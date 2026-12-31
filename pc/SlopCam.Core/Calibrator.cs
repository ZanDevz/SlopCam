using System.Diagnostics;

namespace SlopCam.Core;

/// <summary>
/// Measures how the running game answers to the mouse. It spins the camera at a steady rate and watches how long the
/// scenery takes to come round again. Many games ship their own copy of the freecam, so a fixed number cannot be right for
/// everybody.
/// </summary>
public sealed class Calibrator(GameWindow game, IInputSink sink, FrameMeter meter)
{
    const double SlowRate = 1000;      // mouse counts per second at 60 fps
    const double CaptureDelay = 0.035; // from the game's picture to our copy of it
    const int Notches = 10;           // enough zoom that a small error in timing hardly matters
    public const int W = 64, H = 36;

    readonly List<(double At, byte[] Pixels)> _frames = [];
    readonly Stopwatch _clock = Stopwatch.StartNew();
    double _start, _counts, _rate, _fpsSum;
    int _fpsSeen;
    double Fps => _fpsSeen > 0 ? _fpsSum / _fpsSeen : meter.Rate;

    double Now => _clock.Elapsed.TotalSeconds;

    /// <returns>The measured values, or null if the view did not turn the way a freecam does.</returns>
    public async Task<Tuning?> RunAsync(string ffmpeg, Tuning old, CancellationToken ct)
    {
        using var grabber = Process.Start(new ProcessStartInfo(ffmpeg,
            $"-hide_banner -loglevel quiet -nostdin -filter_complex \"gfxcapture=hwnd={game.Handle}:max_framerate=60:capture_cursor=0,hwdownload,format=bgra,scale={W}:{H}:flags=area,format=gray\" -f rawvideo -flush_packets 1 -")
            { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true }) ?? throw new InvalidOperationException("ffmpeg did not start");
        var reading = ReadAsync(grabber.StandardOutput.BaseStream);
        int zoomed = 0;
        try
        {
            for (double limit = Now + 4; Count == 0 && Now < limit;) await Task.Delay(20, ct);
            if (Count == 0) return null;
            sink.RightButton(true);
            meter.Moving = true;
            await Task.Delay(350, ct);
            byte[] still;
            lock (_frames) still = _frames[^1].Pixels;

            double faster = meter.Rate / Tuning.UsualFps;
            _rate = SlowRate * faster;
            int notches = (int)Math.Round(Notches * faster);
            _start = Now;
            _counts = 0;
            const double settle = 1.1;
            if (await SpinUntilTurned(_start + settle, 0.2, 4.4, ct) is not { } turn) return null;

            // Where in the turn is the first picture seen again? The remainder is the game's own lag.
            double seen = MostAlike(still, _start + settle, _start + settle + turn) - _start - CaptureDelay;
            double lag = seen - Math.Floor(seen / turn) * turn;
            if (lag > 0.6) lag = 0; // slightly early: there is none
            if (lag < 0.08) lag = 0;

            double perDegree = _rate * turn / 360, usual = new Tuning().CountsPerDegree;
            // Two kinds of freecam: one counts the mouse per picture, the other per second. Whichever fits better it is.
            bool perPicture = Math.Abs(Math.Log(perDegree / (usual * Fps / Tuning.UsualFps))) <= Math.Abs(Math.Log(perDegree / usual));
            if (perPicture) perDegree *= Tuning.UsualFps / Fps;
            double perNotch = perPicture ? old.FovPerNotch : old.FovPerNotch / 2;
            (_fpsSum, _fpsSeen) = (0, 0);
            sink.Wheel(notches * 120);
            zoomed = notches;
            if (await SpinUntilTurned(Now + 0.7, turn * 0.95, turn * 2.6, ct) is { } slower && slower / turn > 1.015)
            {
                double s = slower / turn;
                double fov = 2 * Math.Atan(Math.Tan(35 * Math.PI / 180) / (s * s)) * 180 / Math.PI;
                perNotch = Tuning.Effort(fov) / notches * (perPicture ? Fps / Tuning.UsualFps : 1);
            }
            return new Tuning(perDegree, perNotch, lag, perPicture);
        }
        finally
        {
            if (zoomed > 0) sink.Wheel(-zoomed * 120);
            sink.RightButton(false);
            meter.Moving = false;
            try { grabber.Kill(); } catch (InvalidOperationException) { }
            await reading;
        }
    }

    int Count { get { lock (_frames) return _frames.Count; } }

    async Task ReadAsync(Stream pipe)
    {
        try
        {
            while (true)
            {
                var pixels = new byte[W * H];
                await pipe.ReadExactlyAsync(pixels);
                lock (_frames) _frames.Add((Now, pixels));
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { }
    }

    /// <summary>Keeps turning, and looks at the pictures taken after <paramref name="from"/> until one full turn shows.</summary>
    async Task<double?> SpinUntilTurned(double from, double shortest, double longest, CancellationToken ct)
    {
        double nextLook = from + shortest + 0.5;
        while (Now < from + longest + 0.6)
        {
            ct.ThrowIfCancellationRequested();
            if (!game.Focused) return null; // never play input into another program
            int step = (int)((Now - _start) * _rate - _counts);
            if (step > 0) { sink.MoveMouse(step, 0); _counts += step; }
            if (Now > from) { _fpsSum += meter.Rate; _fpsSeen++; }
            if (Now > nextLook)
            {
                (double, byte[])[] frames;
                lock (_frames) frames = [.. _frames.Where(f => f.At > from)];
                var period = await Task.Run(() => FindPeriod(frames, shortest, longest), ct);
                if (period != null) return period;
                nextLook = Now + 0.25;
            }
            await Task.Delay(4, ct);
        }
        lock (_frames) return FindPeriod([.. _frames.Where(f => f.At > from)], shortest, longest, lastChance: true);
    }

    double MostAlike(byte[] still, double from, double to)
    {
        lock (_frames) return _frames.Where(f => f.At > from && f.At < to).MinBy(f => Difference(still, f.Pixels)).At;
    }

    /// <summary>The shortest time after which the pictures repeat, or null while they have not yet.</summary>
    /// <param name="lastChance">
    /// No more pictures will come. A stuttering game never shows quite the same picture twice, so now the best likeness will do.
    /// </param>
    public static double? FindPeriod((double At, byte[] Pixels)[] frames, double shortest, double longest, bool lastChance = false)
    {
        if (frames.Length < 20) return null;
        double span = frames[^1].At - frames[0].At;
        const double grid = 0.004;
        var score = new List<double>();
        for (double p = shortest; p <= Math.Min(longest, span - 0.35); p += grid)
        {
            double sum = 0;
            int n = 0, j = 0;
            for (int i = 0; i < frames.Length; i += 2)
            {
                double want = frames[i].At + p;
                if (want > frames[^1].At) break;
                while (j < frames.Length - 1 && frames[j].At < want) j++;
                if (j == 0) continue;
                // Between two pictures, weigh them by how near they are.
                double part = (want - frames[j - 1].At) / Math.Max(1e-6, frames[j].At - frames[j - 1].At);
                sum += Difference(frames[i].Pixels, frames[j - 1].Pixels) * (1 - part) + Difference(frames[i].Pixels, frames[j].Pixels) * part;
                n++;
            }
            score.Add(n > 8 ? sum / n : double.MaxValue);
        }
        if (score.Count < 10) return null;
        double usual = score.Where(s => s < double.MaxValue).Order().ElementAt(score.Count(s => s < double.MaxValue) / 2);
        double alike = usual * 0.35;
        if (lastChance)
        {
            var later = score.SkipWhile(s => s <= usual * 0.6).ToList();
            if (later.Count == 0) return null;
            alike = Math.Clamp(later.Min() * 1.3, alike, usual * 0.6);
        }
        for (int i = 0; i < score.Count; i++)
        {
            if (score[i] > alike) continue;
            int end = i;
            while (end < score.Count && score[end] <= alike) end++;
            if (i == 0) { i = end; continue; }        // still the likeness of neighbouring pictures
            if (end == score.Count) return null;      // the best match is yet to come
            // The dip is symmetrical, so its centre of mass is steadier than its lowest point.
            double weight = 0, at = 0;
            for (int k = i; k < end; k++) { double w = Math.Pow(alike - score[k], 2); weight += w; at += w * k; }
            return shortest + at / weight * grid;
        }
        return null;
    }

    static double Difference(byte[] a, byte[] b)
    {
        // The middle row band only: the interface at the edges does not turn with the view.
        int sum = 0;
        for (int y = H / 6; y < H * 5 / 6; y++)
            for (int x = y * W; x < (y + 1) * W; x++) sum += Math.Abs(a[x] - b[x]);
        return sum;
    }
}
