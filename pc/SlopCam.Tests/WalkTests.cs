using SlopCam.Core;
using Xunit;
using Xunit.Abstractions;

namespace SlopCam.Tests;

/// <summary>Somebody walks through a room with the phone, and a freecam built like Roblox's own goes the same way.</summary>
public class WalkTests(ITestOutputHelper output)
{
    sealed class Game(double looks = 20) : IInputSink
    {
        public readonly HashSet<Key> Down = [];
        double _goalYaw, _goalPitch = looks, _yawSpeed, _pitchSpeed;
        readonly double[] _v = new double[3], _a = new double[3];
        public double Yaw, Pitch = looks, East, Up, North, Flies = 1, Fps = 60, Roughest, Stiff = 1.5, Shifted = 0.25;
        public void MoveMouse(int dx, int dy) { _goalYaw += dx / 2.67 * 60 / Fps; _goalPitch -= dy / 2.67 * 0.75 * 60 / Fps; }
        public void Wheel(int units) { }
        public void RightButton(bool down) { }
        public void Key(Key k, bool down) { if (down) Down.Add(k); else Down.Remove(k); }
        int Dir(Key a, Key b) => (Down.Contains(a) ? 1 : 0) - (Down.Contains(b) ? 1 : 0);
        public void Frame()
        {
            double dt = 1 / Fps, w = 2 * Math.PI, f = 2 * Math.PI * Stiff;
            for (int i = 0; i < 8; i++)
            {
                double h = dt / 8;
                _yawSpeed += (w * w * (_goalYaw - Yaw) - 2 * w * _yawSpeed) * h; Yaw += _yawSpeed * h;
                _pitchSpeed += (w * w * (_goalPitch - Pitch) - 2 * w * _pitchSpeed) * h; Pitch += _pitchSpeed * h;
                if (Math.Abs(Pitch) > 90) { double end = Math.Clamp(Pitch, -90, 90); _goalPitch -= Pitch - end; Pitch = end; } // what goes beyond is lost
            }
            Flies = Math.Clamp(Flies + 0.75 * dt * Dir(Core.Key.Up, Core.Key.Down), 0.01, 4);
            double speed = 64 * Flies * (Down.Contains(Core.Key.Shift) ? Shifted : 1);
            double[] goal = [Dir(Core.Key.D, Core.Key.A) * speed, Dir(Core.Key.E, Core.Key.Q) * speed, Dir(Core.Key.W, Core.Key.S) * speed];
            for (int i = 0; i < 3; i++)
            {
                double off = _v[i] - goal[i], k = _a[i] + f * off, decay = Math.Exp(-f * dt);
                _v[i] = goal[i] + (off + k * dt) * decay; _a[i] = (_a[i] - f * k * dt) * decay;
                Roughest = Math.Max(Roughest, Math.Abs(_a[i]));
            }
            var (s, c) = Math.SinCos(Pitch * Math.PI / 180); var (sy, cy) = Math.SinCos(Yaw * Math.PI / 180);
            double ahead = _v[2] * c - _v[1] * s, right = _v[0];
            Up += (_v[2] * s + _v[1] * c) * dt;
            East += (right * cy + ahead * sy) * dt; North += (ahead * cy - right * sy) * dt;
        }
    }

    static readonly GameTraits Own = new(Key.P, 90, LevelBy.DoubleTap, 0.25, true);

    sealed record Look(double East, double Up, double North, double Yaw, double Pitch);

    /// <summary>Plays a walk, in metres and degrees, and gives how far off the camera was: on average, at most, and at the end, in metres.</summary>
    (double Mean, double Most, double End) Play(Game game, Func<double, Look> walk, double seconds, GameTraits traits, double late = 0.25, double wait = 4)
    {
        var map = new InputMapper(game) { Traits = traits, Fps = game.Fps };
        double side = 0, up = 0, ahead = 0, keys = 0, frame = 0, sum = 0, most = 0, off = 0;
        int n = 0;
        var was = walk(0);
        double startEast = 0, startUp = 0, startNorth = 0;
        for (double t = -wait; t < seconds + 2; t += 0.008)
        {
            var now = walk(Math.Clamp(t, 0, seconds));
            double e = now.East - was.East, no = now.North - was.North, y = now.Yaw * Math.PI / 180;
            side += e * Math.Cos(y) - no * Math.Sin(y); ahead += e * Math.Sin(y) + no * Math.Cos(y); up += now.Up - was.Up;
            was = now;
            map.Apply(new() { Epoch = 1, Flags = ControlFlags.Aim | ControlFlags.Walk, Yaw = (float)now.Yaw, Pitch = (float)now.Pitch + 10, WalkRight = (float)side, WalkUp = (float)up, WalkAhead = (float)ahead });
            map.Glide(0.008);
            if (t + wait >= keys) { map.Tick(); keys += 0.033; }
            while (frame <= t + wait) { game.Frame(); frame += 1 / game.Fps; }
            if (t < 0) { (startEast, startUp, startNorth) = (game.East, game.Up, game.North); game.Roughest = 0; continue; }
            var then = walk(Math.Clamp(t - late, 0, seconds));
            const double m = 0.28;
            off = Math.Sqrt(Math.Pow((game.East - startEast) * m - then.East, 2) + Math.Pow((game.Up - startUp) * m - then.Up, 2) + Math.Pow((game.North - startNorth) * m - then.North, 2));
            sum += off; n++; most = Math.Max(most, off);
        }
        return (sum / n, most, off);
    }

    static double Ease(double t) => t <= 0 ? 0 : t >= 1 ? 1 : t * t * (3 - 2 * t);

    [Theory]
    [InlineData(60)]
    [InlineData(144)]
    [InlineData(35)]
    public void Goes_where_the_phone_goes(double fps)
    {
        var walks = new (string Name, double Seconds, double Off, Func<double, Look> Walk)[]
        {
            ("two metres ahead", 3, 0.12, t => new(0, 0, 2 * Ease(t / 2.5), 0, 0)),
            ("a step aside and back", 4, 0.14, t => new(0.7 * Math.Sin(t * 1.6), 0, 0, 0, 0)),
            ("down to the wheel, looking down", 3, 0.12, t => new(0, -0.9 * Ease(t / 2), 0.8 * Ease(t / 2.5), 0, -30 * Ease(t / 2))),
            ("half round a car", 8, 0.25, // nine metres, turning all the way
                 t => { double a = Math.PI * Ease(t / 7.5); return new(3 - 3 * Math.Cos(a), 0, 3 * Math.Sin(a), 90 + a * 180 / Math.PI, -5); }),
            ("ten centimetres", 2, 0.05, t => new(0.1 * Ease(t / 0.8), 0, 0, 0, 0)),
        };
        foreach (var (name, seconds, allowed, walk) in walks)
        {
            var first = walk(0);
            // The phone's yaw counts from where the freecam was: start every walk looking the same way as the game.
            var (sin, cos) = Math.SinCos(first.Yaw * Math.PI / 180);
            Look Here(double t) { var w = walk(t); double e = w.East - first.East, n = w.North - first.North; return new(e * cos - n * sin, w.Up - first.Up, e * sin + n * cos, w.Yaw - first.Yaw, w.Pitch); }
            var game = new Game { Fps = fps };
            var (mean, most, end) = Play(game, Here, seconds, Own);
            output.WriteLine($"{fps} fps, {name}: off {mean * 100:0} cm on average, {most * 100:0} at most, {end * 100:0} at the end; jolts {game.Roughest:0}");
            Assert.InRange(mean, 0, allowed);
            Assert.InRange(most, 0, 0.45);
            Assert.InRange(end, 0, allowed);
        }
    }

    [Fact]
    public void Stands_still_when_the_phone_does()
    {
        var game = new Game(); var random = new Random(2);
        var noise = Enumerable.Range(0, 5000).Select(_ => (random.NextDouble() - 0.5) * 0.004).ToArray();
        var (mean, most, _) = Play(game, t => new(noise[(int)(t * 30)], noise[(int)(t * 30) + 900], noise[(int)(t * 30) + 1800], 0, 0), 20, Own);
        output.WriteLine($"{mean * 100:0.0} cm, at most {most * 100:0.0}");
        Assert.InRange(most, 0, 0.05);
        Assert.DoesNotContain(game.Down, k => k != Key.Shift);
    }

    /// <summary>Crouching and standing on tiptoe, which is all that the phones send: as far as the phone and no further, but for what the shortest press of a key gives.</summary>
    [Theory]
    [InlineData(0.1, 0.25, true)]
    [InlineData(0.1, 1, false)]
    [InlineData(0.1, 0.5, false)]
    [InlineData(-0.5, 0.25, true)]
    [InlineData(-0.5, 1, false)]
    [InlineData(-0.5, 0.5, false)]
    public void Crouches_and_stands_on_tiptoe_no_further_than_the_phone(double metres, double slowBy, bool faster)
    {
        double grain = 64 * (faster ? 0.25 : 1) * slowBy / 60 * 0.28, near = 0.05 + 0.6 * grain;
        foreach (double looks in new[] { -5.0, -60 })
        {
            var game = new Game(looks) { Shifted = slowBy };
            double highest = 0, start = double.NaN;
            var (_, _, end) = Play(game, t =>
            {
                if (t > 0) { if (double.IsNaN(start)) start = game.Up; highest = Math.Max(highest, (game.Up - start) * 0.28 / metres); }
                return new(0, metres * Ease(t / 0.8), 0, 0, looks);
            }, 2, new GameTraits(Key.P, 90, LevelBy.DoubleTap, slowBy, faster), wait: 6);
            output.WriteLine($"{metres} m, Shift leaves {slowBy}, looking {looks}: {(game.Up - start) * 0.28:0.000} m, at most {highest:0.00} of the way; off {end * 100:0.0} cm");
            Assert.InRange((game.Up - start) * 0.28, metres - near, metres + near);
            Assert.InRange(highest * Math.Abs(metres), 0, Math.Abs(metres) + near);
        }
    }

    /// <summary>Slow on the phone: the joystick goes a quarter as far, in both modes and whatever Shift and the arrow keys do in this game.</summary>
    [Theory]
    [InlineData(0.25, true)]
    [InlineData(0.25, false)]
    [InlineData(0.5, false)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    public void Slow_slows_the_joystick(double slowBy, bool faster)
    {
        double Far(float speed, bool walks)
        {
            var game = new Game(0) { Shifted = slowBy }; var map = new InputMapper(game) { Traits = new(Key.P, 90, LevelBy.DoubleTap, slowBy, faster), Fps = 60 };
            double keys = 0, frame = 0, from = 0;
            for (double t = 0; t < 12; t += 0.008)
            {
                if (t < 8) from = game.North;
                map.Apply(new() { Epoch = 1, Flags = ControlFlags.Aim | (walks ? ControlFlags.Walk : 0), Pitch = 10, MoveY = t is > 8 and < 11 ? 1 : 0, Speed = t < 7 ? 1 : speed });
                map.Glide(0.008);
                if (t >= keys) { map.Tick(); keys += 0.033; }
                while (frame <= t) { game.Frame(); frame += 1 / game.Fps; }
            }
            return game.North - from;
        }
        foreach (bool walks in new[] { false, true })
        {
            double usual = Far(1, walks), slow = Far(0.25f, walks);
            output.WriteLine($"Shift leaves {slowBy}, arrows {faster}, AR Walk {walks}: {usual:0} studs, slow {slow:0}");
            Assert.InRange(usual, 120, 230);
            Assert.InRange(slow / usual, 0.2, 0.33);
        }
    }

    /// <summary>
    /// With Slow the keys stay down instead of being tapped: the freecam's slow key does it where that leaves about what was asked
    /// for, and else the arrow keys. In one game Shift left a fiftieth, and somebody had made the freecam three times as fast before.
    /// </summary>
    [Theory]
    [InlineData(0.25, 0.25, true, 1, 1.5)]
    [InlineData(0.25, 0.25, false, 1, 0.5)]
    [InlineData(0.02, 1, true, 3, 0.73)]
    [InlineData(0.02, 1, true, 1, 0.73)]
    public void Slow_is_even_and_stays_level(double shifted, double slowBy, bool faster, double flies, double stiff)
    {
        var traits = new GameTraits(Key.P, 90, LevelBy.DoubleTap, slowBy, faster) { Flies = flies, FlyStiff = stiff, Custom = flies > 1 };
        // Without an end to push against and without pictures it has to guess, and 15 down is what it guesses.
        var game = new Game(traits.Newest ? -15 : 0) { Shifted = shifted, Flies = flies, Stiff = stiff };
        var map = new InputMapper(game) { Traits = traits, Fps = 60 };
        double keys = 0, frame = 0;
        int let = 0;
        double Went(double from, double to, float speed)
        {
            double at = game.North; let = 0;
            for (double t = from; t < to; t += 0.008)
            {
                map.Apply(new() { Epoch = 1, Flags = ControlFlags.Aim, Pitch = 10, MoveY = t > 7 ? 1 : 0, Speed = speed });
                map.Glide(0.008);
                if (t >= keys) { map.Tick(); keys += 0.033; if (!game.Down.Contains(Key.W)) let++; }
                while (frame <= t) { game.Frame(); frame += 1 / game.Fps; }
            }
            return (game.North - at) / (to - from);
        }
        Went(0, 10, 1);
        double usual = Went(10, 12, 1);
        Went(12, 16.5, 0.25f);
        double height = game.Up, slow = Went(16.5, 20, 0.25f);
        output.WriteLine($"usual {usual:0}, slow {slow:0.0}, let go {let}, {(game.Down.Contains(Key.Shift) ? "Shift" : "")}, flies {game.Flies:0.00}, up {game.Up - height:0.00}");
        Assert.InRange(slow / usual, 0.2, 0.3);
        Assert.Equal(0, let);
        Assert.Equal(slowBy < 1, game.Down.Contains(Key.Shift));
        Assert.InRange(Math.Abs(game.Up - height), 0, 1);
        Went(20, 24.5, 1);
        Assert.InRange(Went(24.5, 26, 1) / usual, 0.95, 1.05);
        Assert.DoesNotContain(Key.Shift, game.Down);
    }

    [Fact]
    public void Works_without_a_slow_key_or_arrows()
    {
        var game = new Game();
        var (mean, _, end) = Play(game, t => new(0, 0, 2 * Ease(t / 2.5), 0, 0), 3, new GameTraits());
        output.WriteLine($"{mean * 100:0} cm, {end * 100:0} at the end");
        Assert.InRange(end, 0, 0.4);
    }

    /// <summary>In one game Shift kept the camera from moving at all, and with it held, nobody got anywhere.</summary>
    [Fact]
    public void Gets_there_where_shift_holds_the_camera_and_the_spring_is_soft()
    {
        var game = new Game(-15) { Shifted = 0, Stiff = 0.6 };
        var (_, _, end) = Play(game, t => new(0, -0.6 * Ease(t / 1.5), 0, 0, 0), 4, new GameTraits(null, 90, LevelBy.DoubleTap) { FlyStiff = 0.6 }, wait: 8);
        output.WriteLine($"{end * 100:0} cm off at the end");
        Assert.InRange(end, 0, 0.4);
    }

    /// <summary>The keys go where the camera looks, so flying ahead with the camera a little down must not end in the ground.</summary>
    [Theory]
    [InlineData(-25, 0, 1)]
    [InlineData(-25, 0, 0.5f)]
    [InlineData(20, 0, 0.25f)]
    [InlineData(-60, 0, 1)]
    [InlineData(-15, 40, 1)]
    public void Flies_level_wherever_the_camera_looks(double looks, double lean, float speed)
    {
        var game = new Game();
        var map = new InputMapper(game) { Traits = Own };
        double keys = 0, frame = 0, time = 0;
        void Run(double seconds, float push)
        {
            for (double end = time + seconds; time < end; time += 0.008)
            {
                map.Apply(new() { Epoch = 1, Flags = ControlFlags.Aim, Pitch = (float)looks + 10, Roll = (float)lean, MoveY = push, Speed = speed });
                map.Glide(0.008);
                if (time >= keys) { map.Tick(); keys += 0.033; }
                while (frame <= time) { game.Frame(); frame += 1 / game.Fps; }
            }
        }
        Run(4, 0);
        double up = game.Up, north = game.North;
        Run(4, 1);
        Run(1, 0);
        output.WriteLine($"looks {game.Pitch:0}: {game.North - north:0} studs ahead, {game.Up - up:0.0} up");
        if (lean == 0) Assert.InRange(Math.Abs(game.Up - up) / (game.North - north), 0, 0.06); // this game does not lean
        Assert.InRange(game.North - north, 64 * 4 * speed * 0.55, 64 * 4 * speed * 1.2);
    }
}
