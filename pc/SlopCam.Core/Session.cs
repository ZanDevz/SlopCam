using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace SlopCam.Core;

/// <summary>One authenticated phone: small messages and finished clips over TCP, live video over UDP.</summary>
sealed class Session : IDisposable
{
    const int TooLateMs = 300, ChunkSize = 32 * 1024, SmallestWindow = 64 * 1024, LargestWindow = 1024 * 1024;

    readonly TcpClient _client;
    readonly NetworkStream _net;
    readonly RecordCipher _out, _in;
    readonly UdpCipher _up, _down;
    readonly Queue<(ServerMessage type, ReadOnlyMemory<byte> a, ReadOnlyMemory<byte> b, bool video)> _queue = new();
    readonly SemaphoreSlim _ready = new(0);
    readonly Queue<long> _waiting = new(); // when each unsent picture was queued
    readonly VideoLink _video;
    long _lastSeq = -1;
    bool _needKey = true, _disposed;
    volatile IPEndPoint? _phone; // where its UDP packets come from

    public string Address { get; }
    /// <summary>Which phone it is; see <see cref="DeviceBook"/>.</summary>
    public string Device { get; }
    /// <summary>The phone gets no UDP through, so the video goes over TCP as well.</summary>
    public bool OverTcp { get; set; }

    public Session(TcpClient client, SessionKeys keys, string device, Action<byte[], IPEndPoint> sendUdp)
    {
        (_client, Device) = (client, device);
        _net = client.GetStream();
        (_out, _in) = (new(keys.ServerToClient), new(keys.ClientToServer));
        (_up, _down) = (new(keys.UdpUp, keys.SessionId), new(keys.UdpDown, keys.SessionId));
        Address = ((IPEndPoint)client.Client.RemoteEndPoint!).Address.ToString();
        _video = new VideoLink(_down, p => { if (_phone is { } to) sendUdp(p, to); });
    }

    // Incoming UDP

    /// <summary>Opens a packet from the phone; rejects forged, replayed and late ones.</summary>
    public bool TryOpen(byte[] packet, IPEndPoint from, out UdpKind kind, out byte[] content)
    {
        if (!_up.TryOpen(packet, out kind, out uint seq, out content) || seq <= _lastSeq) return false;
        _lastSeq = seq; // only authenticated packets may move the window
        if (!from.Equals(_phone)) _phone = from;
        return true;
    }

    public void OnReport(in LinkReport r)
    {
        _video.Echo(r.Clock);
        if (r.Missing.Length > 0) _video.Resend(r.Missing);
        // Clips give way to the live picture: a growing queue shrinks their share, a short one lets it grow.
        _window = r.QueueMs > 25 ? Math.Max(SmallestWindow, _window * 3 / 4) : Math.Min(LargestWindow, _window + 16 * 1024);
    }

    // Outgoing

    /// <summary>Where the thing is that the camera follows.</summary>
    public void Tell(byte[] mark) { if (!_disposed && _phone != null) _video.Tell(mark); }

    public void Send(ServerMessage type, ReadOnlyMemory<byte> payload) => Enqueue(type, payload, default, false);

    /// <summary>A new stream begins; its first key frame starts it on the phone.</summary>
    public void NewStream() { lock (_queue) _needKey = true; }

    /// <summary>How long the oldest unsent picture has been waiting. Only means something while the video goes over TCP.</summary>
    public long BacklogMs { get { lock (_queue) return _waiting.TryPeek(out var t) ? Environment.TickCount64 - t : 0; } }

    /// <returns>False if the phone will need a key frame to carry on.</returns>
    public bool SendFrame(VideoFrame f, int width, int height, int mbps, int fps)
    {
        lock (_queue)
        {
            if (OverTcp && BacklogMs > TooLateMs && !_needKey)
            {
                var keep = _queue.Where(m => !m.video).ToArray();
                for (int i = _queue.Count - keep.Length; i > 0 && _waiting.Count > 1; i--) _waiting.Dequeue();
                _queue.Clear();
                foreach (var m in keep) _queue.Enqueue(m);
                _needKey = true;
            }
            if (_needKey && !f.IsKey) return false;
            _needKey = false;
        }
        if (!OverTcp)
        {
            if (_phone is null) { lock (_queue) _needKey = true; return false; } // it has not said hello yet
            (_video.Mbps, _video.Fps) = (mbps, fps);
            if (_video.Send(f, width, height)) return true;
            lock (_queue) _needKey = true;
            return false;
        }
        var head = new byte[13];
        head[0] = f.IsKey ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt64BigEndian(head.AsSpan(1), f.PtsUs);
        BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(9), (ushort)width);
        BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(11), (ushort)height);
        Enqueue(ServerMessage.VideoFrame, head, f.AnnexB, true);
        return true;
    }

    void Enqueue(ServerMessage type, ReadOnlyMemory<byte> a, ReadOnlyMemory<byte> b, bool video)
    {
        lock (_queue) { _queue.Enqueue((type, a, b, video)); if (video) _waiting.Enqueue(Environment.TickCount64); }
        try { _ready.Release(); } catch (ObjectDisposedException) { }
    }

    public async Task WriteLoop(CancellationToken ct)
    {
        while (true)
        {
            await _ready.WaitAsync(ct);
            (ServerMessage type, ReadOnlyMemory<byte> a, ReadOnlyMemory<byte> b, bool video) m;
            lock (_queue) if (!_queue.TryDequeue(out m)) continue; // it was thrown away
            await _net.WriteAsync(_out.Seal((byte)m.type, m.a, m.b), ct);
            if (m.video) lock (_queue) _waiting.TryDequeue(out _);
        }
    }

    public async Task<byte[]?> ReadAsync(CancellationToken ct)
    {
        var head = new byte[4];
        if (await _net.ReadAtLeastAsync(head, 4, throwOnEndOfStream: false, ct) < 4) return null;
        int len = BinaryPrimitives.ReadInt32BigEndian(head);
        if (len is <= RecordCipher.TagSize or > 16 * 1024) return null; // phones only send small messages
        var body = new byte[len];
        await _net.ReadExactlyAsync(body, ct);
        return _in.Open(body);
    }

    // Clips. The phone says how much it has; that much and a window more is sent.

    FileStream? _file;
    uint _clip;
    long _sent;
    volatile int _window = 256 * 1024;

    public async Task FetchAsync(Clip clip, long have, CancellationToken ct)
    {
        if (have < 0 || have > clip.Size) return;
        if (_file is null || _clip != clip.Id || have > _sent)
        {
            _file?.Dispose();
            _file = null;
            try { _file = new FileStream(clip.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.Asynchronous | FileOptions.SequentialScan); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; } // the user moved it away
            _clip = clip.Id;
            _sent = have;
            _file.Position = have;
        }
        while (_sent < clip.Size && _sent < have + _window)
        {
            var part = new byte[(int)Math.Min(ChunkSize, clip.Size - _sent)];
            int n = await _file.ReadAtLeastAsync(part, part.Length, throwOnEndOfStream: false, ct);
            if (n < part.Length) return;
            var head = new byte[12];
            BinaryPrimitives.WriteUInt32BigEndian(head, clip.Id);
            BinaryPrimitives.WriteInt64BigEndian(head.AsSpan(4), _sent);
            _sent += n;
            Enqueue(ServerMessage.Chunk, head, part, false);
        }
        if (have == clip.Size) { _file.Dispose(); _file = null; }
    }

    public void Close() => _client.Close();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _video.Dispose();
        _file?.Dispose();
        _out.Dispose(); _in.Dispose(); _up.Dispose(); _down.Dispose();
    }
}
