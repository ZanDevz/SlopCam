using System.Diagnostics;

namespace SlopCam.Core;

/// <summary>
/// Counts how many pictures a second the game draws. Roblox's freecam multiplies the mouse by the time each picture took,
/// so the same movement turns the camera half as far at 120 fps as at 60, and the mouse has to make up for it.
/// Windows' screen capture often delivers one picture twice, so only pictures that differ count, and only while the view
/// moves, when every new one must differ. Right to a few percent up to about 100 fps; faster games are underestimated,
/// because the screen does not show all of their pictures.
/// </summary>
public sealed class FrameMeter(GameWindow game)
{
    const int Side = 32;
    const double Settling = 0.15; // the freecam starts gently; the first pictures of a movement may look the same
    readonly Queue<double> _seen = new();
    readonly Stopwatch _clock = Stopwatch.StartNew();
    double _rate = Tuning.UsualFps;

    /// <summary>Pictures per second just now. Stays at the last known value while nothing can be measured.</summary>
    public double Rate => Volatile.Read(ref _rate);

    /// <summary>Above 60 the game's speed varies more and is harder to measure, so the camera follows less exactly.</summary>
    public bool TooFast => Rate > 75;

    /// <summary>Whether the view is moving, so that the pictures can be told apart.</summary>
    public bool Moving { get => _moving; set => _moving = value; }
    volatile bool _moving;

    /// <summary>Runs until cancelled. Does nothing worse than keep the usual rate if capturing fails.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (game.Refresh() && game.ClientArea() != null && VideoPipeline.FindFfmpeg() is { } ffmpeg) await CountAsync(ffmpeg, game.Handle, ct);
                await Task.Delay(1000, ct);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
    }

    async Task CountAsync(string ffmpeg, nint window, CancellationToken ct)
    {
        using var p = Process.Start(new ProcessStartInfo(ffmpeg,
            $"-hide_banner -loglevel quiet -nostdin -filter_complex \"gfxcapture=hwnd={(ulong)window}:width={Side}:height={Side}:resize_mode=scale:max_framerate=500:capture_cursor=0,hwdownload,format=bgra\" -fps_mode passthrough -f rawvideo -flush_packets 1 -")
            { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true }) ?? throw new InvalidOperationException("ffmpeg did not start");
        try
        {
            _seen.Clear();
            byte[] picture = new byte[Side * Side * 4], last = new byte[Side * Side * 4];
            double still = _clock.Elapsed.TotalSeconds;
            while (game.Handle == window)
            {
                try { await p.StandardOutput.BaseStream.ReadExactlyAsync(picture, ct); }
                catch (EndOfStreamException) { return; }
                double now = _clock.Elapsed.TotalSeconds;
                if (!_moving) { still = now; _seen.Clear(); }
                bool repeated = picture.AsSpan().SequenceEqual(last);
                (picture, last) = (last, picture);
                if (repeated || now - still < Settling) continue;
                _seen.Enqueue(now);
                while (_seen.Peek() < now - 1) _seen.Dequeue();
                if (RateOf([.. _seen]) is { } rate) Volatile.Write(ref _rate, rate);
            }
        }
        finally { try { p.Kill(); } catch (InvalidOperationException) { } }
    }

    /// <param name="times">When each picture came, in seconds, oldest first.</param>
    /// <returns>Null if there are too few to tell.</returns>
    public static double? RateOf(double[] times)
    {
        const double recent = 0.4; // soon enough to follow a game that gets slower, long enough to be steady
        if (times.Length == 0) return null;
        var use = times.Where(t => t >= times[^1] - recent).ToArray();
        if (use.Length < 8) use = times;
        if (use.Length < 4 || use[^1] - use[0] < 0.15) return null;
        var gaps = use.Zip(use.Skip(1), (a, b) => b - a).Order().ToArray();
        // A hiccup, or a moment in which the view stood still, says nothing about the usual rhythm.
        double longest = Math.Max(gaps[gaps.Length / 2] * 2.5, 0.02);
        var usual = gaps.Where(g => g <= longest).ToArray();
        double span = usual.Sum();
        return usual.Length < 3 || span <= 0 ? null : Math.Clamp(usual.Length / span, 5, 500);
    }
}
