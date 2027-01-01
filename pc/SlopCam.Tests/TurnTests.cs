using SlopCam.Core;
using Xunit;
using Xunit.Abstractions;

namespace SlopCam.Tests;

/// <summary>A game that draws more pictures than the screen shows turns less than believed. Gyro, joystick and "center" must be right all the same.</summary>
public class TurnTests(ITestOutputHelper output)
{
    sealed class Game : IInputSink
    {
        public double GoalYaw, GoalPitch, PerCount; public Func<double> Slower = () => 1; // the freecam shows more than asked for, to have room for leaning
        public void MoveMouse(int dx, int dy) { GoalYaw += dx * PerCount / Slower(); GoalPitch -= dy * PerCount * 0.75 / Slower(); }
        public void Wheel(int units) { }
        public void RightButton(bool down) { }
        public void Key(Key key, bool down) { }
    }

    [Theory]
    [InlineData(156, 300, 0.1)]
    [InlineData(156, 240, 0.06)]
    [InlineData(156, 160, 0.03)]
    [InlineData(60, 60, 0.03)]
    public void Turns_as_far_as_the_phone_in_a_game_too_quick_to_count(double counted, double real, double late)
    {
        var game = new Game { PerCount = 1 / 2.67 * 60 / real };
        var map = new InputMapper(game) { Fps = counted };
        game.Slower = () => Tuning.Slowdown(map.Fov);
        double yaw = 0, pitch = 25, yawSpeed = 0, pitchSpeed = 0, time = 0;
        game.GoalPitch = pitch;
        var were = new Queue<(double At, double Yaw, double Pitch)>();
        (double At, double Yaw, double Pitch)? shown = null;
        var random = new Random(3);
        ControlState Phone(double y, double p, byte epoch = 1) => new() { Epoch = epoch, Flags = ControlFlags.Aim | ControlFlags.HoldRight, Yaw = (float)y, Pitch = (float)(p + 10) };
        void Run(double seconds, Func<double, ControlState> phone)
        {
            for (double end = time + seconds, began = time; time < end; time += 0.008)
            {
                map.Apply(phone(time - began));
                map.Glide(0.008);
                for (int k = 0; k < 8; k++)
                {
                    const double w = 2 * Math.PI, h = 0.001;
                    yawSpeed += (w * w * (game.GoalYaw - yaw) - 2 * w * yawSpeed) * h; yaw += yawSpeed * h;
                    pitchSpeed += (w * w * (game.GoalPitch - pitch) - 2 * w * pitchSpeed) * h; pitch += pitchSpeed * h;
                    if (Math.Abs(pitch) > 90) { game.GoalPitch -= pitch - Math.Clamp(pitch, -90, 90); pitch = Math.Clamp(pitch, -90, 90); }
                }
                were.Enqueue((time, yaw, pitch));
                if (were.Peek().At > time - late - 0.03) continue;
                while (were.Count > 1 && were.Peek().At < time - late - 0.03) were.Dequeue();
                var now = were.Peek();
                if (shown is { } before && now.At - before.At < 0.03) continue;
                if (shown is { } last && map.WantsTurns)
                    map.Turned(((now.Yaw - last.Yaw) * Math.Cos(now.Pitch * Math.PI / 180) + random.NextDouble() * 0.1 - 0.05, now.Pitch - last.Pitch + random.NextDouble() * 0.1 - 0.05, -(now.Yaw - last.Yaw) * Math.Sin(now.Pitch * Math.PI / 180) + random.NextDouble() * 0.1 - 0.05), 0.03, true);
                shown = now;
            }
        }
        Run(3, _ => Phone(0, 0));
        output.WriteLine($"level after the start: {pitch:0.0}, turns {map.Turns:0.00}");
        Assert.InRange(pitch, -12, 12);
        Run(8, t => Phone(40 * Math.Sin(t * 1.6), 15 * Math.Sin(t * 1.1)));
        Run(1.5, _ => Phone(0, 0));
        double from = yaw;
        Run(2.5, t => Phone(90 * Math.Min(1, t), 0));
        output.WriteLine($"90 degrees of the phone: {yaw - from:0.0}, turns {map.Turns:0.00}, late {map.Late.Seconds * 1000:0} ms");
        Assert.InRange(yaw - from, 78, 102);
        // Something went wrong and the camera looks far up. "Center" brings it to the horizon all the same.
        game.GoalPitch += 50;
        Run(1.5, _ => Phone(90, 0));
        double up = pitch;
        Run(2.6, _ => Phone(90, 0, 2));
        output.WriteLine($"looked up by {up:0.0}, after center {pitch:0.0}");
        Assert.InRange(up, 30, 90);
        Assert.InRange(pitch, -8, 8);
    }
}
