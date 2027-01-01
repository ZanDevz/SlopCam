namespace SlopCam.Core;

/// <summary>What the freecam of the running game can do, as found out by trying.</summary>
/// <param name="Toggle">The letter that, together with Shift, turns it on and off. Null: the user did it some other way.</param>
/// <param name="TiltRate">Degrees per second that Z and C tilt the game's own camera; 0 if they do not.</param>
/// <param name="Level">How a tilted camera gets level again at once.</param>
/// <param name="SlowBy">What is left of the speed while Shift is held; 1 if Shift does not slow it down.</param>
/// <param name="Faster">Whether the arrow keys make it fly faster, up to four times.</param>
public sealed record GameTraits(Key? Toggle = Key.P, double TiltRate = 0, LevelBy Level = LevelBy.Turning, double SlowBy = 1, bool Faster = false)
{
    public bool Tilts => TiltRate != 0;
    /// <summary>
    /// Swings a second of the spring that the camera turns by, as it was seen: 1 in Roblox's own, and half of that in a game where
    /// the camera stayed askew after each look at the ground. 0 is not seen. Only <see cref="PitchKeeper"/> uses it; the mouse moves as ever.
    /// </summary>
    public double TurnStiff { get; init; }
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
    const int Counts = 26; // about 10 degrees at 60 pictures a second

    Shot? Look() => look();
    /// <summary>What was measured, for diagnostics.</summary>
    public string Log { get; private set; } = "";
    /// <summary>How soft the spring was that the last nudge showed, in swings a second; 0 if it was not softer than Roblox's own.</summary>
    public double Soft { get; private set; }

    static Shot? LookAt(GameWindow game)
    {
        if (!game.Focused || game.ClientArea() is not { } a || a.Width < 300 || a.Height < 300) return null;
        int side = Math.Min(Math.Min(a.Width, a.Height), 1200);
        return ScreenPixels.Grab(a.X + (a.Width - side) / 2, a.Y + (a.Height - side) / 2, side, side) is { } p ? new Shot(p, side, side) : null;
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
            Soft = found == Nudged.Freecam ? Softness(seen) : 0;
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

    /// <summary>
    /// Swings a second of the spring that fits a nudge, or 0. Only one that is clearly softer than Roblox's own counts: with so few
    /// looks at it, a game that shows its pictures late seems a little soft, too.
    /// </summary>
    public static double Softness(IReadOnlyList<(double At, double X)> seen)
    {
        const double Shown = 0.02; // seconds until a picture can be seen, at the least
        double best = double.MaxValue, soft = 0, size = seen.Sum(s => s.X * s.X);
        if (seen.Count < 5 || double.IsNaN(size)) return 0;
        for (double hz = 0.25; hz <= 2; hz += 0.01)
        {
            double Part(double ms) { double x = 2 * Math.PI * hz * Math.Max(0, ms / 1000 - Shown); return 1 - (1 + x) * Math.Exp(-x); }
            double along = seen.Sum(s => s.X * Part(s.At)), all = along / seen.Sum(s => Part(s.At) * Part(s.At));
            double off = size - all * along;
            if (off < best) (best, soft) = (off, hz);
        }
        return best < 0.006 * size && soft is > 0.3 and < 0.7 ? soft : 0;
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

    /// <summary>Tries what this freecam can do. It must be on and at rest. Takes about seven seconds.</summary>
    /// <param name="part">Told how far it is, from 0 to 1.</param>
    public async Task<GameTraits> TraitsAsync(Key? toggle, Action<double> part, CancellationToken ct)
    {
        var t = new GameTraits(toggle) { TurnStiff = Soft };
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
        async Task Push(params Key[] keys) { await HoldAsync(push, ct, keys); await Wait(600, ct); }
        static double? Far(Shot? a, Shot? b) => a is { } from && b is { } to && Sway.Between(from, to) is { } s ? Math.Sqrt(s.X * s.X + s.Y * s.Y) : null;
        var here = Look();
        await Push(Key.D);
        double? usual = Far(here, Look());
        if (usual is null or > 0.25 or < 0.06)
        {
            push = usual is < 0.06 ? 240 : 50; // far away from everything, or so close that it rushes by
            await Push(Key.A); // it is not quite back now, which does not matter
            here = Look();
            await Push(Key.D);
            usual = Far(here, Look());
        }
        Log += $"; push {usual:0.000}";
        bool seen = usual is > 0.02;
        bool Back(double? far) => far is { } f && f < Math.Max(0.012, 0.33 * Math.Min(usual ?? 0, 0.25));
        await Push(Key.Shift, Key.A);
        double? left = Far(here, Look());
        Log += $" slow {left:0.000}";
        if (seen) t = t with { SlowBy = Back(left) ? 1 : 0.25 };
        // Too far from everything to tell. One that leans with C and Z comes from Roblox's own, where Shift slows it down.
        else if (t.TiltRate != 0) t = t with { SlowBy = 0.25 };
        part(0.6);
        if (seen) // or a change could not be told, and it would be left flying fast
        {
            here = Look();
            await Push(Key.D);
            await HoldAsync(1350, ct, Key.Up); // doubles the speed
            part(0.8);
            await Push(Key.A);
            left = Far(here, Look());
            Log += $" fast {left:0.000}";
            if (!Back(left))
            {
                t = t with { Faster = true };
                await HoldAsync(1350, ct, Key.Down);
            }
            else await HoldAsync(45, ct, Key.Up); // in Roblox's newest freecam it opened a menu; this closes it
        }
        part(1);
        return t;
    }
}
