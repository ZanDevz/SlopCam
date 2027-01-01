using SlopCam.Core;
using Xunit;
using Xunit.Abstractions;

namespace SlopCam.Tests;

public class ObjectTrackerTests(ITestOutputHelper output)
{
    const int W = 246, H = 324;

    /// <summary>A street with houses that slides past, and a red car with windows and wheels on it.</summary>
    static Shot Street(double carX, double carY, double size, double slide, double light = 1, double? wall = null, int noise = 3, int seed = 0)
    {
        var p = new byte[W * H * 4];
        var random = new Random(seed);
        void Dot(int x, int y, double r, double g, double b)
        {
            int i = (y * W + x) * 4, n = random.Next(-noise, noise + 1);
            p[i] = (byte)Math.Clamp(b * light + n, 0, 255); p[i + 1] = (byte)Math.Clamp(g * light + n, 0, 255); p[i + 2] = (byte)Math.Clamp(r * light + n, 0, 255);
        }
        for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
        {
            double sx = x + slide;
            int house = (int)Math.Floor(sx / 42), look = Math.Abs(house * 7919 + 13);
            double tall = 60 + look % 110, hue = 60 + look / 7 % 140;
            if (wall is { } at && Math.Abs(x - at) < 34) Dot(x, y, 96, 100, 92);
            else if (y > 210) Dot(x, y, 70, 72, 78);
            else if (y > 210 - tall) { bool window = (int)Math.Floor(sx / 7) % 2 == 0 && y / 9 % 2 == 0; Dot(x, y, window ? 230 : hue, window ? 220 : hue * 0.8, window ? 150 : hue * 0.7); }
            else Dot(x, y, 150, 180, 225);
            double u = (x - carX) / size, v = (y - carY) / size;
            if (wall is { } w2 && Math.Abs(x - w2) < 34) continue;
            if (Math.Pow(Math.Abs(u) - 0.55, 2) + Math.Pow(v - 0.35, 2) < 0.04) Dot(x, y, 20, 20, 22);
            else if (Math.Abs(u) < 0.95 && v is > -0.05 and < 0.35) Dot(x, y, 205, 40, 34);
            else if (Math.Abs(u) < 0.5 && v is > -0.38 and <= -0.05) Dot(x, y, 60, 90, 120);
        }
        return new(p, W, H);
    }

    [Theory]
    [InlineData(1.0, 1.0)]
    [InlineData(1.7, 0.8)] // comes closer while it gets darker
    [InlineData(0.6, 1.25)]
    public void Stays_with_a_car_that_drives_past_houses(double grows, double light)
    {
        double X(int i) => 120 + 60 * Math.Sin(i * 0.045);
        double Y(int i) => 215 + 14 * Math.Sin(i * 0.031);
        double Size(int i) => 26 * Math.Pow(grows, i / 300.0);
        var t = new ObjectTracker(Street(X(0), Y(0), Size(0), 0), new Spot(X(0), Y(0), 0, 0));
        double worst = 0, least = 99;
        for (int i = 1; i <= 300; i++)
        {
            Assert.True(t.Next(Street(X(i), Y(i), Size(i), i * 2.3, 1 + (light - 1) * i / 300, seed: i)), $"lost it in picture {i}, {t.Clearness:0.0}");
            worst = Math.Max(worst, Math.Sqrt(Math.Pow(t.Spot.X - X(i), 2) + Math.Pow(t.Spot.Y - Y(i), 2)));
            least = Math.Min(least, t.Clearness);
        }
        output.WriteLine($"off by {worst:0.0} points at most, clearness at least {least:0.0}, box {t.Spot.W:0} x {t.Spot.H:0} for a car of {Size(300) * 1.9:0} x {Size(300) * 0.9:0}");
        Assert.InRange(worst, 0, 9);
        Assert.InRange(t.Spot.W / (Size(300) * 1.9), 0.55, 1.8);
    }

    [Fact]
    public void Sees_how_large_the_thing_under_the_finger_is()
    {
        var fits = new List<double>();
        for (int i = 0; i < 40; i++)
        {
            double size = 14 + i % 5 * 9, x = 60 + i * 37 % 130, y = 205 + i * 13 % 60;
            var b = ObjectTracker.Outline(Street(x, y, size, i * 31, seed: i), x + size * 0.25 * (i % 3 - 1), y + size * 0.12 * (i % 2));
            double l = x - size * 0.95, r = x + size * 0.95, t = y - size * 0.38, d = y + size * 0.5; // the car
            double both = Math.Max(0, Math.Min(r, b.X + b.W / 2) - Math.Max(l, b.X - b.W / 2)) * Math.Max(0, Math.Min(d, b.Y + b.H / 2) - Math.Max(t, b.Y - b.H / 2));
            fits.Add(both / ((r - l) * (d - t) + b.W * b.H - both));
        }
        output.WriteLine($"off by shares: {string.Join(' ', fits.Select(f => f.ToString("0.0")))}");
        Assert.True(fits.Count(f => f > 0.5) >= 34 && fits.Average() > 0.65, $"{fits.Average():0.00} on average");
    }

    [Theory]
    [InlineData(24)]
    [InlineData(16)]
    [InlineData(28)]
    public void Finds_it_again_behind_a_wall(int size)
    {
        double X(int i) => 60 + i * 1.0;
        var t = new ObjectTracker(Street(X(0), 215, size, 0, wall: 130), new Spot(X(0), 215, 0, 0));
        bool hidden = false; int back = 0;
        output.WriteLine($"off by 0: starts with {t.Spot}");
        for (int i = 1; i < 150; i++)
        {
            bool seen = t.Next(Street(X(i), 215, size, 0, wall: 130, seed: i));
            if (X(i) is > 120 and < 140) hidden |= !seen;
            if (X(i) > 190 && seen && back == 0) back = i;
        }
        output.WriteLine($"back in picture {back}, off by {t.Spot.X - X(149):0.0}");
        Assert.True(hidden || size > 26, "a small one cannot be seen through a wall");
        Assert.True(t.Seen);
        Assert.InRange(t.Spot.X - X(149), -8, 8);
    }

    [Fact]
    public void Gives_up_when_it_is_gone()
    {
        var t = new ObjectTracker(Street(120, 215, 24, 0), new Spot(120, 215, 0, 0));
        for (int i = 1; i < 30; i++) t.Next(Street(120, 215, 24, 0, seed: i));
        int seen = 0;
        for (int i = 30; i < 270; i++) if (t.Next(Street(-900, 215, 24, 0, seed: i))) seen++;
        output.WriteLine($"believed to see it in {seen} of 240 pictures");
        Assert.InRange(seen, 0, 12);
    }

    [Fact]
    public void Is_quick_enough_for_a_weak_PC()
    {
        var shots = Enumerable.Range(0, 20).Select(i => Street(120 + i, 215, 24, 0, seed: i)).ToArray();
        var t = new ObjectTracker(shots[0], new Spot(120, 215, 48, 22));
        foreach (var s in shots) t.Next(s);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 100; i++) t.Next(shots[i % 20 < 10 ? i % 20 : 19 - i % 20]);
        output.WriteLine($"{clock.Elapsed.TotalMilliseconds / 100:0.0} ms for one picture");
        Assert.InRange(clock.Elapsed.TotalMilliseconds / 100, 0, 30);
    }
}

public class FollowTests(ITestOutputHelper output)
{
    sealed class Mouse : IInputSink
    {
        public int X, Y; public bool Right;
        public void MoveMouse(int dx, int dy) { X += dx; Y += dy; }
        public void Wheel(int units) { }
        public void RightButton(bool down) => Right = down;
        public void Key(Key key, bool down) { }
    }

    /// <summary>The whole loop without a screen: mouse, a freecam with its slow spring at 60 fps, late pictures with a little noise.</summary>
    /// <param name="sensitivity">How much further the game really turns than SlopCam believes.</param>
    /// <param name="waits">How much later the game's pictures show than SlopCam is told, in seconds.</param>
    /// <returns>How far the thing was from the middle, in degrees, 120 times a second.</returns>
    static List<double> Play(Func<double, double> thing, double seconds, double sensitivity = 1, double lag = 1 / Math.PI, double late = 0.045, double gone = -1, int fps = 60, double waits = 0)
    {
        var mouse = new Mouse();
        var map = new InputMapper(mouse) { Traits = new(TiltRate: 90), Tuning = new(LagSeconds: lag) };
        var phone = new ControlState { Epoch = 1, Flags = ControlFlags.HoldRight };
        map.Apply(phone);
        Assert.False(map.Follow(), "the camera is still on its way to the ground");
        for (int i = 0; i < 400; i++) map.Glide(0.008);
        Assert.True(map.Follow());
        mouse.X = 0;
        double yaw = 0, speed = 0, nextPicture = 0;
        var made = new Queue<(double At, double Beside)>();
        var random = new Random(4);
        var off = new List<double>();
        for (int i = 0; i < seconds * 240; i++)
        {
            double t = i / 240.0;
            if (t >= nextPicture)
            {
                nextPicture += 1.0 / fps;
                double goal = mouse.X / 2.67 * sensitivity;
                if (lag < 0.02) yaw = goal;
                else for (int k = 0; k < 8; k++) { double w = 2 / lag, h = 1.0 / fps / 8; speed += (w * w * (goal - yaw) - 2 * w * speed) * h; yaw += speed * h; }
                made.Enqueue((t, thing(t) - yaw));
            }
            while (made.Count > 0 && made.Peek().At <= t - late - waits)
            {
                var (at, beside) = made.Dequeue();
                if (at > gone && gone > 0 && at < gone + 0.5) continue;
                map.Seen(Math.Tan(beside * Math.PI / 180) + (random.NextDouble() - 0.5) * 0.004, 0, late);
            }
            if (i % 2 == 0) { map.Apply(phone); map.Glide(1 / 120.0); off.Add(thing(t) - yaw); }
        }
        Assert.True(mouse.Right, "the freecam only turns while the button is down");
        return off;
    }

    [Theory]
    [InlineData(1, 1 / Math.PI)]
    [InlineData(1.3, 1 / Math.PI)] // not calibrated
    [InlineData(0.75, 1 / Math.PI)]
    [InlineData(1, 0)]            // a freecam without smoothing
    public void Brings_it_to_the_middle_and_rests(double sensitivity, double lag)
    {
        var off = Play(_ => 24, 5, sensitivity, lag);
        output.WriteLine($"after 1.2 s {off[144]:0.0}, 2 s {off[240]:0.0}, past the middle by {-off.Min():0.0}, at rest within {off.Skip(420).Max(Math.Abs):0.00}");
        Assert.InRange(Math.Abs(off[300]), 0, 1.5);
        Assert.InRange(-off.Min(), -1, 5);
        Assert.InRange(off.Skip(420).Max(Math.Abs), 0, 0.6);
        // At rest means still: no trembling from the noise in the pictures.
        Assert.InRange(off.Skip(480).Zip(off.Skip(481), (a, b) => Math.Abs(b - a) * 120).Average(), 0, 1.5);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0.06)]
    [InlineData(0.1)] // a heavy game on a real PC: the camera used to swing round and round here
    [InlineData(0.15)]
    [InlineData(0.22)]
    public void Does_not_swing_in_a_game_that_shows_its_pictures_late(double waits)
    {
        foreach (var (sensitivity, fps, lag) in new[] { (1.0, 60, 1 / Math.PI), (1.25, 50, 1 / Math.PI), (0.8, 60, 1 / Math.PI), (1.0, 30, 1 / Math.PI), (1.0, 60, 0.4) })
        {
            var still = Play(_ => 15, 6, sensitivity, lag, fps: fps, waits: waits);
            var near = Play(_ => 1.5, 8, sensitivity, lag, fps: fps, waits: waits); // hardly any turn to learn the delay from
            var car = Play(t => 25 * Math.Sin(t * 1.5), 8, sensitivity, lag, fps: fps, waits: waits);
            double Worst(List<double> off, double from) => off.Skip((int)(from * 120)).Max(Math.Abs);
            output.WriteLine($"{waits * 1000:0} ms, x{sensitivity}, {fps} fps, lag {lag:0.00}: still {Worst(still, 0):0.0} then {Worst(still, 3):0.00}, near {Worst(near, 3):0.00}, a car {Worst(car, 2.5):0.0}");
            Assert.InRange(Worst(still, 3), 0, 1);
            Assert.InRange(Worst(near, 3), 0, 1);
            Assert.InRange(Worst(car, 2.5), 0, 6 + 22 * waits); // what it does in the meantime nobody can know
        }
    }

    [Theory]
    [InlineData(0.4)]
    [InlineData(0.52)] // a game at 240 pictures a second on a screen that shows 165: it turns less than anybody can count
    [InlineData(0.65)]
    [InlineData(1.6)]
    [InlineData(2.2)]
    public void Learns_how_much_the_game_turns(double sensitivity)
    {
        var wrong = new List<string>();
        foreach (var (waits, lag) in new[] { (0.02, 1 / Math.PI), (0.1, 1 / Math.PI), (0.1, 0.44), (0.17, 1 / Math.PI) })
        {
            var still = Play(_ => 15, 7, sensitivity, lag, waits: waits);
            var car = Play(t => 25 * Math.Sin(t * 1.5), 9, sensitivity, lag, waits: waits);
            // Somebody flies past it: the thing seems to jump aside, and the camera has to hurry after it.
            var past = Play(t => t < 3 ? 0 : t < 3.4 ? 60 * (t - 3) : 24, 9, sensitivity, lag, waits: waits);
            double Worst(List<double> off, double from) => off.Skip((int)(from * 120)).Max(Math.Abs);
            var line = $"x{sensitivity}, {waits * 1000:0} ms, lag {lag:0.00}: still {Worst(still, 1):0.0} then {Worst(still, 3.5):0.00}, a car {Worst(car, 3.5):0.0}, flown past {Worst(past, 3):0.0} then {Worst(past, 6.5):0.00}";
            output.WriteLine(line);
            if (Worst(still, 3.5) > 1.5 || Worst(car, 3.5) > 8 + 22 * waits || Worst(past, 6.5) > 2) wrong.Add(line);
        }
        Assert.Empty(wrong);
    }

    [Theory]
    [InlineData(1, 60)]
    [InlineData(1.25, 60)]
    [InlineData(1, 30)]
    public void Keeps_up_with_a_car(double sensitivity, int fps)
    {
        var steady = Play(t => 30 * t, 5, sensitivity, fps: fps);
        output.WriteLine($"30 degrees a second: behind by {steady.Skip(300).Average():0.0}, at most {steady.Skip(300).Max(Math.Abs):0.0}");
        Assert.InRange(steady.Skip(300).Max(Math.Abs), 0, 3.5);
        var curve = Play(t => 25 * Math.Sin(t * 1.5), 8, sensitivity, fps: fps);
        output.WriteLine($"to and fro: off by {curve.Skip(240).Max(Math.Abs):0.0}");
        Assert.InRange(curve.Skip(240).Max(Math.Abs), 0, 7);
    }

    [Fact]
    public void Coasts_on_when_it_is_hidden_for_a_moment()
    {
        var off = Play(t => 20 * t, 6, gone: 3);
        output.WriteLine($"while hidden off by {off.Skip(360).Take(120).Max(Math.Abs):0.0}, afterwards {off.Skip(600).Max(Math.Abs):0.0}");
        Assert.InRange(off.Skip(360).Take(120).Max(Math.Abs), 0, 12);
        Assert.InRange(off.Skip(600).Max(Math.Abs), 0, 3);
    }

    [Fact]
    public void Takes_the_camera_from_the_phone_and_gives_it_back_without_a_jump()
    {
        var mouse = new Mouse();
        var map = new InputMapper(mouse) { Traits = new(TiltRate: 90) };
        Assert.False(map.Follow()); // nobody there yet
        var phone = new ControlState { Epoch = 1, Flags = ControlFlags.Aim | ControlFlags.HoldRight, Yaw = 40, Pitch = 5 };
        void Run(int n) { for (int i = 0; i < n; i++) map.Glide(0.008); }
        map.Apply(phone); Run(600);
        Assert.True(map.Follow());
        (mouse.X, mouse.Y) = (0, 0);
        map.Apply(phone with { Yaw = 70 }); Run(200);
        Assert.Equal((0, 0), (mouse.X, mouse.Y));
        for (int i = 0; i < 300; i++) { map.Seen((mouse.X < 26 ? 1 : 0) * 0.1, 0, 0.04); Run(1); }
        map.Unfollow();
        Assert.InRange(map.Looks.Yaw, 45, 75);
        Run(300);
        int there = mouse.X;
        map.Apply(phone with { Yaw = 70 }); map.Apply(phone with { Epoch = 2, Yaw = (float)map.Looks.Yaw }); Run(200);
        Assert.Equal(there, mouse.X);
        map.Apply(phone with { Epoch = 2, Yaw = (float)map.Looks.Yaw + 10 }); Run(300);
        Assert.InRange(mouse.X - there, 26, 28);
        map.Follow(); map.ReleaseAll();
        Assert.False(map.Following);
    }
}
