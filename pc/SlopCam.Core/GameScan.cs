namespace SlopCam.Core;

/// <summary>What the freecam of the running game can do, as found out by trying.</summary>
/// <param name="Toggle">The letter that, together with Shift, turns it on and off. Null: the user did it some other way.</param>
/// <param name="TiltRate">Degrees per second that Z and C tilt the game's own camera; 0 if they do not.</param>
/// <param name="Level">How a tilted camera gets level again at once.</param>
/// <param name="SlowBy">What is left of the speed while Shift is held; 1 if Shift is not to be used, because it was not seen to slow it down.</param>
/// <param name="Faster">Whether the arrow keys make it fly faster, up to four times.</param>
public sealed record GameTraits(Key? Toggle = Key.P, double TiltRate = 0, LevelBy Level = LevelBy.Turning, double SlowBy = 1, bool Faster = false)
{
    /// <summary>
    /// The newest freecam has a menu in which everybody can set how fast it is and how stiff. So neither is the same everywhere.
    /// Stiffness of turning and flying in swings a second, and degrees for each count of the mouse; as measured, or as it comes.
    /// </summary>
    public double TurnStiff { get; init; } = 1;
    public double FlyStiff { get; init; } = WalkKeeper.UsualStiff;
    public double TurnBy { get; init; } = 1 / Tuning.Newest.CountsPerDegree;
    /// <summary>How fast it flew when it was tried out, where 1 is how Roblox's own comes. The arrow keys add and take away the same from any speed.</summary>
    public double Flies { get; init; } = 1;
    /// <summary>It has arrow keys that make it faster, like Roblox's older one, but turns unlike it: somebody's own, and nobody knows whether it stops straight up.</summary>
    public bool Custom { get; init; }
    /// <summary>How the newest freecam turns here.</summary>
    public Tuning Turning => Tuning.Newest with { CountsPerDegree = 1 / TurnBy, LagSeconds = 1 / (Math.PI * TurnStiff) };
    public bool Tilts => TiltRate != 0;
    /// <summary>
    /// Roblox's newest freecam: a double tap levels it, and the arrow keys open its menu. It does not stop straight up and
    /// straight down, but goes on until it is upside down, so it must never be pushed against an end.
    /// </summary>
    public bool Newest => Tilts && Level == LevelBy.DoubleTap && (!Faster || Custom);
}

public enum LevelBy { Turning, DoubleTap, KeyX }

/// <summary>What a nudge of the mouse did to the picture.</summary>
public enum Nudged
{
    /// <summary>Nothing moved: a menu, or nothing but sky.</summary>
    Nothing,
    /// <summary>The view turned around something that stayed in the middle: an ordinary player.</summary>
    Player,
    /// <summary>It turned on the spot and came to rest slowly, like a freecam on its spring.</summary>
    Freecam,
    /// <summary>It turned at once with nothing in the middle: first person, or a freecam without a spring.</summary>
    Unsure,
}

/// <summary>
/// Finds out what the game does by doing a little of it and looking at the picture: no memory is read, nothing is hooked.
/// Moves the real mouse and presses real keys, so it only ever runs when the user asked for it.
/// </summary>
/// <param name="look">What the middle of the game looks like right now, or null while it is not in front.</param>
/// <param name="clock">Milliseconds; together with <paramref name="wait"/> lets a test run on a time of its own.</param>
public sealed class GameScan(Func<Shot?> look, IInputSink sink, Func<double>? clock = null, Func<int, CancellationToken, Task>? wait = null)
{
    public GameScan(GameWindow game, WindowsInputSink sink) : this(() => LookAt(game), sink) { }

    double Now => clock?.Invoke() ?? Environment.TickCount64;
    Task Wait(int ms, CancellationToken ct) => wait?.Invoke(ms, ct) ?? Task.Delay(ms, ct);
    const int Arrow = 1350; // ms for which an arrow key is held: that much adds 1 to the speed
    const int Counts = 26; // about 10 degrees at 60 pictures a second

    Shot? Look() => look();
    /// <summary>What was measured, for diagnostics.</summary>
    public string Log { get; private set; } = "";

    static Shot? LookAt(GameWindow game)
    {
        if (!game.Focused || game.ClientArea() is not { } a || a.Width < 300 || a.Height < 300) return null;
        int side = Math.Min(Math.Min(a.Width, a.Height), 1200);
        return ScreenPixels.Grab(a.X + (a.Width - side) / 2, a.Y + (a.Height - side) / 2, side, side) is { } p ? new Shot(p, side, side, a.Height) : null;
    }

    /// <returns>Null if it cannot be told, because the game went out of sight.</returns>
    public async Task<Nudged?> NudgeAsync(CancellationToken ct)
    {
        Nudged? first = await NudgeOnceAsync(1, ct);
        // It moved on its own. Perhaps a freecam that somebody has just turned and that still comes to rest: look again then.
        if (_drove) { await Wait(900, ct); first = await NudgeOnceAsync(1, ct); }
        // A game that draws few pictures a second turns much further, too far for the pictures to have anything in common.
        if (_tooFar) { await Wait(900, ct); return await NudgeOnceAsync(0.25, ct); } // at rest first
        // A game that draws more pictures a second turns less, and a far view hides small turns. So push harder before believing in nothing.
        return first == Nudged.Nothing ? await NudgeOnceAsync(3, ct) : first;
    }

    bool _tooFar, _drove;

    async Task<Nudged?> NudgeOnceAsync(double harder, CancellationToken ct)
    {
        int counts = (int)Math.Round(Counts * harder);
        _tooFar = _drove = false;
        if (Look() is not { } before) return null;
        await Wait(90, ct);
        if (Look() is not { } still) return null;
        // A freecam hangs still in the air. What drives along with a player does not.
        var drift = Sway.Between(before, still);
        bool drives = drift is { } d && Math.Abs(d.X) + Math.Abs(d.Y) > 0.012;
        sink.RightButton(true);
        var seen = new List<(double At, double X)>();
        Shot last = still;
        try
        {
            await Wait(60, ct);
            if (Look() is not { } start) return null;
            double began = Now;
            sink.MoveMouse(counts, 0);
            foreach (int at in new[] { 130, 260, 420, 650, 950 })
            {
                await Wait((int)Math.Max(1, at - (Now - began)), ct);
                if (Look() is not { } now) return null;
                seen.Add((Now - began, Sway.Between(start, now)?.X ?? double.NaN));
                last = now;
                // All there at once: no spring, so there is nothing more to see. This makes trying many keys much quicker.
                if (seen.Count == 3 && Math.Abs(seen[2].X) > 0.03 && seen.All(s => Math.Abs(s.X - seen[2].X) < 0.004)) break;
            }
            _tooFar = seen.Any(s => double.IsNaN(s.X) || Math.Abs(s.X) > 0.15) || (Math.Abs(seen[^1].X) < 0.018 && Changed(start, last));
            bool pinned = Pinned(start, last, seen[^1].X);
            _drove = drives && !pinned;
            var found = Judge(seen, pinned, drives);
            Log = $"x{harder}{(pinned ? " pinned" : "")}{(drives ? " drives" : "")} {string.Join(' ', seen.Select(s => $"{s.At:0}:{s.X:0.000}"))}";
            sink.MoveMouse(-counts, 0);
            await Wait(120, ct);
            return found;
        }
        finally { sink.RightButton(false); }
    }

    /// <param name="seen">How far the picture had moved sideways at which millisecond after the nudge, in shares of its height.</param>
    public static Nudged Judge(IReadOnlyList<(double At, double X)> seen, bool pinned, bool drives)
    {
        double all = seen[^1].X;
        if (double.IsNaN(all)) all = seen.Where(s => !double.IsNaN(s.X)).Select(s => s.X).LastOrDefault();
        if (Math.Abs(all) < 0.018) return pinned || !drives ? Nudged.Nothing : Nudged.Player;
        if (pinned || drives) return Nudged.Player;
        // On a spring, two thirds are still missing after a quarter of a second. Without one, all of it is there with the next picture.
        var early = seen.Where(s => s.At is > 200 and < 360 && !double.IsNaN(s.X)).Select(s => s.X / all).ToArray();
        return early.Length > 0 && early[0] < 0.75 ? Nudged.Freecam : Nudged.Unsure;
    }

    /// <summary>Whether something in the middle stayed where it was, although everything else moved: the player's figure or car.</summary>
    public static bool Pinned(Shot a, Shot b, double moved)
    {
        if (double.IsNaN(moved) || Math.Abs(moved) < 0.018) return false;
        int cell = Math.Max(6, a.Height / 60), shift = (int)Math.Round(moved * a.Height);
        int stays = 0, goes = 0;
        for (int y = (int)(a.Height * 0.40); y + cell < a.Height * 0.78; y += cell)
            for (int x = (int)(a.Width * 0.38); x + cell < a.Width * 0.62; x += cell)
            {
                if (x + shift < 0 || x + shift + cell >= a.Width) continue;
                double same = 0, along = 0, mean = 0, rough = 0; int n = 0;
                for (int v = 0; v < cell; v += 2) for (int u = 0; u < cell; u += 2) { mean += Light(a, x + u, y + v); n++; }
                mean /= n;
                for (int v = 0; v < cell; v += 2) for (int u = 0; u < cell; u += 2)
                {
                    double l = Light(a, x + u, y + v);
                    rough += Math.Abs(l - mean); same += Math.Abs(l - Light(b, x + u, y + v)); along += Math.Abs(l - Light(b, x + u + shift, y + v));
                }
                if (Math.Max(same, along) < 9 * n || rough < 4 * n) continue; // as plain as its surroundings
                if (same < along * 0.45) stays++; else if (along < same * 0.8) goes++;
            }
        return stays >= 6 && stays > goes * 0.2;
    }

    /// <summary>Whether there is enough to see for a turn to show.</summary>
    static bool Busy(Shot a)
    {
        int edges = 0, n = 0;
        for (int y = a.Height / 10; y < a.Height * 9 / 10; y += 5) for (int x = a.Width / 10; x < a.Width * 9 / 10; x += 5, n++)
            if (Math.Abs(Light(a, x, y) - Light(a, x + 4, y)) + Math.Abs(Light(a, x, y) - Light(a, x, y + 4)) > 14) edges++;
        return edges > n * 0.02;
    }

    /// <summary>Whether it is another picture altogether, leaving out the middle, where the player stands.</summary>
    static bool Changed(Shot a, Shot b)
    {
        double sum = 0; int n = 0;
        for (int y = 4; y < a.Height; y += 9) for (int x = 4; x < a.Width; x += 9)
            if (Math.Abs(x - a.Width / 2) > a.Width * 0.15) { sum += Math.Abs(Light(a, x, y) - Light(b, x, y)); n++; }
        return sum / n > 9;
    }

    static double Light(Shot s, int x, int y) { int k = (y * s.Width + x) * 4; return (s.Pixels[k] + 2 * s.Pixels[k + 1] + s.Pixels[k + 2]) / 4.0; }

    public async Task HoldAsync(int ms, CancellationToken ct, params Key[] keys)
    {
        if (Look() is null) return; // never into another window
        try
        {
            foreach (var k in keys) { sink.Key(k, true); if (keys.Length > 1) await Wait(40, ct); }
            await Wait(ms, ct);
        }
        finally { foreach (var k in keys.Reverse()) sink.Key(k, false); }
    }

    /// <summary>Waits until the view stands still. How long that takes depends on how stiff the freecam is set.</summary>
    async Task RestAsync(CancellationToken ct)
    {
        await Wait(300, ct);
        var before = Look();
        for (int i = 0; i < 12; i++)
        {
            await Wait(150, ct);
            var now = Look();
            if (before is not { } b || now is not { } n || Sway.Between(b, n) is not { } s || Math.Abs(s.X) + Math.Abs(s.Y) < 0.0016) return;
            before = now;
        }
    }

    /// <summary>
    /// The same after flying. Where the spring is soft, a push with the slow key starts so gently that one look at it would take it
    /// for standing still, so this one waits for three in a row.
    /// </summary>
    async Task LandAsync(CancellationToken ct)
    {
        await Wait(300, ct);
        var before = new Queue<Shot?>([Look()]);
        for (int i = 0; i < 26; i++)
        {
            await Wait(150, ct);
            var now = Look();
            if (before.Count == 3 && (before.Peek() is not { } b || now is not { } n || Sway.Between(b, n) is not { } s || Math.Abs(s.X) + Math.Abs(s.Y) < 0.0022)) return;
            before.Enqueue(now);
            if (before.Count > 3) before.Dequeue();
        }
    }

    /// <summary>
    /// How stiff the newest freecam is set, and how fast it turns: a nudge to the side and back, watched closely. The way back
    /// is measured as well, and both must agree.
    /// </summary>
    async Task<GameTraits> StiffnessAsync(GameTraits t, int push, CancellationToken ct)
    {
        const int counts = 32; // 12 degrees as it comes
        var found = new List<(double Stiff, double By)>();
        sink.RightButton(true);
        try
        {
            await Wait(80, ct);
            foreach (int way in new[] { counts, -counts })
            {
                if (Look() is not { } shot) return t;
                var last = shot.Grey(); double began = Now, yaw = 0;
                var seen = new List<(double At, double Yaw)>();
                sink.MoveMouse(way, 0);
                while (Now - began < 1700)
                {
                    await Wait(28, ct);
                    double at = Now - began;
                    if (Look() is not { } next) return t;
                    var grey = next.Grey();
                    if (ViewTurn.Between(last, grey, shot.GreyFov, 16 / 9.0) is not { } turn) { seen.Clear(); break; }
                    last = grey; yaw += turn.Yaw;
                    seen.Add((at / 1000, yaw));
                }
                if (seen.Count > 12 && Fit(seen) is { } f) found.Add((f.Stiff, f.All / way));
            }
        }
        finally { sink.RightButton(false); }
        // The same for flying: a push to the side and one back.
        await LandAsync(ct); // a view that still turns looks like flying
        var flies = new List<double>();
        foreach (var key in new[] { Key.D, Key.A })
        {
            if (Look() is not { } from) return t;
            var seen = new List<(double At, double Way)>();
            double began = Now, let = 0;
            sink.Key(key, true);
            try
            {
                while (Now - began < 2200)
                {
                    await Wait(45, ct);
                    if (let == 0 && Now - began >= push) { let = (Now - began) / 1000; sink.Key(key, false); }
                    double at = (Now - began) / 1000;
                    if (Look() is { } next && Sway.Between(from, next) is { } s) seen.Add((at, s.X)); // somebody may run through the picture
                    if (let > 0 && at > 1 && seen.Count > 12 && Math.Abs(seen[^1].Way - seen[^8].Way) < 0.001) break; // it stands still again
                }
            }
            finally { if (let == 0) sink.Key(key, false); }
            await LandAsync(ct);
            if (seen.Count > 12 && Math.Abs(seen[^1].Way) is > 0.02 and < 0.3 && FitPush(seen, let) is { } hz) flies.Add(hz);
        }
        Log += "; flies " + string.Join(' ', flies.Select(f => $"{f:0.00} Hz"));
        if (flies.Count == 2 && Math.Abs(Math.Log(flies[0] / flies[1])) < 0.5) t = t with { FlyStiff = Math.Clamp(Math.Sqrt(flies[0] * flies[1]), 0.25, 6) };
        Log += "; turns " + string.Join(' ', found.Select(f => $"{f.Stiff:0.00} Hz {f.By:0.000}"));
        if (found.Count < 2 || Math.Abs(Math.Log(found[0].Stiff / found[1].Stiff)) > 0.35 || Math.Abs(found[0].By / found[1].By - 1) > 0.2) return t;
        double by = (found[0].By + found[1].By) / 2;
        if (by is < 0.02 or > 4) return t;
        if (Math.Abs(by * Tuning.Newest.CountsPerDegree - 1) < 0.05) by = 1 / Tuning.Newest.CountsPerDegree; // as it comes
        return t with { TurnStiff = Math.Sqrt(found[0].Stiff * found[1].Stiff), TurnBy = by };
    }

    /// <summary>The spring that explains best how the view came to where it came. Null if none does.</summary>
    /// <param name="seen">Seconds since the nudge, and degrees.</param>
    public static (double Stiff, double All)? Fit(IReadOnlyList<(double At, double Yaw)> seen)
    {
        double best = double.MaxValue, stiff = 0, all = 0, size = seen.Sum(s => s.Yaw * s.Yaw);
        for (double hz = 0.2; hz < 8; hz *= 1.04)
            for (double late = 0; late < 0.13; late += 0.01)
            {
                double w = 2 * Math.PI * hz, xx = 0, xy = 0;
                double At(double t) => t <= late ? 0 : 1 - (1 + w * (t - late)) * Math.Exp(-w * (t - late));
                foreach (var (at, yaw) in seen) { double x = At(at); xx += x * x; xy += x * yaw; }
                if (xx < 1e-6) continue;
                double far = xy / xx, off = size - far * xy;
                if (off < best) (best, stiff, all) = (off, hz, far);
            }
        return size > 1 && best < 0.01 * size ? (stiff, all) : null;
    }

    /// <summary>The same for a key that was held for <paramref name="held"/> seconds: how stiff the spring of the speed is.</summary>
    public static double? FitPush(IReadOnlyList<(double At, double Way)> seen, double held)
    {
        double best = double.MaxValue, stiff = 0, size = seen.Sum(s => s.Way * s.Way);
        for (double hz = 0.2; hz < 8; hz *= 1.05)
            for (double late = 0; late < 0.13; late += 0.01)
            {
                double w = 2 * Math.PI * hz, xx = 0, xy = 0;
                double Gone(double t) => t <= 0 ? 0 : t - 2 / w + (t + 2 / w) * Math.Exp(-w * t);
                foreach (var (at, way) in seen) { double x = Gone(at - late) - Gone(at - late - held); xx += x * x; xy += x * way; }
                if (xx < 1e-9) continue;
                double off = size - xy * xy / xx;
                if (off < best) (best, stiff) = (off, hz);
            }
        return best < 0.03 * size ? stiff : null;
    }

    /// <summary>Tries what this freecam can do. It must be on and at rest. Takes about fifteen seconds.</summary>
    /// <param name="part">Told how far it is, from 0 to 1.</param>
    public async Task<GameTraits> TraitsAsync(Key? toggle, Action<double> part, CancellationToken ct)
    {
        var t = new GameTraits(toggle);
        await Wait(500, ct); // the nudge before has to come to rest
        part(0);

        // Tilting: Roblox's own freecam has Z and C, and so have some games that bring their own.
        for (int round = 0; round < 3; round++)
        {
            if (Look() is not { } upright) return t;
            double down = Now;
            await HoldAsync(240, ct, Key.C);
            double held = (Now - down) / 1000.0;
            await Wait(900, ct);
            double? turned0 = Look() is { } leaning ? Sway.Turned(upright, leaning, -90 * held) : null;
            Log = $"turned {turned0:0.0} in {held:0.00}";
            if (turned0 is not { } turned || Math.Abs(turned) <= 5)
            {
                await HoldAsync(240, ct, Key.Z); // in case it did lean, only nobody can see it
                await Wait(700, ct);
                if (round == 2 || (turned0 != null && Busy(upright))) break; // it would have been seen
                // Nothing but sky, or nothing but road. So look further down, and then further up.
                sink.RightButton(true);
                try { await Wait(60, ct); sink.MoveMouse(0, round == 0 ? 100 : -220); await Wait(1300, ct); }
                finally { sink.RightButton(false); }
                continue;
            }
            double rate = -turned / held; // a camera that leans to the right sees the world lean to the left
            if (Math.Abs(Math.Abs(rate) - 90) < 22) rate = Math.Sign(rate) * 90; // what Roblox's own does; the measuring is only this rough
            await HoldAsync(45, ct, Key.Z); await Wait(50, ct); await HoldAsync(45, ct, Key.Z);
            await Wait(450, ct);
            bool Level(Shot? now) => now is { } n && Sway.Level(upright, n, turned);
            var how = LevelBy.Turning;
            if (Level(Look())) how = LevelBy.DoubleTap;
            else
            {
                await HoldAsync(45, ct, Key.X); await Wait(900, ct);
                if (Level(Look())) how = LevelBy.KeyX;
                else await HoldAsync((int)Math.Max(0, held * 1000 - 90), ct, rate > 0 ? Key.Z : Key.C);
                await Wait(600, ct);
            }
            t = t with { TiltRate = rate, Level = how };
            break;
        }
        part(0.35);

        // Flying: a short push there and the same one back end where they began, unless one of them was slower or faster. How far
        // a push goes is hard to tell among things near and far, but whether everything is back in its place is not.
        int push = 110;
        async Task Push(params Key[] keys) { await HoldAsync(push, ct, keys); await LandAsync(ct); }
        static double? Far(Shot? a, Shot? b) => a is { } from && b is { } to && Sway.Between(from, to) is { } s ? Math.Sqrt(s.X * s.X + s.Y * s.Y) : null;
        var here = Look();
        await Push(Key.D);
        double? usual = Far(here, Look());
        // Far away from everything, or so close that it rushes by.
        foreach (int other in usual switch { null => [50, 240], > 0.25 => [50], < 0.015 => [480], < 0.06 => [240], _ => Array.Empty<int>() })
        {
            if (push != 110 && usual is > 0.02) break;
            push = other;
            await Push(Key.A); // it is not quite back now, which does not matter
            here = Look();
            await Push(Key.D);
            usual = Far(here, Look());
        }
        Log += $"; push {usual:0.000}";
        bool seen = usual is > 0.02;
        // Where the view is now, counted in pushes of the kind that led away from there: 0 is back in its place, and less is beyond it.
        var (wentX, wentY) = here is { } h0 && Look() is { } h1 && Sway.Between(h0, h1) is { } went ? (went.X, went.Y) : (0, 0);
        double? At(Shot? from) => seen && from is { } a && Look() is { } b && Sway.Between(a, b) is { } s
            && wentX * wentX + wentY * wentY is var whole && Math.Abs(s.X * wentY - s.Y * wentX) < 0.5 * whole ? (s.X * wentX + s.Y * wentY) / whole : null; // not aside: that is something else which looks alike
        // The same way back with Shift, and then three times as far. Roblox's own leaves a quarter of the speed, which brings it
        // back just then, but not every game leaves the same. Both must say the same, or Shift stays out of it: in some games
        // it does something else, and holding it might even keep the camera from moving at all.
        await HoldAsync(push - 40, ct, Key.Shift, Key.A); // the second key is down for 40 ms before it begins to count
        await LandAsync(ct);
        double? left = At(here);
        Log += $" slow {left:0.00}";
        if (!(Math.Abs(left ?? 9) < 0.15)) // else it is back at once, and Shift does nothing
        {
            await HoldAsync(3 * push - 40, ct, Key.Shift, Key.A);
            await LandAsync(ct);
            double? then = At(here);
            Log += $" {then:0.00}";
            if (Math.Abs(then ?? 9) < 0.15) t = t with { SlowBy = 0.25 };
            else if (left is { } one && then is { } four && (1 - four) / 4 is var far && Math.Abs(1 - one - far) < 0.31 && (1 - one + far) / 2 is var share && share is > 0.12 and < 0.75)
                t = t with { SlowBy = Math.Round(share, 2) };
            Log += $" so {t.SlowBy:0.00}";
            if (then is { } off && Math.Abs(off) is > 0.15 and < 4) { await HoldAsync((int)(push * Math.Abs(off)), ct, off > 0 ? Key.A : Key.D); await LandAsync(ct); }
        }
        part(0.6);
        if (seen) // or a change could not be told, and it would be left flying fast
        {
            here = Look();
            await HoldAsync(2 * push, ct, Key.D);
            await LandAsync(ct);
            await HoldAsync(Arrow, ct, Key.Up); // doubles the speed
            part(0.8);
            await Push(Key.A); // so this is the whole way back, and only half of it if the arrow key did nothing
            left = At(here);
            Log += $" fast {left:0.00}";
            if (!(Math.Abs((left ?? 9) - 1) < 0.3) && !(Math.Abs(left ?? 9) < 0.15))
            {
                // In Roblox's newest freecam the arrow keys open a menu, drawn over the view. Without it there is more to see.
                await HoldAsync(45, ct, Key.Up);
                await RestAsync(ct);
                left = At(here) ?? left;
                Log += $" {left:0.00}";
            }
            else if (left > 0.5) await HoldAsync(45, ct, Key.Up); // closes that menu, if there was one
            t = t with { Faster = left is > -0.85 and < 0.3 };
            if (t.Faster && left is > 0.12) t = t with { Flies = 1 / (1 - left.Value) };
            if (left is >= 0.3 and < 1.25 || (left is null && usual is > 0.1)) await SlowerAsync();
            else if (t.Faster || left is null or < 0.5 or > 1.5) await HoldAsync(Arrow, ct, Key.Down); // also in doubt, or it would be left flying fast
            if (!t.Faster) await Push(Key.A);
        }
        // Somebody may have made it faster already, and then the arrow key adds little to that, or nothing at the very end (4). Taking
        // away three times as much shows it: what flew twice as fast or less then stands nearly still, and the fastest keeps a quarter.
        async Task SlowerAsync()
        {
            bool most = left > 0.8; // nothing could be added: it was at the very end
            await HoldAsync(3 * Arrow, ct, Key.Down);
            var from = Look();
            await Push(Key.D);
            double? less = from is { } a && Look() is { } b && Sway.Between(a, b) is { } s ? (s.X * wentX + s.Y * wentY) / (wentX * wentX + wentY * wentY) : null;
            Log += $" slower {less:0.00}";
            await HoldAsync(2 * Arrow, ct, Key.Up);
            if (less is > -0.2 and < 0.62) t = t with { Faster = true, Flies = 2 * Arrow * 0.00075 + (most ? 0.96 : Math.Clamp(3.4 * less.Value, 0.01, 0.96)) };
            else await HoldAsync(45, ct, Key.Up); // the menu again, if there is one
        }
        if (t.Tilts && t.Level == LevelBy.DoubleTap)
        {
            var turns = await StiffnessAsync(t, usual is > 0.02 ? (int)Math.Clamp(push * 0.11 / usual.Value, 90, 400) : 220, ct);
            // Roblox's older one turns with one swing a second. What is much softer, and still has its arrow keys, was made by somebody
            // else. Not what seems stiffer: that is how it looks when little can be seen.
            t = !t.Faster || turns.TurnStiff < 0.74 ? turns with { Custom = t.Faster } : t with { FlyStiff = turns.FlyStiff };
        }
        part(1);
        return t;
    }
}
