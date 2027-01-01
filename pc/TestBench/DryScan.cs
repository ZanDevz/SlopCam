using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using SlopCam.Core;

namespace TestBench;

/// <summary>Lets the scan loose on many kinds of fake game, with neither window nor mouse, on a clock of its own.</summary>
static class DryScan
{
    const int W = 1280, H = 720;

    sealed class World : IInputSink
    {
        public readonly GameForm Form;
        readonly Bitmap _full = new(W, H, PixelFormat.Format32bppRgb);
        readonly Graphics _g;
        readonly double _step;
        double _now; int _x, _y; bool _right;
        public int Left { get; private set; }

        public World(GameForm form, double fps) { Form = form; _g = Graphics.FromImage(_full); _step = 1000 / fps; for (int i = 0; i < 20; i++) Tick(); }
        void Tick() { _now += _step; Form.Advance(_now, _right ? _x : 0, _right ? _y : 0); _x = _y = 0; }
        public double Clock() => _now;
        public Task Wait(int ms, CancellationToken ct) { for (double until = _now + ms; _now < until;) Tick(); return Task.CompletedTask; }
        public Shot? Look()
        {
            _g.ResetTransform();
            Form.Draw(_g, W, H);
            var data = _full.LockBits(new((W - H) / 2, 0, H, H), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            var pixels = new byte[H * H * 4];
            for (int y = 0; y < H; y++) Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * H * 4, H * 4);
            _full.UnlockBits(data);
            return new(pixels, H, H);
        }
        public void MoveMouse(int dx, int dy) { _x += dx; _y += dy; Left += dx; }
        public void Wheel(int units) { }
        public void RightButton(bool down) => _right = down;
        public void Key(Key key, bool down) => Form.Press(key == SlopCam.Core.Key.Shift ? Keys.ShiftKey : Enum.Parse<Keys>(key.ToString()), down);
        public void Save(string path) { Look(); _full.Save(path); }
    }

    public static void Run(string report, int seed = 5)
    {
        var lines = new System.Collections.Concurrent.ConcurrentBag<string>();
        async Task Nudge(string what, Nudged[] right, Action<GameForm> set, double fps = 60, string? picture = null)
        {
            var form = new GameForm { Springy = true }; set(form);
            var world = new World(form, fps);
            if (picture != null) world.Save(picture);
            if (form.Turning) { form.Advance(world.Clock() + 1, (int)(fps * 1.5), 0); await world.Wait(250, default); }
            var scan = new GameScan(world.Look, world, world.Clock, world.Wait);
            var got = await scan.NudgeAsync(default);
            lines.Add($"{(got is { } g && right.Contains(g) ? "PASS" : "FAIL")}  {what}, {fps} fps: {got} (pushed back to {world.Left}) {scan.Log}");
        }
        async Task Traits(string what, GameTraits right, Action<GameForm> set, double fps = 60, bool sure = true)
        {
            var form = new GameForm { Springy = true, FreecamOn = true }; set(form); form.Begin();
            var world = new World(form, fps);
            var scan = new GameScan(world.Look, world, world.Clock, world.Wait);
            double began = world.Clock();
            var got = await scan.TraitsAsync(Key.P, _ => { }, default);
            bool ok = Math.Abs(got.TiltRate - right.TiltRate) < 1 && (!right.Tilts || got.Level == right.Level) && (Math.Abs(got.SlowBy - right.SlowBy) < 0.08 || (got.SlowBy == 1 && !sure)) && got.Faster == right.Faster && (!got.Newest || Math.Abs(got.TurnStiff / form.Stiff - 1) < 0.15)
                && Math.Abs(form.Roll) < 2 && Math.Abs(form.Flies - 1) < 0.1 && !form.PanelOpen;
            lines.Add($"{(ok ? "PASS" : "FAIL")}  {what}, {fps} fps: tilts {got.TiltRate:0}, level by {got.Level}, slow {got.SlowBy}, faster {got.Faster}; left at roll {form.Roll:0.0}, speed {form.Flies:0.00}; {(world.Clock() - began) / 1000:0.0} s {scan.Log}");
        }
        async Task All()
        {
            foreach (double fps in new[] { 8.0, 15, 30, 60, 144 })
            {
                await Nudge("freecam", [Nudged.Freecam], f => f.FreecamOn = true, fps);
                await Nudge("freecam among trees", [Nudged.Freecam], f => (f.FreecamOn, f.Trees) = (true, true), fps);
                await Nudge("freecam just turned by hand", [Nudged.Freecam], f => (f.FreecamOn, f.Turning) = (true, true), fps);
                await Nudge("freecam looking up", [Nudged.Freecam, Nudged.Nothing], f => (f.FreecamOn, f.StartsAt) = (true, 50), fps);
                await Nudge("freecam with a car driving by", [Nudged.Freecam], f => (f.FreecamOn, f.Drive) = (true, t => (8 * Math.Sin(t), -4 + 4 * Math.Cos(t))), fps);
                await Nudge("freecam without a spring", [Nudged.Unsure, Nudged.Freecam], f => (f.FreecamOn, f.Springy) = (true, false), fps);
                await Nudge("player", [Nudged.Player], f => f.ThirdPerson = true, fps, fps == 60 ? report + ".png" : null);
                await Nudge("player among trees", [Nudged.Player], f => (f.ThirdPerson, f.Trees) = (true, true), fps);
                await Nudge("first person", [Nudged.Unsure, Nudged.Player], f => { }, fps);
                await Nudge("a menu", [Nudged.Nothing], f => { f.MenuKey = Keys.M; f.Press(Keys.M, true); f.Press(Keys.M, false); }, fps);
            }
            foreach (double fps in new[] { 30.0, 60, 144 })
            {
                var full = new GameTraits(Key.P, 90, LevelBy.DoubleTap, 0.25, true);
                await Traits("Roblox's own freecam", full, f => { }, fps);
                await Traits("the same among trees", full, f => f.Trees = true, fps);
                foreach (int at in new[] { -80, -55, -30, 30 }) await Traits($"begun looking {at} up", full, f => f.StartsAt = at, fps, at > -60);
                await Traits("no tilting", full with { TiltRate = 0 }, f => f.Tilts = false, fps);
                await Traits("no faster flying", full with { Faster = false }, f => f.ArrowsSpeedUp = false, fps);
                foreach (double stiff in new[] { 0.5, 2 }) await Traits($"the newest, turning {stiff} stiff", full with { Faster = false }, f => (f.ArrowsSpeedUp, f.Stiff) = (false, stiff), fps);
                await Traits("the newest, Shift holds it", full with { Faster = false, SlowBy = 1 }, f => (f.ArrowsSpeedUp, f.ShiftStops) = (false, true), fps);
                foreach (double left in new[] { 0.4, 0.55 }) await Traits($"the newest with its menu, Shift leaves {left}", full with { Faster = false, SlowBy = left }, f => (f.ArrowsSpeedUp, f.ArrowsMenu, f.Shifted) = (false, true, left), fps);
                await Traits("no slow flying", full with { SlowBy = 1 }, f => f.ShiftSlows = false, fps);
                await Traits("level with X", full with { Level = LevelBy.KeyX }, f => f.DoubleTapLevels = false, fps);
                await Traits("nothing but looking and flying", new(Key.P), f => (f.Tilts, f.ArrowsSpeedUp, f.ShiftSlows) = (false, false, false), fps);
            }
        }
        if (seed == 5) All().GetAwaiter().GetResult();
        // From anywhere, looking anywhere: what it finds must not depend on the view.
        var dice = new Random(seed);
        var places = new List<Action>();
        for (int i = 0; i < (seed == 5 ? 40 : 100); i++)
        {
            double fps = i % 3 == 0 ? 30 : 60;
            double x = dice.NextDouble() * 60 - 30, y = 2 + dice.NextDouble() * 25, z = dice.NextDouble() * 60 - 30, yaw = dice.NextDouble() * 360; int at = dice.Next(-85, 20);
            places.Add(() => Traits($"from {x:0} {y:0} {z:0} looking {yaw:0} and {at} up", new GameTraits(Key.P, 90, LevelBy.DoubleTap, 0.25, true), f => { f.StartsAt = at; f.Trees = at % 2 == 0; f.Begin(x, y, z, yaw); }, fps, false).GetAwaiter().GetResult());
        }
        Parallel.Invoke(new ParallelOptions { MaxDegreeOfParallelism = 3 }, [.. places]); // each on a clock of its own
        File.WriteAllLines(report, lines.Order());
    }
}
