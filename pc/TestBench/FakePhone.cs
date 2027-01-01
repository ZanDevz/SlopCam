using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using SlopCam.Core;

namespace TestBench;

/// <summary>A minimal phone: enough of the protocol to test the server without a device.</summary>
public sealed class FakePhone : IDisposable
{
    readonly TcpClient _tcp = new() { NoDelay = true };
    readonly UdpClient _udp = new();
    RecordCipher _in = null!, _out = null!;
    UdpCipher _up = null!, _down = null!;
    readonly object _gate = new();
    readonly Dictionary<uint, (int Left, byte[][] Parts, bool Key, long Pts)> _parts = [];
    readonly SortedDictionary<uint, (double Since, double Asked, int Times)> _missing = [];
    readonly object _link = new();
    int _received, _lost;
    uint _highest;
    uint _nextFrame;
    bool _needKey = true, _any;
    double _fastest = double.MaxValue, _queue;
    public int Repaired { get; private set; }
    public int GivenUp { get; private set; }

    public List<(double At, bool Key, long Pts, byte[] Data)> Frames { get; } = [];
    public (int W, int H)? Config { get; private set; }
    public string Status { get; private set; } = "";
    public List<string> ClipNews { get; } = [];
    public MemoryStream File { get; } = new();
    /// <summary>Where the PC says that the thing it follows is; the first byte is 1 when it sees it.</summary>
    public List<byte[]> Marks { get; } = [];
    public double? PingMs { get; private set; }

    double _reported;
    static double NowMs => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;

    /// <summary>What this phone is known by, once it has been paired.</summary>
    public (byte[] Id, byte[] Key)? Known { get; set; }
    /// <summary>What it calls itself.</summary>
    public string Name { get; set; } = "Fake phone";

    public async Task<bool> ConnectAsync(int port, byte[] pairingKey)
    {
        await _tcp.ConnectAsync("127.0.0.1", port);
        _udp.Connect("127.0.0.1", port);
        var s = _tcp.GetStream();
        var hello = new byte[5 + 16 + 65];
        await s.ReadExactlyAsync(hello);
        if (Encoding.ASCII.GetString(hello, 0, 4) != "SLOP" || hello[4] != CamServer.Version) return false;
        using var own = new Ephemeral();
        byte[] nonce = RandomNumberGenerator.GetBytes(16), serverNonce = hello[5..21], serverPublic = hello[21..], mine = own.Public;
        var (id, key) = Known ?? (new byte[16], pairingKey);
        var keys = new SessionKeys(id, key, serverNonce, nonce, serverPublic, mine, own.Agree(serverPublic));
        await s.WriteAsync((byte[])[.. id, .. nonce, .. mine, .. keys.ClientProof]);
        var answer = new byte[33];
        await s.ReadExactlyAsync(answer);
        if (answer[0] != 1 || !CryptographicOperations.FixedTimeEquals(answer.AsSpan(1), keys.ServerProof)) return false;
        (_in, _out) = (new(keys.ServerToClient), new(keys.ClientToServer));
        (_up, _down) = (new(keys.UdpUp, keys.SessionId), new(keys.UdpDown, keys.SessionId));
        Known ??= (keys.DeviceId, keys.DeviceKey);
        await SendAsync(ClientMessage.Device, Encoding.UTF8.GetBytes($$"""{"name":"{{Name}}","system":"Android 15"}"""));
        _ = Task.Run(UdpLoop);
        _ = Task.Run(async () => { try { while (true) { await SendAsync(ClientMessage.Alive); await Task.Delay(1000); } } catch (Exception e) when (e is ObjectDisposedException or IOException or InvalidOperationException) { } });
        _ = Task.Run(async () => { try { while (true) { Report(); await Task.Delay(15); } } catch (Exception e) when (e is ObjectDisposedException or SocketException) { } });
        return true;
    }

    void Report()
    {
        LinkReport r;
        lock (_link)
        {
            double now = NowMs;
            var ask = new List<uint>();
            foreach (var (seq, m) in _missing.ToArray())
            {
                if (now - m.Since > 250) { _missing.Remove(seq); GivenUp++; continue; }
                if (now - m.Since < 6 || now - m.Asked < Math.Max(25, (PingMs ?? 20) * 1.3) * (1 << Math.Max(0, m.Times - 1)) || ask.Count == LinkReport.MaxMissing) continue;
                if (m.Times == 0) _lost++; // not merely overtaken by another packet
                ask.Add(seq); _missing[seq] = (m.Since, now, m.Times + 1);
            }
            if (ask.Count == 0 && now - _reported < 45) return;
            _reported = now;
            r = new LinkReport((uint)now, (ushort)_received, (ushort)_lost, (ushort)Math.Clamp(_queue, 0, 60000), _needKey && _any, [.. ask]);
            _received = _lost = 0;
        }
        Send(UdpKind.Report, r.Bytes());
    }

    async Task UdpLoop()
    {
        try
        {
            while (true)
            {
                var p = await _udp.ReceiveAsync();
                if (!_down.TryOpen(p.Buffer, out var kind, out uint seq, out var c)) continue;
                bool again;
                lock (_link)
                {
                    _received++;
                    again = _missing.Remove(seq);
                    if (again) Repaired++;
                    else if (kind == UdpKind.Video)
                    {
                        double under = NowMs - BinaryPrimitives.ReadUInt32BigEndian(c.AsSpan(17));
                        _fastest = Math.Min(_fastest + 0.0005, under); _queue += (under - _fastest - _queue) * 0.1;
                    }
                    if (!_any) { _any = true; _highest = seq; }
                    for (uint i2 = _highest + 1; i2 < seq; i2++) _missing[i2] = (NowMs, 0, 0);
                    _highest = Math.Max(_highest, seq);
                }
                if (kind == UdpKind.Echo) { PingMs = NowMs - BinaryPrimitives.ReadUInt32BigEndian(c); continue; }
                if (kind == UdpKind.Track) { lock (Marks) Marks.Add(c); continue; }
                if (kind != UdpKind.Video) continue;
                uint frame = BinaryPrimitives.ReadUInt32BigEndian(c);
                int i = BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(4)), n = BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(6));
                if (!_parts.TryGetValue(frame, out var f)) f = (n, new byte[n][], c[8] == 1, BinaryPrimitives.ReadInt64BigEndian(c.AsSpan(9)));
                if (f.Parts[i] != null) continue;
                Config = (BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(21)), BinaryPrimitives.ReadUInt16BigEndian(c.AsSpan(23)));
                f.Parts[i] = c[VideoLink.HeaderSize..];
                f.Left--;
                _parts[frame] = f;
                if (f.Left > 0) continue;
                _whole[frame] = f; _parts.Remove(frame);
                Play();
            }
        }
        catch (Exception e) when (e is ObjectDisposedException or SocketException) { }
    }

    readonly SortedDictionary<uint, (int Left, byte[][] Parts, bool Key, long Pts)> _whole = [];

    /// <summary>Pictures build on each other, so they are shown in order; a hole is only skipped at a key frame.</summary>
    void Play()
    {
        while (_whole.Count > 0)
        {
            var (n, f) = _whole.First();
            if (n < _nextFrame) { _whole.Remove(n); continue; }
            if (n != _nextFrame || _needKey)
            {
                var key = _whole.FirstOrDefault(x => x.Value.Key && x.Key >= _nextFrame);
                if (key.Value.Parts is null) { if (_whole.Count > 14) { _needKey = true; _whole.Clear(); } return; }
                foreach (var old in _whole.Keys.Where(k => k < key.Key).ToArray()) _whole.Remove(old);
                (n, f) = (key.Key, key.Value);
            }
            _whole.Remove(n);
            (_nextFrame, _needKey) = (n + 1, false);
            lock (Frames) Frames.Add((NowMs, f.Key, f.Pts, [.. f.Parts.SelectMany(x => x)]));
        }
    }

    public async Task ReadLoop()
    {
        var s = _tcp.GetStream();
        var head = new byte[4];
        try
        {
            while (true)
            {
                await s.ReadExactlyAsync(head);
                var body = new byte[BinaryPrimitives.ReadInt32BigEndian(head)];
                await s.ReadExactlyAsync(body);
                var m = _in.Open(body);
                switch ((ServerMessage)m[0])
                {
                    case ServerMessage.VideoFrame:
                        lock (Frames) Frames.Add((NowMs, m[1] == 1, BinaryPrimitives.ReadInt64BigEndian(m.AsSpan(2)), m[14..]));
                        break;
                    case ServerMessage.Status: Status = Encoding.UTF8.GetString(m, 1, m.Length - 1); break;
                    case ServerMessage.Clip: lock (ClipNews) ClipNews.Add(Encoding.UTF8.GetString(m, 1, m.Length - 1)); break;
                    case ServerMessage.Chunk:
                        File.Position = BinaryPrimitives.ReadInt64BigEndian(m.AsSpan(5));
                        File.Write(m.AsSpan(13));
                        await FetchAsync(BinaryPrimitives.ReadUInt32BigEndian(m.AsSpan(1)), File.Length);
                        break;
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
    }

    public Task SendAsync(ClientMessage type, params byte[] payload) { lock (_gate) return _tcp.GetStream().WriteAsync(_out.Seal((byte)type, payload)).AsTask(); }

    public Task FetchAsync(uint id, long have)
    {
        var b = new byte[12];
        BinaryPrimitives.WriteUInt32BigEndian(b, id);
        BinaryPrimitives.WriteInt64BigEndian(b.AsSpan(4), have);
        return SendAsync(ClientMessage.Fetch, b);
    }

    public byte[] Seal(UdpKind kind, byte[] content) { lock (_gate) return _up.Seal(kind, content); }
    void Send(UdpKind kind, byte[] content) => SendRaw(Seal(kind, content));
    public void Control(in ControlState s) => Send(UdpKind.Control, s.Bytes());
    public void SendRaw(byte[] packet) => _udp.Send(packet);
    public void Dispose() { _tcp.Dispose(); _udp.Dispose(); }
}
