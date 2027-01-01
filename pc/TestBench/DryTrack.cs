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

    public const int Runs = 20;

    /// <summary>Windows draws one picture at a time in each process, so every run gets its own.</summary>
    public static void RunAll(string report, string? folder)
    {
        var lines = new string[Runs];
        Parallel.For(0, Runs, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount * 2 / 3) }, i =>
        {
            string part = $"{report}.{i}";
            using var one = System.Diagnostics.Process.Start(Environment.ProcessPath!, ["--track-dry-one", i.ToString(), part, .. folder is null ? Array.Empty<string>() : [folder]]);
            one.WaitForExit();
            lines[i] = File.Exists(part) ? File.ReadAllText(part) : $"run {i}: crashed";
            File.Delete(part);
        });
        File.WriteAllLines(report, lines);
    }

    public static string Run(int i, string? folder) => One(i, i % 2 == 1 ? 0.6 : 0, folder);

    static string Low(List<double> l) => l.Count == 0 ? "-" : $"{l.Order().ElementAt(l.Count / 50):0.00} {l.Order().ElementAt(l.Count / 10):0.00} {l.Order().ElementAt(l.Count / 2):0.00}";
    static string High(List<double> l) => l.Count == 0 ? "-" : $"{l.Order().ElementAt(l.Count / 2):0.00} {l.Order().ElementAt(l.Count * 9 / 10):0.00}";

    static string One(int run, double walk, string? folder)
    {
        Color[] paint = [Color.FromArgb(40, 150, 96), Color.FromArgb(190, 40, 40), Color.FromArgb(232, 232, 234), Color.FromArgb(30, 30, 34), Color.FromArgb(240, 190, 40), Color.FromArgb(40, 80, 190)];
        var form = new GameForm { FreecamOn = true, Springy = true, Trees = run >= 8, CarColour = run < 8 ? paint[0] : paint[(run - 8) / 2], Drive = t => (13 * Math.Sin(t * (0.35 + run * 0.05) + run), -8 + 7 * Math.Cos(t * (0.35 + run * 0.05) + run)) };
        var hand = new Hand();
        var map = new InputMapper(hand);
        var phone = new ControlState { Epoch = 1, Flags = ControlFlags.HoldRight };

        map.Apply(phone);
        using var full = new Bitmap(1280, 720, PixelFormat.Format32bppRgb);
        using var small = new Bitmap(W, H, PixelFormat.Format32bppRgb);
        using var g = Graphics.FromImage(full);
        using var shrink = Graphics.FromImage(small);
        shrink.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
        var late = new Queue<(double At, Shot Shot, bool Clear, RectangleF Car)>();
        ObjectTracker? tracker = null;
        double start = 0, now = start, began = 0; // milliseconds
        form.Advance(now, 0, 0);
        // How many pictures the game keeps waiting before one shows. The program believes three, and has to find out.
        int wait = new[] { 3, 6, 9, 12, 15 }[run % 5];
        List<double> offs = [];
        int good = 0, clear = 0, hidden = 0, wrong = 0, unseen = 0, picture = 0;
        double away = 0, longest = 0;
        var path = new List<string>();
        int inSight = 0, taken = 0, ghosts = 0;
        double gone = double.MaxValue;
        List<double> likeOn = [], likeOff = [], sawMs = [0], hidMs = [0], truths = [], mosts = [];
        for (int i = 0; i < 60 * 30; i++)
        {
            now += 1000 / 60.0;
            for (int k = 0; k < 2; k++) { map.Apply(phone); map.Glide(1 / 120.0); }
            form.Advance(now, hand.X, hand.Y);
            hand.X = hand.Y = 0;
            if (gone < now)
            {
                if (now - gone > 400 && tracker!.Seen) ghosts++;
                if (now - gone > 400 && tracker!.Seen && ghosts == 1) path.Add($"ghost {tracker.Like:0.00}@{now - gone:0}");
                if (now - gone > 9000) break;
            }
            g.ResetTransform();
            form.Draw(g, 1280, 720);
            shrink.DrawImage(full, new Rectangle(0, 0, W, H), new Rectangle((1280 - FullW) / 2, 0, FullW, FullH), GraphicsUnit.Pixel);
            var data = small.LockBits(new(0, 0, W, H), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            var pixels = new byte[W * H * 4];
            Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
            small.UnlockBits(data);
            var seen = form.CarSeen[^1]; if (gone < now) seen = seen with { Clear = false };
            double off = Math.Sqrt(seen.Right * seen.Right + seen.Up * seen.Up);
            late.Enqueue((now, new(pixels, W, H), form.CarInSight(), form.CarBox));
            inSight = form.CarInSight() ? inSight + 1 : 0;
            if (late.Count < wait + 1) continue;
            var (at, shot, sight, box) = late.Dequeue();
            if (tracker is null)
            {
                if (!map.KnowsPitch) start = now; // the controls open only then
                if (now < start + 1200 || inSight < 90 || Math.Abs(seen.Right) > 14) continue;
                map.Follow();
                tracker = new ObjectTracker(new(pixels, W, H), new Spot((form.CarAt.X - (1280 - FullW) / 2.0) * W / FullW, form.CarAt.Y * H / FullH, 0, 0));
                path.Add($"box {tracker.Spot.W:0}x{tracker.Spot.H:0}");
                began = now; late.Clear();
                if (folder != null)
                {
                    // For --boxes: the picture, and where the finger and the car were.
                    var car = form.CarBox; double k = (double)W / FullW;
                    File.WriteAllBytes(Path.Combine(folder, $"pick{run}.raw"), pixels);
                    File.WriteAllText(Path.Combine(folder, $"pick{run}.txt"), FormattableString.Invariant($"{(form.CarAt.X - (1280 - FullW) / 2.0) * k:0} {form.CarAt.Y * k:0} {(car.Left - (1280 - FullW) / 2.0) * k:0} {(car.Right - (1280 - FullW) / 2.0) * k:0} {car.Top * k:0} {car.Bottom * k:0}"));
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
            var clock = System.Diagnostics.Stopwatch.StartNew();
            bool was = tracker.Seen, saw = tracker.Next(shot);
            (saw ? sawMs : hidMs).Add(clock.Elapsed.TotalMilliseconds);
            if (was != saw) path.Add($"[{tracker.Why}]");
            var s = tracker.Spot;
            if (saw) { double tan = Math.Tan(map.Fov * Math.PI / 360); map.Seen((s.X - W / 2.0) / (H / 2.0) * tan, (s.Y - H / 2.0) / (H / 2.0) * tan, 0.05); }
            if (walk > 0) { form.Down.Clear(); double turn = (now - began) % 4000; form.Down.Add(turn < 2000 == (run % 4 == 1) ? Keys.D : Keys.A); if (run % 8 < 4) form.Down.Add(Keys.ShiftKey); }
            if (folder != null && taken++ % 10 == 0)
            {
                using var note = new Bitmap(W, H, PixelFormat.Format32bppRgb);
                var to = note.LockBits(new(0, 0, W, H), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                Marshal.Copy(shot.Pixels, 0, to.Scan0, shot.Pixels.Length);
                note.UnlockBits(to);
                using (var d = Graphics.FromImage(note))
                {
                    d.DrawRectangle(Pens.Lime, (float)((box.X - (1280 - FullW) / 2.0) * W / FullW), box.Y * H / FullH, box.Width * W / FullW, box.Height * H / FullH);
                    d.DrawRectangle(saw ? Pens.Yellow : Pens.Magenta, (float)(s.X - s.W / 2), (float)(s.Y - s.H / 2), (float)s.W, (float)s.H);
                    d.DrawString($"{taken} {tracker.Like:0.00}", SystemFonts.DefaultFont, Brushes.White, 2, 2);
                }
                note.Save(Path.Combine(folder, $"dry{run}-{taken:0000}.png"));
            }
            if (now - began < 1500 || gone < now) continue;
            sight &= Math.Abs(seen.Right) < 30; // it can only be found in the picture
            if (sight) { clear++; offs.Add(off); if (off < 3.5) { good++; away = 0; } else longest = Math.Max(longest, away += 1 / 60.0); if (!saw) unseen++; }
            else hidden++;
            // Is the frame on the car? Its middle may be off by half a car, as when only the tail shows.
            double cx = (box.X + box.Width / 2 - (1280 - FullW) / 2.0) * W / FullW, cy = (box.Y + box.Height / 2) * H / FullH, half = Math.Max(box.Width, box.Height) * W / FullW / 2;
            bool on = Math.Abs(s.X - cx) < half + 3 && Math.Abs(s.Y - cy) < half + 3;
            if (sight && !saw)
            {
                double truth = tracker.LikeAt(shot, new(cx, cy, box.Width * W / FullW, box.Height * H / FullH));
                truths.Add(truth); if (Math.Abs(s.X - cx) > half * 2) mosts.Add(tracker.Most);
            }
            if (saw) { if (on) { likeOn.Add(tracker.Like); } else { wrong++; likeOff.Add(tracker.Like); } }
            if (picture++ % 30 == 0) path.Add($"{seen.Right:0}{(sight ? "" : "h")}{(saw ? on ? "" : "!" : "?")}");
            if (now - began > 10000) break;
            // Every other run the thing is gone for good after a while. Whatever it follows then is something else.
            if (run % 4 < 2 && now - began > 7000 && sight && form.Drive != null) { form.Drive = null; gone = now; path.Add("gone"); }
        }
        return $"run {run}{(walk > 0 ? " walking" : "")}: in the middle {(clear == 0 ? 0 : 100 * good / clear)} % of the time it was in sight, longest away {longest:0.0} s, off {High(offs)}, waits {wait * 1000 / 60 - 50} ms more, measured {map.Late.Seconds * 1000:0} ({map.Late.Measured}x, turns {map.Late.Turns:0.00}), hidden {hidden}, not found though in sight {unseen}, on something else {wrong} of {picture}, {(gone < now ? $"ghosts {ghosts}" : "never gone")}; {sawMs.Average():0.0} / {hidMs.Average():0.0} ms, like {Low(likeOn)} / {High(likeOff)}, missed {Low(truths)}, best {High(mosts)} | {string.Join(' ', path)}";
    }
}
