using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace SlopCam.Core;

/// <summary>What the phone says about the video it gets, about twenty times a second.</summary>
/// <param name="Clock">The phone's own clock, sent back unchanged so that it can tell the round trip.</param>
/// <param name="QueueMs">How much longer packets are under way now than at best: the length of the queue in the router.</param>
/// <param name="NeedKey">A picture is lost for good; only a fresh start helps.</param>
/// <param name="Missing">Packets that never came.</param>
public readonly record struct LinkReport(uint Clock, ushort Received, ushort Lost, ushort QueueMs, bool NeedKey, uint[] Missing)
{
    public const int MaxMissing = 64;

    public byte[] Bytes()
    {
        var b = new byte[12 + 4 * Missing.Length];
        BinaryPrimitives.WriteUInt32BigEndian(b, Clock);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(4), Received);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(6), Lost);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(8), QueueMs);
        b[10] = NeedKey ? (byte)1 : (byte)0;
        b[11] = (byte)Missing.Length;
        for (int i = 0; i < Missing.Length; i++) BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(12 + 4 * i), Missing[i]);
        return b;
    }

    public static bool TryRead(ReadOnlySpan<byte> b, out LinkReport r)
    {
        r = default;
        if (b.Length < 12 || b[11] > MaxMissing || b.Length != 12 + 4 * b[11]) return false;
        var missing = new uint[b[11]];
        for (int i = 0; i < missing.Length; i++) missing[i] = BinaryPrimitives.ReadUInt32BigEndian(b[(12 + 4 * i)..]);
        r = new(BinaryPrimitives.ReadUInt32BigEndian(b), BinaryPrimitives.ReadUInt16BigEndian(b[4..]), BinaryPrimitives.ReadUInt16BigEndian(b[6..]),
            BinaryPrimitives.ReadUInt16BigEndian(b[8..]), b[10] == 1, missing);
        return true;
    }
}

/// <summary>
/// Sends the video as many small UDP packets. On Wi-Fi a lost packet then costs only itself: it is asked for and sent
/// again while the rest keeps flowing. Over TCP everything behind it would have to wait.
/// </summary>
public sealed class VideoLink : IDisposable
{
    public const int Payload = 1180, HeaderSize = 25;
    const int Remembered = 4096;           // packets; about a second at full speed
    const double WorthResending = 0.7;     // seconds; a fresh start takes longer than that

    readonly UdpCipher _cipher;
    readonly Action<byte[]> _send;
    readonly BlockingCollection<(VideoFrame Picture, ushort W, ushort H)> _frames = [];
    readonly (byte[]? Packet, long At, int Times)[] _sent = new (byte[]?, long, int)[Remembered];
    readonly object _gate = new();
    readonly Thread _thread;
    uint _frame;

    /// <summary>The bitrate in use, for pacing.</summary>
    public int Mbps { get; set; } = 10;
    public int Fps { get; set; } = 60;
    public long Resent { get; private set; }

    public VideoLink(UdpCipher cipher, Action<byte[]> send)
    {
        (_cipher, _send) = (cipher, send);
        _thread = new Thread(Run) { IsBackground = true, Name = "video-out", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    /// <returns>False if the sender cannot keep up; the stream then needs a fresh start.</returns>
    public bool Send(VideoFrame f, int width, int height)
    {
        if (_frames.IsAddingCompleted) return true;
        if (_frames.Count > 12) { while (_frames.TryTake(out _)) { } return false; }
        try { _frames.Add((f, (ushort)width, (ushort)height)); } catch (InvalidOperationException) { }
        return true;
    }

    public void Echo(uint clock)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, clock);
        lock (_gate) _send(_cipher.Seal(UdpKind.Echo, b));
    }

    /// <summary>Tells where the thing is that the camera follows. The next one says the same, so a lost one is no loss.</summary>
    public void Tell(byte[] mark) { lock (_gate) _send(_cipher.Seal(UdpKind.Track, mark)); }

    /// <summary>Sends packets again that got lost. The very same bytes, so no nonce is used for two different contents.</summary>
    public void Resend(uint[] missing)
    {
        long now = Stopwatch.GetTimestamp();
        lock (_gate)
            foreach (uint seq in missing)
            {
                ref var s = ref _sent[seq % Remembered];
                if (s.Packet is null || BinaryPrimitives.ReadUInt32BigEndian(s.Packet.AsSpan(7)) != seq || s.Times >= 6) continue;
                if ((now - s.At) / (double)Stopwatch.Frequency > WorthResending) continue;
                s.Times++;
                Resent++;
                _send(s.Packet);
            }
    }

    void Run()
    {
        var plain = new byte[HeaderSize + Payload];
        foreach (var (f, width, height) in _frames.GetConsumingEnumerable())
        {
            int count = (f.AnnexB.Length + Payload - 1) / Payload;
            if (count > ushort.MaxValue) continue;
            // A burst would overflow the router's queue, so a picture is spread over part of the time until the next one.
            double perSecond = Math.Max(Mbps * 1e6 / 8 * 2.5, f.AnnexB.Length * Fps / 0.6) / (Payload + UdpCipher.Overhead);
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < count; i++)
            {
                var part = f.AnnexB.AsSpan(i * Payload, Math.Min(Payload, f.AnnexB.Length - i * Payload));
                BinaryPrimitives.WriteUInt32BigEndian(plain, _frame);
                BinaryPrimitives.WriteUInt16BigEndian(plain.AsSpan(4), (ushort)i);
                BinaryPrimitives.WriteUInt16BigEndian(plain.AsSpan(6), (ushort)count);
                plain[8] = f.IsKey ? (byte)1 : (byte)0;
                BinaryPrimitives.WriteInt64BigEndian(plain.AsSpan(9), f.PtsUs);
                BinaryPrimitives.WriteUInt32BigEndian(plain.AsSpan(17), (uint)(Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency));
                BinaryPrimitives.WriteUInt16BigEndian(plain.AsSpan(21), width);
                BinaryPrimitives.WriteUInt16BigEndian(plain.AsSpan(23), height);
                part.CopyTo(plain.AsSpan(HeaderSize));
                lock (_gate)
                {
                    uint seq = _cipher.Next;
                    var packet = _cipher.Seal(UdpKind.Video, plain.AsSpan(0, HeaderSize + part.Length));
                    _sent[seq % Remembered] = (packet, Stopwatch.GetTimestamp(), 0);
                    _send(packet);
                }
                if (i % 6 != 5) continue;
                double due = (i + 1) / perSecond, passed = Stopwatch.GetElapsedTime(start).TotalSeconds;
                if (due - passed > 0.0005) Thread.Sleep(TimeSpan.FromSeconds(Math.Min(due - passed, 0.02)));
            }
            _frame++;
        }
    }

    public void Dispose()
    {
        _frames.CompleteAdding();
        _thread.Join(500);
    }
}
