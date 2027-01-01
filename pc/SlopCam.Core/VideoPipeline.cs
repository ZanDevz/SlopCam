using System.Diagnostics;
using System.Text;

namespace SlopCam.Core;

public enum VideoSource { Game, Screen }
public enum VideoState { WaitingForGame, Starting, Live, Failed }
/// <summary>The outline of the picture. Auto is upright or wide, whichever the game's window is.</summary>
public enum Shape { Vertical, Horizontal, Square, Auto }

/// <param name="Short">Pixels along the shorter side of the live picture, at most.</param>
/// <param name="Mbps">The most the live picture may use. It uses less when the Wi-Fi is weak.</param>
/// <param name="ClipShort">Pixels along the shorter side of recordings.</param>
/// <param name="ClipQuality">0 small files, 1 high, 2 best, 3 ultra: as many pixels as the game draws.</param>
/// <param name="Large">While the freecam is on, the game's window gets the phone's shape and is made as large as the screen allows.</param>
public record VideoSettings(Shape Shape = Shape.Vertical, int Short = 1080, int Fps = 60, int Mbps = 20, int ClipShort = 1080, int ClipFps = 60, int ClipQuality = 1, bool Large = false)
{
    public VideoSettings Sane() => new(Enum.IsDefined(Shape) ? Shape : Shape.Vertical, Math.Clamp(Short, 240, 1440) & ~1, Math.Clamp(Fps, 24, 120), Math.Clamp(Mbps, 2, 80),
        Math.Clamp(ClipShort, 480, 2160) & ~1, Math.Clamp(ClipFps, 24, 120), Math.Clamp(ClipQuality, 0, 3), Large);
}

/// <summary>Captures and encodes with ffmpeg, on the GPU where possible, and restarts it when the window changes.</summary>
public sealed class VideoPipeline(GameWindow game)
{
    static readonly string[] Encoders = ["h264_nvenc", "h264_amf", "h264_qsv", "h264_mf", "libx264"];
    /// <summary>
    /// How much more is filmed than shown, in each direction at most. An upright picture that leans needs as much as it is high;
    /// one that only shakes needs next to nothing.
    /// </summary>
    public const double RoomToLean = 16 / 9.0, RoomToShake = 1.12;
    /// <summary>Width by height of what is filmed when the window gives all that is wanted, and of what is shown. Null where the picture follows the window.</summary>
    public (double Filmed, double Shown)? Wants => _settings.Shape switch
    {
        Shape.Auto => null,
        Shape.Horizontal => (16 / 9.0, 16 / 9.0),
        Shape.Square => (Math.Min(_room, 1.5), 1),
        _ => (9 / 16.0 * _room, 9 / 16.0),
    };
    public double Room { get => _room; set => Change(() => _room = value, _room != value); }
    double _room = RoomToLean;
    /// <summary>Width by height of the part of the live picture that is meant to be seen, from its middle.</summary>
    public double Shown { get; private set; } = 9 / 16.0;
    const double SharpBits = 0.075; // bits per pixel below which fast motion turns to mush
    readonly object _gate = new();
    VideoSettings _settings = new();
    VideoSource _source = VideoSource.Game;
    CancellationTokenSource _restart = new();
    string? _encoder;
    volatile int _mbps = 8;
    volatile bool _fresh;

    public VideoSettings Settings
    {
        get => _settings;
        set
        {
            var next = value.Sane();
            // Only what shapes the live picture needs a restart.
            Change(() => _settings = next, next with { Mbps = _settings.Mbps, ClipShort = _settings.ClipShort, ClipFps = _settings.ClipFps, ClipQuality = _settings.ClipQuality, Large = _settings.Large } != _settings);
            _settings = next;
        }
    }
    /// <summary>The bitrate in use. Changing it never interrupts the picture: the new encoder takes over once it delivers.</summary>
    public int Mbps { get => _mbps; set => _mbps = value; }
    public VideoSource Source { get => _source; set => Change(() => _source = value, _source != value); }
    public string? Encoder => _encoder;
    /// <summary>Asks for a picture that needs none of the earlier ones, because the phone lost one.</summary>
    public void Refresh() => _fresh = true;
    public string? Error { get; private set; }
    public VideoState State { get; private set; } = VideoState.WaitingForGame;

    /// <summary>Raised when a new stream starts: width, height, fps, SPS+PPS.</summary>
    public event Action<int, int>? Started;
    public event Action<VideoFrame>? Frame;
    public event Action? StateChanged;

    public static string? FindFfmpeg()
    {
        // Never from the folder this program lies in: that is often Downloads, where any website can put an ffmpeg.exe.
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(d => d.Trim().Trim('"')).Where(Path.IsPathFullyQualified)
            .Select(d => Path.Combine(d, "ffmpeg.exe")).FirstOrDefault(File.Exists);
    }

    void Change(Action apply, bool changed)
    {
        if (!changed) return;
        lock (_gate) { apply(); _restart.Cancel(); }
    }

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            CancellationToken restart;
            lock (_gate)
            {
                if (_restart.IsCancellationRequested) _restart = new();
                restart = _restart.Token;
            }
            using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, restart);
            try
            {
                var ffmpeg = FindFfmpeg() ?? throw new InvalidOperationException("ffmpeg");
                _encoder ??= await PickEncoderAsync(ffmpeg, ct);
                if (Size() is not { } size)
                {
                    SetState(VideoState.WaitingForGame);
                    await Task.Delay(500, both.Token);
                    continue;
                }
                SetState(VideoState.Starting);
                await StreamAsync(ffmpeg, size, both);
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is InvalidOperationException or IOException or InvalidDataException or System.ComponentModel.Win32Exception)
            {
                Error = e.Message;
                SetState(VideoState.Failed);
                try { await Task.Delay(2000, both.Token); } catch (OperationCanceledException) { }
            }
        }
    }

    /// <summary>Size of what is being filmed, or null when there is nothing to film yet.</summary>
    public (int W, int H)? Size()
    {
        if (_source == VideoSource.Screen) return (Native.GetSystemMetrics(0), Native.GetSystemMetrics(1));
        return game.Refresh() && game.ClientArea() is { } a ? (a.Width, a.Height) : null;
    }

    async Task StreamAsync(string ffmpeg, (int W, int H) source, CancellationTokenSource stop)
    {
        var s = _settings;
        var watcher = WatchSizeAsync(source, stop);
        Encoding? current = null, next = null;
        byte[] sets = [];
        try
        {
            _fresh = false;
            current = Encode(_mbps, null);
            while (true)
            {
                if (next is null && (_mbps != current.Mbps || (_fresh && current.Age > 0.7)))
                {
                    _fresh = false;
                    next = Encode(_mbps, current.Picture);
                }
                if (next is null) await current.Next;
                else await Task.WhenAny(current.Next, next.Next);

                if (next is { Next.IsCompleted: true })
                {
                    if (next.Next is { IsCompletedSuccessfully: true, Result: not null }) (current, next) = (next, current);
                    else _mbps = current.Mbps; // it would not start; carry on with the one that works
                    next!.Dispose();
                    next = null;
                }
                if (!current.Next.IsCompleted) continue;
                if (await current.Next is not { } frame) throw new InvalidOperationException(current.Log is { Length: > 0 } log ? log : "The video stream ended");
                if (!sets.AsSpan().SequenceEqual(current.ParameterSets))
                {
                    sets = current.ParameterSets;
                    Error = null;
                    Started?.Invoke(current.Picture.Width, current.Picture.Height);
                    SetState(VideoState.Live);
                }
                Frame?.Invoke(frame with { PtsUs = _lastPts = Math.Max(_lastPts + 1, frame.PtsUs + current.StartedAtUs(frame)) });
                current.ReadNext(stop.Token);
            }
        }
        finally
        {
            stop.Cancel();
            current?.Dispose();
            next?.Dispose();
            await watcher;
        }

        Encoding Encode(int mbps, Picture? before)
        {
            var picture = Picture.Of(source, s.Shape, SharpestSide(source, s, mbps, before), false, _room, true);
            Shown = (double)picture.ShownWidth / picture.ShownHeight;
            return new Encoding(ffmpeg, BuildArguments(s, picture, mbps), mbps, picture, stop.Token);
        }
    }

    /// <summary>A smaller but clean picture beats a large smeared one, so the size follows the bitrate.</summary>
    int SharpestSide((int, int) source, VideoSettings s, int mbps, Picture? before)
    {
        double pixels = mbps * 1e6 / s.Fps / SharpBits;
        int now = before is { } b ? Math.Min(b.ShownWidth, b.ShownHeight) : 0;
        foreach (int side in new[] { 1440, 1080, 900, 720, 540, 432 }.Where(x => x < s.Short).Prepend(s.Short))
        {
            var p = Picture.Of(source, s.Shape, side, false, _room, true);
            // Growing takes some headroom, or the size would flip back and forth.
            if ((double)p.Width * p.Height <= (now > 0 && Math.Min(p.ShownWidth, p.ShownHeight) > now ? pixels * 0.85 : pixels)) return side;
        }
        return Math.Min(360, s.Short);
    }

    long _lastPts;

    /// <summary>One running ffmpeg. Its next frame is always being read, so two can be watched side by side.</summary>
    sealed class Encoding : IDisposable
    {
        readonly Process _process;
        readonly FlvReader _reader;
        readonly StringBuilder _log = new();
        long _startUs = -1;

        readonly long _born = Stopwatch.GetTimestamp();

        public int Mbps { get; }
        public Picture Picture { get; }
        public double Age => Stopwatch.GetElapsedTime(_born).TotalSeconds;
        public Task<VideoFrame?> Next { get; private set; }
        public byte[] ParameterSets => _reader.ParameterSets;
        public string Log { get { lock (_log) return _log.ToString().Trim(); } }

        /// <summary>Windows only takes the wish once the program has opened the graphics card.</summary>
        static async Task PreferAsync(Process p, CancellationToken ct)
        {
            try { for (int i = 0; i < 8 && !Native.PreferOnGraphicsCard(p); i++) await Task.Delay(400, ct); }
            catch (OperationCanceledException) { }
        }

        public Encoding(string ffmpeg, string arguments, int mbps, Picture picture, CancellationToken ct)
        {
            (Mbps, Picture) = (mbps, picture);
            _process = Process.Start(new ProcessStartInfo(ffmpeg, arguments)
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            }) ?? throw new InvalidOperationException("ffmpeg did not start");
            try { _process.PriorityClass = ProcessPriorityClass.AboveNormal; } // a heavy game must not starve the picture
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            _ = PreferAsync(_process, ct);
            _process.ErrorDataReceived += (_, e) => { lock (_log) if (e.Data != null && _log.Length < 4000) _log.AppendLine(e.Data); };
            _process.BeginErrorReadLine();
            _reader = new FlvReader(_process.StandardOutput.BaseStream);
            Next = _reader.ReadAsync(ct);
        }

        public void ReadNext(CancellationToken ct) => Next = _reader.ReadAsync(ct);

        /// <summary>Every ffmpeg counts from zero; this puts them all on one clock.</summary>
        public long StartedAtUs(VideoFrame first)
        {
            if (_startUs < 0) _startUs = Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 1_000_000) - first.PtsUs;
            return _startUs;
        }

        public void Dispose()
        {
            _ = Next.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted); // nobody waits for it any more
            try { _process.Kill(); } catch (InvalidOperationException) { }
            _process.Dispose();
        }
    }

    /// <summary>
    /// Which part of the window is filmed, and how large it is sent. More is filmed than shown, where the window has more to
    /// give: a picture that leans over needs its surroundings to fill the corners.
    /// </summary>
    public readonly record struct Picture(int Width, int Height, int CropX, int CropY, int ShownWidth, int ShownHeight)
    {
        /// <param name="shortSide">Pixels along the shorter side.</param>
        /// <param name="enlarge">Whether a small window may be blown up to reach that.</param>
        /// <param name="room">How many times as much to film, at most, in each direction.</param>
        /// <param name="samePixels">Whether the whole may have only a third more pixels than the shown part alone would have had.</param>
        public static Picture Of((int W, int H) source, Shape shape, int shortSide, bool enlarge, double room = 1, bool samePixels = false)
        {
            if (shape == Shape.Auto) shape = source.W >= source.H ? Shape.Horizontal : Shape.Vertical;
            var (x, y) = shape switch { Shape.Horizontal => (16, 9), Shape.Square => (1, 1), _ => (9, 16) };
            int cropX = 0, cropY = 0;
            if ((long)source.W * y > (long)source.H * x) cropX = (source.W - source.H * x / y) / 2;
            else cropY = (source.H - source.W * y / x) / 2;
            int w = source.W - 2 * cropX, h = source.H - 2 * cropY, small = Math.Min(w, h);
            int allW = (int)Math.Min(source.W, w * room), allH = (int)Math.Min(source.H, h * room);
            double side = (enlarge ? shortSide : Math.Min(shortSide, small)) & ~1;
            if (samePixels) side = (int)(side * Math.Min(1, Math.Sqrt(4 / 3.0 * w * h / ((double)allW * allH)))) & ~1;
            int Even(double n) => (int)Math.Round(n / 2) * 2;
            int shownW = Even(side * x / Math.Min(x, y)), shownH = Even(side * y / Math.Min(x, y));
            return new(allW > w ? Even((double)shownW * allW / w) : shownW, allH > h ? Even((double)shownH * allH / h) : shownH,
                allW > w ? (source.W - allW) / 2 : cropX, allH > h ? (source.H - allH) / 2 : cropY, shownW, shownH);
        }
    }

    async Task WatchSizeAsync((int, int) size, CancellationTokenSource stop)
    {
        try
        {
            while (true)
            {
                await Task.Delay(500, stop.Token);
                if (_source == VideoSource.Game && game.Exists && game.ClientArea() is null) continue; // minimised: keep the last picture
                if (Size() != size) { stop.Cancel(); return; }
            }
        }
        catch (OperationCanceledException) { }
    }

    string BuildArguments(VideoSettings s, Picture p, int mbps)
    {
        var graph = Capture(p, s.Fps);
        var tune = _encoder switch
        {
            "h264_nvenc" => "-preset p4 -tune ull -rc cbr -zerolatency 1 -delay 0 -spatial-aq 1",
            "h264_amf" => "-usage ultralowlatency -quality speed -rc cbr",
            "h264_qsv" => "-preset veryfast -async_depth 1 -low_power 1",
            "h264_mf" => "-scenario live_streaming -rate_control cbr -hw_encoding 1",
            _ => "-preset ultrafast -tune zerolatency",
        };
        // The encoder is told the capture's rate, but gets every other picture. Twice the bitrate at twice the rate is the
        // same share for each picture.
        int told = s.Fps * Oversample, bits = mbps * Oversample;
        int blocks = (p.Width + 15) / 16 * ((p.Height + 15) / 16);
        // A fixed level keeps the stream header the same at every bitrate, so a recording can run on.
        return $"-hide_banner -loglevel error -nostdin -filter_complex \"{graph}\" -c:v {_encoder} {tune} "
             + $"-level:v {(blocks <= 8704 && blocks * told <= 522240 ? "4.2" : blocks * told <= 983040 ? "5.1" : "5.2")} "
             + $"-b:v {bits}M -maxrate {bits}M -bufsize {mbps * 45}k -g {s.Fps * 2} -bf 0 "
             + "-flush_packets 1 -f flv -flvflags no_duration_filesize pipe:1";
    }

    /// <summary>
    /// The filter that hands small pictures of the filmed part to the program itself, for following something in them, and
    /// how they lie in the window. Null while there is nothing to film.
    /// </summary>
    public (string Filter, Picture Picture, (int W, int H) Window)? Small(int shortSide, int fps)
    {
        if (Size() is not { } size) return null;
        var p = Picture.Of(size, _settings.Shape, shortSide, false, _room);
        var target = _source == VideoSource.Screen ? "monitor_idx=0" : $"hwnd={(ulong)game.Handle}";
        return ($"gfxcapture={target}:crop_left={p.CropX}:crop_right={p.CropX}:crop_top={p.CropY}:crop_bottom={p.CropY}:width={p.Width}:height={p.Height}:resize_mode=scale:scale_mode=bicubic:max_framerate={fps}:capture_cursor=0,hwdownload,format=bgra", p, size);
    }

    /// <summary>The filter that films the chosen part of the game, ready for the encoder.</summary>
    public string Capture(Picture p, int fps)
    {
        var target = _source == VideoSource.Screen ? "monitor_idx=0" : $"hwnd={(ulong)game.Handle}";
        var graph = $"gfxcapture={target}:crop_left={p.CropX}:crop_right={p.CropX}:crop_top={p.CropY}:crop_bottom={p.CropY}:width={p.Width}:height={p.Height}:resize_mode=scale:scale_mode=bicubic:max_framerate={fps * Oversample}:capture_cursor=0{Even(fps)}";
        if (_encoder != "h264_nvenc") graph += ",hwdownload,format=bgra,format=" + (_encoder == "libx264" ? "yuv420p" : "nv12");
        return graph;
    }

    /// <summary>
    /// Picks the pictures that come closest to an even rhythm. Asking Windows itself for 60 a second gives fewer: it skips
    /// every picture that comes a moment too early, and on a 164 Hz screen that left 46 of them.
    /// </summary>
    const int Oversample = 2;
    static string Even(int fps) => string.Create(System.Globalization.CultureInfo.InvariantCulture,
        $",select='if(gte(t\\,ld(0)-0.003)\\,st(0\\,max(ld(0)\\,t-{0.25 / fps:0.000000})+{1.0 / fps:0.000000})*0+1\\,0)'");

    /// <summary>Finds the first encoder this PC can really run, by encoding a few blank frames with each.</summary>
    static async Task<string> PickEncoderAsync(string ffmpeg, CancellationToken ct)
    {
        foreach (var e in Encoders)
        {
            using var p = Process.Start(new ProcessStartInfo(ffmpeg,
                $"-hide_banner -loglevel error -nostdin -f lavfi -i color=s=1280x720:r=30 -frames:v 3 -pix_fmt {(e == "libx264" ? "yuv420p" : "nv12")} -c:v {e} -f null -")
                { UseShellExecute = false, CreateNoWindow = true })!;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(8000);
            try
            {
                await p.WaitForExitAsync(limit.Token);
                if (p.ExitCode == 0) return e;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { p.Kill(); }
        }
        throw new InvalidOperationException("No working H.264 encoder found");
    }

    void SetState(VideoState s)
    {
        if (State == s) return;
        State = s;
        StateChanged?.Invoke();
    }
}
