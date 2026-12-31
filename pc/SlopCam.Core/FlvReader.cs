using System.Buffers.Binary;

namespace SlopCam.Core;

public readonly record struct VideoFrame(bool IsKey, long PtsUs, byte[] AnnexB);

/// <summary>
/// Reads H.264 out of ffmpeg's FLV output. FLV states each frame's size up front, so a frame is
/// complete the moment its last byte arrives. Raw H.264 would hold every frame until the next one starts.
/// </summary>
public sealed class FlvReader(Stream input)
{
    static ReadOnlySpan<byte> StartCode => [0, 0, 0, 1];
    readonly byte[] _head = new byte[15];
    byte[] _parameterSets = [];
    int _lengthSize = 4;
    bool _started;

    /// <summary>SPS and PPS with start codes; empty until the stream header arrived.</summary>
    public byte[] ParameterSets => _parameterSets;

    public async Task<VideoFrame?> ReadAsync(CancellationToken ct)
    {
        if (!_started)
        {
            await input.ReadExactlyAsync(_head.AsMemory(0, 9), ct);
            if (_head[0] != 'F' || _head[1] != 'L' || _head[2] != 'V') throw new InvalidDataException("Not an FLV stream");
            _started = true;
        }
        while (true)
        {
            // Trailing size of the previous tag (4 bytes), then this tag's header (11 bytes).
            int got = await input.ReadAtLeastAsync(_head, _head.Length, throwOnEndOfStream: false, ct);
            if (got < _head.Length) return null;
            int size = _head[5] << 16 | _head[6] << 8 | _head[7];
            long dts = (uint)(_head[11] << 24 | _head[8] << 16 | _head[9] << 8 | _head[10]);
            var data = new byte[size];
            await input.ReadExactlyAsync(data, ct);
            if (_head[4] != 9 || size < 5) continue;
            if ((data[0] & 0x8F) != 7) throw new InvalidDataException("Expected H.264 video");

            if (data[1] == 0) ReadConfig(data.AsSpan(5));
            else if (data[1] == 1)
            {
                bool key = data[0] >> 4 == 1;
                int cts = (data[2] << 24 | data[3] << 16 | data[4] << 8) >> 8;
                return new VideoFrame(key, (dts + cts) * 1000, ToAnnexB(data.AsSpan(5), key));
            }
        }
    }

    void ReadConfig(ReadOnlySpan<byte> c)
    {
        using var sets = new MemoryStream();
        _lengthSize = (c[4] & 3) + 1;
        int at = 5;
        for (int kind = 0; kind < 2; kind++)
        {
            int count = kind == 0 ? c[at] & 0x1F : c[at];
            at++;
            for (int i = 0; i < count; i++)
            {
                int len = BinaryPrimitives.ReadUInt16BigEndian(c[at..]);
                sets.Write(StartCode);
                sets.Write(c.Slice(at + 2, len));
                at += 2 + len;
            }
        }
        _parameterSets = sets.ToArray();
    }

    byte[] ToAnnexB(ReadOnlySpan<byte> d, bool key)
    {
        using var au = new MemoryStream(d.Length + _parameterSets.Length + 32);
        if (key) au.Write(_parameterSets);
        for (int at = 0; at + _lengthSize <= d.Length;)
        {
            int len = 0;
            for (int i = 0; i < _lengthSize; i++) len = len << 8 | d[at++];
            if (len < 0 || at + len > d.Length) throw new InvalidDataException("Bad NAL length");
            int type = len > 0 ? d[at] & 0x1F : 0;
            if (type is not (0 or 7 or 8 or 9)) // sets are already in front; delimiters add nothing
            {
                au.Write(StartCode);
                au.Write(d.Slice(at, len));
            }
            at += len;
        }
        return au.ToArray();
    }
}
