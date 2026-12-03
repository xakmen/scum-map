// The relay behind SCUM Map's groups: friends who joined the same group see each other on the map.
//
//   POST /groups             -> {"code":"ABC234"}   makes a group
//   GET  /groups/CODE/ws?v=1 -> WebSocket           joins it (404 no such group, 403 full, 426 program too old)
//
// One Durable Object is one group. It keeps nothing but the fact that the group exists;
// names and positions live only with the open connections and vanish with them.
//
// Messages are JSON with a type in "t". From a member:
//   {"t":"hello","name":"...","color":3,"key":"..."}   first, once; "key" tells a reconnect from a newcomer
//   {"t":"pos","x":1,"y":2,"z":3,"yaw":90}             where they are (yaw may be null)
//   {"t":"hide"}                                        stopped sharing
//   anything else with a "t"                            passed on to the others as it is
// To a member: "welcome" (own id, everyone present, how often to send), "join", "leave",
// and the others' messages with the sender's "id" added.

import { DurableObject } from "cloudflare:workers";

const PROTOCOL = 1;          // newest protocol this server speaks
const OLDEST_SUPPORTED = 1;  // clients below this are told to update
const ALPHABET = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // no 0/O, 1/I
const CODE_LENGTH = 6;
const MAX_MEMBERS = 16;
const MAX_MESSAGE = 1024;                    // characters
const SEND_EVERY_MS = 1000;                  // how often a moving member should report; clients obey this
const BURST = 10, PER_SECOND = 4;            // per-connection message allowance
const EMPTY_FOR_MS = 30 * 24 * 3600 * 1000;  // an unused group is forgotten after this

const json = (body, status = 200) => Response.json(body, { status });

export default {
	async fetch(request, env) {
		const url = new URL(request.url);
		const parts = url.pathname.split("/").filter(Boolean);

		if (parts.length === 1 && parts[0] === "groups" && request.method === "POST") {
			for (let attempt = 0; attempt < 5; attempt++) {
				const code = randomCode();
				if (await room(env, code).create()) return json({ code });
			}
			return json({ error: "busy" }, 503);
		}

		if (parts.length === 3 && parts[0] === "groups" && parts[2] === "ws" && request.method === "GET") {
			if (request.headers.get("Upgrade") !== "websocket") return json({ error: "websocket expected" }, 426);
			const version = Number(url.searchParams.get("v"));
			if (!(version >= OLDEST_SUPPORTED)) return json({ error: "update" }, 426);
			const code = parts[1].toUpperCase();
			if (!isCode(code)) return json({ error: "no such group" }, 404);
			return room(env, code).fetch(request);
		}

		if (parts.length === 0) return new Response(`SCUM Map groups, protocol ${PROTOCOL}\n`);
		return json({ error: "not found" }, 404);
	},
};

const room = (env, code) => env.ROOMS.get(env.ROOMS.idFromName(code));

function randomCode() {
	const bytes = crypto.getRandomValues(new Uint8Array(CODE_LENGTH));
	let code = "";
	for (const b of bytes) code += ALPHABET[b % ALPHABET.length]; // 32 letters: no bias
	return code;
}

function isCode(code) {
	if (code.length !== CODE_LENGTH) return false;
	for (const c of code) if (!ALPHABET.includes(c)) return false;
	return true;
}

const finite = (v) => (typeof v === "number" && Number.isFinite(v) ? v : null);

export class Room extends DurableObject {
	// Message allowance per connection. Lost when the object sleeps, which only resets it to full.
	budgets = new Map();

	/** Marks the group as existing. False when the code is already taken. */
	async create() {
		if (await this.ctx.storage.get("created")) return false;
		await this.ctx.storage.put("created", Date.now());
		await this.ctx.storage.setAlarm(Date.now() + EMPTY_FOR_MS);
		return true;
	}

	async fetch(request) {
		if (!(await this.ctx.storage.get("created"))) return json({ error: "no such group" }, 404);
		if (this.ctx.getWebSockets().length >= MAX_MEMBERS) return json({ error: "full" }, 403);

		const [client, server] = Object.values(new WebSocketPair());
		this.ctx.acceptWebSocket(server);
		server.serializeAttachment({ id: this.freeId(), name: null, color: 0, key: null, pos: null });
		return new Response(null, { status: 101, webSocket: client });
	}

	freeId() {
		const taken = new Set(this.ctx.getWebSockets().map((ws) => ws.deserializeAttachment()?.id));
		for (let id = 1; ; id++) if (!taken.has(id)) return id;
	}

	/** Everyone who has said hello, except the given connection. */
	others(except) {
		return this.ctx.getWebSockets().filter((ws) => ws !== except && ws.deserializeAttachment()?.name != null);
	}

	send(ws, message) {
		try {
			ws.send(typeof message === "string" ? message : JSON.stringify(message));
		} catch {
			// The connection is already gone; its close event does the tidying up.
		}
	}

	broadcast(except, message) {
		const text = JSON.stringify(message);
		for (const ws of this.others(except)) this.send(ws, text);
	}

	allowed(ws) {
		const now = Date.now();
		const b = this.budgets.get(ws) ?? { left: BURST, at: now };
		b.left = Math.min(BURST, b.left + ((now - b.at) / 1000) * PER_SECOND);
		b.at = now;
		this.budgets.set(ws, b);
		if (b.left < 1) return false;
		b.left -= 1;
		return true;
	}

	async webSocketMessage(ws, raw) {
		if (typeof raw !== "string" || raw.length > MAX_MESSAGE) return ws.close(1009, "too big");
		if (!this.allowed(ws)) return; // talking too fast: dropped, the next position replaces it anyway

		let message;
		try {
			message = JSON.parse(raw);
		} catch {
			return;
		}
		if (message === null || typeof message !== "object" || typeof message.t !== "string" || message.t.length > 16) return;

		const me = ws.deserializeAttachment();
		if (!me) return;

		if (message.t === "hello") {
			if (me.name != null) return;
			me.name = String(message.name ?? "").replace(/[\u0000-\u001f\u007f]/g, "").trim().slice(0, 24) || "Гравець";
			me.color = Math.max(0, Math.min(31, Math.trunc(Number(message.color)) || 0));
			me.key = typeof message.key === "string" ? message.key.slice(0, 40) : null;

			// The same program coming back after a lost connection replaces its old self.
			if (me.key) {
				for (const old of this.ctx.getWebSockets()) {
					const them = old.deserializeAttachment();
					if (old === ws || !them || them.key !== me.key) continue;
					if (them.name != null) this.broadcast(old, { t: "leave", id: them.id });
					old.serializeAttachment({ ...them, name: null, key: null });
					old.close(4000, "replaced");
				}
			}
			ws.serializeAttachment(me);

			const members = this.others(ws).map((other) => {
				const a = other.deserializeAttachment();
				return { id: a.id, name: a.name, color: a.color, ...(a.pos ?? {}) };
			});
			this.send(ws, { t: "welcome", v: PROTOCOL, you: me.id, every: SEND_EVERY_MS, members });
			this.broadcast(ws, { t: "join", id: me.id, name: me.name, color: me.color });
			return;
		}

		if (me.name == null) return; // nothing counts before hello

		if (message.t === "pos") {
			const x = finite(message.x), y = finite(message.y);
			if (x === null || y === null) return;
			me.pos = { x, y, z: finite(message.z) ?? 0, yaw: finite(message.yaw) };
			ws.serializeAttachment(me);
			this.broadcast(ws, { t: "pos", id: me.id, ...me.pos });
			return;
		}

		if (message.t === "hide") {
			me.pos = null;
			ws.serializeAttachment(me);
			this.broadcast(ws, { t: "hide", id: me.id });
			return;
		}

		if (["welcome", "join", "leave"].includes(message.t)) return; // only the server says these
		this.broadcast(ws, { ...message, id: me.id });
	}

	async left(ws) {
		this.budgets.delete(ws);
		const me = ws.deserializeAttachment();
		if (me?.name != null) this.broadcast(ws, { t: "leave", id: me.id });
		if (this.ctx.getWebSockets().every((other) => other === ws))
			await this.ctx.storage.setAlarm(Date.now() + EMPTY_FOR_MS);
	}

	async webSocketClose(ws) {
		await this.left(ws);
	}

	async webSocketError(ws) {
		await this.left(ws);
	}

	/** Nobody came back for a long time: the group is forgotten and its code becomes free. */
	async alarm() {
		if (this.ctx.getWebSockets().length === 0) await this.ctx.storage.deleteAll();
	}
}
