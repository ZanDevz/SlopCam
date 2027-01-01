using SlopCam.Core;

/// <summary>
/// Runs the tracker on a film of a real game: raw bgr0 pictures, one after the other. Writes where it was, and the film
/// again with the box drawn into it (yellow while it sees the thing, red while it searches).
/// </summary>
static class FilmTrack
{
    public static void Run(string film, int width, int height, int from, double x, double y, int count, string report)
    {
        int size = width * height * 4;
        using var file = File.OpenRead(film);
        using var drawn = File.Create(report + ".raw");
        var lines = new List<string>();
        ObjectTracker? tracker = null;
        int seen = 0, all = 0;
        var took = new List<double>();
        var clock = new System.Diagnostics.Stopwatch();
        for (int n = from; n < from + count && (long)(n + 1) * size <= file.Length; n++)
        {
            var pixels = new byte[size];
            file.Position = (long)n * size;
            file.ReadExactly(pixels);
            var shot = new Shot(pixels, width, height);
            clock.Restart();
            if (tracker is null) tracker = new ObjectTracker(shot, new Spot(x, y, 0, 0));
            else tracker.Next(shot);
            took.Add(clock.Elapsed.TotalMilliseconds);
            var s = tracker.Spot;
            all++; if (tracker.Seen) seen++;
            lines.Add(FormattableString.Invariant($"{n} {(tracker.Seen ? "sees" : "----")} {s.X:0} {s.Y:0} {s.W:0}x{s.H:0} clear {tracker.Clearness:0.0} like {tracker.Like:0.00} {took[^1]:0.0} ms {tracker.Why}"));
            Draw((byte[])pixels.Clone(), width, height, s, tracker.Seen, drawn);
        }
        lines.Insert(0, FormattableString.Invariant($"saw it in {seen} of {all} pictures; {took[0]:0} ms for the first, then {took.Skip(1).Order().ElementAt(took.Count / 2):0.0} usually and {took.Skip(1).Max():0.0} at most"));
        File.WriteAllLines(report, lines);
    }

    /// <summary>
    /// How well the box around a tapped thing fits. Each line of the list: picture, x, y, and the right left, right, top
    /// and bottom. Taps a little beside as well, as fingers do. Writes the share that the two boxes have in common.
    /// </summary>
    public static void Boxes(string film, int width, int height, string list, string report)
    {
        var all = File.ReadAllBytes(film);
        var lines = new List<string>();
        var every = new List<double>();
        foreach (var line in File.ReadLines(list).Where(l => l.Length > 0))
        {
            int[] v = [.. line.Split(' ').Select(int.Parse)];
            var shot = new Shot(all[(v[0] * width * height * 4)..((v[0] + 1) * width * height * 4)], width, height);
            var told = new List<string>();
            foreach (var (dx, dy) in new[] { (0, 0), (-14, 0), (14, 0), (0, -12), (0, 12), (20, 10), (-20, -8) })
            {
                var s = ObjectTracker.Outline(shot, v[1] + dx, v[2] + dy);
                double l = Math.Max(0, s.X - s.W / 2), r = Math.Min(width, s.X + s.W / 2), top = Math.Max(0, s.Y - s.H / 2), b = Math.Min(height, s.Y + s.H / 2);
                double both = Math.Max(0, Math.Min(r, v[4]) - Math.Max(l, v[3])) * Math.Max(0, Math.Min(b, v[6]) - Math.Max(top, v[5]));
                double fits = both / ((r - l) * (b - top) + (v[4] - v[3]) * (v[6] - v[5]) - both);
                every.Add(fits);
                told.Add(FormattableString.Invariant($"{fits:0.00} ({l:0}-{r:0} {top:0}-{b:0})"));
            }
            lines.Add($"{v[0],2}: {string.Join("  ", told)}");
        }
        lines.Insert(0, FormattableString.Invariant($"fits {every.Average():0.00} on average, {every.Count(e => e > 0.5)} of {every.Count} more than half"));
        File.WriteAllLines(report, lines);
    }

    static void Draw(byte[] px, int width, int height, Spot s, bool seen, Stream to)
    {
        void Dot(int a, int b) { if (a < 0 || b < 0 || a >= width || b >= height) return; int i = (b * width + a) * 4; px[i] = 0; px[i + 1] = (byte)(seen ? 230 : 0); px[i + 2] = 255; }
        int left = (int)(s.X - s.W / 2), right = (int)(s.X + s.W / 2), top = (int)(s.Y - s.H / 2), bottom = (int)(s.Y + s.H / 2);
        for (int t = 0; t < 2; t++)
        {
            for (int a = left; a <= right; a++) { Dot(a, top + t); Dot(a, bottom - t); }
            for (int b = top; b <= bottom; b++) { Dot(left + t, b); Dot(right - t, b); }
        }
        to.Write(px);
    }
}
