using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace SlopCam.Core;

/// <summary>
/// Key schedule and mutual proof for a session. See docs/PROTOCOL.md. The secret from the QR code proves who is talking;
/// the one-time P-256 keys make every session's traffic unreadable even to somebody who learns that secret later.
/// </summary>
public sealed class SessionKeys
{
    public const int NonceSize = 16, PublicKeySize = 65;
    public byte[] ServerProof { get; }
    public byte[] ClientProof { get; }
    public byte[] ServerToClient { get; }
    public byte[] ClientToServer { get; }
    public byte[] UdpUp { get; }
    public byte[] UdpDown { get; }
    public uint SessionId { get; }
    /// <summary>What a phone that was just paired is known by from now on, and its own secret for the next time.</summary>
    public byte[] DeviceId { get; }
    public byte[] DeviceKey { get; }

    /// <param name="device">Who the phone says it is; all zero while it is being paired.</param>
    /// <param name="key">The secret from the code while it is being paired, and its own afterwards.</param>
    /// <param name="shared">The X coordinate of the P-256 key agreement.</param>
    public SessionKeys(byte[] device, byte[] key, byte[] serverNonce, byte[] clientNonce, byte[] serverPublic, byte[] clientPublic, byte[] shared)
    {
        byte[][] said = [device, serverNonce, clientNonce, serverPublic, clientPublic, shared];
        ClientProof = Mac(key, "client", said);
        ServerProof = Mac(key, "server", said);
        var session = Mac(key, "session", said);
        ServerToClient = Mac(session, "s2c")[..16];
        ClientToServer = Mac(session, "c2s")[..16];
        UdpUp = Mac(session, "udp-up")[..16];
        UdpDown = Mac(session, "udp-down")[..16];
        SessionId = BinaryPrimitives.ReadUInt32BigEndian(Mac(session, "id"));
        DeviceId = Mac(session, "device-id")[..16];
        DeviceKey = Mac(session, "device")[..16];
    }

    static byte[] Mac(byte[] key, string label, params byte[][] parts)
    {
        using var h = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key);
        h.AppendData(Encoding.ASCII.GetBytes(label));
        foreach (var p in parts) h.AppendData(p);
        return h.GetHashAndReset();
    }
}

/// <summary>One side's one-time key for a single connection.</summary>
public sealed class Ephemeral : IDisposable
{
    readonly ECDiffieHellman _own = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

    /// <summary>Uncompressed point: 04, X, Y.</summary>
    public byte[] Public
    {
        get { var q = _own.ExportParameters(false).Q; return [4, .. q.X!, .. q.Y!]; }
    }

    /// <summary>Throws a <see cref="CryptographicException"/> when the other side's point is not on the curve.</summary>
    public byte[] Agree(ReadOnlySpan<byte> other)
    {
        if (other.Length != SessionKeys.PublicKeySize || other[0] != 4) throw new CryptographicException("Bad public key");
        try
        {
            using var theirs = ECDiffieHellman.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = other[1..33].ToArray(), Y = other[33..].ToArray() },
            });
            return _own.DeriveRawSecretAgreement(theirs.PublicKey);
        }
        catch (PlatformNotSupportedException e) { throw new CryptographicException("Bad public key", e); } // how Windows says "not on the curve"
    }

    public void Dispose() => _own.Dispose();
}

/// <summary>One direction of the TCP channel: AES-GCM records with an implicit counter nonce.</summary>
public sealed class RecordCipher(byte[] key) : IDisposable
{
    public const int TagSize = 16;
    public const int MaxRecord = 8 * 1024 * 1024;
    readonly AesGcm _aes = new(key, TagSize);
    readonly byte[] _nonce = new byte[12];
    ulong _counter;

    /// <summary>Returns [length][ciphertext][tag], ready for the socket.</summary>
    public byte[] Seal(byte type, params ReadOnlyMemory<byte>[] parts)
    {
        int size = 1 + parts.Sum(p => p.Length);
        var plain = new byte[size];
        plain[0] = type;
        int at = 1;
        foreach (var p in parts) { p.CopyTo(plain.AsMemory(at)); at += p.Length; }

        var record = new byte[4 + size + TagSize];
        BinaryPrimitives.WriteInt32BigEndian(record, size + TagSize);
        _aes.Encrypt(NextNonce(), plain, record.AsSpan(4, size), record.AsSpan(4 + size, TagSize));
        return record;
    }

    /// <summary>Opens a record body (without the length prefix). Throws if it was tampered with.</summary>
    public byte[] Open(ReadOnlySpan<byte> body)
    {
        if (body.Length <= TagSize) throw new CryptographicException("Record too short");
        var plain = new byte[body.Length - TagSize];
        _aes.Decrypt(NextNonce(), body[..^TagSize], body[^TagSize..], plain);
        return plain;
    }

    byte[] NextNonce()
    {
        BinaryPrimitives.WriteUInt64BigEndian(_nonce.AsSpan(4), _counter++);
        return _nonce;
    }

    public void Dispose() => _aes.Dispose();
}

public enum UdpKind : byte { Control = 1, Report = 2, Video = 3, Echo = 4, Track = 5 }

/// <summary>
/// One direction of the UDP channel: 'S' 'C' kind session sequence, then the sealed content. The sequence number doubles
/// as the nonce and each direction has its own key, so a nonce never repeats.
/// </summary>
public sealed class UdpCipher(byte[] key, uint session) : IDisposable
{
    public const int HeaderSize = 11, Overhead = HeaderSize + RecordCipher.TagSize;
    readonly AesGcm _aes = new(key, RecordCipher.TagSize);
    uint _next;

    /// <summary>The number the next packet will carry. Only one thread may seal.</summary>
    public uint Next => _next;

    public byte[] Seal(UdpKind kind, ReadOnlySpan<byte> content)
    {
        if (_next == uint.MaxValue) throw new CryptographicException("Sequence numbers used up"); // after about two weeks
        var packet = new byte[Overhead + content.Length];
        packet[0] = (byte)'S'; packet[1] = (byte)'C'; packet[2] = (byte)kind;
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(3), session);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(7), _next);
        Span<byte> nonce = stackalloc byte[12];
        Nonce(nonce, _next++);
        _aes.Encrypt(nonce, content, packet.AsSpan(HeaderSize, content.Length), packet.AsSpan(HeaderSize + content.Length), packet.AsSpan(0, HeaderSize));
        return packet;
    }

    /// <summary>Checks and opens a packet. Says nothing about whether it was seen before.</summary>
    public bool TryOpen(ReadOnlySpan<byte> packet, out UdpKind kind, out uint seq, out byte[] content)
    {
        (kind, seq, content) = (0, 0, []);
        int size = packet.Length - Overhead;
        if (size < 0 || packet[0] != 'S' || packet[1] != 'C' || BinaryPrimitives.ReadUInt32BigEndian(packet[3..]) != session) return false;
        seq = BinaryPrimitives.ReadUInt32BigEndian(packet[7..]);
        Span<byte> nonce = stackalloc byte[12];
        Nonce(nonce, seq);
        var plain = new byte[size];
        try { _aes.Decrypt(nonce, packet.Slice(HeaderSize, size), packet[(HeaderSize + size)..], plain, packet[..HeaderSize]); }
        catch (CryptographicException) { return false; }
        kind = (UdpKind)packet[2];
        content = plain;
        return true;
    }

    static void Nonce(Span<byte> n, uint seq)
    {
        BinaryPrimitives.WriteUInt32BigEndian(n, 1);
        BinaryPrimitives.WriteUInt64BigEndian(n[4..], seq);
    }

    public void Dispose() => _aes.Dispose();
}
