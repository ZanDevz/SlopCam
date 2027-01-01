using System.Net;
using System.Net.Sockets;
using System.Text;
using SlopCam.Core;
using Xunit;
using Xunit.Abstractions;

namespace SlopCam.Tests;

/// <summary>A freecam like Roblox's own, seen from the keyboard and the wheel: tilting, flying and the field of view.</summary>
sealed class KeyFreecam : IInputSink
{
    public readonly HashSet<Key> Down = [];
    readonly Dictionary<Key, double> _pressed = [];
    double _time, _rollGoal, _rollSpeed, _fovGoalLeft, _vel;
    bool _levelled;
    public double Roll, Fov = 70, Speed = 1, Flown, Fps = 60, Lost = 0;
    public int Presses, Levelled;

    public void MoveMouse(int dx, int dy) { }
    public void RightButton(bool down) { }
    public void Wheel(int units) => _fovGoalLeft += units * (1 - Lost);
    public void Key(Key k, bool down)
    {
        Assert.True(down ? Down.Add(k) : Down.Remove(k));
        if (!down) { if (k is Core.Key.Z or Core.Key.C) _levelled = false; return; }
        Presses++;
        if (k is not (Core.Key.Z or Core.Key.C)) return;
        if (_time - _pressed.GetValueOrDefault(k, -9) <= 0.25) { (Roll, _rollGoal, _rollSpeed, _levelled) = (0, 0, 0, true); Levelled++; }
        _pressed[k] = _time;
    }

    public void Frame()
    {
        double dt = 1 / Fps, slow = Tuning.Slowdown(Fov);
        _time += dt;
        double Dir(Key a, Key b) => (Down.Contains(a) ? 1 : 0) - (Down.Contains(b) ? 1 : 0);
        if (!_levelled) _rollGoal += Dir(Core.Key.C, Core.Key.Z) * 90 * dt / slow;
        const double w = 2 * Math.PI;
        for (int i = 0; i < 8; i++) { double h = dt / 8; _rollSpeed += (w * w * (_rollGoal - Roll) - 2 * w * _rollSpeed) * h; Roll += _rollSpeed * h; }
        Speed = Math.Clamp(Speed + 0.75 * dt * Dir(Core.Key.Up, Core.Key.Down), 0.01, 4);
        _vel += (Dir(Core.Key.D, Core.Key.A) * Speed * (Down.Contains(Core.Key.Shift) ? 0.25 : 1) - _vel) * (1 - Math.Exp(-dt / 0.15));
        Flown += _vel * dt;
        double part = _fovGoalLeft * Math.Min(1, dt * 12);
        _fovGoalLeft -= part;
        Fov = Math.Clamp(Fov - part / 120 * 2.5 * slow0(), 1, 120);
        double slow0() => 60 / Fps / slow;
    }
}

public class FreecamTests(ITestOutputHelper output)
{
    static readonly GameTraits Own = new(Key.P, 90, LevelBy.DoubleTap, 0.25, true);

    /// <summary>Lets the phone do something for a while: the mapper at 125 a second, its keys at 30, the game at its own rate.</summary>
    static void Play(InputMapper map, KeyFreecam game, double seconds, Func<double, ControlState> phone, Action<double>? look = null)
    {
        double keys = 0, frame = 0;
        map.Fps = game.Fps;
        for (double t = 0; t < seconds; t += 0.008)
        {
            map.Apply(phone(t));
            map.Glide(0.008);
            if (t >= keys) { map.Tick(); keys += 0.033; }
            while (frame <= t) { game.Frame(); frame += 1 / game.Fps; }
            look?.Invoke(t);
        }
    }

    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    [InlineData(144)]
    public void The_games_camera_leans_as_far_as_the_phone(double fps)
    {
        var game = new KeyFreecam { Fps = fps };
        var map = new InputMapper(game) { Traits = Own };
        foreach (float to in new[] { 20f, 85, -40, -130, 3, 0 })
        {
            Play(map, game, 3.5, _ => new() { Epoch = 1, Roll = to });
            output.WriteLine($"{to}: {game.Roll:0.0}, believed {map.Leans:0.0}");
            Assert.InRange(Math.IEEERemainder(game.Roll - to, 360), -6, 6);
        }
        Assert.InRange(game.Roll, -2.5, 2.5);
    }

    [Fact]
    public void A_slow_lean_never_levels_the_camera_by_accident()
    {
        var game = new KeyFreecam();
        var map = new InputMapper(game) { Traits = Own };
        double worst = 0;
        Play(map, game, 20, t => new() { Epoch = 1, Roll = (float)(50 * Math.Sin(t * 0.7)) }, t => { if (t > 2) worst = Math.Max(worst, Math.Abs(game.Roll - 50 * Math.Sin((t - 0.38) * 0.7))); });
        output.WriteLine($"at most {worst:0.0} degrees off, {game.Presses} presses, levelled {game.Levelled}");
        Assert.Equal(0, game.Levelled);
        Assert.InRange(worst, 0, 9);
        Play(map, game, 4, _ => new() { Epoch = 1 });
        Assert.Equal(1, game.Levelled); // now it may
        Assert.Equal(0, game.Roll, 1);
        Assert.Empty(game.Down);
    }

    [Fact]
    public void A_game_without_such_keys_gets_none()
    {
        var game = new KeyFreecam();
        var map = new InputMapper(game);
        Play(map, game, 2, _ => new() { Epoch = 1, Roll = 60 });
        Assert.Equal(0, game.Presses);
        Assert.Equal(1.2, Tilt.Enlarge(9, 16, 16, 16, new ControlState { Roll = 60 }.Pose(false)), 3);
        Assert.Equal(1, Tilt.Enlarge(9, 16, 16, 16, new ControlState { Roll = 60 }.Pose(true)), 3);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0.1)]
    [InlineData(0.25)]
    [InlineData(0.6)]
    [InlineData(2)]
    [InlineData(4)]
    public void Flies_as_fast_as_the_slider_says(float speed)
    {
        foreach (float stick in new[] { 1f, 0.5f })
        {
            var game = new KeyFreecam();
            var map = new InputMapper(game) { Traits = Own };
            var state = new ControlState { Epoch = 1, MoveX = stick, Speed = speed };
            Play(map, game, 5, _ => state);
            double from = game.Flown;
            Play(map, game, 5, _ => state);
            output.WriteLine($"{speed} x {stick}: {(game.Flown - from) / 5:0.000}");
            Assert.InRange((game.Flown - from) / 5 / (speed * stick), 0.85, 1.15);
            Play(map, game, 5, _ => state with { Speed = 1, MoveX = 0 });
            Assert.Equal(1, game.Speed, 1);
            Assert.Empty(game.Down);
        }
    }

    [Fact]
    public void Holds_no_shift_where_that_would_end_the_freecam()
    {
        var game = new KeyFreecam();
        var map = new InputMapper(game) { Traits = Own with { Toggle = Key.Z } };
        bool shift = false;
        Play(map, game, 3, _ => new() { Epoch = 1, MoveX = 1, Speed = 0.2f, Roll = 40 }, _ => shift |= game.Down.Contains(Key.Shift));
        Assert.False(shift);
        Assert.InRange(game.Roll, 30, 50);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(0.15, true)]
    [InlineData(-0.12, true)]
    [InlineData(0.15, false)]
    public void Half_zoom_is_the_same_after_any_way_there(double lost, bool tilts)
    {
        // Some of the wheel gets lost, or does more than it should. However often: .5x must be .5x again.
        var game = new KeyFreecam { Lost = lost };
        var map = new InputMapper(game) { Traits = tilts ? Own : new() };
        ControlState At(double zoom) => new() { Epoch = 1, Zoom = (float)zoom };
        for (int i = 0; i < 6; i++)
        {
            foreach (double zoom in new[] { Math.Log2(3), -1 })
            {
                double start = i == 0 && zoom > 0 ? 0 : zoom > 0 ? -1 : Math.Log2(3);
                Play(map, game, 2, t => At(start + (zoom - start) * Math.Min(1, t / 0.35)));
                output.WriteLine($"{zoom:0.0}: {game.Fov:0.0} degrees, meant {map.Fov:0.0}");
                if (zoom < 0) Assert.InRange(game.Fov, 117, 120); else Assert.InRange(game.Fov, 15, 45);
            }
        }
    }

    [Fact]
    public void Photo_looks_do_what_their_names_say()
    {
        byte[] Of(string name, byte r, byte g, byte b) { byte[] p = [b, g, r, 0]; Look.All.Single(l => l.Name == name).Apply(p); return [p[2], p[1], p[0]]; }
        Assert.Equal([200, 90, 40], Of("Original", 200, 90, 40));
        Assert.True(Of("Vivid", 200, 90, 40)[0] > 210 && Of("Vivid", 200, 90, 40)[2] < 30);
        Assert.True(Of("Vivid Warm", 128, 128, 128)[0] > Of("Vivid Warm", 128, 128, 128)[2] + 15);
        Assert.True(Of("Vivid Cool", 128, 128, 128)[0] < Of("Vivid Cool", 128, 128, 128)[2] - 15);
        foreach (var name in new[] { "Mono", "Silvertone", "Noir" }) { var c = Of(name, 200, 90, 40); Assert.True(c[0] == c[1] && c[1] == c[2]); }
        Assert.True(Of("Noir", 60, 60, 60)[0] < Of("Silvertone", 60, 60, 60)[0]);
        // The phones compute the same ones.
        Assert.Equal([1.5287, -0.3, -0.0303, -0.0535], Look.All[2].Matrix()[..4].Select(x => Math.Round(x, 4)));
    }
}

public class DeviceTests
{
    static readonly byte[] Code = Encoding.ASCII.GetBytes("0123456789abcdef");

    static async Task<bool> Eventually(Func<bool> what) { for (int i = 0; i < 60 && !what(); i++) await Task.Delay(50); return what(); }

    [Fact]
    public async Task A_code_lets_in_one_phone_and_a_removed_phone_stays_out()
    {
        byte[] code = Code;
        var book = new DeviceBook();
        await using var server = new CamServer(code, new GameWindow(["nothing like this runs"]), 0, null, book) { CodeUsed = k => code = k };
        server.Start();
        using (var first = new TestBench.FakePhone { Name = "Rina's\u202e phone" })
        {
            Assert.True(await first.ConnectAsync(server.Port, Code));
            Assert.True(await Eventually(() => book.All is [{ Name: "Rina's phone" }] && server.PhoneId == book.All[0].Id));
            Assert.Equal("127.0.0.1", book.All[0].Address);
            Assert.NotEqual(Code, code);
            using (var second = new TestBench.FakePhone()) Assert.False(await second.ConnectAsync(server.Port, Code)); // the code is used up
            using (var second = new TestBench.FakePhone()) Assert.True(await second.ConnectAsync(server.Port, code));
            Assert.True(await Eventually(() => book.All.Length == 2));

            using (var again = new TestBench.FakePhone { Known = first.Known })
            {
                Assert.True(await again.ConnectAsync(server.Port, Code)); // needs no code any more
                Assert.True(await Eventually(() => server.PhoneId == Convert.ToHexString(first.Known!.Value.Id)));
                server.Remove(Convert.ToHexString(first.Known!.Value.Id));
                Assert.True(await Eventually(() => server.PhoneId is null));
            }
            using (var again = new TestBench.FakePhone { Known = first.Known }) Assert.False(await again.ConnectAsync(server.Port, code));
            Assert.Single(book.All);
        }
        var kept = DeviceBook.Load(book.Save());
        Assert.Equal(book.All[0].Key, kept.All.Single().Key);
        Assert.Empty(DeviceBook.Load([1, 2, 3]).All);
    }
}
