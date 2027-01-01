using System.Buffers.Binary;
using System.Diagnostics;

namespace SlopCam.Core;

/// <summary>Lost means that it was given up; the phone tells its user, and then it is as good as Off.</summary>
public enum FollowState { Off, Ready, Following, Searching, Lost }

/// <summary>
/// Watches the game's picture for something the user picked and says where it is, so that the camera can keep it in the
/// middle. Films the game a second time, small, and only while it is needed. Looks at nothing but the picture.
/// </summary>
public sealed class ObjectFollower(VideoPipeline video) : IAsyncDisposable
{
    const int ShortSide = 256, Fps = 60;
    const double CaptureDelay = 0.03;  // from the game's picture to our copy of it
    const double PhoneDelay = 0.10;    // from our copy to the finger that taps on it
    const double PatienceSeconds = 10;  // how long to look for something that went out of sight
    static readonly TimeSpan PickWithin = TimeSpan.FromSeconds(40);

    /// <summary>Takes over the camera; false if it is not free.</summary>
    public required Func<bool> Begin { get; init; }
    /// <summary>It was seen: right and down from the middle, in halves of the window's height, and how many seconds ago. False once the camera is taken away.</summary>
    public required Func<double, double, double, bool> See { get; init; }
    /// <summary>Whether the camera is still ours.</summary>
    public required Func<bool> Goes { get; init; }
    public required Action End { get; init; }
    /// <summary>Where it is, as a packet for the phone.</summary>
    public required Action<byte[]> Tell { get; init; }

    readonly object _gate = new();
    CancellationTokenSource? _stop;
    Task _task = Task.CompletedTask;
    (float X, float Y, float W, float H)? _picked;
    volatile FollowState _state;

    public FollowState State => _state;
    /// <summary>The last reason why the picture could not be watched, for diagnostics.</summary>
    public string? Error { get; private set; }
    /// <summary>Why it was last out of sight or found again, for diagnostics.</summary>
    public string Why { get; private set; } = "";
    /// <summary>How long one picture takes to look through, in milliseconds.</summary>
    public double Effort { get; private set; }

    /// <summary>Starts watching, so that a pick finds the pictures ready.</summary>
    public void Prepare() { lock (_gate) if (_stop is null) Launch(); }

    /// <summary>Follows what is here in the filmed picture, from 0 to 1. A size of 0: find out how large it is.</summary>
    public void Pick(float x, float y, float w, float h) { lock (_gate) { _picked = (x, y, w, h); if (_stop is null) Launch(); } }

    public void Stop() { lock (_gate) { _picked = null; _stop?.Cancel(); if (_state == FollowState.Lost) _state = FollowState.Off; } }

    void Launch()
    {
        var stop = _stop = new();
        _state = FollowState.Ready;
        _task = _task.ContinueWith(_ => Run(stop), CancellationToken.None, TaskContinuationOptions.LongRunning, TaskScheduler.Default);
    }

    void Run(CancellationTokenSource stop)
    {
        var end = FollowState.Off;
        try { end = Watch(stop.Token); }
        catch (Exception e) when (e is IOException or InvalidOperationException or ObjectDisposedException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            if (!stop.IsCancellationRequested) { Error = e.Message; end = FollowState.Lost; }
        }
        finally
        {
            End(); // first, so that whoever sees the new state finds the camera free
            lock (_gate)
            {
                _stop = null;
                _state = end;
                stop.Dispose();
                if (_picked != null && end == FollowState.Off) Launch(); // picked again just as it ended
            }
        }
    }

    FollowState Watch(CancellationToken ct)
    {
        if (VideoPipeline.FindFfmpeg() is not { } ffmpeg || video.Small(ShortSide, Fps) is not { } view) return FollowState.Lost;
        var p = view.Picture;
        using var grabber = Process.Start(new ProcessStartInfo(ffmpeg, $"-hide_banner -loglevel error -nostdin -filter_complex \"{view.Filter}\" -fps_mode passthrough -f rawvideo -flush_packets 1 -")
            { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true }) ?? throw new InvalidOperationException("ffmpeg did not start");
        using var kill = ct.Register(() => { try { grabber.Kill(); } catch (InvalidOperationException) { } });
        try
        {
            // One point here is this many halves of the window's height.
            double scale = 2.0 * (view.Window.H - 2 * p.CropY) / p.Height / view.Window.H;
            var pipe = grabber.StandardOutput.BaseStream;
            var clock = Stopwatch.StartNew();
            var past = new Queue<(double At, Shot Shot)>();
            var spare = new Stack<byte[]>();
            ObjectTracker? tracker = null;
            double lastSeen = 0, checkedAt = 0, began = 0;
            int pictures = 0;
            while (true)
            {
                var pixels = spare.Count > 0 ? spare.Pop() : new byte[p.Width * p.Height * 4];
                pipe.ReadExactly(pixels);
                double now = clock.Elapsed.TotalSeconds;
                var shot = new Shot(pixels, p.Width, p.Height);
                past.Enqueue((now, shot));
                while (past.Peek().At < now - 0.25) spare.Push(past.Dequeue().Shot.Pixels);
                if (now - checkedAt > 0.5) { checkedAt = now; if (video.Size() is { } size && size != view.Window) return FollowState.Lost; }

                (float X, float Y, float W, float H)? pick;
                lock (_gate) (pick, _picked) = (_picked, null);
                if (pick is { } k)
                {
                    // The finger tapped on a picture that is a moment old. Start there and catch up.
                    var known = past.Where(f => f.At >= now - PhoneDelay).ToArray();
                    if (!Begin()) return FollowState.Off;
                    tracker = new ObjectTracker(known[0].Shot, new Spot(k.X * p.Width, k.Y * p.Height, k.W * p.Width, k.H * p.Height));
                    foreach (var (_, s) in known.Skip(1)) tracker.Next(s);
                    (lastSeen, began, pictures) = (now, now, 0);
                    Trace.Write($"picked at {k.X:0.00} {k.Y:0.00}, box {tracker.Spot.W:0}x{tracker.Spot.H:0}");
                }
                else if (tracker is null)
                {
                    if (clock.Elapsed > PickWithin) return FollowState.Off;
                    continue;
                }
                else tracker.Next(shot);

                var spot = tracker.Spot;
                Why = tracker.Why;
                if (tracker.Seen)
                {
                    lastSeen = now;
                    double age = clock.Elapsed.TotalSeconds - now + CaptureDelay;
                    if (!See((spot.X - p.Width / 2.0) * scale, (spot.Y - p.Height / 2.0) * scale, age)) return FollowState.Off;
                }
                else if (!Goes()) return FollowState.Off;
                else if (now - lastSeen > PatienceSeconds) return FollowState.Lost;
                _state = tracker.Seen ? FollowState.Following : FollowState.Searching;
                if (Trace.On && ++pictures % 6 == 0)
                    Trace.Write($"{_state} x {(spot.X - p.Width / 2.0) * scale:0.000} y {(spot.Y - p.Height / 2.0) * scale:0.000} box {spot.W:0}x{spot.H:0} of {p.Width}x{p.Height} clear {tracker.Clearness:0} like {tracker.Like:0.00} work {Effort:0.0} ms {pictures / Math.Max(0.1, now - began):0} a second {Why}");
                Tell(Mark(tracker.Seen, spot, p.Width, p.Height));
                double took = (clock.Elapsed.TotalSeconds - now) * 1000;
                Effort += (took - Effort) * 0.05;
            }
        }
        catch (EndOfStreamException) { return ct.IsCancellationRequested ? FollowState.Off : FollowState.Lost; }
        finally { try { grabber.Kill(); } catch (InvalidOperationException) { } }
    }

    public static byte[] Mark(bool seen, Spot s, int width, int height)
    {
        var b = new byte[17];
        b[0] = seen ? (byte)1 : (byte)2;
        double[] all = [s.X / width, s.Y / height, s.W / width, s.H / height];
        for (int i = 0; i < 4; i++) BinaryPrimitives.WriteSingleBigEndian(b.AsSpan(1 + 4 * i), (float)all[i]);
        return b;
    }

    public async ValueTask DisposeAsync() { Stop(); await _task; }
}
