using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using SlopCam.Core;

namespace TestBench;

/// <summary>Follows the car in the fake game with neither window nor mouse: draws each picture small, as the capture would, and hands it over late.</summary>
static class DryTrack
{
    const int W = 340, H = 324, FullW = 756, FullH = 720; // the filmed part of a window of 1280 x 720, and how small it is looked at

    sealed class Hand : IInputSink
    {
        public int X, Y;
        public void MoveMouse(int dx, int dy) { X += dx; Y += dy; }
        public void Wheel(int units) { }
        public void RightButton(bool down) { }
        public void Key(Key key, bool down) { }
    }

    public static List<string> Run(string? folder)
    {
        var lines = new string[8];
        Parallel.For(0, lines.Length, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i => lines[i] = One(i, i % 2 == 1 ? 0.6 : 0, folder));
        return [.. lines];
    }

    static string One(int run, double walk, string? folder)
    {
        var form = new GameForm { FreecamOn = true, Springy = true, Drive = t => (13 * Math.Sin(t * (0.35 + run * 0.05) + run), -8 + 7 * Math.Cos(t * (0.35 + run * 0.05) + run)) };
        var hand = new Hand();
        var map = new InputMapper(hand);
        var phone = new ControlState { Epoch = 1, Flags = ControlFlags.HoldRight };

        map.Apply(phone);
        using var full = new Bitmap(1280, 720, PixelFormat.Format32bppRgb);
        using var small = new Bitmap(W, H, PixelFormat.Format32bppRgb);
        using var g = Graphics.FromImage(full);
        using var shrink = Graphics.FromImage(small);
        shrink.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
        var late = new Queue<(double At, Shot Shot, bool Clear, double Right)>();
        ObjectTracker? tracker = null;
        double start = 0, now = start, began = 0; // milliseconds
        form.Advance(now, 0, 0);
        int good = 0, clear = 0, hidden = 0, wrong = 0, unseen = 0, picture = 0;
        double away = 0, longest = 0;
        var path = new List<string>();
        int inSight = 0;
        for (int i = 0; i < 60 * 30; i++)
        {
            now += 1000 / 60.0;
            for (int k = 0; k < 2; k++) { map.Apply(phone); map.Glide(1 / 120.0); }
            form.Advance(now, hand.X, hand.Y);
            hand.X = hand.Y = 0;
            g.ResetTransform();
            form.Draw(g, 1280, 720);
            shrink.DrawImage(full, new Rectangle(0, 0, W, H), new Rectangle((1280 - FullW) / 2, 0, FullW, FullH), GraphicsUnit.Pixel);
            var data = small.LockBits(new(0, 0, W, H), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            var pixels = new byte[W * H * 4];
            Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
            small.UnlockBits(data);
            var seen = form.CarSeen[^1];
            double off = Math.Sqrt(seen.Right * seen.Right + seen.Up * seen.Up);
            late.Enqueue((now, new(pixels, W, H), form.CarInSight(), seen.Right));
            inSight = form.CarInSight() ? inSight + 1 : 0;
            if (late.Count < 4) continue;
            var (at, shot, sight, _) = late.Dequeue();
            if (tracker is null)
            {
                if (now < start + 1000 || inSight < 90 || Math.Abs(seen.Right) > 14) continue;
                map.Follow();
                tracker = new ObjectTracker(new(pixels, W, H), new Spot((form.CarAt.X - (1280 - FullW) / 2.0) * W / FullW, form.CarAt.Y * H / FullH, 0, 0));
                path.Add($"box {tracker.Spot.W:0}x{tracker.Spot.H:0}");
                began = now; late.Clear();
                if (folder != null)
                {
                    var b = tracker.Spot;
                    using var note = (Bitmap)small.Clone();
                    using (var draw = Graphics.FromImage(note))
                    {
                        draw.DrawRectangle(Pens.Yellow, (float)(b.X - b.W / 2), (float)(b.Y - b.H / 2), (float)b.W, (float)b.H);
                        draw.DrawEllipse(Pens.Magenta, (form.CarAt.X - (1280 - FullW) / 2f) * W / FullW - 3, form.CarAt.Y * H / FullH - 3, 6, 6);
                    }
                    note.Save(Path.Combine(folder, $"dry{run}-0000.png"));
                }
                continue;
            }
            bool saw = tracker.Next(shot);
            var s = tracker.Spot;
            if (saw) { double tan = Math.Tan(map.Fov * Math.PI / 360); map.Seen((s.X - W / 2.0) / (H / 2.0) * tan, (s.Y - H / 2.0) / (H / 2.0) * tan, (now - at) / 1000); }
            if (walk > 0) { form.Down.Clear(); form.Down.Add(run % 4 == 1 ? Keys.D : Keys.A); form.Down.Add(Keys.ShiftKey); }
            if (now - began < 1500) continue;
            if (sight) { clear++; if (off < 3.5) { good++; away = 0; } else longest = Math.Max(longest, away += 1 / 60.0); if (!saw) unseen++; }
            else hidden++;
            if (saw && off > 6) wrong++;
            if (picture++ % 30 == 0) path.Add($"{seen.Right:0}{(sight ? "" : "h")}{(saw ? "" : "?")}");
            if (folder != null && picture % 20 == 0)
            {
                using var note = (Bitmap)small.Clone();
                using (var d = Graphics.FromImage(note)) d.DrawRectangle(saw ? Pens.Yellow : Pens.Magenta, (float)(s.X - s.W / 2), (float)(s.Y - s.H / 2), (float)s.W, (float)s.H);
                note.Save(Path.Combine(folder, $"dry{run}-{picture:0000}.png"));
            }
            if (now - began > 12000) break;
        }
        return $"run {run}{(walk > 0 ? " walking" : "")}: in the middle {(clear == 0 ? 0 : 100 * good / clear)} % of the time it was in sight, longest away {longest:0.0} s, hidden {hidden}, not found though in sight {unseen}, on something else {wrong} of {picture} | {string.Join(' ', path)}";
    }
}
