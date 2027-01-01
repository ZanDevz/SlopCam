using SlopCam.Core;
using Xunit;
using Xunit.Abstractions;

namespace SlopCam.Tests;

/// <summary>Roblox's newest freecam does not stop straight up and straight down. Where it looks must be seen, never pushed for.</summary>
public class NewestTests(ITestOutputHelper output)
{
    sealed class Game(double pitch, double stiff = 1) : IInputSink
    {
        public double Yaw, Pitch = pitch, Lowest = pitch, Highest = pitch;
        double _goalYaw, _goalPitch = pitch, _yawSpeed, _pitchSpeed;
        public void MoveMouse(int dx, int dy) { _goalYaw += dx * 0.375; _goalPitch -= dy * 0.28125; }
        public void Hand(double degrees) => _goalPitch += degrees;
        public void Wheel(int units) { }
        public void RightButton(bool down) { }
        public void Key(Key key, bool down) { }
        public void Draw()
        {
            for (int k = 0; k < 8; k++)
            {
                double w = 2 * Math.PI * stiff; const double h = 0.001;
                _yawSpeed += (w * w * (_goalYaw - Yaw) - 2 * w * _yawSpeed) * h; Yaw += _yawSpeed * h;
                _pitchSpeed += (w * w * (_goalPitch - Pitch) - 2 * w * _pitchSpeed) * h; Pitch += _pitchSpeed * h;
            }
            (Lowest, Highest) = (Math.Min(Lowest, Pitch), Math.Max(Highest, Pitch));
        }
    }

    sealed class Play(Game game, double late = 0.06, bool blind = false, double believed = 1)
    {
        public readonly InputMapper Map = new(game) { Traits = new(Key.L, 90, LevelBy.DoubleTap, 0.25), Tuning = new GameTraits { TurnStiff = believed }.Turning };
        readonly Queue<(double At, double Yaw, double Pitch)> _were = new();
        (double At, double Yaw, double Pitch)? _shown;
        readonly Random _random = new(3);
        double _time;
        double Noise => _random.NextDouble() * 0.2 - 0.1;
        public static ControlState Phone(double yaw, double pitch, byte epoch = 1) => new() { Epoch = epoch, Flags = ControlFlags.Aim | ControlFlags.HoldRight, Yaw = (float)yaw, Pitch = (float)(pitch + 10) };
        public void Run(double seconds, Func<double, ControlState> phone)
        {
            for (double end = _time + seconds, began = _time; _time < end; _time += 0.008)
            {
                Map.Apply(phone(_time - began));
                Map.Glide(0.008);
                game.Draw();
                _were.Enqueue((_time, game.Yaw, game.Pitch));
                while (_were.Count > 1 && _were.Peek().At < _time - late - 0.03) _were.Dequeue();
                var now = _were.Peek();
                if (_shown is { } before && now.At - before.At < 0.03) continue;
                double turn = now.Yaw - (_shown?.Yaw ?? 0), up = now.Pitch * Math.PI / 180;
                if (!blind && _shown is { } last && Map.Moving && Map.WantsTurns)
                    Map.Turned((turn * Math.Cos(up) + Noise, now.Pitch - last.Pitch + Noise, -turn * Math.Sin(up) + Noise), 0.03, true, now.At - last.At);
                _shown = now;
            }
        }
    }

    [Theory]
    [InlineData(-15)]
    [InlineData(-60)]
    [InlineData(40)]
    [InlineData(-149)] // somebody left it upside down
    public void An_upright_phone_looks_level_wherever_it_began(double began)
    {
        var game = new Game(began);
        var play = new Play(game);
        play.Run(4, _ => Play.Phone(0, 0));
        output.WriteLine($"from {began}: looks {game.Pitch:0.0}, turned {game.Yaw:0.0}, was between {game.Lowest:0} and {game.Highest:0}");
        Assert.InRange(game.Pitch, -3, 3);
        Assert.InRange(game.Yaw, -1, 1);          // it looked around and came back
        Assert.InRange(game.Lowest, Math.Min(began, 0) - 4, 90); // and did not go to the ground for that
        play.Run(2, t => Play.Phone(0, -60 * Math.Min(1, t)));
        Assert.InRange(game.Pitch, -64, -56);
        play.Run(2, t => Play.Phone(0, -60 + 60 * Math.Min(1, t)));
        Assert.InRange(game.Pitch, -3, 3);
        play.Run(2, t => Play.Phone(0, 120 * Math.Min(1, t))); // further than straight up
        Assert.InRange(game.Pitch, 80, 90);
        play.Run(2, t => Play.Phone(0, 120 - 120 * Math.Min(1, t)));
        Assert.InRange(game.Pitch, -3, 3);
    }

    [Fact]
    public void What_went_wrong_is_put_right_while_the_phone_turns_and_by_center()
    {
        var game = new Game(-15);
        var play = new Play(game);
        play.Run(4, _ => Play.Phone(0, 0));
        game.Hand(-40);
        play.Run(3, t => Play.Phone(50 * Math.Sin(t * 1.5), 0));
        output.WriteLine($"after turning: {game.Pitch:0.0}");
        Assert.InRange(game.Pitch, -4, 4);
        play.Run(15, _ => Play.Phone(0, 0));
        game.Hand(35);
        play.Run(1, _ => Play.Phone(0, 0));
        play.Run(4, _ => Play.Phone(0, 0, 2));
        output.WriteLine($"after center: {game.Pitch:0.0}");
        Assert.InRange(game.Pitch, -3, 3);
    }

    /// <summary>Somebody walks about with the phone. With the wrong stiffness the camera was believed to look elsewhere, and sank.</summary>
    [Theory]
    [InlineData(1, 1)]
    [InlineData(0.5, 0.5)]
    [InlineData(2, 2)]
    [InlineData(0.5, 0.62)] // measured a little wrong
    public void Does_not_sink_while_the_phone_moves(double stiff, double believed)
    {
        var game = new Game(-15, stiff);
        var play = new Play(game, believed: believed);
        play.Run(6, _ => Play.Phone(0, 0));
        play.Run(40, t => Play.Phone(50 * Math.Sin(t * 1.1) + 6 * Math.Sin(t * 7), -10 + 25 * Math.Sin(t * 1.7) + 4 * Math.Sin(t * 9)));
        play.Run(3, _ => Play.Phone(0, -10));
        output.WriteLine($"{stiff} Hz believed {believed}: looks {game.Pitch:0.0}, turned {game.Yaw:0.0}, was between {game.Lowest:0} and {game.Highest:0}");
        Assert.InRange(game.Pitch, -15, -5);
        Assert.InRange(game.Lowest, -55, 90);
    }

    [Fact]
    public void In_the_dark_it_goes_on_from_where_players_usually_look()
    {
        var game = new Game(-15);
        new Play(game, blind: true).Run(8, _ => Play.Phone(0, 0));
        Assert.InRange(game.Pitch, -3, 3);
        Assert.InRange(game.Yaw, -1, 1);
    }
}
