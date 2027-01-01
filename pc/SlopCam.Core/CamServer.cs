using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SlopCam.Core;

public enum ServerMessage : byte { VideoFrame = 1, Status = 2, Clip = 4, Chunk = 5 }
public enum ClientMessage : byte { Settings = 1, Alive = 2, Calibrate = 3, Record = 4, Photo = 5, Fetch = 6, Got = 7, Freecam = 8, UseTcp = 9, Track = 10, Device = 11 }

/// <summary>What the phone needs to tell its user. Field names are part of the protocol.</summary>
public record CamStatus(string Video, bool GameFound, bool Focused, bool InputEnabled, string? Encoder,
    string Calibration, bool Calibrated, string Freecam, string Recording, double ZoomShift, double Shown,
    string Track, double TrackYaw, double TrackPitch,
    string ScanStep, string ScanKey, double ScanPart, string Toggle, bool Tilts, bool Slows, bool Faster);

/// <summary>A recording or photo, as the phone hears about it.</summary>
public record ClipNews(uint Id, string Stage, bool Photo, long Size, double Seconds);

/// <summary>Accepts one phone at a time. Messages and clips use TCP; live video and controls use UDP on the same port.</summary>
public sealed class CamServer : IAsyncDisposable
{
    public const int DefaultPort = 47800;
    public const byte Version = 5;
    static readonly byte[] Hello = [.. "SLOP"u8, Version];
    static readonly TimeSpan ControlTimeout = TimeSpan.FromMilliseconds(300), PhoneTimeout = TimeSpan.FromSeconds(8);
    /// <summary>A recording outlives a lost connection by this much, so that a hiccup does not end it.</summary>
    static readonly TimeSpan RecordingGrace = TimeSpan.FromSeconds(30);
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };

    readonly CancellationTokenSource _stop = new();
    readonly GameWindow _game;
    readonly WindowsInputSink _sink;
    readonly InputMapper _mapper;
    readonly object _inputGate = new();
    readonly TcpListener _tcp;
    readonly Socket _udp;
    readonly List<Task> _loops = [];
    volatile Session? _session;
    volatile byte[] _pairingKey;
    volatile bool _inputEnabled = true;
    readonly BitrateGovernor _governor = new(new VideoSettings().Mbps);
    (int W, int H) _size;
    long _lastControl, _phoneLeft;
    bool _driving;

    /// <summary>How the game answers to the mouse, or null until somebody measured it.</summary>
    public Tuning? Tuning
    {
        get => _tuning;
        set { lock (_inputGate) { _tuning = value; _mapper.Tuning = ToUse; _mapper.ForgetPitch(); } }
    }
    Tuning? _tuning;
    Tuning ToUse => Freecam?.Traits is { Newest: true } t ? t.Turning : _tuning ?? new();
    /// <summary>Raised with freshly measured values, so that they can be kept.</summary>
    public event Action<Tuning>? Calibrated;
    /// <summary>Whether a freecam that was never measured is measured as soon as it is found.</summary>
    public bool MeasureByItself { get; set; }
    volatile string _calibration = "idle"; // idle, running, done, failed

    public VideoPipeline Video { get; }
    public ClipStudio Clips { get; }
    public FreecamGate Freecam { get; }
    public FrameMeter Meter { get; }
    public ObjectFollower Follower { get; }
    /// <summary>Whether recordings stay on the PC once the phone has them.</summary>
    public bool KeepCopies { get; set; } = true;
    public int Port { get; }
    public string? PhoneAddress => _session?.Address;
    /// <summary>The phones that may connect.</summary>
    public DeviceBook Devices { get; }
    /// <summary>Which of them is connected.</summary>
    public string? PhoneId => _session?.Device;
    /// <summary>The code was used, so here is the next one: each lets in one phone. Null keeps the code, for tests.</summary>
    public Action<byte[]>? CodeUsed { get; set; }
    /// <summary>How many control packets were accepted; for diagnostics.</summary>
    public long ControlPackets { get; private set; }
    public LinkReport LastReport { get; private set; }
    public event Action? Changed;

    /// <param name="clipFolder">Where recordings are written.</param>
    public CamServer(byte[] pairingKey, GameWindow game, int port = DefaultPort, string? clipFolder = null, DeviceBook? devices = null)
    {
        Devices = devices ?? new();
        Devices.Changed += () => Changed?.Invoke();
        _pairingKey = pairingKey;
        _game = game;
        _sink = new WindowsInputSink(game);
        _mapper = new InputMapper(_sink);
        _tcp = new TcpListener(IPAddress.Any, port);
        _tcp.Start(16);
        Port = ((IPEndPoint)_tcp.LocalEndpoint).Port;
        _udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { SendBufferSize = 1 << 20, ReceiveBufferSize = 1 << 18 };
        _udp.Bind(new IPEndPoint(IPAddress.Any, Port));
        const int sioUdpConnReset = -1744830452; // otherwise a phone that vanished breaks the next receive
        _udp.IOControl(sioUdpConnReset, [0], null);

        Meter = new FrameMeter(game) { Wanted = () => _mapper.WantsTurns || Trace.On, Compare = Compare };
        Freecam = new FreecamGate(game, _sink);
        Freecam.Changed += () =>
        {
            if (Freecam.State != FreecamState.On) Follower?.Stop();
            else Video!.Room = Freecam.Traits.Tilts ? VideoPipeline.RoomToShake : VideoPipeline.RoomToLean;
            Shape();
            lock (_inputGate)
            {
                if (Freecam.State == FreecamState.On) { _mapper.Traits = Freecam.Traits; _mapper.Tuning = ToUse; _mapper.FreshFreecam(); } else ReleaseLocked();
            }
            Changed?.Invoke();
        };
        Video = new VideoPipeline(game);
        Clips = new ClipStudio(Video, clipFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "SlopCam"));
        Clips.Changed += c => { _session?.Send(ServerMessage.Clip, News(c)); Changed?.Invoke(); };
        Follower = new ObjectFollower(Video)
        {
            Begin = () => { lock (_inputGate) return Free && _mapper.Follow(); },
            See = (x, y, age) =>
            {
                lock (_inputGate)
                {
                    if (!_mapper.Following) return false;
                    double tan = Math.Tan(_mapper.Fov * Math.PI / 360);
                    _mapper.Seen(x * tan, y * tan, age);
                    return true;
                }
            },
            Goes = () => { lock (_inputGate) return _mapper.Following; },
            End = () => { lock (_inputGate) _mapper.Unfollow(); },
            Tell = mark => { try { _session?.Tell(mark); } catch (ObjectDisposedException) { } },
        };
        Video.Started += (w, h) => { _size = (w, h); _session?.NewStream(); };
        Video.Frame += f =>
        {
            if (_session is not { } s) return;
            bool sent = s.SendFrame(f, _size.W, _size.H, Video.Mbps, Video.Settings.Fps);
            if (!sent && !f.IsKey) Video.Refresh();
            if (s.OverTcp)
            {
                lock (_governor) _governor.Sample(Environment.TickCount64 / 1000.0, s.BacklogMs, 0, !sent);
                Video.Mbps = _governor.Mbps;
            }
        };
        Video.StateChanged += () => Changed?.Invoke();
    }

    /// <summary>Whether the phone may steer at the moment.</summary>
    bool Free => _inputEnabled && _game.Focused && Freecam.State == FreecamState.On && _calibration != "running";

    public bool InputEnabled
    {
        get => _inputEnabled;
        set { _inputEnabled = value; if (!value) Release(); Changed?.Invoke(); }
    }

    /// <summary>Swaps the code that lets in a new phone. The ones that are paired already have their own keys.</summary>
    public void ResetPairing(byte[] key) => _pairingKey = key;

    /// <summary>Forgets a phone. It is cut off at once and cannot come back without a new code.</summary>
    public void Remove(string id)
    {
        Devices.Remove(id);
        if (_session is { } s && s.Device == id) s.Close();
    }

    public void Start()
    {
        _loops.Add(Task.Run(AcceptLoop));
        _loops.Add(Task.Factory.StartNew(ReceiveUdp, TaskCreationOptions.LongRunning));
        _loops.Add(Task.Run(TickLoop));
        _loops.Add(Task.Run(StatusLoop));
    }

    // Connecting

    /// <summary>Only the own network may even try: nothing from the internet, whatever the router forwards.</summary>
    public static bool IsLocal(IPAddress a)
    {
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        if (IPAddress.IsLoopback(a)) return true;
        if (a.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = a.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and < 32) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254)
            || (b[0] == 100 && b[1] is >= 64 and < 128); // some phone hotspots
    }

    const int MostHandshakes = 12, MostPerDevice = 2; // so that one device cannot take every place
    readonly ConcurrentDictionary<IPAddress, int> _busy = new();
    int _handshakes;
    readonly ConcurrentDictionary<IPAddress, (int Failures, long Until)> _strangers = new();

    async Task AcceptLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _tcp.AcceptTcpClientAsync(_stop.Token); }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { continue; }
            var from = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
            bool banned = from != null && _strangers.TryGetValue(from, out var s) && s.Failures >= 8 && Environment.TickCount64 < s.Until;
            if (from is null || !IsLocal(from) || banned || Volatile.Read(ref _handshakes) >= MostHandshakes
                || _busy.GetValueOrDefault(from) >= MostPerDevice) { client.Dispose(); continue; }
            Interlocked.Increment(ref _handshakes);
            _busy.AddOrUpdate(from, 1, (_, n) => n + 1);
            _ = Task.Run(() => ServeAsync(client, from));
        }
    }

    async Task ServeAsync(TcpClient client, IPAddress from)
    {
        using var _ = client;
        client.NoDelay = true;
        client.SendBufferSize = 64 * 1024;
        (SessionKeys Keys, string Id, bool New)? known = null;
        try { known = await HandshakeAsync(client.GetStream()); }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException) { return; } // the Wi-Fi dropped; no reason to be suspicious
        catch (Exception e) when (e is OperationCanceledException or CryptographicException) { }
        finally
        {
            Interlocked.Decrement(ref _handshakes);
            if (_busy.AddOrUpdate(from, 0, (_, n) => n - 1) <= 0) _busy.TryRemove(new(from, 0));
        }
        if (known is not { } who)
        {
            if (_strangers.Count > 1000) _strangers.Clear();
            _strangers.AddOrUpdate(from, (1, Environment.TickCount64 + 60_000), (_, o) => (Environment.TickCount64 > o.Until ? 1 : o.Failures + 1, Environment.TickCount64 + 60_000));
            return;
        }
        _strangers.TryRemove(from, out var _);
        using var session = new Session(client, who.Keys, who.Id, (packet, to) => { try { _udp.SendTo(packet, to); } catch (Exception e) when (e is SocketException or ObjectDisposedException) { } });
        try
        {
            if (who.New)
            {
                // Only once it says something: an answer that somebody recorded earlier opens nothing.
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                limit.CancelAfter(5000);
                if (await session.ReadAsync(limit.Token) is not { } first) return;
                lock (Devices) { Devices.Put(new(who.Id, who.Keys.DeviceKey, "Phone", "", session.Address, DateTime.UtcNow, DateTime.UtcNow)); }
                Introduce(session, first);
                if (CodeUsed is { } used) { _pairingKey = RandomNumberGenerator.GetBytes(16); used(_pairingKey); }
            }
            else if (!Update(who.Id, d => d with { Address = session.Address, Seen = DateTime.UtcNow })) return; // removed this very moment
            var previous = Interlocked.Exchange(ref _session, session);
            previous?.Close();
            lock (_governor) { _governor.Reset(); Video.Mbps = _governor.Mbps; }
            if (previous is null) StartVideo(); else Video.Refresh();
            foreach (var clip in Clips.Waiting) session.Send(ServerMessage.Clip, News(clip));
            if (Clips.Current is { } now) session.Send(ServerMessage.Clip, News(now));
            if (Devices.Find(who.Id) is null) session.Close();
            Changed?.Invoke();
            try { await await Task.WhenAny(session.WriteLoop(_stop.Token), ReadLoop(session)); }
            finally
            {
                session.Close();
                if (Interlocked.CompareExchange(ref _session, null, session) == session) { _phoneLeft = Environment.TickCount64; StopVideo(); Follower.Stop(); Release(); Shape(); }
                Changed?.Invoke();
            }
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or CryptographicException or ObjectDisposedException) { }
    }

    async Task<(SessionKeys Keys, string Id, bool New)?> HandshakeAsync(NetworkStream s)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        limit.CancelAfter(5000);
        using var own = new Ephemeral();
        var serverNonce = RandomNumberGenerator.GetBytes(SessionKeys.NonceSize);
        var serverPublic = own.Public;
        await s.WriteAsync((byte[])[.. Hello, .. serverNonce, .. serverPublic], limit.Token);
        var answer = new byte[DeviceBook.IdSize + SessionKeys.NonceSize + SessionKeys.PublicKeySize + 32];
        await s.ReadExactlyAsync(answer, limit.Token);
        byte[] id = answer[..DeviceBook.IdSize], clientNonce = answer[DeviceBook.IdSize..][..SessionKeys.NonceSize], clientPublic = answer[(DeviceBook.IdSize + SessionKeys.NonceSize)..^32];
        bool isNew = id.All(b => b == 0);
        // A phone that is not known is treated like a wrong answer, so nobody can find out which ones are.
        var key = isNew ? _pairingKey : Devices.Find(Convert.ToHexString(id))?.Key ?? RandomNumberGenerator.GetBytes(16);
        var keys = new SessionKeys(id, key, serverNonce, clientNonce, serverPublic, clientPublic, own.Agree(clientPublic));
        if (!CryptographicOperations.FixedTimeEquals(keys.ClientProof, answer.AsSpan(^32)))
        {
            await s.WriteAsync(new byte[33], limit.Token); // 0 = refused
            return null;
        }
        await s.WriteAsync((byte[])[1, .. keys.ServerProof], limit.Token);
        return (keys, Convert.ToHexString(isNew ? keys.DeviceId : id), isNew);
    }

    bool Update(string id, Func<Device, Device> change)
    {
        lock (Devices)
        {
            if (Devices.Find(id) is not { } d) return false;
            Devices.Put(change(d));
            return true;
        }
    }

    /// <summary>What the phone says about itself, if this message is that.</summary>
    void Introduce(Session session, byte[] message)
    {
        if ((ClientMessage)message[0] != ClientMessage.Device || message.Length > 1000) return;
        try
        {
            if (JsonSerializer.Deserialize<DeviceInfo>(message.AsSpan(1), Json) is { } i)
                Update(session.Device, d => d with { Name = DeviceBook.Clean(i.Name, "Phone"), System = DeviceBook.Clean(i.System, "") });
        }
        catch (JsonException) { }
    }

    // Capture only runs while a phone is watching.
    readonly object _videoGate = new();
    CancellationTokenSource? _videoStop;
    Task _videoTask = Task.CompletedTask;

    void StartVideo()
    {
        lock (_videoGate)
        {
            var stop = _videoStop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            _videoTask = _videoTask.ContinueWith(_ => Task.WhenAll(Video.RunAsync(stop.Token), Meter.RunAsync(stop.Token))).Unwrap();
        }
    }

    void StopVideo() { lock (_videoGate) _videoStop?.Cancel(); }

    static byte[] News(Clip c) => JsonSerializer.SerializeToUtf8Bytes(new ClipNews(c.Id, c.Stage.ToString().ToLowerInvariant(), c.Photo, c.Size, Math.Round(c.Seconds, 1)), Json);

    async Task ReadLoop(Session session)
    {
        while (true)
        {
            using var silence = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            silence.CancelAfter(PhoneTimeout); // a phone says something every second; this one is gone
            if (await session.ReadAsync(silence.Token) is not { } m) return;
            var body = m.AsMemory(1);
            switch ((ClientMessage)m[0])
            {
                case ClientMessage.Alive: break;
                case ClientMessage.Device: Introduce(session, m); break;
                case ClientMessage.Settings:
                    try
                    {
                        if (JsonSerializer.Deserialize<VideoSettings>(body.Span, Json) is { } v)
                        {
                            Video.Settings = v;
                            Shape();
                            lock (_governor) { _governor.SetLimit(Video.Settings.Mbps); Video.Mbps = _governor.Mbps; }
                        }
                    }
                    catch (JsonException) { }
                    break;
                case ClientMessage.Calibrate:
                    if (_calibration != "running") _ = CalibrateAsync();
                    break;
                case ClientMessage.Record when body.Length == 1:
                    _ = body.Span[0] == 1 ? Clips.StartAsync() : Clips.StopAsync();
                    break;
                case ClientMessage.Photo when body.Length == 1 && body.Span[0] < Look.All.Length: _ = Clips.PhotoAsync(_game, Look.All[body.Span[0]]); break;
                case ClientMessage.Fetch when body.Length == 12:
                    if (Clips.Find(BinaryPrimitives.ReadUInt32BigEndian(body.Span)) is { Stage: ClipStage.Ready } clip)
                        await session.FetchAsync(clip, BinaryPrimitives.ReadInt64BigEndian(body.Span[4..]), _stop.Token);
                    break;
                case ClientMessage.Got when body.Length == 4:
                    Clips.MarkDelivered(BinaryPrimitives.ReadUInt32BigEndian(body.Span), KeepCopies);
                    Changed?.Invoke();
                    break;
                case ClientMessage.Freecam when body.Length == 1 && _inputEnabled && _calibration != "running":
                    _ = (FreecamWish)body.Span[0] switch
                    {
                        FreecamWish.Enter => ThenMeasureAsync(Freecam.EnterAsync(_stop.Token)),
                        FreecamWish.Check => ThenMeasureAsync(Freecam.CheckAsync(_stop.Token)),
                        FreecamWish.Trust => Task.Run(Freecam.Trust),
                        _ => Freecam.LeaveAsync(_stop.Token),
                    };
                    break;
                case ClientMessage.Track when body.Length == 1:
                    if (body.Span[0] == 1 && Free) Follower.Prepare(); else Follower.Stop();
                    break;
                case ClientMessage.Track when body.Length == 17 && body.Span[0] == 2 && Free:
                    var box = new float[4];
                    for (int i = 0; i < 4; i++) box[i] = BinaryPrimitives.ReadSingleBigEndian(body.Span[(1 + 4 * i)..]);
                    if (box.All(b => b is >= 0 and <= 1)) Follower.Pick(box[0], box[1], box[2], box[3]); // also refuses what is no number
                    break;
                case ClientMessage.UseTcp: session.OverTcp = true; Video.Refresh(); break;
            }
        }
    }

    /// <summary>Spins the game's camera for a few seconds to learn how it answers to the mouse.</summary>
    public async Task<Tuning?> CalibrateAsync()
    {
        lock (_inputGate)
        {
            if (_calibration == "running") return null;
            if (!_inputEnabled || !_game.Focused || Freecam.State != FreecamState.On || VideoPipeline.FindFfmpeg() is null) { _calibration = "failed"; return null; }
            Follower.Stop();
            _calibration = "running"; // from here on the phone's own input is ignored
            ReleaseLocked();
        }
        Tuning? found = null;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            limit.CancelAfter(20000);
            found = await Task.Run(() => new Calibrator(_game, _sink, Meter).RunAsync(VideoPipeline.FindFfmpeg()!, new Tuning(), limit.Token));
        }
        catch (Exception e) when (e is OperationCanceledException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        if (found != null) { Tuning = found; Calibrated?.Invoke(found); }
        _calibration = found != null ? "done" : "failed";
        Trace.Write($"measured: {found?.ToString() ?? "nothing"} at {Meter.Rate:0} fps");
        return found;
    }

    /// <summary>Right after the freecam was found: how far it turns differs by half from game to game, and the camera is to turn as far as the phone.</summary>
    async Task ThenMeasureAsync(Task found)
    {
        await found;
        if (!MeasureByItself || _tuning != null || Freecam.Traits.Newest || _measured || Freecam.State != FreecamState.On) return;
        _measured = true; // once; if it does not work out, there is the button
        await CalibrateAsync();
    }
    bool _measured;

    void ReceiveUdp()
    {
        var buffer = new byte[2048];
        while (!_stop.IsCancellationRequested)
        {
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
            int n;
            try { n = _udp.ReceiveFrom(buffer, ref from); }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { if (_stop.IsCancellationRequested) return; continue; }

            UdpKind kind; byte[] content;
            var session = _session;
            try { if (session is null || !session.TryOpen(buffer[..n], (IPEndPoint)from, out kind, out content)) continue; }
            catch (ObjectDisposedException) { continue; } // the phone left while its last packets were in flight

            if (kind == UdpKind.Report && LinkReport.TryRead(content, out var report))
            {
                LastReport = report;
                try { session.OnReport(report); } catch (ObjectDisposedException) { continue; }
                if (report.NeedKey) Video.Refresh();
                int all = report.Received + report.Lost;
                lock (_governor)
                {
                    _governor.Sample(Environment.TickCount64 / 1000.0, report.QueueMs, all == 0 ? 0 : (double)report.Lost / all, report.NeedKey);
                    Video.Mbps = _governor.Mbps;
                }
            }
            else if (kind == UdpKind.Control && ControlState.TryRead(content, out var state))
            {
                Clips.Hold(state.Pose(Freecam.Traits.Tilts));
                lock (_inputGate)
                {
                    ControlPackets++;
                    _lastControl = Environment.TickCount64;
                    if (_calibration == "running") continue;
                    if (!_inputEnabled || !_game.Focused || Freecam.State != FreecamState.On) { ReleaseLocked(); continue; }
                    _driving = true;
                    _mapper.Fps = Meter.Rate;
                    _mapper.Apply(state);
                }
            }
        }
    }

    async Task TickLoop()
    {
        Native.timeBeginPeriod(1); // Windows' usual 15 ms steps would make the movement stutter
        using var timer = new PeriodicTimer(InputMapper.GlideInterval);
        var clock = Stopwatch.StartNew();
        double last = 0, keys = 0;
        try
        {
            while (await timer.WaitForNextTickAsync(_stop.Token))
            {
                Freecam.Watch(_stop.Token);
                lock (_inputGate)
                {
                    double now = clock.Elapsed.TotalSeconds, dt = Math.Min(now - last, 0.1);
                    last = now;
                    if (_calibration != "running") Meter.Moving = _driving && _mapper.Moving;
                    if (!_driving) continue;
                    bool stale = Environment.TickCount64 - _lastControl > ControlTimeout.TotalMilliseconds;
                    if (stale || !_game.Focused) ReleaseLocked();
                    else
                    {
                        _mapper.Glide(dt);
                        if (now - keys < InputMapper.TickInterval.TotalSeconds - 0.002) continue;
                        keys = now;
                        _mapper.Tick();
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        finally { Native.timeEndPeriod(1); }
    }

    /// <summary>The game's view moved from one picture to the other: was that as far as the mouse should have turned it?</summary>
    void Compare(ViewTurn.Grey before, ViewTurn.Grey after, double age, double since, bool joined)
    {
        if (_game.ClientArea() is not { } area) return;
        double fov = _mapper.Fov;
        var clock = Stopwatch.StartNew();
        var turn = ViewTurn.Between(before, after, fov, (double)area.Width / Math.Max(1, area.Height));
        lock (_inputGate)
            if (Math.Abs(_mapper.Fov - fov) < 0.1) _mapper.Turned(turn, age + clock.Elapsed.TotalSeconds + Lateness.Copying, joined, since);
    }

    readonly object _shapeGate = new();
    /// <summary>
    /// For the best picture the game's window takes the phone's shape and becomes as large as it can, but only while the freecam
    /// is on and a phone asks for that. Then it gets its own size back.
    /// </summary>
    void Shape()
    {
        lock (_shapeGate)
            if (_session != null && Freecam.State == FreecamState.On && Video is { Settings.Large: true, Wants: var (filmed, shown) }) { if (_game.Enlarge(filmed, shown)) Trace.Write($"the game's window is {_game.ClientArea()} now"); }
            else if (Freecam.State != FreecamState.Checking || _session is null || !Video!.Settings.Large) _game.PutBack();
    }

    void Release() { lock (_inputGate) ReleaseLocked(); }
    void ReleaseLocked() { _driving = false; _mapper.ReleaseAll(); }

    async Task StatusLoop()
    {
        CamStatus? last = null;
        bool fast = false;
        Session? sentTo = null;
        long sentAt = 0;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        try
        {
            while (await timer.WaitForNextTickAsync(_stop.Token))
            {
                if (fast != Meter.TooFast) { fast = Meter.TooFast; Changed?.Invoke(); }
                if (!_game.Refresh() && Freecam.State != FreecamState.Off) Freecam.Lock(); // the next game starts without freecam
                if (_session is null && Clips.Current != null && Environment.TickCount64 - _phoneLeft > RecordingGrace.TotalMilliseconds) _ = Clips.StopAsync();
                var now = Status();
                if (now != last) Changed?.Invoke();
                if (_session is { } s && (now != last || s != sentTo || Environment.TickCount64 - sentAt > 2000)) // also the sign of life the phone waits for
                {
                    sentAt = Environment.TickCount64;
                    s.Send(ServerMessage.Status, JsonSerializer.SerializeToUtf8Bytes(now, Json));
                    sentTo = s;
                }
                last = now;
            }
        }
        catch (OperationCanceledException) { }
    }

    public CamStatus Status() => new(Video.State switch
    {
        VideoState.Live => "live",
        VideoState.Starting => "starting",
        VideoState.Failed => VideoPipeline.FindFfmpeg() is null ? "noffmpeg" : Video.Encoder is null ? "unsupported" : "failed",
        _ => "waiting",
    }, _game.Exists, _game.Focused, _inputEnabled, Video.Encoder, _calibration, _tuning != null || Freecam.Traits.Newest,
        Freecam.State.ToString().ToLowerInvariant(), Clips.Current?.Stage.ToString().ToLowerInvariant() ?? "off", ShiftNow(), Math.Round(Video.Shown, 4),
        Follower.State.ToString().ToLowerInvariant(), LooksNow().Yaw, LooksNow().Pitch,
        Freecam.Scan.Step, Freecam.Scan.Key, Freecam.Scan.Part, Freecam.Traits.Toggle is { } k ? $"Shift+{k}" : "", Freecam.Traits.Tilts, Freecam.Traits.SlowBy < 1, Freecam.Traits.Faster);

    /// <summary>Where the camera was left when it stopped following something, for the phone to go on from.</summary>
    (double Yaw, double Pitch) LooksNow() { lock (_inputGate) return (Math.Round(_mapper.Looks.Yaw, 2), Math.Round(_mapper.Looks.Pitch, 2)); }

    double ShiftNow() { lock (_inputGate) return Math.Round(_mapper.ZoomShift, 3); }

    /// <summary>The wheel of the PC's own mouse was turned; 120 units are one notch.</summary>
    public void WheelTurned(int units)
    {
        lock (_inputGate) if (Freecam.State == FreecamState.On && _game.Focused && _calibration != "running") _mapper.WheelTurned(units);
    }

    /// <summary>The PC's own mouse was moved down by this many counts, or up if it is negative.</summary>
    public void MouseMoved(int down)
    {
        lock (_inputGate) if (Freecam.State == FreecamState.On && _game.Focused && _calibration != "running") _mapper.MouseMoved(down);
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _session?.Close();
        _tcp.Stop();
        _udp.Dispose();
        await Task.WhenAll(_loops);
        await _videoTask;
        await Follower.DisposeAsync();
        await Clips.DisposeAsync();
        Release();
        _game.PutBack();
    }
}
