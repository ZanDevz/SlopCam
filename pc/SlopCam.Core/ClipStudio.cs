using System.Diagnostics;
using System.Text;

namespace SlopCam.Core;

public enum ClipStage { Starting, Recording, Saving, Ready, Failed }

/// <summary>One recording or photo on its way to the phone's gallery.</summary>
public sealed class Clip
{
    public required uint Id { get; init; }
    public required bool Photo { get; init; }
    public required string Path { get; init; }
    public ClipStage Stage { get; internal set; }
    public long Size { get; internal set; }
    public double Seconds { get; internal set; }
    /// <summary>The phone has it.</summary>
    public bool Delivered { get; internal set; }
}

/// <summary>
/// Records on the PC, straight from the game and at full quality. The Wi-Fi has no part in it: a weak or broken connection
/// can neither blur nor end a recording. The finished file is handed to the phone afterwards.
/// </summary>
public sealed class ClipStudio(VideoPipeline video, string folder) : IAsyncDisposable
{
    const long SpaceToKeep = 1L << 30;
    static readonly TimeSpan Longest = TimeSpan.FromMinutes(60);

    readonly List<Clip> _clips = [];
    readonly SemaphoreSlim _gate = new(1);
    Process? _recorder;
    Task _running = Task.CompletedTask;
    uint _nextId = (uint)Environment.TickCount;
    /// <summary>How much more than the picture is recorded, so that it can lean over afterwards.</summary>
    const double Room = VideoPipeline.RoomToLean;
    readonly CancellationTokenSource _closing = new();
    readonly object _poseGate = new();
    readonly List<Task> _finishing = [];
    Pose _pose;
    Track? _track;
    static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    /// <summary>The phone's camera is held like this at the moment.</summary>
    public void Hold(in Pose pose) { lock (_poseGate) { _pose = pose; _track?.Add(Now, pose); } }

    /// <summary>Raised whenever a clip moves on to its next stage.</summary>
    public event Action<Clip>? Changed;
    public string Folder => folder;
    public string? Error { get; private set; }

    public Clip? Current { get { lock (_clips) return _clips.LastOrDefault(c => !c.Photo && c.Stage is ClipStage.Starting or ClipStage.Recording); } }
    /// <summary>Finished, but not yet on the phone.</summary>
    public Clip[] Waiting { get { lock (_clips) return [.. _clips.Where(c => c.Stage == ClipStage.Ready && !c.Delivered)]; } }
    public Clip? Find(uint id) { lock (_clips) return _clips.Find(c => c.Id == id); }

    Clip Add(bool photo)
    {
        Directory.CreateDirectory(folder);
        var clip = new Clip { Id = ++_nextId, Photo = photo, Path = System.IO.Path.Combine(folder, $"SlopCam_{DateTime.Now:yyyyMMdd_HHmmss_fff}.{(photo ? "jpg" : "mp4")}") };
        lock (_clips) _clips.Add(clip);
        return clip;
    }

    void Move(Clip c, ClipStage stage) { c.Stage = stage; Changed?.Invoke(c); }

    public async Task<bool> StartAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (!_running.IsCompleted) return Current != null;
            Error = null;
            if (VideoPipeline.FindFfmpeg() is not { } ffmpeg || video.Encoder is null || video.Size() is not { } source) return false;
            var clip = Add(false);
            Changed?.Invoke(clip);
            var s = video.Settings;
            // Ultra follows the PC: no more pixels than the game has, or the phone gets large files of nothing. 1440 is as sharp as a phone shows.
            int own = Math.Min(VideoPipeline.Picture.Of(source, s.Shape, 2160, false).ShownWidth, VideoPipeline.Picture.Of(source, s.Shape, 2160, false).ShownHeight);
            var picture = VideoPipeline.Picture.Of(source, s.Shape, s.ClipQuality == 3 ? Math.Clamp(own, 1440, 2160) : s.ClipShort, true, Room);
            try
            {
                lock (_poseGate) { _track = new(); _track.Add(Now, _pose); }
                _recorder = Process.Start(new ProcessStartInfo(ffmpeg, Arguments(video.Encoder, $"-filter_complex \"{video.Capture(picture, s.ClipFps)}\"", picture.Width, picture.Height, s, Raw(clip), "+hybrid_fragmented"))
                {
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
                }) ?? throw new InvalidOperationException("ffmpeg did not start");
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
            {
                Error = e.Message;
                Move(clip, ClipStage.Failed);
                return false;
            }
            _running = WatchAsync(ffmpeg, video.Encoder, _recorder, clip, picture, s);
            return true;
        }
        finally { _gate.Release(); }
    }

    /// <summary>As it comes from the game, before it is finished.</summary>
    static string Raw(Clip c) => System.IO.Path.ChangeExtension(c.Path, ".part.mp4");

    static string Arguments(string encoder, string input, int width, int height, VideoSettings s, string path, string movie)
    {
        int cq = s.ClipQuality switch { 0 => 26, 1 => 21, 2 => 17, _ => 15 };
        // A ceiling for scenes full of detail: about 25, 50 and 90 Mbit/s for 1080p at 60 fps.
        int most = (int)Math.Clamp((double)width * height * s.ClipFps * (s.ClipQuality switch { 0 => 0.2, 1 => 0.4, 2 => 0.72, _ => 0.9 }) / 1e6, 6, 200);
        var quality = encoder switch
        {
            "h264_nvenc" => $"-preset p5 -tune hq -rc vbr -cq {cq} -b:v 0 -maxrate {most}M -bufsize {most * 2}M -spatial-aq 1",
            "h264_amf" => $"-usage transcoding -quality quality -rc cqp -qp_i {cq - 1} -qp_p {cq + 1}",
            "h264_qsv" => $"-preset medium -global_quality {cq}",
            "h264_mf" => $"-rate_control cbr -b:v {most * 2 / 3}M -hw_encoding 1",
            _ => $"-preset superfast -crf {cq} -maxrate {most}M -bufsize {most * 2}M",
        };
        // A fragmented file is readable up to the last moment even if the PC crashes; it becomes an ordinary one at the end.
        return $"-hide_banner -loglevel error -progress pipe:1 -stats_period 0.1 {input} -c:v {encoder} {quality} -profile:v high "
             + $"-fps_mode cfr -r {s.ClipFps} -g {s.ClipFps * 2} -bf 0 -color_range tv -movflags {movie} -f mp4 -y \"{path}\"";
    }

    async Task WatchAsync(string ffmpeg, string encoder, Process p, Clip clip, VideoPipeline.Picture picture, VideoSettings s)
    {
        double began = double.MaxValue; // when the first picture was taken
        var log = new StringBuilder();
        p.ErrorDataReceived += (_, e) => { lock (log) if (e.Data != null && log.Length < 2000) log.AppendLine(e.Data); };
        p.BeginErrorReadLine();
        var drive = new DriveInfo(System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(clip.Path))!);
        while (await p.StandardOutput.ReadLineAsync() is { } line)
        {
            if (line.StartsWith("frame=") && clip.Stage == ClipStage.Starting && long.TryParse(line.AsSpan(6), out long n) && n > 0) Move(clip, ClipStage.Recording);
            if (line.StartsWith("out_time_us=") && long.TryParse(line.AsSpan(12), out long us) && us > 0)
            {
                clip.Seconds = us / 1e6;
                began = Math.Min(began, Now - clip.Seconds);
                if (clip.Seconds > Longest.TotalSeconds || drive.AvailableFreeSpace < SpaceToKeep) Quit(p);
            }
        }
        await p.WaitForExitAsync();
        p.Dispose();
        Track track;
        lock (_poseGate) (track, _track) = (_track ?? new(), null);
        var file = new FileInfo(Raw(clip));
        if (file is { Exists: true, Length: > 2000 } && clip.Seconds > 0)
        {
            if (clip.Stage != ClipStage.Saving) Move(clip, ClipStage.Saving);
            // The next recording need not wait for this one.
            lock (_finishing) { _finishing.RemoveAll(t => t.IsCompleted); _finishing.Add(Task.Run(() => FinishAsync(ffmpeg, encoder, clip, picture, s, track, began))); }
            return;
        }
        lock (log) Error = log.ToString().Trim();
        if (file.Exists) file.Delete();
        Move(clip, ClipStage.Failed);
    }

    async Task FinishAsync(string ffmpeg, string encoder, Clip clip, VideoPipeline.Picture p, VideoSettings s, Track track, double began)
    {
        string raw = Raw(clip);
        bool whole = (p.Width, p.Height) == (p.ShownWidth, p.ShownHeight), done = false;
        try
        {
            if (!track.IsLevel) done = await LeanAsync(ffmpeg, encoder, raw, clip.Path, p, s, track, began, _closing.Token);
            // Nothing leaned, or it could not be drawn: just tell players to leave the edges out. Quick, and costs no quality.
            if (!done && !whole) done = await TrimAsync(ffmpeg, raw, clip.Path, p);
            if (done) File.Delete(raw); else File.Move(raw, clip.Path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException) { Error = e.Message; }
        var file = new FileInfo(clip.Path);
        clip.Size = file.Exists ? file.Length : 0;
        Move(clip, clip.Size > 2000 ? ClipStage.Ready : ClipStage.Failed);
    }

    internal static async Task<bool> TrimAsync(string ffmpeg, string from, string to, VideoPipeline.Picture p)
    {
        int left = (p.Width - p.ShownWidth) / 4 * 2, top = (p.Height - p.ShownHeight) / 4 * 2;
        // Counted from the whole blocks that the film is made of, which may already reach beyond the picture.
        int right = (p.Width + 15) / 16 * 16 - left - p.ShownWidth, bottom = (p.Height + 15) / 16 * 16 - top - p.ShownHeight;
        using var trim = Process.Start(new ProcessStartInfo(ffmpeg, $"-hide_banner -loglevel error -nostdin -i \"{from}\" -c copy "
            + $"-bsf:v h264_metadata=crop_left={left}:crop_right={right}:crop_top={top}:crop_bottom={bottom} -movflags +faststart -y \"{to}\"") { UseShellExecute = false, CreateNoWindow = true })!;
        await trim.WaitForExitAsync();
        return trim.ExitCode == 0;
    }

    /// <summary>Draws the film again, leaned and shaken as the camera was.</summary>
    internal static async Task<bool> LeanAsync(string ffmpeg, string encoder, string from, string to, VideoPipeline.Picture p, VideoSettings s, Track track, double began, CancellationToken ct)
    {
        Process Run(string arguments, bool reads)
        {
            var r = Process.Start(new ProcessStartInfo(ffmpeg, arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = !reads, RedirectStandardOutput = reads })!;
            try { r.PriorityClass = ProcessPriorityClass.BelowNormal; } // the game comes first
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            return r;
        }
        using var source = Run($"-hide_banner -loglevel error -nostdin -threads {Math.Clamp(Environment.ProcessorCount / 2, 1, 8)} -i \"{from}\" -f rawvideo -pix_fmt nv12 pipe:1", true);
        string size = $"{p.ShownWidth}x{p.ShownHeight}";
        using var film = Run(Arguments(encoder, $"-f rawvideo -pixel_format nv12 -video_size {size} -framerate {s.ClipFps} -i pipe:0", p.ShownWidth, p.ShownHeight, s, to, "+faststart").Replace("-progress pipe:1 -stats_period 0.1 ", ""), false);
        try
        {
            byte[] now = new byte[p.Width * p.Height * 3 / 2], next = new byte[now.Length], drawn = new byte[p.ShownWidth * p.ShownHeight * 3 / 2];
            var input = source.StandardOutput.BaseStream;
            var output = film.StandardInput.BaseStream;
            async Task<bool> Fill(byte[] b) => await input.ReadAtLeastAsync(b, b.Length, false, ct) == b.Length;
            var more = Fill(now);
            for (long n = 0; await more; n++)
            {
                more = Fill(next);
                Tilt.DrawNv12(now, p.Width, p.Height, drawn, p.ShownWidth, p.ShownHeight, track.At(began + (double)n / s.ClipFps));
                await output.WriteAsync(drawn, ct);
                (now, next) = (next, now);
            }
            film.StandardInput.Close();
            await film.WaitForExitAsync(ct);
            return film.ExitCode == 0;
        }
        catch (Exception e) when (e is IOException or OperationCanceledException)
        {
            foreach (var r in new[] { source, film }) try { r.Kill(); r.WaitForExit(1000); } catch (InvalidOperationException) { }
            return false;
        }
    }

    static void Quit(Process p)
    {
        try { p.StandardInput.Write('q'); p.StandardInput.Flush(); }
        catch (Exception e) when (e is IOException or InvalidOperationException) { }
    }

    public async Task StopAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_running.IsCompleted || _recorder is not { } p) return;
            if (Current is { } c) Move(c, ClipStage.Saving);
            Quit(p);
            if (await Task.WhenAny(_running, Task.Delay(15000)) != _running) { try { p.Kill(); } catch (InvalidOperationException) { } }
            await _running;
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// An upright piece of a game window is small, and a phone would stretch it until it looks soft. So it gets there large
    /// already, by a finer method, and sharper before and after that, each point only as far as its surroundings bear it.
    /// </summary>
    static string Finish(int w, int h)
    {
        double times = Math.Clamp(1440.0 / Math.Min(w, h), 1, 2);
        return $"cas=0.6,scale={(int)(w * times) & ~1}:{(int)(h * times) & ~1}:flags=lanczos,cas=0.5";
    }

    /// <summary>How much neighbouring points differ. Only for comparing pictures of the same view.</summary>
    static double Sharpness(byte[] bgra, int w, int h)
    {
        long sum = 0;
        for (int y = 2; y < h; y += 3)
            for (int x = 2, i = (y * w + 2) * 4 + 1; x < w; x += 2, i += 8) { int across = bgra[i] - bgra[i - 4], down = bgra[i] - bgra[i - w * 4]; sum += across * across + down * down; }
        return sum;
    }

    /// <summary>Takes the picture that is on the screen this very moment, at the game's own resolution.</summary>
    public async Task<bool> PhotoAsync(GameWindow game, Look? look = null)
    {
        if (VideoPipeline.FindFfmpeg() is not { } ffmpeg || video.Size() is not { } source) return false;
        var area = video.Source == VideoSource.Screen ? (0, 0, source.W, source.H) : game.ClientArea() ?? default;
        if (area.Item3 <= 0) return false;
        var p = VideoPipeline.Picture.Of(source, video.Settings.Shape, int.MaxValue - 1, false, Room);
        int w = (area.Item3 - 2 * p.CropX) & ~1, h = (area.Item4 - 2 * p.CropY) & ~1;
        // A moving game blurs some of its pictures more than others. Of a few in a row, the sharpest one is the photo.
        byte[]? pixels = null;
        Pose pose = default;
        double best = -1;
        for (int i = 0; i < 4; i++)
        {
            if (i > 0) await Task.Delay(18);
            Pose then;
            lock (_poseGate) then = _pose;
            if (ScreenPixels.Grab(area.Item1 + p.CropX, area.Item2 + p.CropY, w, h) is not { } grabbed) continue;
            if (Sharpness(grabbed, w, h) is var s && s > best * 1.03) (pixels, pose, best) = (grabbed, then, s);
        }
        if (pixels is null) return false;
        int shownW = Math.Min(w, p.ShownWidth), shownH = Math.Min(h, p.ShownHeight);
        var leaned = new byte[shownW * shownH * 4];
        Tilt.Draw(pixels, 0, w, h, leaned, 0, shownW, shownH, 4, pose, Tilt.Enlarge(shownW, shownH, w, h, pose));
        look?.Apply(leaned);
        var clip = Add(true);
        try
        {
            using var jpeg = Process.Start(new ProcessStartInfo(ffmpeg,
                $"-hide_banner -loglevel error -f rawvideo -pixel_format bgra -video_size {shownW}x{shownH} -i pipe:0 -frames:v 1 -vf \"{Finish(shownW, shownH)}\" -q:v {(video.Settings.ClipQuality == 3 ? 1 : 2)} -qmin 1 -pix_fmt yuvj444p -f mjpeg -y \"{clip.Path}\"")
                { RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true })!;
            await jpeg.StandardInput.BaseStream.WriteAsync(leaned);
            jpeg.StandardInput.Close();
            await jpeg.WaitForExitAsync();
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception) { Error = e.Message; }
        var file = new FileInfo(clip.Path);
        clip.Size = file.Exists ? file.Length : 0;
        Move(clip, clip.Size > 0 ? ClipStage.Ready : ClipStage.Failed);
        return clip.Size > 0;
    }

    public void MarkDelivered(uint id, bool keepCopy)
    {
        if (Find(id) is not { Stage: ClipStage.Ready } c) return;
        c.Delivered = true;
        if (keepCopy) return;
        try { File.Delete(c.Path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _closing.Cancel(); // no time left to draw: keep the film straight rather than lose it
        Task[] left;
        lock (_finishing) left = [.. _finishing];
        await Task.WhenAll(left);
    }
}
