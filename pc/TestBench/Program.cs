using System.Diagnostics;
using System.Security.Cryptography;
using SlopCam.Core;

namespace TestBench;

static class Program
{
    /// <summary>
    /// No arguments: just the fake game, to try a real phone against (SlopCam finds it as a game window).
    /// --check report.txt [video.h264]: runs the whole chain with a fake phone and writes a report.
    /// --track report.txt: follows a driving car in the fake game. Also moves the mouse.
    /// --serve port key seconds report.txt: hosts a server for the Android live test.
    /// </summary>
    [System.Runtime.InteropServices.DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);

    [STAThread]
    static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var form = new GameForm { CountRealMouse = args.Length == 0 };
        int failures = 0;
        if (args is ["--check" or "--track", var report, ..])
            form.Shown += async (_, _) =>
            {
                var check = new Check(form);
                try { await (args[0] == "--track" ? check.TrackAsync() : check.RunAsync(args.ElementAtOrDefault(2))); }
                catch (Exception e) { check.Expect(false, "crashed: " + e); }
                failures = check.Failures;
                File.WriteAllLines(report, check.Log);
                form.Close();
            };
        // --track-dry REPORT [FOLDER]: the same without window, mouse and film, many times over; to try changes to the tracker.
        if (args is ["--track-dry", var dry, ..])
        {
            DryTrack.RunAll(dry, args.ElementAtOrDefault(2));
            return 0;
        }
        // --track-film FILM WIDTH HEIGHT FIRST X Y COUNT REPORT: the tracker on a film of a real game, tapped at X, Y.
        if (args is ["--track-film", var film, var fw, var fh, var first, var fx, var fy, var count, var filmReport])
        {
            FilmTrack.Run(film, int.Parse(fw), int.Parse(fh), int.Parse(first), double.Parse(fx), double.Parse(fy), int.Parse(count), filmReport);
            return 0;
        }
        if (args is ["--boxes", var stills, var sw, var sh, var list, var fits]) { FilmTrack.Boxes(stills, int.Parse(sw), int.Parse(sh), list, fits); return 0; }
        if (args is ["--scan-dry", var scan, ..]) { DryScan.Run(scan, args.Length > 2 ? int.Parse(args[2]) : 5); return 0; }
        if (args is ["--track-dry-one", var which, var into, ..])
        {
            File.WriteAllText(into, DryTrack.Run(int.Parse(which), args.ElementAtOrDefault(3)));
            return 0;
        }
        // --shape REPORT: whether a window takes the phone's shape and gets its own back. Moves no mouse.
        if (args is ["--shape", var shapes])
            form.Shown += async (_, _) =>
            {
                var game = new GameWindow([Process.GetCurrentProcess().ProcessName]);
                var lines = new List<string>();
                async Task Say(string what) { await Task.Delay(400); lines.Add($"{what}: {game.ClientArea()} shaped {game.Shaped}"); }
                form.WindowState = FormWindowState.Normal; form.FormBorderStyle = FormBorderStyle.Sizable; form.SetBounds(300, 200, 1480, 966);
                game.Refresh();
                await Say("before");
                lines.Add($"enlarged {game.Enlarge(9 / 16.0 * 1.12, 9 / 16.0)}"); await Say("upright");
                lines.Add($"again {game.Enlarge(9 / 16.0 * 1.12, 9 / 16.0)}"); await Say("upright");
                game.PutBack(); await Say("back");
                game.Enlarge(9 / 16.0, 9 / 16.0); form.Left += 90; await Say("moved by the user"); game.PutBack(); await Say("stays");
                form.WindowState = FormWindowState.Maximized; await Say("maximized"); lines.Add($"enlarged {game.Enlarge(0.63, 9 / 16.0)}");
                File.WriteAllLines(shapes, lines);
                form.Close();
            };
        // Hosts the server for the Android project's live test, then reports what the "game" received.
        if (args is ["--serve", var port, var key, var seconds, var result])
            form.Shown += async (_, _) =>
            {
                await using var server = new CamServer(Convert.FromHexString(key), new GameWindow([Process.GetCurrentProcess().ProcessName]), int.Parse(port), Path.Combine(Path.GetTempPath(), "slopcam-test"));
                form.FreecamOn = false;
                server.Start();
                form.TopMost = true;
                Check.TakeFocus(form.Handle);
                var rolls = new List<string>();
                for (int i = 0; i < int.Parse(seconds) * 5; i++) { await Task.Delay(200); if (form.Roll != 0) rolls.Add($"{form.Roll:0}{(form.Down.Contains(Keys.C) ? "C" : form.Down.Contains(Keys.Z) ? "Z" : "")}"); }
                File.WriteAllText(result, $"{server.Freecam.Saw}\n{server.Freecam.Traits}\nleaned {string.Join(' ', rolls.Take(90))}\nyaw {form.CountsX} pitch {form.CountsY} wheel {form.WheelNotches} w {form.HeldMs.GetValueOrDefault(Keys.W):0} freecam {form.FreecamToggles} roll {form.Roll:0} packets {server.ControlPackets} held {form.Down.Count} right {form.RightHeld}");
                form.Close();
            };
        // Weak Wi-Fi: --slow PROCESS SECONDS MBPS LOSS SETTINGS-JSON REPORT films a program for a phone behind a bad link. PROCESS "self" is this test game.
        if (args is ["--window-picture", var picture, ..]) // the PC window, drawn into a file
        {
            string own = Directory.CreateTempSubdirectory("slopcam").FullName; // not the user's own settings
            Environment.SetEnvironmentVariable("SLOPCAM_DATA", own);
            if (args.Length > 3) System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = System.Globalization.CultureInfo.CurrentUICulture = new(args[3]);
            var app = new SlopCam.App.App();
            app.InitializeComponent();
            typeof(System.Windows.Application).GetField("_startupUri", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(app, null); // this opens the window itself
            var w = new SlopCam.App.MainWindow { ShowInTaskbar = false, ShowActivated = false, Left = -4000, WindowStartupLocation = System.Windows.WindowStartupLocation.Manual };
            w.Loaded += async (_, _) =>
            {
                var phones = new List<FakePhone>();
                for (int i = 0; i < (args.Length > 2 ? int.Parse(args[2]) : 0); i++)
                {
                    phones.Add(new FakePhone { Name = new[] { "TECNO SPARK 20", "Somebody's Galaxy phone with a long name" }[i % 2] });
                    await phones[^1].ConnectAsync(w.Server.Port, w.Code);
                    await Task.Delay(500);
                }
                await Task.Delay(700);
                var content = (System.Windows.FrameworkElement)w.Content;
                var canvas = new System.Windows.Media.DrawingVisual();
                using (var d = canvas.RenderOpen())
                {
                    var area = new System.Windows.Rect(0, 0, w.ActualWidth, w.ActualHeight);
                    d.DrawRectangle(w.Background, null, area);
                    d.DrawRectangle(new System.Windows.Media.VisualBrush(content) { Stretch = System.Windows.Media.Stretch.None }, null, new(content.Margin.Left, content.Margin.Top, content.ActualWidth, content.ActualHeight));
                }
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)w.ActualWidth * 2, (int)w.ActualHeight * 2, 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(canvas);
                var png = new System.Windows.Media.Imaging.PngBitmapEncoder { Frames = { System.Windows.Media.Imaging.BitmapFrame.Create(bitmap) } };
                using (var file = File.Create(picture)) png.Save(file);
                phones.ForEach(p => p.Dispose());
                w.Close();
                Directory.Delete(own, true);
            };
            app.Run(w);
            return 0;
        }
        if (args is ["--slow", var process, var time, var speed, var loss, var json, var slowReport])
            form.Shown += async (_, _) =>
            {
                File.WriteAllText(slowReport, await Slow.RunAsync(process, int.Parse(time), double.Parse(speed, System.Globalization.CultureInfo.InvariantCulture), double.Parse(loss, System.Globalization.CultureInfo.InvariantCulture), json));
                form.Close();
            };
        // --gate REPORT: how often is the freecam taken for on or off by mistake, on fast and slow PCs?
        if (args is ["--gate", var gateReport])
            form.Shown += async (_, _) =>
            {
                var game = new GameWindow([Process.GetCurrentProcess().ProcessName]);
                game.Refresh();
                form.TopMost = true;
                Check.TakeFocus(form.Handle);
                await Task.Delay(400);
                var gate = new FreecamGate(game, new WindowsInputSink(game));
                var lines = new List<string>();
                foreach (int ms in new[] { 16, 66, 125 })
                {
                    form.DrawEvery(ms);
                    form.Springy = true;
                    gate.FindsFeatures = false; // the check looks at those; this one only at on and off
                    foreach (var (what, allowed, already) in ms == 66 ? [("offers it", true, false), ("has it on already", true, true)] : new[] { ("offers it", true, false), ("has it on already", true, true), ("has none", false, false) })
                    {
                        (form.FreecamAllowed, form.FreecamOn) = (allowed, already);
                        gate.Lock();
                        await Task.Delay(300);
                        var t = Stopwatch.StartNew();
                        await gate.EnterAsync(default);
                        bool right = allowed ? gate.State == FreecamState.On && form.FreecamOn : gate.State == FreecamState.Missing;
                        lines.Add($"{(right ? "PASS" : "FAIL")}  {1000 / ms} fps, the game {what}: {gate.State}, really {form.FreecamOn}, {t.Elapsed.TotalSeconds:0.0} s {gate.Saw}");
                    }
                }
                File.WriteAllLines(gateReport, lines);
                form.Close();
            };
        // --pointer PROCESS REPORT: is the game drawing its mouse pointer? Then presses Shift+P the way the server does, and looks again.
        if (args is ["--pointer", var pointed, var told])
        {
            var game = new GameWindow([pointed]);
            if (!game.Refresh()) return 2;
            Check.TakeFocus(game.Handle);
            Thread.Sleep(500);
            timeBeginPeriod(1);
            var gate = new FreecamGate(game, new WindowsInputSink(game));
            var lines = new List<string>();
            Task.Run(async () =>
            {
                lines.Add($"pointer shows: {await gate.PointerShowsAsync(default)}, again: {await gate.PointerShowsAsync(default)}");
                var t = Stopwatch.StartNew();
                await gate.EnterAsync(default); lines.Add($"enter: {gate.State} after {t.ElapsedMilliseconds} ms");
                lines.Add($"pointer shows: {await gate.PointerShowsAsync(default)}, again: {await gate.PointerShowsAsync(default)}");
                await gate.LeaveAsync(default); lines.Add($"leave: {gate.State}, pointer shows: {await gate.PointerShowsAsync(default)}");
            }).GetAwaiter().GetResult();
            File.WriteAllLines(told, lines);
            return 0;
        }
        // Plays input steps into a real program: --probe PROCESS "right 1;move 270 0 100;wait 500;wheel 24;tap;right 0"
        if (args is ["--probe", var target, var steps])
        {
            var game = new GameWindow([target]);
            if (!game.Refresh()) return 2;
            Check.TakeFocus(game.Handle);
            Thread.Sleep(400);
            if (!game.Focused) return 3;
            var sink = new WindowsInputSink(game);
            sink.KeepCursorInside();
            timeBeginPeriod(1);
            try
            {
                foreach (var step in steps.Split(';'))
                {
                    if (!game.Focused) return 4;
                    var p = step.Trim().Split(' ');
                    int n(int i) => int.Parse(p[i]);
                    switch (p[0])
                    {
                        case "wait": Thread.Sleep(n(1)); break;
                        case "right": sink.RightButton(p[1] == "1"); break;
                        case "wheel": sink.Wheel(n(1)); break;
                        case "tap": foreach (var (k, d) in new[] { (Key.Shift, true), (Key.P, true), (Key.P, false), (Key.Shift, false) }) { sink.Key(k, d); Thread.Sleep(50); } break;
                        case "move": // counts x, counts y, milliseconds
                            var t = Stopwatch.StartNew(); int x = 0, y = 0;
                            for (double part = 0; part < 1;)
                            {
                                part = Math.Min(1, t.Elapsed.TotalMilliseconds / n(3));
                                int nx = (int)Math.Round(n(1) * part), ny = (int)Math.Round(n(2) * part);
                                if (nx != x || ny != y) sink.MoveMouse(nx - x, ny - y);
                                (x, y) = (nx, ny);
                                Thread.Sleep(4);
                            }
                            break;
                    }
                }
            }
            finally { sink.RightButton(false); sink.Key(Key.Shift, false); sink.Key(Key.P, false); }
            return 0;
        }
        // --film PROCESS port key seconds: hosts a server for a real program, for the Android project's film test.
        if (args is ["--film", var filmed, var filmPort, var filmKey, var filmSeconds])
        {
            var game = new GameWindow([filmed]);
            if (!game.Refresh()) return 2;
            Task.Run(async () =>
            {
                await using var server = new CamServer(Convert.FromHexString(filmKey), game, int.Parse(filmPort), Path.Combine(Path.GetTempPath(), "slopcam-test"));
                server.Start();
                Check.TakeFocus(game.Handle);
                await Task.Delay(int.Parse(filmSeconds) * 1000);
            }).GetAwaiter().GetResult();
            return 0;
        }
        // --fps WINDOW SECONDS REPORT: what the frame meter makes of a window whose view keeps moving.
        if (args is ["--fps", var fpsOf, var fpsTime, var fpsReport])
        {
            var meter = new FrameMeter(new GameWindow([fpsOf])) { Moving = true };
            using var stop = new CancellationTokenSource(int.Parse(fpsTime) * 1000);
            var counting = Task.Run(() => meter.RunAsync(stop.Token));
            var seen = new List<double>();
            while (!counting.Wait(50)) seen.Add(meter.Rate);
            File.WriteAllText(fpsReport, string.Join(' ', seen.Select(r => $"{r:0}")));
            return 0;
        }
        // --calibrate PROCESS: measures a real program's freecam, which must be switched on already.
        if (args is ["--calibrate", var who, var where])
        {
            var game = new GameWindow([who]);
            if (!game.Refresh()) return 2;
            Check.TakeFocus(game.Handle);
            Thread.Sleep(500);
            timeBeginPeriod(1);
            var t = Stopwatch.StartNew();
            using var stop = new CancellationTokenSource();
            var meter = new FrameMeter(game);
            var counting = Task.Run(() => meter.RunAsync(stop.Token));
            Thread.Sleep(1500);
            var found = Task.Run(() => new Calibrator(game, new WindowsInputSink(game), meter).RunAsync(VideoPipeline.FindFfmpeg()!, new Tuning(), CancellationToken.None)).GetAwaiter().GetResult();
            stop.Cancel();
            counting.Wait();
            File.WriteAllText(where, $"{found?.ToString() ?? "nothing found"} in {t.Elapsed.TotalSeconds:0.0} s");
            return 0;
        }
        Application.Run(form);
        return failures;
    }
}

static class Slow
{
    public static async Task<string> RunAsync(string process, int seconds, double mbps, double loss, string settings)
    {
        var key = RandomNumberGenerator.GetBytes(16);
        await using var server = new CamServer(key, new GameWindow([process == "self" ? Process.GetCurrentProcess().ProcessName : process]), 0, Path.Combine(Path.GetTempPath(), "slopcam-test")) { InputEnabled = false };
        server.Start();
        using var wifi = new WeakWifi(server.Port, mbps, loss);
        using var phone = new FakePhone();
        if (!await phone.ConnectAsync(wifi.Port, key)) return "not connected";
        var reading = phone.ReadLoop();
        await phone.SendAsync(ClientMessage.Settings, System.Text.Encoding.UTF8.GetBytes(settings));
        var pings = new List<double>();
        var rates = new List<int>();
        for (int i = 0; i < seconds * 10; i++)
        {
            await Task.Delay(100);
            if (phone.PingMs is { } p) pings.Add(p);
            if (i % 10 == 9) rates.Add(server.Video.Mbps);
        }
        phone.Dispose();
        await reading;
        var f = phone.Frames;
        if (f.Count < 2) return "no video: " + server.Video.Error;
        var perSecond = f.GroupBy(x => (int)((x.At - f[0].At) / 1000)).OrderBy(g => g.Key).Select(g => g.Count()).SkipLast(1).ToList();
        double gap = f.Zip(f.Skip(1)).Max(p => p.Second.At - p.First.At);
        pings.Sort();
        return $"{phone.Config?.W}x{phone.Config?.H}, frames each second: {string.Join(' ', perSecond)}, longest freeze {gap:0} ms, ping median {pings[pings.Count / 2]:0} worst tenth {pings[pings.Count * 9 / 10]:0} ms, Mbit/s {string.Join(' ', rates)}, resent {phone.Repaired}, given up {phone.GivenUp}, dropped by the Wi-Fi {wifi.Lost} of {wifi.Lost + wifi.Passed}";
    }
}

sealed class Check(GameForm form)
{
    public List<string> Log { get; } = [];
    public int Failures { get; private set; }

    public void Expect(bool ok, string what)
    {
        Log.Add($"{(ok ? "PASS" : "FAIL")}  {what}");
        if (!ok) Failures++;
    }

    /// <summary>Follows a car with everything as it is with Roblox: a slow freecam, late pictures, other things in the way.</summary>
    public async Task TrackAsync()
    {
        var key = RandomNumberGenerator.GetBytes(16);
        var game = new GameWindow([Process.GetCurrentProcess().ProcessName]);
        await using var server = new CamServer(key, game, 0, Path.Combine(Path.GetTempPath(), "slopcam-test")) { KeepCopies = false };
        server.Start();
        form.Springy = true;
        form.Drive = t => (13 * Math.Sin(t * 0.55), -8 + 7 * Math.Cos(t * 0.55));
        using var phone = new FakePhone();
        if (!await phone.ConnectAsync(server.Port, key)) { Expect(false, "phone connects"); return; }
        var reading = phone.ReadLoop();
        await phone.SendAsync(ClientMessage.Settings, "{\"shape\":\"vertical\",\"short\":404,\"fps\":60,\"mbps\":12}"u8.ToArray());
        await WaitFor(() => phone.Frames.Count > 0, 12000);
        form.TopMost = true;
        TakeFocus(form.Handle);
        await Task.Delay(300);
        await phone.SendAsync(ClientMessage.Freecam, 1);
        await WaitFor(() => server.Freecam.State == FreecamState.On, 30000); // it also finds out what the freecam can do
        Expect(server.Freecam.State == FreecamState.On, $"freecam is on ({server.Freecam.State}, really {form.FreecamOn}, pressed {form.FreecamToggles} times, in front {game.Focused}, instead {FrontWindow()})");
        if (server.Freecam.State != FreecamState.On) return;
        var s = new ControlState { Epoch = 1, Flags = ControlFlags.Aim | ControlFlags.HoldRight };
        async Task Hold(double seconds) { for (var t = Stopwatch.StartNew(); t.Elapsed.TotalSeconds < seconds;) { phone.Control(s); await Precise(8.3); } }
        for (int i = 1; i <= 150; i++) { phone.Control(s with { Yaw = 20 * (float)Math.Sin(i * 2 * Math.PI / 150) }); await Precise(8.3); }
        await Hold(1);

        async Task Pick()
        {
            var p = server.Video.Small(256, 60)!.Value;
            float x = (form.CarAt.X - p.Picture.CropX) / (p.Window.W - 2 * p.Picture.CropX), y = (form.CarAt.Y - p.Picture.CropY) / (p.Window.H - 2 * p.Picture.CropY);
            await Hold(0.12); // a finger sees a picture that is a moment old
            var b = new byte[17];
            b[0] = 2;
            System.Buffers.Binary.BinaryPrimitives.WriteSingleBigEndian(b.AsSpan(1), x); System.Buffers.Binary.BinaryPrimitives.WriteSingleBigEndian(b.AsSpan(5), y);
            await phone.SendAsync(ClientMessage.Track, b);
        }
        string Tracked() => phone.Status[phone.Status.IndexOf("\"track\"")..].Split(',')[0];
        double Far((double At, double Right, double Up, bool Clear) c) => Math.Sqrt(c.Right * c.Right + c.Up * c.Up);
        // Waits until the car is in sight, as somebody would before tapping on it.
        async Task InSight() { for (int i = 0; i < 200 && (!form.CarSeen.TakeLast(40).All(c => c.Clear && Math.Abs(c.Right) < 12 && Math.Abs(c.Up) < 25) || !form.StaysInSight(2.5)); i++) await Hold(0.1); }

        await phone.SendAsync(ClientMessage.Track, 1);
        await Hold(1);
        await InSight();
        await Pick();
        await Hold(1.6);
        Expect(phone.Status.Contains("\"track\":\"following\""), $"it follows the car after a tap ({phone.Status[phone.Status.IndexOf("\"track\"")..]}) {server.Follower.Error}");
        int from = form.CarSeen.Count, marks = phone.Marks.Count;
        await Hold(12);
        // Behind something nobody can see it. The camera waits there rather than guess, so coming out it needs a moment to catch up.
        List<double> Offs(int first) => [.. form.CarSeen.Skip(first).Where((_, i) => form.CarSeen.Skip(first + i - 110).Take(111).All(c => c.Clear)).Select(Far).Order()];
        var far = Offs(from);
        var steps = form.CarSeen.Skip(from).ToList();
        Expect(far[far.Count / 2] < 2.5 && far[far.Count * 95 / 100] < 6, $"the car stays in the middle whenever it can be seen ({far.Count / 60.0:0.0} of 12 s): off by {far[far.Count / 2]:0.0} degrees usually, {far[far.Count * 95 / 100]:0.0} at the 95th percentile, {far[^1]:0.0} at most");
        Log.Add("info  off to the right, each half second: " + string.Join(' ', steps.Where((_, i) => i % 30 == 0).Select(c => $"{c.Right:0.0}{(c.Clear ? "" : "h")}")));
        lock (phone.Marks) Expect(phone.Marks.Count - marks > 500, $"the phone hears where it is ({(phone.Marks.Count - marks) / 12.0:0} times a second, {phone.Marks.Skip(marks).Count(m => m[0] == 2)} times out of sight)");
        Log.Add($"info  {server.Follower.Effort:0.0} ms of work for each picture");

        var stood = form.Position;
        s = s with { MoveX = 0.6f };
        from = form.CarSeen.Count;
        await Hold(4);
        s = s with { MoveX = 0 };
        far = Offs(from + 60);
        Expect(far[far.Count * 9 / 10] < 8, $"also while walking sideways: off by {far[far.Count / 2]:0.0} usually, {far[far.Count * 9 / 10]:0.0} at the 90th percentile");

        // Letting go: the phone takes over exactly where the camera is.
        await phone.SendAsync(ClientMessage.Track, 0);
        await WaitFor(() => phone.Status.Contains("\"track\":\"off\""), 1000);
        var status = System.Text.Json.JsonDocument.Parse(phone.Status).RootElement;
        s = s with { Epoch = 2, Yaw = (float)status.GetProperty("trackYaw").GetDouble(), Pitch = (float)status.GetProperty("trackPitch").GetDouble() };
        await Hold(1.2);
        double yaw = form.Yaw, pitch = form.Pitch;
        await Hold(1);
        Expect(status.GetProperty("track").GetString() == "off" && Math.Abs(form.Yaw - yaw) < 0.7 && Math.Abs(form.Pitch - pitch) < 0.7, $"after letting go the camera rests (moved {form.Yaw - yaw:0.00}, {form.Pitch - pitch:0.00})");
        Expect(Math.Abs(s.Pitch - 10 - form.Pitch) < 3, $"and the phone knows how far up it looks ({s.Pitch - 10:0.0}, really {form.Pitch:0.0})");

        // The car drives away for good. First back to where the camera stood, for the walk may have ended against a wall.
        form.Begin(stood.X, stood.Y, stood.Z, form.Yaw);
        await phone.SendAsync(ClientMessage.Track, 1);
        for (int i = 0; i < 40; i++) { s = s with { Yaw = s.Yaw + 0.12f * (float)form.CarSeen[^1].Right }; await Hold(0.1); } // look for it by hand
        // A finger waits until the picture rests, or it taps on what is behind the car.
        for (int i = 0; i < 160; i++)
        {
            if (Math.Abs(form.CarSeen[^1].Right) < 12 && form.StaysInSight(3.5)) { await Hold(0.8); if (Math.Abs(form.CarSeen[^1].Right) < 20) break; }
            s = s with { Yaw = s.Yaw + 0.12f * (float)form.CarSeen[^1].Right };
            await Hold(0.1);
        }
        await Pick();
        await Hold(2);
        Expect(phone.Status.Contains("\"track\":\"following\"") && Far(form.CarSeen[^1]) < 4, $"it can be followed again ({Tracked()}, off by {form.CarSeen[^1].Right:0.0}, {server.Follower.Why}, car {form.CarBox.Width:0}x{form.CarBox.Height:0}) {server.Follower.Error}");
        form.Drive = null;
        yaw = form.Yaw; marks = phone.Marks.Count;
        await Hold(1.5);
        Expect(phone.Status.Contains("\"track\":\"searching\""), $"when it is gone it looks for it ({Tracked()}, told {phone.Marks.Count - marks} times, {server.Follower.Why})");
        await Hold(10);
        Expect(phone.Status.Contains("\"track\":\"lost\"") && Math.Abs(form.Yaw - yaw) < 25, $"and then gives up, without running off (turned {form.Yaw - yaw:0.0}, {Tracked()})");
        phone.Dispose();
        await reading;
    }

    public async Task RunAsync(string? saveTo)
    {
        var key = RandomNumberGenerator.GetBytes(16);
        var game = new GameWindow([Process.GetCurrentProcess().ProcessName]);
        await using var server = new CamServer(key, game, 0, Path.Combine(Path.GetTempPath(), "slopcam-test")) { KeepCopies = false };
        server.Start();
        // Somebody may be using SlopCam at the same time; its ffmpeg is none of our business.
        var others = Process.GetProcessesByName("ffmpeg").Select(p => p.Id).ToHashSet();

        using (var stranger = new FakePhone())
            Expect(!await stranger.ConnectAsync(server.Port, RandomNumberGenerator.GetBytes(16)), "a phone with the wrong key is refused");

        using var phone = new FakePhone();
        Expect(await phone.ConnectAsync(server.Port, key), "paired phone connects");
        var reading = phone.ReadLoop();
        await phone.SendAsync(ClientMessage.Settings, "{\"shape\":\"vertical\",\"short\":404,\"fps\":60,\"mbps\":12,\"clipShort\":1080,\"clipFps\":60,\"clipQuality\":1}"u8.ToArray());
        await WaitFor(() => phone.Frames.Count > 0, 12000);
        Expect(phone.Frames.Count > 0, $"video arrives ({server.Video.Encoder}, {phone.Config?.W}x{phone.Config?.H}) {server.Video.Error}");
        if (phone.Frames.Count == 0) return;
        await WaitFor(() => phone.PingMs != null, 1000);
        Log.Add($"info  ping {phone.PingMs:0.0} ms, status {phone.Status}");

        TakeFocus(form.Handle);
        await Task.Delay(300);
        Expect(game.Focused, "the test window has focus (keep hands off the mouse during the check)");

        // Nothing may move before the freecam is on.
        int program = form.MovedByProgram, hand = form.MovedByHand;
        var early = Cursor.Position;
        for (int i = 0; i < 30; i++) { phone.Control(new ControlState { Epoch = 9, Flags = ControlFlags.Aim | ControlFlags.HoldRight, Yaw = i * 3, MoveY = 1 }); await Precise(8); }
        await Task.Delay(50);
        program = form.MovedByProgram - program; hand = form.MovedByHand - hand;
        Expect(program == 0 && form.Down.Count == 0 && !form.RightHeld && (Cursor.Position == early || hand > 0),
            $"before the freecam is on, the phone moves neither pointer nor player (moved {program} times by a program, {hand} by a hand; keys [{string.Join(",", form.Down)}], right {form.RightHeld}, pointer {early} to {Cursor.Position})");

        form.FreecamAllowed = false;
        form.Springy = true;
        await phone.SendAsync(ClientMessage.Freecam, 1);
        await WaitFor(() => server.Freecam.State == FreecamState.Missing, 60000); // after every key that games use
        Expect(server.Freecam.State == FreecamState.Missing, $"a game without freecam is recognised ({server.Freecam.State})");
        form.FreecamAllowed = true;
        int pressed = form.FreecamToggles;
        form.StartsAt = -55;
        await phone.SendAsync(ClientMessage.Freecam, 1);
        await WaitFor(() => server.Freecam.State == FreecamState.On, 30000); // it also finds out what the freecam can do
        Expect(server.Freecam.State == FreecamState.On && form.FreecamOn, $"the freecam button turns it on and sees that it is on ({server.Freecam.State}, really {form.FreecamOn})");
        Expect(form.FreecamToggles == pressed + 1, $"it presses Shift+P once (got {form.FreecamToggles - pressed})");

        // The player looked down when the freecam came on. An upright phone looks straight ahead all the same, also after the
        // camera ran into its ends. The game counts from the horizon, the phone from 10 degrees below it.
        form.TopMost = true;
        form.Springy = true;
        double began = form.StartsAt;
        var u = new ControlState { Epoch = 1, Flags = ControlFlags.Aim | ControlFlags.HoldRight, Pitch = 10 };
        async Task Tip(double to, double wait)
        {
            for (double from = u.Pitch, n = Math.Ceiling(Math.Abs(to + 10 - from) / 1.2), i = 1; i <= n; i++) { u = u with { Pitch = (float)(from + (to + 10 - from) * i / n) }; phone.Control(u); await Precise(8.3); }
            for (var t = Stopwatch.StartNew(); t.Elapsed.TotalSeconds < wait;) { phone.Control(u); await Precise(8.3); }
        }
        await Tip(0, 3);
        var levels = new List<double> { form.Pitch };
        foreach (double end in new[] { -87.0, 87, -87 })
        {
            await Tip(end, 0.8);
            levels.Add(form.Pitch);
            await Tip(0, 1.2);
            levels.Add(form.Pitch);
        }
        Expect(levels.Where((_, i) => i % 2 == 0).All(l => Math.Abs(l) < 4) && levels[1] < -85 && levels[3] > 85 && levels[5] < -85,
            $"an upright phone looks straight ahead, begun at {began:0}, and after all the way down, up and down ({string.Join(", ", levels.Select(l => $"{l:0.0}"))})");
        form.Springy = false;

        // Pan 90 degrees right and 20 up over one second at 120 Hz, losing every fourth packet.
        form.TopMost = true;
        var s = new ControlState { Epoch = 1, Flags = ControlFlags.Aim | ControlFlags.HoldRight };
        phone.Control(s);
        await Task.Delay(60);
        Expect(form.RightHeld, $"right button goes down when aiming (cursor {Cursor.Position}, window {form.Bounds})");
        await Task.Delay(40);
        // The frame rate shows only while the view moves, so look around a little first, as people do.
        async Task LookAround()
        {
            for (int i = 1; i <= 150; i++) { phone.Control(s with { Yaw = s.Yaw + 30 * (float)Math.Sin(i * 2 * Math.PI / 150) }); await Precise(8.3); }
            for (int i = 0; i < 40; i++) { phone.Control(s); await Precise(8.3); }
        }
        await LookAround();
        double yaw0 = form.Yaw, pitch0 = form.Pitch;
        var counted = new List<double>();
        for (int i = 1; i <= 120; i++)
        {
            s = s with { Yaw = 90f * i / 120, Pitch = 20f * i / 120 };
            if (i % 10 == 0) counted.Add(server.Meter.Rate);
            if (i % 4 != 0 || i == 120) phone.Control(s);
            await Precise(8.3);
        }
        await Task.Delay(280);
        Log.Add("info  fps counted during the turn: " + string.Join(' ', counted.Select(r => $"{r:0}")));
        double turned = form.Yaw - yaw0, nodded = form.Pitch - pitch0;
        Expect(Math.Abs(turned - 90) < 5, $"90 degrees of the phone turn the camera 90 degrees despite 25% packet loss (got {turned:0.0}; {server.Meter.Rate:0} fps counted, {form.RealFps:0} real)");
        Expect(Math.Abs(nodded - 20) < 2, $"20 degrees up tilt it 20 degrees (got {nodded:0.0})");

        // The same again in a game that draws only half as often.
        form.DrawEvery(40);
        await LookAround();
        yaw0 = form.Yaw;
        for (int i = 1; i <= 120; i++) { s = s with { Yaw = 90f - 90f * i / 120 }; phone.Control(s); await Precise(8.3); }
        for (int i = 0; i < 20; i++) { phone.Control(s); await Precise(16.6); }
        Expect(Math.Abs(form.Yaw - yaw0 + 90) < 10, $"and 90 degrees back when the game is slower (got {form.Yaw - yaw0:0.0}; {server.Meter.Rate:0} fps counted, {form.RealFps:0} real)");
        form.DrawEvery(16);
        await LookAround();

        // Half stick forward should hold W about half of the time.
        form.HeldMs.Clear();
        s = s with { MoveY = 0.5f };
        for (int i = 0; i < 100; i++) { phone.Control(s); await Precise(16.6); }
        double duty = form.HeldMs.GetValueOrDefault(Keys.W) / 1660;
        Expect(duty is > 0.38 and < 0.62, $"half stick holds W half of the time ({duty:P0})");

        s = s with { MoveY = 1f, MoveX = -1f, Zoom = 1 };
        for (int i = 1; i <= 50; i++) { phone.Control(s with { Zoom = Math.Min(1, i / 40f) }); await Precise(16.6); } // fingers never zoom in one jump
        Expect(form.Down.Contains(Keys.W) && form.Down.Contains(Keys.A), "full diagonal holds W and A");
        Expect(Math.Abs(form.Fov - Tuning.FovAt(1)) < 2, $"zooming to 2x narrows the view to {Tuning.FovAt(1):0.0} degrees (got {form.Fov:0.0})");

        s = s with { MoveX = 0, MoveY = 0, Zoom = 0 };
        foreach (float lean in new[] { 25f, 80, 0 })
        {
            for (int i = 0; i < 110; i++) { phone.Control(s with { Roll = lean }); await Precise(16.6); }
            Expect(Math.Abs(form.Roll - lean) < 4, $"leaning the phone by {lean:0} leans the game's own camera ({form.Roll:0.0}, {server.Freecam.Traits})");
        }

        var replayed = phone.Seal(UdpKind.Control, (s with { Epoch = 1, Yaw = 40 }).Bytes());
        phone.SendRaw(replayed);
        await Task.Delay(50);
        long before = form.CountsX, packets = server.ControlPackets;
        phone.SendRaw(replayed);
        var forged = phone.Seal(UdpKind.Control, (s with { Epoch = 1, Yaw = 0 }).Bytes());
        forged[20] ^= 1;
        phone.SendRaw(forged);
        await Task.Delay(100);
        Expect(server.ControlPackets == packets, $"forged and replayed packets do nothing ({server.ControlPackets - packets})");

        await Task.Delay(500);
        Expect(form.Down.Count == 0 && !form.RightHeld, "everything is released when the phone goes silent");

        // Latency: how long after a drastic picture change does its (much larger) frame arrive?
        var samples = new List<double>();
        for (int i = 0; i < 8; i++)
        {
            await Task.Delay(320 + i * 7);
            int from; double typical;
            lock (phone.Frames) { from = phone.Frames.Count; typical = phone.Frames.Skip(from - 25).Where(f => !f.Key).Average(f => f.Data.Length); }
            form.Flash = true;
            form.Refresh();
            double shown = form.FlashShownAt!.Value;
            await Task.Delay(180);
            lock (phone.Frames)
            {
                var hit = phone.Frames.Skip(from).FirstOrDefault(f => f.At > shown && !f.Key && f.Data.Length > typical * 1.8 + 1500);
                if (hit.Data != null) samples.Add(hit.At - shown);
            }
            form.Flash = false;
        }
        samples.Sort();
        if (samples.Count > 0) Log.Add($"info  window change to phone socket: median {samples[samples.Count / 2]:0} ms, worst {samples[^1]:0} ms ({samples.Count} samples)");
        Expect(samples.Count >= 5 && samples[samples.Count / 2] < 60, $"capture + encode + send stays under 60 ms ({samples.Count} of 8 seen)");

        List<(double At, bool Key, long Pts, byte[] Data)> frames;
        lock (phone.Frames) frames = [.. phone.Frames];
        double seconds = (frames[^1].At - frames[0].At) / 1000;
        Expect(frames.Count / seconds > 50, $"frame rate holds ({frames.Count / seconds:0.0} fps over {seconds:0.0} s, {frames.Sum(f => (long)f.Data.Length) * 8 / seconds / 1e6:0.0} Mbps)");
        Expect(frames.Zip(frames.Skip(1)).All(p => p.Second.Pts > p.First.Pts), "timestamps only go forward");
        if (saveTo != null)
        {
            using var f = File.Create(saveTo);
            foreach (var frame in frames) f.Write(frame.Data);
        }

        // Record, lose the connection in the middle, come back, and collect the clip.
        await phone.SendAsync(ClientMessage.Record, 1);
        await WaitFor(() => server.Clips.Current?.Stage == ClipStage.Recording, 5000);
        Expect(server.Clips.Current?.Stage == ClipStage.Recording, $"recording starts ({server.Clips.Current?.Stage}) {server.Clips.Error}");
        await Task.Delay(1000);
        form.ClientSize = new Size(1100, 700); // the live picture restarts; the recording must not care
        await Task.Delay(1000);
        phone.Dispose();
        await Task.Delay(1500);
        Expect(server.Clips.Current != null, "recording goes on while the phone is away");
        using var again = new FakePhone();
        Expect(await again.ConnectAsync(server.Port, key), "the phone comes back");
        var readingAgain = again.ReadLoop();
        await again.SendAsync(ClientMessage.Photo, (byte)1);
        await Task.Delay(1000);
        await again.SendAsync(ClientMessage.Record, 0);
        await WaitFor(() => server.Clips.Waiting.Length == 2, 8000);
        var movie = server.Clips.Waiting.FirstOrDefault(c => !c.Photo);
        var photo = server.Clips.Waiting.FirstOrDefault(c => c.Photo);
        Expect(movie is { Seconds: > 4 }, $"recording survived the lost connection and a resized window ({movie?.Seconds:0.0} s, {movie?.Size / 1e6:0.0} MB) {server.Clips.Error}");
        Expect(photo != null && File.ReadAllBytes(photo.Path).AsSpan(0, 2).SequenceEqual(new byte[] { 0xFF, 0xD8 }), $"photo taken ({photo?.Size / 1e3:0} kB)");
        if (movie != null)
        {
            var original = File.ReadAllBytes(movie.Path);
            if (saveTo != null) { File.WriteAllBytes(saveTo + ".mp4", original); if (photo != null) File.Copy(photo.Path, saveTo + ".jpg", true); }
            var t = Stopwatch.StartNew();
            await again.FetchAsync(movie.Id, 0);
            await WaitFor(() => again.File.Length == movie.Size, 20000);
            Expect(again.File.ToArray().AsSpan().SequenceEqual(original), $"clip arrives at the phone byte for byte ({movie.Size / 1e6 / t.Elapsed.TotalSeconds:0} MB/s)");
            var id = new byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(id, movie.Id);
            await again.SendAsync(ClientMessage.Got, id);
            await WaitFor(() => movie.Delivered && !File.Exists(movie.Path), 3000);
            Expect(!File.Exists(movie.Path), "the PC's copy goes when the user does not want to keep it");
        }

        // Another window in front must never receive input.
        var other = new Form { Text = "other", Size = new Size(300, 200), TopMost = true };
        var stray = new List<string>();
        other.KeyPreview = true;
        other.KeyDown += (_, e) => { if (e.KeyValue != 0xE8) stray.Add(e.KeyCode.ToString()); };
        other.MouseDown += (_, e) => stray.Add(e.Button.ToString());
        form.TopMost = false;
        other.Show(); TakeFocus(other.Handle);
        await Task.Delay(300);
        before = form.CountsX;
        for (int i = 0; i < 30; i++) { again.Control(s with { Epoch = 2, Yaw = i * 3 }); await Precise(16.6); }
        Expect(stray.Count == 0 && form.CountsX == before && !form.RightHeld, $"no input while another window is in front (stray [{string.Join(',', stray)}], moved {form.CountsX - before}, focused {game.Focused})");
        other.Close();

        again.Dispose();
        await reading; await readingAgain;
        await WaitFor(() => server.PhoneAddress == null, 2000);
        Expect(server.PhoneAddress == null, "server notices that the phone left");
        await Task.Delay(700);
        Expect(server.Status().Video != "live" || Process.GetProcessesByName("ffmpeg").All(p => others.Contains(p.Id)), "capture stops with no phone connected");
    }

    /// <summary>Windows only lets the program that got the last input take focus, so tap an unassigned key first.</summary>
    public static void TakeFocus(nint window)
    {
        if (IsIconic(window)) { ShowWindow(window, 9); Thread.Sleep(700); }
        keybd_event(0xE8, 0, 0, 0);
        SetForegroundWindow(window);
        keybd_event(0xE8, 0, 2, 0);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsIconic(nint h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ShowWindow(nint h, int how);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(nint h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, nint extra);

    static string FrontWindow()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out uint id);
        try { return Process.GetProcessById((int)id).ProcessName; } catch (ArgumentException) { return "?"; }
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint h, out uint id);

    static async Task WaitFor(Func<bool> done, int ms)
    {
        for (var t = Stopwatch.StartNew(); !done() && t.ElapsedMilliseconds < ms;) await Task.Delay(20);
    }

    /// <summary>Waits off the UI thread, so the window keeps handling input meanwhile.</summary>
    static Task Precise(double ms) => Task.Run(() =>
    {
        var t = Stopwatch.StartNew();
        while (t.Elapsed.TotalMilliseconds < ms) Thread.SpinWait(200);
    });
}
