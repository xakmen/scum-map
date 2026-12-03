// Talks to a running server the way two copies of the program would, and checks the answers.
//   node test/smoke.mjs [http://127.0.0.1:8787]
import http from "node:http";
import https from "node:https";

const base = process.argv[2] ?? "http://127.0.0.1:8787";
const wsBase = base.replace(/^http/, "ws");
let failed = 0;

function check(what, pass) {
	if (!pass) failed++;
	console.log(`${pass ? "PASS" : "FAIL"}  ${what}`);
}

/** A connection that queues what it receives, so the test can await messages one by one. */
function connect(code, version = 1) {
	const ws = new WebSocket(`${wsBase}/groups/${code}/ws?v=${version}`);
	const queue = [], waiting = [];
	ws.addEventListener("message", (e) => {
		const message = JSON.parse(e.data);
		const taker = waiting.shift();
		if (taker) taker(message);
		else queue.push(message);
	});
	return {
		ws,
		opened: new Promise((resolve) => {
			ws.addEventListener("open", () => resolve(true));
			ws.addEventListener("error", () => resolve(false));
		}),
		closed: new Promise((resolve) => ws.addEventListener("close", (e) => resolve(e.code))),
		send: (message) => ws.send(JSON.stringify(message)),
		next: () =>
			queue.length > 0
				? Promise.resolve(queue.shift())
				: new Promise((resolve, reject) => {
						waiting.push(resolve);
						setTimeout(() => reject(new Error("no message within 3 s")), 3000);
					}),
		quiet: async (ms = 400) => {
			await new Promise((resolve) => setTimeout(resolve, ms));
			return queue.length === 0;
		},
	};
}

/** The HTTP status a WebSocket handshake is turned down with (fetch may not send Upgrade itself). */
const refusal = (path) =>
	new Promise((resolve, reject) => {
		const request = (base.startsWith("https") ? https : http).get(base + path, {
			headers: { Connection: "Upgrade", Upgrade: "websocket", "Sec-WebSocket-Version": "13", "Sec-WebSocket-Key": "dGhlIHNhbXBsZSBub25jZQ==" },
		});
		request.on("response", (response) => { response.resume(); resolve(response.statusCode); });
		request.on("upgrade", (_, socket) => { socket.destroy(); resolve(101); });
		request.on("error", reject);
	});

try {
	const made = await fetch(base + "/groups", { method: "POST" });
	const { code } = await made.json();
	check(`group made: ${code}`, made.status === 200 && /^[A-HJ-NP-Z2-9]{6}$/.test(code));

	check("unknown group refused", !(await connect("ZZZZZZ").opened));
	check("unknown group is 404", (await refusal("/groups/ZZZZZZ/ws?v=1")) === 404);
	check("old program is 426", (await refusal(`/groups/${code}/ws?v=0`)) === 426);

	const a = connect(code);
	check("first member connects", await a.opened);
	a.send({ t: "pos", x: 1, y: 2 }); // before hello: ignored
	a.send({ t: "hello", name: "  Аня\u0007  ", color: 2, key: "key-a" });
	const welcomeA = await a.next();
	check("welcome with own id, nobody else", welcomeA.t === "welcome" && welcomeA.you >= 1 && welcomeA.members.length === 0 && welcomeA.every > 0);
	a.send({ t: "pos", x: 100.5, y: -200, z: 3, yaw: 90 });

	const b = connect(code.toLowerCase());
	check("second member connects (lower-case code)", await b.opened);
	b.send({ t: "hello", name: "Borys", color: 5, key: "key-b" });
	const welcomeB = await b.next();
	const seenA = welcomeB.members[0];
	check("newcomer gets the first member with name and position",
		welcomeB.members.length === 1 && seenA.name === "Аня" && seenA.color === 2 && seenA.x === 100.5 && seenA.y === -200 && seenA.yaw === 90);
	check("ids differ", welcomeB.you !== welcomeA.you);

	const join = await a.next();
	check("first member hears the join", join.t === "join" && join.id === welcomeB.you && join.name === "Borys" && join.color === 5);

	b.send({ t: "pos", x: 7, y: 8, z: 9, yaw: null });
	const pos = await a.next();
	check("position relayed with the sender's id", pos.t === "pos" && pos.id === welcomeB.you && pos.x === 7 && pos.y === 8 && pos.yaw === null);
	check("sender does not hear itself", await b.quiet());

	b.send({ t: "pos", x: "nope", y: 1 });
	b.send({ t: "leave", id: welcomeA.you }); // a member may not speak for the server
	b.send({ t: "ping-map", x: 5, y: 6, id: 999 });
	const custom = await a.next();
	check("unknown type passed on, id cannot be forged", custom.t === "ping-map" && custom.id === welcomeB.you && custom.x === 5);

	b.send({ t: "hide" });
	const hide = await a.next();
	check("hide relayed", hide.t === "hide" && hide.id === welcomeB.you);

	// The same program reconnecting replaces its old connection.
	const b2 = connect(code);
	await b2.opened;
	b2.send({ t: "hello", name: "Borys", color: 5, key: "key-b" });
	const welcomeB2 = await b2.next();
	check("reconnect sees one other member, not its old self", welcomeB2.members.length === 1 && welcomeB2.members[0].name === "Аня");
	check("old connection closed as replaced", (await b.closed) === 4000);
	const first = await a.next(), second = await a.next();
	check("others hear leave then join", first.t === "leave" && first.id === welcomeB.you && second.t === "join");

	b2.ws.close();
	const leave = await a.next();
	check("leaving is announced", leave.t === "leave" && leave.id === welcomeB2.you);

	// Flooding: the allowance lets a burst through and drops the rest.
	const c = connect(code);
	await c.opened;
	c.send({ t: "hello", name: "C", color: 0, key: "key-c" });
	await c.next();
	await a.next(); // C's join
	for (let i = 0; i < 60; i++) c.send({ t: "pos", x: i, y: 0 });
	await new Promise((resolve) => setTimeout(resolve, 600));
	let got = 0;
	while (!(await a.quiet(50))) { await a.next(); got++; }
	check(`flood of 60 cut down (${got} passed)`, got > 0 && got <= 15);

	c.send({ t: "x".repeat(2000) });
	check("oversized message closes the connection", (await c.closed) === 1009);

	a.ws.close();
} catch (e) {
	failed++;
	console.log("FAIL  " + e.stack);
}
console.log(failed === 0 ? "ALL PASS" : `${failed} FAILED`);
process.exit(failed);
