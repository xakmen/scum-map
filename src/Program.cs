using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ScumMap;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Developer checks that need neither the game nor a visible window.
        if (args.Length >= 2 && args[0] == "--selftest") return SelfTest(args[1]);
        if (args.Length >= 5 && args[0] == "--snapshot") return Snapshot(args);
        if (args.Length >= 3 && args[0] == "--snapshot-panel") return SnapshotPanel(args);
        if (args.Length >= 2 && args[0] == "--bench") return Bench(args);
        if (args.Length >= 2 && args[0] == "--make-icon") return MakeIcon(args[1]);
        if (args.Length >= 2 && args[0] == "--show-full") return ShowFullTest(args[1], args.Length >= 3 && args[2] == "soft");
        if (args.Length >= 2 && args[0] == "--arrive") return ArriveTest(args[1]);
        if (args.Length >= 4 && args[0] == "--build-roads") return BuildRoads(args);
        if (args.Length >= 6 && args[0] == "--route") return RouteTest(args);
        if (args.Length >= 3 && args[0] == "--apply-update-test") return ApplyUpdateTest(args);
        if (args.Length >= 3 && args[0] == "--check-update") return CheckUpdateTest(args);
        if (args.Length >= 3 && args[0] == "--party-test") return PartyTest(args[1], args[2]);

        using var single = new Mutex(initiallyOwned: true, "ScumMap.SingleInstance", out bool isFirst);
        if (!isFirst) return 0;

        Config cfg = Config.Load();
        if (!File.Exists(Config.FilePath)) cfg.Save(); // write the defaults so they can be edited

        if (cfg.SoftwareRendering) RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        Log.Write(cfg, $"start: software rendering={cfg.SoftwareRendering}");

        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        return app.Run(new MainWindow(cfg));
    }

    /// <summary>Parses sample clipboard strings and checks a few pure functions; writes the results to a file.</summary>
    private static int SelfTest(string outPath)
    {
        (string Text, bool Ok, double X, double Y, double? Yaw)[] cases =
        {
            // Real sample copied from the game.
            ("{X=249461.734 Y=599938.812 Z=20697.844|P=344.329193 Y=124.945000 R=0.000000}", true, 249461.734, 599938.812, 124.945),
            ("{X=163085.000 Y=-274347.500 Z=19286.000|P=0.000000 Y=91.500000 R=0.000000}", true, 163085, -274347.5, 91.5),
            ("X=163085.000 Y=-274347.500 Z=19286.000", true, 163085, -274347.5, null),
            ("#Teleport 163085.000 -274347.500 19286.000", true, 163085, -274347.5, null),
            ("#Teleport 163085 -274347.5 19286 45", true, 163085, -274347.5, 45),
            ("163085.0, -274347.5, 19286.0", true, 163085, -274347.5, null),
            ("hello world", false, 0, 0, null),
            ("call me on 555 123 4567 tomorrow", false, 0, 0, null),
            ("", false, 0, 0, null),
        };

        var sb = new StringBuilder();
        int failed = 0;
        void Check(string what, bool pass)
        {
            if (!pass) failed++;
            sb.AppendLine($"{(pass ? "PASS" : "FAIL")}  {what}");
        }

        foreach (var c in cases)
        {
            bool ok = LocationParser.TryParse(c.Text, out Location loc);
            Check($"parse \"{c.Text}\"", ok == c.Ok && (!ok || (loc.X == c.X && loc.Y == c.Y && loc.Yaw == c.Yaw)));
        }

        var cfg = new Config();
        // The two ends of a route on the reference site, with the sector codes it shows for them.
        Check("sector code A2K8", MapView.SectorCode(cfg, -109043, -337618) == "A2K8");
        Check("sector code B1K1", MapView.SectorCode(cfg, -306511, -213950) == "B1K1");
        Check("sector outside the map", MapView.SectorCode(cfg, 9e6, 0) == "--");

        Check("tag v1.2.3", Updater.ParseTag("v1.2.3") == new Version(1, 2, 3));
        Check("tag 0.4", Updater.ParseTag("0.4") == new Version(0, 4, 0));
        Check("tag nightly", Updater.ParseTag("nightly") is null);
        Check("newer tag wins", Updater.ParseTag("v0.10.0") > Updater.ParseTag("v0.9.9"));
        Check("repo accepted", Updater.IsValidRepo("owner/name-1.x"));
        Check("repo with path rejected", !Updater.IsValidRepo("owner/name/../x"));
        Check("repo empty rejected", !Updater.IsValidRepo(""));

        sb.AppendLine(failed == 0 ? "ALL PASS" : $"{failed} FAILED");
        File.WriteAllText(outPath, sb.ToString());
        return failed;
    }

    /// <summary>--route out.txt x1 y1 x2 y2 : computes one route and writes its length, time and surface split.</summary>
    private static int RouteTest(string[] args)
    {
        double P(int i) => double.Parse(args[i], CultureInfo.InvariantCulture);
        Config cfg = Config.Load();
        RoadGrid? grid = RoadGrid.TryLoad(RoadGrid.DefaultPath);
        if (grid is null) { File.WriteAllText(args[1], "no data/roads.bin"); return 1; }

        double[] kmh = { cfg.SpeedOffRoadKmh, cfg.SpeedWaterKmh, cfg.SpeedDirtKmh, cfg.SpeedPavedKmh };
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Route? route = Router.Find(grid, cfg, P(2), P(3), P(4), P(5), kmh, CancellationToken.None);
        watch.Stop();
        File.WriteAllText(args[1], route is null
            ? "no route"
            : string.Create(CultureInfo.InvariantCulture,
                $"total {route.TotalMetres:0} m, {route.TotalSeconds / 60:0.0} min, {route.Points.Length} points, search {watch.ElapsedMilliseconds} ms\n" +
                $"paved {route.MetresByKind[RoadGrid.Paved]:0} m, dirt {route.MetresByKind[RoadGrid.Dirt]:0} m, " +
                $"off-road {route.MetresByKind[RoadGrid.Land]:0} m, water {route.MetresByKind[RoadGrid.Water]:0} m\n"));
        return route is null ? 2 : 0;
    }

    /// <summary>--build-roads tilesDir perSide outDir : recognises roads and writes roads.bin plus previews.</summary>
    private static int BuildRoads(string[] args)
    {
        string outDir = args[3];
        Directory.CreateDirectory(outDir);
        var log = new StringBuilder();
        try
        {
            int perSide = int.Parse(args[2], CultureInfo.InvariantCulture);
            RoadGrid grid = RoadBuilder.Build(args[1], perSide, shrink: perSide * 1280 / 2560, s => log.AppendLine(s));
            grid.Save(Path.Combine(outDir, "roads.bin"));
            RoadBuilder.SavePreview(grid, Path.Combine(outDir, "roads-snow.png"), new Int32Rect(880, 250, 350, 350));
            RoadBuilder.SavePreview(grid, Path.Combine(outDir, "roads-town.png"), new Int32Rect(250, 150, 350, 350));
            RoadBuilder.SavePreview(grid, Path.Combine(outDir, "roads-south.png"), new Int32Rect(900, 2000, 700, 500));
            log.AppendLine("saved");
            return 0;
        }
        catch (Exception e)
        {
            log.AppendLine(e.ToString());
            return 1;
        }
        finally
        {
            File.WriteAllText(Path.Combine(outDir, "roads-build.log"), log.ToString());
        }
    }

    /// <summary>--apply-update-test zip log : runs the file-swap step against this folder, without restarting.</summary>
    private static int ApplyUpdateTest(string[] args)
    {
        try
        {
            string staging = Path.Combine(Path.GetTempPath(), "ScumMapUpdateTest", "files");
            Directory.CreateDirectory(Path.GetDirectoryName(staging)!);
            Updater.Apply(args[1], staging, AppContext.BaseDirectory, restart: false);
            File.WriteAllText(args[2], "apply script started");
            return 0;
        }
        catch (Exception e)
        {
            File.WriteAllText(args[2], e.ToString());
            return 1;
        }
    }

    /// <summary>--check-update owner/repo log : asks GitHub for the latest release and reports what was understood.</summary>
    private static int CheckUpdateTest(string[] args)
    {
        var updater = new Updater(new Config { UpdateRepo = args[1] });
        updater.CheckAsync().GetAwaiter().GetResult();
        // With "install", also download the update and swap the files (without restarting).
        if (args.Length >= 4 && args[3] == "install" && updater.UpdateAvailable)
        {
            bool started = updater.DownloadAndApplyAsync(restart: false).GetAwaiter().GetResult();
            File.WriteAllText(args[2], $"install started {started}, status: {updater.Status}");
            return started ? 0 : 1;
        }
        File.WriteAllText(args[2], $"current {Updater.Current}, latest {updater.Latest}, package {updater.PackageFound}, available {updater.UpdateAvailable}, status: {updater.Status}");
        return 0;
    }

    /// <summary>
    /// --party-test http://server outDir : three copies of the group client talk through a real server
    /// (a local "wrangler dev" or the deployed one); writes what happened and pictures of the result.
    /// </summary>
    private static int PartyTest(string server, string outDir)
    {
        // Awaits must come back to this thread, as they do inside the running program.
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        Directory.CreateDirectory(outDir);
        var sb = new StringBuilder();
        int failed = 0;
        void Check(string what, bool pass)
        {
            if (!pass) failed++;
            sb.AppendLine($"{(pass ? "PASS" : "FAIL")}  {what}");
        }
        bool Wait(Func<bool> until, double seconds = 8)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (!until() && watch.Elapsed.TotalSeconds < seconds) Pump(0.05);
            return until();
        }
        Config Settings(string name, int color)
        {
            Config c = Config.Unsaved();
            c.PartyServer = server;
            c.PartyName = name;
            c.PartyColor = color;
            return c;
        }

        try
        {
            Config mine = Settings("Я", 4);
            Services s = MakeServices(mine, out MapLayers layers);
            Party me = s.Party;
            Config annaSettings = Settings("Анна", 0), borysSettings = Settings("Борис", 2);
            var anna = new Party(annaSettings);
            var borys = new Party(borysSettings);

            _ = me.CreateAsync();
            Check("group made and joined", Wait(() => me.State == PartyState.Online) && me.Code is { Length: 6 });
            sb.AppendLine($"      code {me.Code}");
            string code = me.Code ?? "";

            anna.Join(code.ToLowerInvariant());
            borys.Join(" " + code[..3] + "-" + code[3..] + " ");
            Check("two friends joined (lower case, with a dash)", Wait(() => anna.State == PartyState.Online && borys.State == PartyState.Online));
            Check("everyone sees the two others", Wait(() => me.Members.Count == 2 && anna.Members.Count == 2 && borys.Members.Count == 2));
            Check("names and colours arrive", me.Members.Any(m => m.Name == "Анна" && m.Color == 0) && me.Members.Any(m => m.Name == "Борис" && m.Color == 2));

            double x = -109043, y = -337618;
            s.Player.SetStatus(TrackerStatus.Tracking);
            s.Player.AddSample(new Location(x, y, 0, 40));
            me.Report(new Location(x, y, 0, 40));
            anna.Report(new Location(x + 9000, y + 4000, 0, 200));   // 100 m away
            borys.Report(new Location(x - 150000, y + 90000, 0, null)); // far off: a pointer on the minimap's rim
            PartyMember? Seen(Party by, string name) => by.Members.FirstOrDefault(m => m.Name == name);
            Check("positions arrive", Wait(() => Seen(me, "Анна") is { HasPosition: true } && Seen(me, "Борис") is { HasPosition: true }
                && Seen(anna, "Я") is { HasPosition: true }));
            Check("position is exact", Seen(me, "Анна") is PartyMember a0 && Math.Abs(a0.X - (x + 9000)) < 1 && Math.Abs(a0.Y - (y + 4000)) < 1);
            Check("heading from yaw", Seen(me, "Анна")?.Heading is not null);
            Check("no heading without yaw while still", Seen(me, "Борис") is { Heading: null });

            // A newcomer learns at once where everyone is, without waiting for them to move.
            var late = new Party(Settings("Пізній", 5));
            late.Join(code);
            Check("newcomer gets known positions with the welcome", Wait(() => late.Members.Count == 3 && late.Members.All(m => m.HasPosition)));
            late.Leave();
            Check("leaving is seen", Wait(() => me.Members.Count == 2));

            // The real program joins with its windows up: the panel on screen, both maps listening.
            Services s2 = MakeServices(Settings("З вікнами", 6), out MapLayers layers2);
            var full2 = new FullMapView(s2.Cfg, layers2, s2.Player, s2.Markers, s2.Custom, s2.Nav, s2.Party);
            var shown = new Window { Width = 420, Height = 700, Left = -2000, Top = -2000, ShowActivated = false, ShowInTaskbar = false,
                Content = new System.Windows.Controls.StackPanel { Children = { new MenuPanel(s2), new PartyPanel(s2), full2 } } };
            shown.Show();
            s2.Party.Moved += s2.Player.InvalidateVisual;
            s2.Player.SetStatus(TrackerStatus.Tracking);
            s2.Player.AddSample(new Location(x + 500, y, 0, 10));
            s2.Party.Report(new Location(x + 500, y, 0, 10));
            s2.Party.Join(code);
            Check("joining with the windows up gets online", Wait(() => s2.Party.State == PartyState.Online));
            Pump(1.2);
            s2.Party.Report(new Location(x + 600, y, 0, 10));
            Check("and its position reaches the others", Wait(() => Seen(me, "З вікнами") is { HasPosition: true }, 4));
            s2.Party.Leave();
            shown.Close();
            Check("it leaves", Wait(() => me.Members.Count == 2));

            // Anna walks east for a few seconds; the picture of her should follow.
            for (int i = 1; i <= 4; i++)
            {
                Pump(1.05);
                anna.Report(new Location(x + 9000 - i * 600, y + 4000, 0, 200));
            }
            Check("movement followed", Wait(() => Seen(me, "Анна") is PartyMember a1 && Math.Abs(a1.X - (x + 9000 - 2400)) < 700, 3));

            // Everyone sees where the others are heading.
            s.Nav.SetMode("vehicle");
            s.Nav.SetTarget(x - 60000, y + 30000);
            Check("my target reaches the others", Wait(() => Seen(anna, "Я") is { TargetX: double tx, TargetWalk: false } && Math.Abs(tx - (x - 60000)) < 1));
            annaSettings.WaypointX = x - 20000;
            annaSettings.WaypointY = y - 45000;
            anna.ShareTarget();
            borysSettings.WaypointX = x + 15000;
            borysSettings.WaypointY = y + 20000;
            borysSettings.NavMode = "walk";
            borys.ShareTarget();
            Check("the friends' targets arrive, with how they travel",
                Wait(() => Seen(me, "Анна") is { TargetX: not null, TargetWalk: false } && Seen(me, "Борис") is { TargetX: not null, TargetWalk: true }));
            Check("a driving friend's road route is worked out here", Wait(() => Seen(me, "Анна")?.Route is { Points.Length: > 2 }, 30));
            Check("a walking friend gets no road route", Seen(me, "Борис")?.Route is null);
            var later = new Party(Settings("Ще пізніший", 5));
            later.Join(code);
            Check("a newcomer hears of all three targets", Wait(() => later.Members.Count == 3 && later.Members.All(m => m.TargetX is not null)));
            later.Leave();
            Check("the newcomer leaves", Wait(() => me.Members.Count == 2));

            SavePng(s.Player, 320, 320, Path.Combine(outDir, "party-mini.png"));
            var full = new FullMapView(mine, layers, s.Player, s.Markers, s.Custom, s.Nav, me);
            full.Measure(new Size(1080, 1080));
            full.Arrange(new Rect(0, 0, 1080, 1080));
            full.Fit();
            full.ZoomAtPlayer(5);
            SavePng(full, 1080, 1080, Path.Combine(outDir, "party-full.png"));
            Pump(2);
            SavePng(s.Player, 320, 320, Path.Combine(outDir, "party-mini.png"));
            SavePng(full, 1080, 1080, Path.Combine(outDir, "party-full.png"));
            var panel = new PartyPanel(s);
            SavePng(Ui.Panel(panel), 400, 620, Path.Combine(outDir, "party-panel.png"));
            var menu = new MenuPanel(s);
            SavePng(Ui.Panel(menu), 300, 300, Path.Combine(outDir, "party-tabs-narrow.png"));

            annaSettings.WaypointX = annaSettings.WaypointY = null;
            anna.ShareTarget();
            Check("a target taken off is taken off for the others", Wait(() => Seen(me, "Анна") is { TargetX: null, Route: null }));

            borys.SetSharing(false);
            Check("hiding is seen, and takes the target along", Wait(() => Seen(me, "Борис") is { HasPosition: false, TargetX: null }));
            borys.SetSharing(true);
            borys.Report(new Location(x, y, 0, null));
            Check("sharing again is seen", Wait(() => Seen(me, "Борис") is { HasPosition: true }));

            // Changing the name means coming in again; the others must not see a double.
            anna.Rejoin();
            Check("rejoin leaves no double", Wait(() => anna.State == PartyState.Online) && Wait(() => me.Members.Count == 2 && me.Members.Count(m => m.Name == "Анна") == 1));

            var lost = new Party(Settings("Чужий", 1));
            lost.Join("ZZZZZZ");
            Check("unknown code is refused in words", Wait(() => lost.State == PartyState.Failed) && lost.Error.Length > 0 && lost.Code is null);
            sb.AppendLine($"      \"{lost.Error}\"");

            var nowhere = new Party(Settings("Офлайн", 1));
            nowhere.Join("ABCDEF");
            nowhere.Leave();
            Check("leaving while connecting ends quietly", nowhere.State == PartyState.Off);

            anna.Leave();
            borys.Leave();
            Check("everyone gone", Wait(() => me.Members.Count == 0));
            me.Leave();

            var entrance = new PartyPanel(s);
            SavePng(Ui.Panel(entrance), 400, 420, Path.Combine(outDir, "party-entrance.png"));
        }
        catch (Exception e)
        {
            failed++;
            sb.AppendLine(e.ToString());
        }
        sb.AppendLine(failed == 0 ? "ALL PASS" : $"{failed} FAILED");
        File.WriteAllText(Path.Combine(outDir, "party.txt"), sb.ToString());
        return failed;
    }

    private static Services MakeServices(Config cfg, out MapLayers layers)
    {
        layers = new MapLayers(cfg, Dispatcher.CurrentDispatcher);
        var markers = new MarkerStore(cfg);
        var mini = new MapView(cfg, layers, markers);
        RoadGrid? roads = RoadGrid.TryLoad(RoadGrid.DefaultPath);
        var nav = new Navigator(cfg, roads)
        {
            Player = () => mini.HasFix ? (mini.PlayerX, mini.PlayerY) : null,
        };
        mini.Nav = nav;
        // Dev runs keep their markers apart from the real ones.
        var custom = new UserMarkers(cfg, Path.Combine(Path.GetTempPath(), "scum-map-dev-markers.json"));
        mini.Custom = custom;
        var party = new Party(cfg, roads);
        mini.Party = party;
        nav.Changed += party.ShareTarget;
        return new Services { Cfg = cfg, Markers = markers, Custom = custom, Nav = nav, Player = mini, Updater = new Updater(cfg), Party = party };
    }

    /// <summary>Lets background work (tile loading, routing) finish while keeping the dispatcher alive.</summary>
    private static void Pump(double seconds)
    {
        var frame = new DispatcherFrame();
        var wait = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        wait.Tick += (_, _) => { wait.Stop(); frame.Continue = false; };
        wait.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void SavePng(FrameworkElement view, int width, int height, string path)
    {
        view.Measure(new Size(width, height));
        view.Arrange(new Rect(0, 0, width, height));
        view.UpdateLayout();
        if (view is FullMapView fullMap) fullMap.ForceRender(); // it draws on demand, not in OnRender
        var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        target.Render(view);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(target));
        using FileStream fs = File.Create(path);
        png.Save(fs);
    }

    /// <summary>--snapshot out.png x y yaw [full [zoom] | nofix] : renders a map at a position to a PNG.</summary>
    private static int Snapshot(string[] args)
    {
        Config cfg = Config.Load();
        double x = double.Parse(args[2], CultureInfo.InvariantCulture);
        double y = double.Parse(args[3], CultureInfo.InvariantCulture);
        double? yaw = args[4] == "none" ? null : double.Parse(args[4], CultureInfo.InvariantCulture);

        if (args.Length >= 6 && args[5] == "rotate") cfg.RotateMinimap = true;
        Services s = MakeServices(cfg, out MapLayers layers);
        if (args.Length < 6 || args[5] != "nofix")
        {
            s.Player.SetStatus(TrackerStatus.Tracking);
            s.Player.AddSample(new Location(x, y, 0, yaw));
        }

        // "full" renders the full map instead (square, like the real window); an optional zoom factor follows it.
        bool full = args.Length >= 6 && args[5] == "full";
        int size = full ? 1080 : 320;
        FrameworkElement view = s.Player;
        if (full)
        {
            var fullView = new FullMapView(cfg, layers, s.Player, s.Markers, s.Custom, s.Nav, s.Party);
            view = fullView;
            fullView.Measure(new Size(size, size));
            fullView.Arrange(new Rect(0, 0, size, size));
            fullView.Fit();
            if (args.Length >= 7) fullView.ZoomAtPlayer(double.Parse(args[6], CultureInfo.InvariantCulture));
        }

        SavePng(view, size, size, args[1]); // first pass asks for the tiles it needs
        s.Nav.Update();
        Pump(2.5);
        if (!full) view.InvalidateVisual();
        SavePng(view, size, size, args[1]);
        return 0;
    }

    /// <summary>--bench out.txt : times redraws of the full map, to catch rendering that is too slow to feel smooth.</summary>
    private static int Bench(string[] args)
    {
        Config cfg = Config.Load();
        Services s = MakeServices(cfg, out MapLayers layers);
        s.Markers.SetEnabledQuietly(all: true);
        s.Player.AddSample(new Location(-109043, -337618, 0, 40));
        var view = new FullMapView(cfg, layers, s.Player, s.Markers, s.Custom, s.Nav, s.Party);
        view.Measure(new Size(1080, 1080));
        view.Arrange(new Rect(0, 0, 1080, 1080));

        var sb = new StringBuilder();
        foreach (double zoom in new[] { 1.0, 3.0, 8.0 })
        {
            view.Fit();
            if (zoom > 1) view.ZoomAtPlayer(zoom);
            view.ForceRender();
            Pump(1.5); // let the tiles for this view load
            var watch = System.Diagnostics.Stopwatch.StartNew();
            const int frames = 200;
            for (int i = 0; i < frames; i++) view.ForceRender();
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"zoom x{zoom}: {watch.Elapsed.TotalMilliseconds / frames:0.00} ms per full redraw, all {s.Markers.Count} markers enabled"));
        }
        File.WriteAllText(args[1], sb.ToString());
        return 0;
    }

    /// <summary>--arrive outDir : drives a made-up player to a target and saves what the arrival looks like.</summary>
    private static int ArriveTest(string outDir)
    {
        // The run saves settings as it goes (target, measured pace); the real file is put back afterwards.
        byte[]? realSettings = File.Exists(Config.FilePath) ? File.ReadAllBytes(Config.FilePath) : null;
        Config cfg = Config.Load();
        cfg.NavMode = "walk";
        cfg.ClearTargetOnArrival = true;
        Services s = MakeServices(cfg, out MapLayers layers);
        double x = 245000, y = 595000;
        s.Player.SetStatus(TrackerStatus.Tracking);
        s.Player.AddSample(new Location(x, y, 0, 90));
        double? keepX = cfg.WaypointX, keepY = cfg.WaypointY;
        var report = new StringBuilder();
        try
        {
            s.Nav.SetTarget(x + 30000, y); // 300 m away
            var panel = new MenuPanel(s);
            for (int i = 0; i < 14 && s.Nav.HasTarget; i++)
            {
                x += 2500; // 25 m a second: 90 km/h
                s.Player.AddSample(new Location(x, y, 0, 90));
                Pump(1.05);
                report.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"step {i}: left {s.Nav.StraightMetres:0} m, pace {s.Nav.PaceKmh:0} km/h, target {s.Nav.HasTarget}, arrived {s.Nav.JustArrived}"));
            }
            Trip? trip = s.Nav.LastTrip;
            report.AppendLine(trip is null ? "no trip" : $"trip: {trip.DistanceText}, {trip.TimeText}, avg {trip.AverageText}, max {trip.MaxText}");

            SavePng(s.Player, 320, 320, Path.Combine(outDir, "arrive-mini.png"));
            var full = new FullMapView(cfg, layers, s.Player, s.Markers, s.Custom, s.Nav, s.Party);
            full.Measure(new Size(1080, 1080));
            full.Arrange(new Rect(0, 0, 1080, 1080));
            full.Fit();
            full.ZoomAtPlayer(10);
            SavePng(full, 1080, 1080, Path.Combine(outDir, "arrive-full.png"));
            Pump(1.5);
            SavePng(full, 1080, 1080, Path.Combine(outDir, "arrive-full.png"));
            panel.Measure(new Size(400, 700));
            SavePng(Ui.Panel(panel), 400, 700, Path.Combine(outDir, "arrive-panel.png"));
        }
        catch (Exception e)
        {
            report.AppendLine(e.ToString());
        }
        cfg.WaypointX = keepX;
        cfg.WaypointY = keepY;
        if (realSettings is not null) File.WriteAllBytes(Config.FilePath, realSettings);
        File.WriteAllText(Path.Combine(outDir, "arrive.txt"), report.ToString());
        return 0;
    }

    /// <summary>--show-full log.txt : opens the full map over the foreground window for a moment and reports which windows are up.</summary>
    private static int ShowFullTest(string log, bool soft)
    {
        var report = new StringBuilder();
        try
        {
            if (soft) RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            report.AppendLine($"software={soft} tier={RenderCapability.Tier >> 16}");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Services s = MakeServices(Config.Load(), out MapLayers layers);
            var window = new FullMapWindow(s, layers);
            report.AppendLine($"built in {watch.ElapsedMilliseconds} ms");
            watch.Restart();
            window.Prepare();
            report.AppendLine($"prepared in {watch.ElapsedMilliseconds} ms");
            watch.Restart();
            window.ShowOver(Native.GetForegroundWindow());
            report.AppendLine($"first open {watch.ElapsedMilliseconds} ms");
            report.AppendLine("at once:  " + window.DebugState());
            watch.Restart();
            Pump(1.5);
            report.AppendLine($"pump 1.5 s took {watch.ElapsedMilliseconds} ms");
            report.AppendLine("settled:  " + window.DebugState());
            watch.Restart();
            window.View.ZoomAtPlayer(4);
            Pump(1);
            report.AppendLine($"zoom + pump 1 s took {watch.ElapsedMilliseconds} ms");
            report.AppendLine("zoomed:   " + window.DebugState());
            window.HideMap();
            report.AppendLine("hidden:   " + window.DebugState());
            watch.Restart();
            window.ShowOver(Native.GetForegroundWindow());
            report.AppendLine($"second open {watch.ElapsedMilliseconds} ms");
            watch.Restart();
            Pump(1);
            report.AppendLine($"pump 1 s took {watch.ElapsedMilliseconds} ms");
            report.AppendLine("reopened: " + window.DebugState());
            window.HideMap();
            window.Close();
        }
        catch (Exception e)
        {
            report.AppendLine(e.ToString());
        }
        File.WriteAllText(log, report.ToString());
        return 0;
    }

    /// <summary>--make-icon app.ico : draws the program's icon (a map pin on a yellow disc) in the usual sizes.</summary>
    private static int MakeIcon(string path)
    {
        Geometry pin = Geometry.Parse("F1 " + UserIcons.All.First(i => i.Key == "position-marker").Path);
        Brush disc = Ui.Accent, ink = Ui.Make(0xFF, 0x14, 0x14, 0x14);
        int[] sizes = { 16, 20, 24, 32, 48, 64, 256 };
        var images = new List<byte[]>();
        foreach (int size in sizes)
        {
            var visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                double half = size / 2.0;
                dc.DrawEllipse(disc, new Pen(ink, size / 16.0), new Point(half, half), half - size / 24.0, half - size / 24.0);
                Rect b = pin.Bounds;
                double scale = size * 0.62 / Math.Max(b.Width, b.Height);
                var fit = new TransformGroup();
                fit.Children.Add(new TranslateTransform(-(b.X + b.Width / 2), -(b.Y + b.Height / 2)));
                fit.Children.Add(new ScaleTransform(scale, scale));
                fit.Children.Add(new TranslateTransform(half, half));
                dc.PushTransform(fit);
                dc.DrawGeometry(ink, null, pin);
            }
            var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var memory = new MemoryStream();
            png.Save(memory);
            images.Add(memory.ToArray());
        }

        // An .ico is a small directory followed by the pictures, here stored as PNG.
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write((short)0); writer.Write((short)1); writer.Write((short)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            writer.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); writer.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            writer.Write((byte)0); writer.Write((byte)0);
            writer.Write((short)1); writer.Write((short)32);
            writer.Write(images[i].Length); writer.Write(offset);
            offset += images[i].Length;
        }
        foreach (byte[] image in images) writer.Write(image);
        return 0;
    }

    /// <summary>--snapshot-panel out.png markers|menu|settings [x y] : renders a side panel to a PNG.</summary>
    private static int SnapshotPanel(string[] args)
    {
        Config cfg = Config.Load();
        Services s = MakeServices(cfg, out _);
        if (args.Length >= 5)
        {
            s.Player.AddSample(new Location(double.Parse(args[3], CultureInfo.InvariantCulture),
                double.Parse(args[4], CultureInfo.InvariantCulture), 0, 0));
            s.Nav.Update();
            Pump(2.5);
        }

        UIElement content = args[2] switch
        {
            "markers" => new MarkersPanel(s.Markers, s.Custom),
            "mapmenu" => new MapMenu(s, 0, 0, null, () => { }, () => { }),
            "settings" => PanelParts.Scroll(new SettingsPanel(s)),
            "party" => PanelParts.Scroll(new PartyPanel(s)),
            _ => new MenuPanel(s),
        };
        if (content is MarkersPanel panel) panel.Groups.UnfoldAll();
        if (args[2] == "mapmenu")
        {
            content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            SavePng((FrameworkElement)content, (int)Math.Ceiling(content.DesiredSize.Width), (int)Math.Ceiling(content.DesiredSize.Height), args[1]);
            return 0;
        }
        SavePng(Ui.Panel(content), 400, args[2] == "settings" ? 1700 : 1080, args[1]);
        return 0;
    }
}
