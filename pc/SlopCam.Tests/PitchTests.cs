using SlopCam.Core;
using Xunit;
using Xunit.Abstractions;

namespace SlopCam.Tests;

/// <summary>
/// Looking up and down. The game never tells where its camera looks, so nothing may depend on where it began, and a camera
/// that ran into its end must not stay askew.
/// </summary>
public class PitchTests(ITestOutputHelper output)
{
    /// <summary>Roblox's freecam: it starts where the player looked, trails behind the mouse and stops straight up and straight down.</summary>
    sealed class Game(double pitch, double strength, double lag = 1 / Math.PI) : IInputSink
    {
        public double Pitch = pitch;
        public int X, Moved;
        public bool Right;
        double _goal = pitch, _speed;
        public void MoveMouse(int dx, int dy) { Assert.True(Right, "the freecam only turns while the button is down"); X += dx; Moved += Math.Abs(dy); _goal -= dy / 2.67 * 0.75 * strength / Tuning.Slowdown(_fov); }
        double _fov = 70, _wheel;
        public void Wheel(int units) => _wheel += units;
        public void RightButton(bool down) => Right = down;
        public void Key(Key key, bool down) { }
        /// <summary>Somebody at the PC looks around with the mouse there.</summary>
        public void Hand(double degrees) => _goal += degrees;
        public void Draw(double dt)
        {
            double part = _wheel * Math.Min(1, dt * 12); // the view widens a little at first, as it does in the real game
            _wheel -= part; _fov = Math.Clamp(_fov - part / 120 * 2.5 / Tuning.Slowdown(_fov), 1, 120);
            if (lag < 0.02) Pitch = _goal;
            else for (int i = 0; i < 8; i++) { double w = 2 / lag, h = dt / 8; _speed += (w * w * (_goal - Pitch) - 2 * w * _speed) * h; Pitch += _speed * h; }
            double over = Pitch - Math.Clamp(Pitch, -90, 90); // the way that it could not go is lost
            Pitch -= over; _goal -= over;
        }
    }

    sealed class Phone(Game game, double lag = 1 / Math.PI, double stiff = 0)
    {
        public readonly InputMapper Map = new(game) { Tuning = new(LagSeconds: lag), Traits = new() { TurnStiff = stiff } };
        const float Level = 10; // the phone counts from 10 degrees below the horizon
        public ControlState Now = new() { Epoch = 1, Pitch = Level, Flags = ControlFlags.Aim | ControlFlags.HoldRight };
        int _steps; // or the game would run twice as fast while the phone tips
        public void Hold(double seconds, Action? each = null)
        {
            for (int i = 0; i < seconds * 120; i++) { Map.Apply(Now); Map.Glide(1 / 120.0); if (_steps++ % 2 == 0) game.Draw(1 / 60.0); each?.Invoke(); }
        }
        /// <summary>Tips the phone at 120 degrees a second, which is brisk.</summary>
        public void Tip(double to)
        {
            to += Level;
            for (double from = Now.Pitch, d = to - from, i = 1, n = Math.Ceiling(Math.Abs(d)); i <= n; i++) { Now = Now with { Pitch = (float)(from + d * i / n) }; Hold(1 / 120.0); }
        }
    }

    [Theory]
    [InlineData(-8, 1)]
    [InlineData(-55, 1)]   // the player looked down when the freecam came on
    [InlineData(40, 1)]
    [InlineData(-80, 1.1)] // and the measure is a little off
    [InlineData(30, 0.9)]
    public void An_upright_phone_looks_level_wherever_the_game_began(double began, double strength)
    {
        var game = new Game(began, strength);
        var phone = new Phone(game);
        phone.Hold(4);
        output.WriteLine($"level: {game.Pitch:0.0}");
        Assert.InRange(game.Pitch, -9.5, 9.5);
        if (strength == 1) Assert.InRange(game.Pitch, -1.5, 1.5);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1.25)]
    [InlineData(0.8)]
    public void All_the_way_down_and_up_again_it_is_level_again(double strength)
    {
        var game = new Game(-30, strength);
        var phone = new Phone(game);
        phone.Hold(4);
        double before = game.Pitch;
        foreach (double end in new[] { -86.0, 86, -86, -86, 86, 86 })
        {
            phone.Tip(end); phone.Hold(1);
            Assert.InRange(game.Pitch * Math.Sign(end), 75, 90); // it does look at the ground, and at the sky
            double there = game.Pitch;
            phone.Tip(end * 0.6);
            phone.Hold(1);
            Assert.InRange(Math.Abs(there) - Math.Abs(game.Pitch), 12, 60); // and comes back as soon as the phone does
            phone.Tip(0); phone.Hold(1);
            output.WriteLine($"after {end}: {game.Pitch:0.0}, before {before:0.0}");
            Assert.InRange(game.Pitch, -90 * Math.Abs(1 - strength) - 2, 90 * Math.Abs(1 - strength) + 2);
        }
    }

    [Fact]
    public void Half_an_hour_of_looking_around_does_not_add_up()
    {
        var game = new Game(-30, 1.08); // measured a little wrong
        var phone = new Phone(game);
        phone.Hold(4);
        var r = new Random(11);
        double worst = 0;
        for (int i = 0; i < 300; i++)
        {
            double to = r.NextDouble() < 0.15 ? 88 * Math.Sign(r.NextDouble() - 0.5) : r.NextDouble() * 110 - 60;
            phone.Tip(to); phone.Hold(0.2 + r.NextDouble());
            if (i % 10 == 9) { phone.Tip(0); phone.Hold(1.2); worst = Math.Max(worst, Math.Abs(game.Pitch)); }
        }
        output.WriteLine($"level within {worst:0.0}");
        Assert.InRange(worst, 0, 12); // 7 come from the wrong measure alone; they do not grow
    }

    [Fact]
    public void A_bump_against_the_mouse_is_made_good()
    {
        var game = new Game(-8, 1);
        var phone = new Phone(game);
        phone.Hold(4);
        game.Hand(-40); phone.Map.MouseMoved((int)(40 * 2.67 * 4 / 3 * Tuning.Slowdown(phone.Map.Fov)));
        phone.Hold(3);
        Assert.InRange(game.Pitch, -1.5, 1.5);
    }

    [Theory]
    [InlineData(0, 1 / Math.PI)]           // a freecam without smoothing, not measured yet
    [InlineData(1 / Math.PI, 0)]
    [InlineData(0, 0)]
    [InlineData(0.45, 1 / Math.PI)] // calibrating would tell
    public void Also_when_the_game_smooths_otherwise_than_believed(double really, double believed)
    {
        var game = new Game(35, 1, really);
        var phone = new Phone(game, believed);
        phone.Hold(5);
        output.WriteLine($"level: {game.Pitch:0.0}");
        Assert.InRange(game.Pitch, -15, 15);
        foreach (double end in new[] { -86.0, 86, 40, -86 })
        {
            phone.Tip(end); phone.Hold(1.5); phone.Tip(0); phone.Hold(2);
            output.WriteLine($"after {end}: {game.Pitch:0.0}");
            Assert.InRange(game.Pitch, -10, 10);
        }
    }

    /// <summary>A freecam that turns half as stiff as Roblox's own. What its spring still held against the end ate up the way back.</summary>
    [Theory]
    [InlineData(0.5, 0.5)]
    [InlineData(0.5, 0.55)]
    [InlineData(0.5, 0.45)]
    [InlineData(0.35, 0.35)]
    [InlineData(2, 2)]
    public void A_soft_camera_is_level_again_after_looking_up_or_down(double really, double seen)
    {
        var game = new Game(-20, 1, 1 / (Math.PI * really));
        var phone = new Phone(game, stiff: seen);
        phone.Hold(6);
        output.WriteLine($"level: {game.Pitch:0.0}");
        double first = game.Pitch, worst = 0, slowest = 0;
        foreach (double end in new[] { -86.0, 60, 86, -60, -86, -86, 86 })
        {
            phone.Tip(end); phone.Hold(0.3); phone.Tip(0);
            double t = 0, back = 0;
            phone.Hold(4, () => { t += 1 / 120.0; if (Math.Abs(game.Pitch) > 12) back = t; });
            output.WriteLine($"after {end}: {game.Pitch:0.0}, back after {back:0.00} s");
            worst = Math.Max(worst, Math.Abs(game.Pitch)); slowest = Math.Max(slowest, back);
        }
        Assert.InRange(first, -8, 8);
        Assert.InRange(worst, 0, 8);
        Assert.InRange(slowest, 0, 0.75 / really);
    }

    [Theory]
    [InlineData(0.1)]
    [InlineData(0.6)]
    [InlineData(1.2)]
    public void Another_window_in_between_does_no_harm(double after)
    {
        var game = new Game(-60, 1);
        var phone = new Phone(game);
        phone.Hold(after);
        phone.Map.ReleaseAll();
        for (int i = 0; i < 60; i++) { phone.Map.Glide(1 / 60.0); game.Draw(1 / 60.0); }
        phone.Hold(4);
        Assert.InRange(game.Pitch, -3, 3);
    }

    [Fact]
    public void At_rest_the_mouse_rests_also_against_an_end()
    {
        var game = new Game(-8, 1);
        var phone = new Phone(game);
        phone.Hold(4);
        foreach (double at in new[] { 0.0, 86, -86, 30 })
        {
            phone.Tip(at); phone.Hold(6);
            int before = game.Moved;
            phone.Hold(2);
            Assert.InRange(game.Moved - before, 0, 6);
        }
    }

    [Fact]
    public void The_first_look_at_the_ground_is_over_soon_and_ends_softly()
    {
        var game = new Game(20, 1);
        var phone = new Phone(game);
        double t = 0, down = 0, level = 0, before = 20, speed = 0, hardest = 0;
        phone.Hold(4, () =>
        {
            t += 1 / 120.0;
            if (game.Pitch < -89 && down == 0) down = t;
            if (level == 0 && down > 0 && Math.Abs(game.Pitch) < 3) level = t;
            if (level > 0) { double s = (game.Pitch - before) * 120; hardest = Math.Max(hardest, Math.Abs(game.Pitch)); speed = s; }
            before = game.Pitch;
        });
        output.WriteLine($"on the ground after {down:0.00} s, level after {level:0.00} s, past it by {hardest:0.0}");
        Assert.InRange(level, 0.5, 2.2);
        Assert.InRange(hardest, 0, 6);
    }

    [Theory]
    [InlineData(30, 20)]
    [InlineData(63, -55)]
    [InlineData(144, 40)]
    [InlineData(240, 60)]
    public void The_frame_rate_only_shows_once_the_view_moves(double fps, double began)
    {
        var game = new Game(began, 60 / fps); // the freecam turns less for the same mouse when it draws more often
        var phone = new Phone(game);
        double moving = 0, before = began;
        var r = new Random(2);
        phone.Hold(6, () =>
        {
            moving = Math.Abs(game.Pitch - before) > 0.02 ? moving + 2 / 120.0 : moving - 1 / 120.0;
            before = game.Pitch;
            if (moving > 0.35) phone.Map.Fps = fps * (1 + 0.02 * (r.NextDouble() - 0.5));
            moving = Math.Clamp(moving, 0, 0.5);
        });
        output.WriteLine($"level: {game.Pitch:0.0}");
        Assert.InRange(phone.Map.Fps, fps * 0.98, fps * 1.02);
        Assert.InRange(game.Pitch, -3, 3);
    }
}
