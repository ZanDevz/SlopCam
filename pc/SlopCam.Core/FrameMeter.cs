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
    const int W = ViewTurn.FullW, H = ViewTurn.FullH;
    const double Apart = 0.03; // seconds between the pictures that are compared
    const double Settling = 0.15; // the freecam starts gently; the first pictures of a movement may look the same
    readonly Queue<double> _seen = new();
    readonly Stopwatch _clock = Stopwatch.StartNew();
    double _rate = Tuning.UsualFps;

    /// <summary>Pictures per second just now. Stays at the last known value while nothing can be measured.</summary>
    public double Rate => Volatile.Read(ref _rate);

    /// <summary>
    /// Two pictures of the moving view, for finding out how far the camera turned in between: how long ago the second one was
    /// made, the seconds between them, and whether the first one is the second one of the time before. Null: nobody wants them now.
    /// </summary>
    public Action<ViewTurn.Grey, ViewTurn.Grey, double, double, bool>? Compare { get; set; }
    public Func<bool>? Wanted { get; set; }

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
            $"-hide_banner -loglevel quiet -nostdin -filter_complex \"gfxcapture=hwnd={(ulong)window}:width={W}:height={H}:resize_mode=scale:max_framerate=500:capture_cursor=0,hwdownload,format=bgra\" -fps_mode passthrough -f rawvideo -flush_packets 1 -")
            { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true }) ?? throw new InvalidOperationException("ffmpeg did not start");
        try
        {
            _seen.Clear();
            byte[] picture = new byte[W * H * 4], last = new byte[W * H * 4];
            (double At, ViewTurn.Grey Picture)? shown = null;
            bool joined = false;
            Task comparing = Task.CompletedTask;
            double still = _clock.Elapsed.TotalSeconds;
            while (game.Handle == window)
            {
                try { await p.StandardOutput.BaseStream.ReadExactlyAsync(picture, ct); }
                catch (EndOfStreamException) { return; }
                double now = _clock.Elapsed.TotalSeconds;
                if (!_moving) { still = now; _seen.Clear(); shown = null; }
                bool repeated = picture.AsSpan().SequenceEqual(last);
                (picture, last) = (last, picture);
                if (repeated) continue;
                if (_moving && Compare is { } compare && comparing.IsCompleted && !(shown?.At > now - Apart) && Wanted?.Invoke() != false)
                {
                    var grey = new ViewTurn.Grey(last);
                    if (shown is { } before && now - before.At < 0.12)
                    {
                        bool on = joined;
                        comparing = Task.Run(() => compare(before.Picture, grey, _clock.Elapsed.TotalSeconds - now, now - before.At, on), CancellationToken.None);
                        joined = true;
                    }
                    else joined = false;
                    shown = (now, grey);
                }
                if (now - still < Settling) continue;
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
