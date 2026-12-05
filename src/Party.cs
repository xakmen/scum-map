using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace ScumMap;

/// <summary>Somebody else in the group, as last heard of.</summary>
public sealed class PartyMember
{
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public int Color { get; init; }

    /// <summary>False until their first position arrives, and again once they stop sharing.</summary>
    public bool HasPosition { get; internal set; }
    /// <summary>Smoothed position, in world units.</summary>
    public double X { get; internal set; }
    public double Y { get; internal set; }
    /// <summary>Degrees clockwise from map-up, or null while unknown.</summary>
    public double? Heading { get; internal set; }

    internal double SampleX, SampleY, VelX, VelY, SampleTime;
}

public enum PartyState { Off, Connecting, Online, Reconnecting, Failed }

/// <summary>
/// A group of friends who see each other on the map. The program holds one WebSocket to a small
/// relay server (see server/): it reports the player's position there and hears the others'.
/// Everything here runs on the UI thread; the awaits come back to it.
/// </summary>
public sealed class Party : IDisposable
{
    private const int Protocol = 1;
    /// <summary>Nothing heard from a member for this long: they are drawn faded.</summary>
    private const double StaleSeconds = 25;
    /// <summary>A position is repeated this often even when standing still, so the others know it still holds.</summary>
    private const double RepeatSeconds = 10;

    /// <summary>Arrow colours on offer. The player's own arrow is yellow, so yellow is not among them.</summary>
    public static readonly Brush[] Colors =
    {
        Ui.Make(0xFF, 0xE5, 0x39, 0x35), // red
        Ui.Make(0xFF, 0x4C, 0xC2, 0x4C), // green
        Ui.Make(0xFF, 0x3D, 0x8B, 0xFF), // blue
        Ui.Make(0xFF, 0xA9, 0x5C, 0xE6), // purple
        Ui.Make(0xFF, 0xF2, 0xF2, 0xF2), // white
        Ui.Make(0xFF, 0xFF, 0x8A, 0x1F), // orange
        Ui.Make(0xFF, 0x2C, 0xD3, 0xD3), // cyan
        Ui.Make(0xFF, 0xFF, 0x6F, 0xB5), // pink
    };

    public static Brush ColorOf(int index) => Colors[Math.Clamp(index, 0, Colors.Length - 1)];

    // One way out to the server for everything here, so that a slow route is never waited on (see OpenAsync).
    private static readonly SocketsHttpHandler Handler = new() { ConnectCallback = OpenAsync };
    private static readonly HttpMessageInvoker Invoker = new(Handler);
    private static readonly HttpClient Http = new(Handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(15) };

    /// <summary>
    /// Opens the connection itself instead of leaving it to .NET, which tries the server's addresses one
    /// after another, IPv6 first, and waits some twenty seconds on each that does not answer. Many home
    /// networks hand out IPv6 addresses that lead nowhere; there joining a group took the better part of a minute.
    /// Here IPv4 goes first and no address is given more than a few seconds.
    /// </summary>
    private static async ValueTask<Stream> OpenAsync(SocketsHttpConnectionContext context, CancellationToken stop)
    {
        IPAddress[] addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, stop);
        Exception? last = null;
        foreach (IPAddress address in addresses.OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1))
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
            limit.CancelAfter(TimeSpan.FromSeconds(4));
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), limit.Token);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception e) when (e is SocketException or OperationCanceledException)
            {
                socket.Dispose();
                last = e;
                if (stop.IsCancellationRequested) throw;
            }
        }
        throw last ?? new SocketException((int)SocketError.HostNotFound);
    }

    /// <summary>A whole attempt to get in (find the server, connect, shake hands) may take this long.</summary>
    private static readonly TimeSpan AttemptLimit = TimeSpan.FromSeconds(12);

    private readonly Config cfg;
    private readonly List<PartyMember> members = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly DispatcherTimer frames;
    private readonly SemaphoreSlim sending = new(1, 1);
    private CancellationTokenSource? session;
    private ClientWebSocket? socket;
    private double sendEvery = 1;      // seconds; the server says how often
    private double lastFrame;

    // What was last reported, and when.
    private Location lastSent;
    private double lastSentAt = double.NegativeInfinity;
    private Location? latest;
    private double latestAt;

    /// <summary>The group, its members or the connection changed.</summary>
    public event Action? Changed;
    /// <summary>Somebody moved on the map.</summary>
    public event Action? Moved;

    public PartyState State { get; private set; } = PartyState.Off;
    /// <summary>Why the last attempt failed, in words for the user; empty otherwise.</summary>
    public string Error { get; private set; } = "";
    public bool Busy { get; private set; }
    public IReadOnlyList<PartyMember> Members => members;
    /// <summary>The code of the group the program is in (or is trying to get back into).</summary>
    public string? Code => string.IsNullOrWhiteSpace(cfg.PartyCode) ? null : cfg.PartyCode;

    /// <summary>The server address compiled into the program (see PartyServer in the project file).</summary>
    public static string BuiltInServer =>
        typeof(Party).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "PartyServer")?.Value ?? "";

    public string Server => (string.IsNullOrWhiteSpace(cfg.PartyServer) ? BuiltInServer : cfg.PartyServer).Trim().TrimEnd('/');

    public Party(Config cfg)
    {
        this.cfg = cfg;
        if (string.IsNullOrWhiteSpace(cfg.PartyKey)) cfg.PartyKey = Guid.NewGuid().ToString("N");
        if (cfg.PartyColor < 0 || cfg.PartyColor >= Colors.Length) cfg.PartyColor = Random.Shared.Next(Colors.Length);
        if (string.IsNullOrWhiteSpace(cfg.PartyName)) cfg.PartyName = "Гравець";
        frames = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(66) };
        frames.Tick += (_, _) => OnFrame();
    }

    /// <summary>Goes back into the group the program was in when it was last closed.</summary>
    public void Resume()
    {
        if (Code is string code && State == PartyState.Off) Join(code);
    }

    /// <summary>Letters and digits of a group code as typed or pasted: upper case, no spaces or dashes.</summary>
    public static string CleanCode(string? typed) =>
        new string((typed ?? "").ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());

    /// <summary>Asks the server for a new group and joins it.</summary>
    public async Task CreateAsync()
    {
        if (Busy) return;
        if (!Uri.TryCreate(Server, UriKind.Absolute, out Uri? server)) { Fail("Адресу сервера груп не задано"); return; }
        Busy = true;
        Error = "";
        Changed?.Invoke();
        try
        {
            using HttpResponseMessage reply = await Http.PostAsync(new Uri(server, "/groups"), null);
            reply.EnsureSuccessStatusCode();
            using JsonDocument doc = JsonDocument.Parse(await reply.Content.ReadAsStringAsync());
            string code = CleanCode(doc.RootElement.GetProperty("code").GetString());
            if (code.Length == 0) throw new JsonException("no code");
            Busy = false;
            Join(code);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
        {
            Busy = false;
            Fail("Сервер груп не відповідає. Спробуйте ще раз.");
        }
    }

    /// <summary>Joins the group with this code, leaving the current one. Keeps trying until told to leave.</summary>
    public void Join(string typedCode)
    {
        string code = CleanCode(typedCode);
        if (code.Length == 0) { Fail("Введіть код групи"); return; }
        Stop();
        cfg.PartyCode = code;
        cfg.Save();
        Error = "";
        session = new CancellationTokenSource();
        _ = RunAsync(code, session.Token);
    }

    /// <summary>Connects anew under the current name and colour, if in a group.</summary>
    public void Rejoin()
    {
        if (Code is string code && State != PartyState.Off) Join(code);
    }

    public void Leave()
    {
        Stop();
        cfg.PartyCode = "";
        cfg.Save();
        Error = "";
        Set(PartyState.Off);
    }

    private void Stop()
    {
        session?.Cancel();
        session = null;
        socket = null;
        members.Clear();
        frames.Stop();
    }

    private void Fail(string why)
    {
        Stop();
        Error = why;
        Set(PartyState.Failed);
    }

    private void Set(PartyState state)
    {
        State = state;
        Changed?.Invoke();
        Moved?.Invoke();
    }

    // ---- Connection ----

    private async Task RunAsync(string code, CancellationToken stop)
    {
        if (!Uri.TryCreate(Server, UriKind.Absolute, out Uri? server))
        {
            Fail("Адресу сервера груп не задано");
            return;
        }
        var address = new UriBuilder(new Uri(server, $"/groups/{code}/ws")) { Query = $"v={Protocol}" };
        address.Scheme = server.Scheme == Uri.UriSchemeHttp ? "ws" : "wss";

        int wait = 1;
        bool wasOnline = false;
        var watch = new Stopwatch();
        while (!stop.IsCancellationRequested)
        {
            Set(wasOnline ? PartyState.Reconnecting : PartyState.Connecting);
            using var ws = new ClientWebSocket();
            // Protocol-level pings: they cost nothing on the server and show a dead line within seconds.
            ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
            ws.Options.KeepAliveTimeout = TimeSpan.FromSeconds(15);
            ws.Options.CollectHttpResponseDetails = true;
            watch.Restart();
            try
            {
                using (var attempt = CancellationTokenSource.CreateLinkedTokenSource(stop))
                {
                    attempt.CancelAfter(AttemptLimit);
                    await ws.ConnectAsync(address.Uri, Invoker, attempt.Token);
                }
                Log.Write(cfg, $"group: connected in {watch.ElapsedMilliseconds} ms");
                socket = ws;
                lastSentAt = double.NegativeInfinity;
                await SendAsync(ws, new JsonObject
                {
                    ["t"] = "hello", ["name"] = cfg.PartyName, ["color"] = cfg.PartyColor, ["key"] = cfg.PartyKey,
                }, stop);
                WebSocketCloseStatus? closed = await ReceiveAsync(ws, stop);
                if (stop.IsCancellationRequested) return;
                Log.Write(cfg, $"group: connection closed by the server ({(int?)closed}) after {watch.Elapsed.TotalSeconds:0} s");
                if ((int?)closed == 4000) { cfg.PartyCode = ""; cfg.Save(); Fail("Групу відкрито в іншій копії програми"); return; }
                if (State == PartyState.Online) { wasOnline = true; wait = 1; }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e) when (e is WebSocketException or HttpRequestException or IOException or OperationCanceledException or JsonException)
            {
                if (stop.IsCancellationRequested) return;
                Log.Write(cfg, $"group: {(State == PartyState.Online ? "connection lost" : "could not connect")} after {watch.ElapsedMilliseconds} ms, "
                    + $"http {(int)ws.HttpStatusCode}: {e.GetType().Name}: {e.Message}");
                // The server turned the handshake down: trying again would not help.
                string? refusal = ws.HttpStatusCode switch
                {
                    HttpStatusCode.NotFound => "Групи з таким кодом немає",
                    HttpStatusCode.Forbidden => "Група заповнена",
                    HttpStatusCode.UpgradeRequired => "Ця версія програми застара для груп — оновіть її",
                    _ => null,
                };
                if (refusal is not null)
                {
                    cfg.PartyCode = "";
                    cfg.Save();
                    Fail(refusal);
                    return;
                }
                if (State == PartyState.Online) { wasOnline = true; wait = 1; }
            }
            finally
            {
                if (ReferenceEquals(socket, ws)) socket = null;
            }

            members.Clear();
            Set(wasOnline ? PartyState.Reconnecting : PartyState.Connecting);
            try { await Task.Delay(TimeSpan.FromSeconds(wait), stop); }
            catch (OperationCanceledException) { return; }
            wait = Math.Min(wait * 2, 30);
        }
    }

    private async Task SendAsync(ClientWebSocket ws, JsonObject message, CancellationToken stop)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(message.ToJsonString());
        await sending.WaitAsync(stop);
        try { await ws.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, stop); }
        finally { sending.Release(); }
    }

    /// <summary>Sends without waiting; a failure shows up in the receive loop, which reconnects.</summary>
    private async void Post(JsonObject message)
    {
        if (socket is not { State: WebSocketState.Open } ws || session is not { } current) return;
        try { await SendAsync(ws, message, current.Token); }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException or IOException) { }
    }

    /// <returns>The close status, once the server or the network ends the connection.</returns>
    private async Task<WebSocketCloseStatus?> ReceiveAsync(ClientWebSocket ws, CancellationToken stop)
    {
        var buffer = new byte[4096];
        using var text = new MemoryStream();
        while (ws.State == WebSocketState.Open)
        {
            ValueWebSocketReceiveResult part = await ws.ReceiveAsync(buffer.AsMemory(), stop);
            if (part.MessageType == WebSocketMessageType.Close) return ws.CloseStatus;
            text.Write(buffer, 0, part.Count);
            if (!part.EndOfMessage) continue;
            if (text.Length <= 64 * 1024 && part.MessageType == WebSocketMessageType.Text)
            {
                try
                {
                    using JsonDocument doc = JsonDocument.Parse(text.GetBuffer().AsMemory(0, (int)text.Length));
                    Handle(doc.RootElement);
                }
                catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
                {
                    // A message this version does not understand: skip it.
                }
            }
            text.SetLength(0);
        }
        return ws.CloseStatus;
    }

    private static double? Number(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private void Handle(JsonElement m)
    {
        if (m.ValueKind != JsonValueKind.Object) return;
        string? type = m.TryGetProperty("t", out JsonElement t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
        int id = (int)(Number(m, "id") ?? 0);
        switch (type)
        {
            case "welcome":
                members.Clear();
                sendEvery = Math.Clamp((Number(m, "every") ?? 1000) / 1000, 0.25, 30);
                foreach (JsonElement other in m.GetProperty("members").EnumerateArray())
                {
                    PartyMember member = Add(other);
                    if (Number(other, "x") is double x && Number(other, "y") is double y) Place(member, x, y, Number(other, "yaw"));
                }
                Error = "";
                Log.Write(cfg, $"group: in, {members.Count} others");
                Set(PartyState.Online);
                // The others should not wait for the next step to learn where we are.
                if (latest is Location known && clock.Elapsed.TotalSeconds - latestAt < 5) Report(known);
                break;

            case "join":
                members.RemoveAll(o => o.Id == id);
                Add(m);
                Changed?.Invoke();
                break;

            case "leave":
                if (members.RemoveAll(o => o.Id == id) > 0) { Changed?.Invoke(); Moved?.Invoke(); }
                break;

            case "pos":
                if (members.Find(o => o.Id == id) is PartyMember mover && Number(m, "x") is double px && Number(m, "y") is double py)
                    Place(mover, px, py, Number(m, "yaw"));
                break;

            case "hide":
                if (members.Find(o => o.Id == id) is PartyMember hidden && hidden.HasPosition)
                {
                    hidden.HasPosition = false;
                    Changed?.Invoke();
                    Moved?.Invoke();
                }
                break;
        }
    }

    private PartyMember Add(JsonElement m)
    {
        string name = m.TryGetProperty("name", out JsonElement n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
        if (name.Length > 24) name = name[..24];
        var member = new PartyMember { Id = (int)(Number(m, "id") ?? 0), Name = name, Color = (int)(Number(m, "color") ?? 0) };
        members.Add(member);
        return member;
    }

    // ---- The others' movement, smoothed between reports like the player's own ----

    private double SignX => Math.Sign(cfg.WorldRightX - cfg.WorldLeftX);
    private double SignY => Math.Sign(cfg.WorldBottomY - cfg.WorldTopY);

    private void Place(PartyMember m, double x, double y, double? yaw)
    {
        double now = clock.Elapsed.TotalSeconds, dt = now - m.SampleTime;
        double dx = x - m.SampleX, dy = y - m.SampleY;
        bool appeared = !m.HasPosition;

        // A jump this big is a teleport or a respawn, and after a long silence the old speed means nothing.
        if (appeared || Math.Sqrt(dx * dx + dy * dy) > 20000 || dt > sendEvery * 4 + 1)
        {
            m.VelX = m.VelY = 0;
            m.X = x;
            m.Y = y;
        }
        else if (dt > 0.1)
        {
            m.VelX = dx / dt;
            m.VelY = dy / dt;
        }
        m.SampleX = x;
        m.SampleY = y;
        m.SampleTime = now;
        m.HasPosition = true;

        if (yaw is double degrees)
        {
            double rad = (degrees + cfg.YawOffset) * Math.PI / 180;
            m.Heading = Math.Atan2(Math.Cos(rad) * SignX, -(Math.Sin(rad) * SignY)) * 180 / Math.PI;
        }
        else if (Math.Sqrt(m.VelX * m.VelX + m.VelY * m.VelY) > 60)
        {
            m.Heading = Math.Atan2(m.VelX * SignX, -(m.VelY * SignY)) * 180 / Math.PI;
        }

        if (appeared) Changed?.Invoke();
        if (!frames.IsEnabled)
        {
            lastFrame = now;
            frames.Start();
        }
        Moved?.Invoke();
    }

    private void OnFrame()
    {
        double now = clock.Elapsed.TotalSeconds, dt = now - lastFrame;
        lastFrame = now;
        double k = 1 - Math.Exp(-dt * 8);
        bool moving = false;
        foreach (PartyMember m in members)
        {
            if (!m.HasPosition) continue;
            // Predict a little past the last report, but never further than about one interval.
            double since = now - m.SampleTime, ahead = Math.Min(since, sendEvery * 1.5);
            double targetX = m.SampleX + m.VelX * ahead, targetY = m.SampleY + m.VelY * ahead;
            m.X += (targetX - m.X) * k;
            m.Y += (targetY - m.Y) * k;
            bool settled = Math.Abs(targetX - m.X) < 5 && Math.Abs(targetY - m.Y) < 5;
            bool predicting = since < sendEvery * 1.5 && (m.VelX != 0 || m.VelY != 0);
            if (!settled || predicting) moving = true;
        }
        Moved?.Invoke();
        if (!moving) frames.Stop();
    }

    /// <summary>True when nothing has been heard from the member for a while (game minimised, connection lost).</summary>
    public bool IsStale(PartyMember m) => clock.Elapsed.TotalSeconds - m.SampleTime > StaleSeconds;

    // ---- The player's own position ----

    /// <summary>Takes every position the game gives; passes on only as many as the server asked for.</summary>
    public void Report(Location loc)
    {
        double now = clock.Elapsed.TotalSeconds;
        latest = loc;
        latestAt = now;
        if (State != PartyState.Online || !cfg.PartyShare) return;

        double since = now - lastSentAt;
        if (since < sendEvery) return;
        bool moved = Math.Abs(loc.X - lastSent.X) + Math.Abs(loc.Y - lastSent.Y) > 30
            || (loc.Yaw is double a && lastSent.Yaw is double b && Math.Abs(((a - b) % 360 + 540) % 360 - 180) > 3)
            || loc.Yaw.HasValue != lastSent.Yaw.HasValue;
        if (!moved && since < RepeatSeconds) return;

        lastSent = loc;
        lastSentAt = now;
        Post(new JsonObject
        {
            ["t"] = "pos",
            ["x"] = Math.Round(loc.X), ["y"] = Math.Round(loc.Y), ["z"] = Math.Round(loc.Z),
            ["yaw"] = loc.Yaw is double yaw ? Math.Round(yaw, 1) : null,
        });
    }

    /// <summary>Starts or stops telling the group where the player is; staying in it either way.</summary>
    public void SetSharing(bool on)
    {
        cfg.PartyShare = on;
        cfg.Save();
        lastSentAt = double.NegativeInfinity;
        if (!on) Post(new JsonObject { ["t"] = "hide" });
        else if (latest is Location known && clock.Elapsed.TotalSeconds - latestAt < 5) Report(known);
        Changed?.Invoke();
    }

    // ---- Drawing ----

    /// <summary>
    /// Draws the others as arrows in their colours with their names underneath.
    /// On the minimap (a centre and a reach are given) those out of view become pointers on the rim.
    /// </summary>
    /// <param name="turned">Degrees the map itself is turned by, taken off every arrow's heading.</param>
    public void Draw(DrawingContext dc, Func<double, double, Point> toScreen, double width, double height,
        double scale, double dip, Point? rimCentre = null, double rimReach = 0, double turned = 0)
    {
        foreach (PartyMember m in members)
        {
            if (!m.HasPosition) continue;
            Point at = toScreen(m.X, m.Y);
            Brush fill = ColorOf(m.Color);
            bool faded = IsStale(m);
            if (faded) dc.PushOpacity(0.45);

            if (rimCentre is Point centre && (at - centre).Length > rimReach)
            {
                Vector to = at - centre;
                to.Normalize();
                Point rim = centre + to * rimReach;
                dc.PushTransform(new TranslateTransform(rim.X, rim.Y));
                dc.PushTransform(new RotateTransform(Math.Atan2(to.X, -to.Y) * 180 / Math.PI));
                dc.DrawGeometry(fill, RimPen, RimPointer);
                dc.Pop();
                dc.Pop();
            }
            else if (at.X > -40 && at.Y > -40 && at.X < width + 40 && at.Y < height + 40)
            {
                MapView.DrawPlayer(dc, at, m.Heading - turned, scale, fill);
                FormattedText name = MapView.Text(m.Name, 11 + scale, Brushes.White, dip);
                MapView.DrawPill(dc, name, at.X, at.Y + 12 * scale + name.Height / 2 + 3);
            }
            if (faded) dc.Pop();
        }
    }

    private static readonly Pen RimPen = MapView.FrozenPen(System.Windows.Media.Colors.Black, 1.5);
    private static readonly Geometry RimPointer = MakeRimPointer();

    private static Geometry MakeRimPointer()
    {
        var pointer = new StreamGeometry();
        using (StreamGeometryContext g = pointer.Open())
        {
            g.BeginFigure(new Point(0, -9), isFilled: true, isClosed: true);
            g.LineTo(new Point(6, 5), true, false);
            g.LineTo(new Point(-6, 5), true, false);
        }
        pointer.Freeze();
        return pointer;
    }

    public void Dispose() => Stop();
}
