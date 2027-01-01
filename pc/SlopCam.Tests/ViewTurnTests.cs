using SlopCam.Core;
using Xunit;
using Xunit.Abstractions;

namespace SlopCam.Tests;

public class ViewTurnTests(ITestOutputHelper output)
{
    /// <summary>A world of soft blobs and hard edges around the camera, seen in this direction, with a little noise.</summary>
    static ViewTurn.Grey Look(double yaw, double pitch, double roll = 0, double light = 1, int seed = 0, bool words = false)
    {
        const int w = ViewTurn.FullW, h = ViewTurn.FullH;
        double high = Math.Tan(35 * Math.PI / 180), wide = high * 16 / 9;
        double cy = Math.Cos(yaw * Math.PI / 180), sy = Math.Sin(yaw * Math.PI / 180), cp = Math.Cos(pitch * Math.PI / 180), sp = Math.Sin(pitch * Math.PI / 180), cr = Math.Cos(roll * Math.PI / 180), sr = Math.Sin(roll * Math.PI / 180);
        var random = new Random(seed);
        var p = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double u = ((x + 0.5) / w * 2 - 1) * wide, v = (1 - (y + 0.5) / h * 2) * high, z = 1;
                (u, v) = (u * cr + v * sr, v * cr - u * sr);
                (v, z) = (v * cp + z * sp, z * cp - v * sp);
                (u, z) = (u * cy + z * sy, z * cy - u * sy);
                double a = Math.Atan2(u, z), e = Math.Atan2(v, Math.Sqrt(u * u + z * z));
                double value = e < -0.02 ? 70 + 25 * Math.Sin(a * 9 + e * 14) + 20 * Math.Sin(a * 23 - e * 31) : Math.Floor(a * 7) % 2 == 0 && e < 0.35 + 0.2 * Math.Sin(Math.Floor(a * 7)) ? 110 + 40 * Math.Sin(Math.Floor(a * 7) * 3) : 190 - 60 * e;
                if (words && y < 24 && x / 6 % 2 == 0) value = 250;
                byte b = (byte)Math.Clamp(value * light + random.Next(-3, 4), 0, 255);
                int i = (y * w + x) * 4;
                p[i] = p[i + 1] = p[i + 2] = b;
            }
        return new(p);
    }

    [Theory]
    [InlineData(0.3, 0, 0)]
    [InlineData(2, 0.4, 0)]
    [InlineData(-5, 1, 0)]
    [InlineData(0.5, -4, 0)]
    [InlineData(1.5, 1.5, 2)]
    [InlineData(0, 0, 0)]
    public void Sees_how_far_the_camera_turned(double yaw, double pitch, double roll)
    {
        foreach (var (at, light, words) in new[] { (-8.0, 1.0, false), (10, 1, false), (-8, 0.25, false), (-8, 1, true) })
        {
            var turn = ViewTurn.Between(Look(30, at, 0, light, 1, words), Look(30 + yaw / Math.Cos(at * Math.PI / 180), at + pitch, roll, light, 2, words), 70, 16.0 / 9);
            output.WriteLine($"{yaw} {pitch} {roll} from {at}, light {light}{(words ? ", words" : "")}: {turn?.Yaw:0.00} {turn?.Pitch:0.00}");
            if (words && (turn is null || Math.Abs(yaw) + Math.Abs(pitch) < 1)) continue; // so many words hide a small turn; no answer is fine, too
            Assert.NotNull(turn);
            Assert.InRange(turn.Value.Yaw, yaw - 0.12 - Math.Abs(yaw) * 0.06, yaw + 0.12 + Math.Abs(yaw) * 0.06);
            Assert.InRange(turn.Value.Pitch, pitch - 0.15 - Math.Abs(pitch) * 0.06, pitch + 0.15 + Math.Abs(pitch) * 0.06);
        }
    }

    /// <summary>Going round the upright axis looks like a turn to the side and the picture going round, and how much of each tells how far up the camera looks.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-15)]
    [InlineData(-50)]
    [InlineData(35)]
    [InlineData(-131)] // upside down
    public void A_turn_to_the_side_tells_how_far_up_the_camera_looks(double at)
    {
        foreach (double by in new[] { 2.5, -2.5 })
        {
            var turn = ViewTurn.Between(Look(30, at, 0, 1, 1), Look(30 + by, at, 0, 1, 2), 70, 16.0 / 9);
            Assert.NotNull(turn);
            double seen = Math.Atan2(-turn.Value.Roll * Math.Sign(by), turn.Value.Yaw * Math.Sign(by)) * 180 / Math.PI;
            output.WriteLine($"{at} turned by {by}: {turn.Value.Yaw:0.00} {turn.Value.Pitch:0.00} {turn.Value.Roll:0.00}, so {seen:0.0}");
            Assert.InRange(seen, at - 4, at + 4);
        }
    }

    [Fact]
    public void Says_nothing_about_pictures_that_do_not_belong_together() =>
        Assert.Null(ViewTurn.Between(Look(30, -8), Look(140, 20), 70, 16.0 / 9));

    [Fact]
    public void Is_quick()
    {
        ViewTurn.Grey a = Look(0, -8), b = Look(2, -7.5);
        for (int i = 0; i < 20; i++) ViewTurn.Between(a, b, 70, 16.0 / 9);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 50; i++) ViewTurn.Between(a, b, 70, 16.0 / 9);
        output.WriteLine($"{clock.Elapsed.TotalMilliseconds / 50:0.00} ms");
        Assert.InRange(clock.Elapsed.TotalMilliseconds / 50, 0, 12);
    }
}
