using System.Security.Cryptography;
using SlopCam.Core;
using Xunit;

namespace SlopCam.Tests;

public class ProtocolTests
{
    static readonly byte[] Pairing = Convert.FromHexString("000102030405060708090a0b0c0d0e0f");
    static byte[] Many(byte b, int n) => Enumerable.Repeat(b, n).ToArray();
    static SessionKeys Keys() => new(Many(0x66, 16), Pairing, Many(0x11, 16), Many(0x22, 16), Many(0x33, 65), Many(0x44, 65), Many(0x55, 32));

    // The expected values come from a separate Node.js implementation; the Android tests check the same ones.
    [Fact]
    public void Matches_the_reference_vectors()
    {
        var keys = Keys();
        Assert.Equal("0a2805ed30cebd8e68adcfca09c06c3aa181b7bc31d2a8b7a39c70d43240fd3d", Convert.ToHexStringLower(keys.ClientProof));
        Assert.Equal("4a357a930ca67711455db25c4e1ac00bbf402161246a4989982280790aef91a9", Convert.ToHexStringLower(keys.ServerProof));
        Assert.Equal("2a73ae3953b82327ee96bca8997b9a51", Convert.ToHexStringLower(keys.DeviceId));
        Assert.Equal("51c8bd4676c51b067fabbc00796579ba", Convert.ToHexStringLower(keys.DeviceKey));
        using var udp = new UdpCipher(keys.UdpUp, keys.SessionId);
        Assert.True(udp.TryOpen(Convert.FromHexString("534301bf991575000000059d9d65828679bbedcf9d4a3a84c957f9bf5f67159e22b81e54d8888dd20dbfe856bd0ed5b7a08c982eff74926a03918930283b0bb0c6153c0196f7655d7b90d73ebad453a2783492852d54"), out var kind, out uint seq, out var content));
        Assert.Equal((UdpKind.Control, 5u), (kind, seq));
        Assert.True(ControlState.TryRead(content, out var s));
        Assert.Equal(new ControlState(3, ControlFlags.Aim | ControlFlags.Walk | ControlFlags.HoldRight, 12.5f, -7.25f, -20, 0.5f, -1, 0, 3, 0.01f, -0.02f, 0.03f, 0.25f, 1.5f, -0.25f, 2.75f), s);
        Assert.Equal(content, s.Bytes());
        Assert.True(udp.TryOpen(Convert.FromHexString("534302bf99157500000006dc80a67729ee020729b4d170964e09605188a85fc96c050917bc039a5b4129d95d0e0a27"), out kind, out seq, out content));
        Assert.True(LinkReport.TryRead(content, out var r));
        Assert.Equal((12345678u, (ushort)200, (ushort)5, (ushort)17, true), (r.Clock, r.Received, r.Lost, r.QueueMs, r.NeedKey));
        Assert.Equal([7u, 9u], r.Missing);
        using var down = new UdpCipher(keys.UdpDown, keys.SessionId);
        Assert.True(down.TryOpen(Convert.FromHexString("534305bf991575000000096eac89b0237983bf33d1762fcbaab49d5b9e32f88f76a87cb1dea90c6afbbd9109"), out kind, out seq, out content));
        Assert.Equal((UdpKind.Track, 9u), (kind, seq));
        Assert.Equal(content, ObjectFollower.Mark(false, new Spot(25, 125, 10, 40), 100, 200));
        using var records = new RecordCipher(keys.ClientToServer);
        records.Seal(2);
        Assert.Equal("000000132f556011e617cd79301a99b0af0baec2b387fc", Convert.ToHexStringLower(records.Seal(2, new byte[] { 0xAA, 0xBB })));
    }

    [Fact]
    public void Udp_rejects_forgeries_and_nonsense()
    {
        var keys = Keys();
        using var a = new UdpCipher(keys.UdpUp, keys.SessionId);
        using var b = new UdpCipher(keys.UdpUp, keys.SessionId);
        var good = a.Seal(UdpKind.Control, new ControlState().Bytes());
        for (int i = 0; i < good.Length; i++)
        {
            var bad = good.ToArray();
            bad[i] ^= 0x40;
            Assert.False(b.TryOpen(bad, out _, out _, out _));
        }
        Assert.False(b.TryOpen([], out _, out _, out _));
        Assert.True(b.TryOpen(good, out _, out _, out _));
        using var otherWay = new UdpCipher(keys.UdpDown, keys.SessionId);
        Assert.False(otherWay.TryOpen(good, out _, out _, out _)); // a packet cannot be sent back to where it came from
        Assert.False(ControlState.TryRead(new ControlState { Yaw = float.NaN }.Bytes(), out _));
        Assert.False(ControlState.TryRead(new byte[30], out _));
        Assert.False(LinkReport.TryRead(new byte[11], out _));
        Assert.False(LinkReport.TryRead([.. new byte[11], 200], out _)); // promises more than it holds
    }

    [Fact]
    public void One_time_keys_agree_and_bad_points_are_refused()
    {
        using var a = new Ephemeral();
        using var b = new Ephemeral();
        Assert.Equal(a.Agree(b.Public), b.Agree(a.Public));
        var bad = b.Public;
        bad[40] ^= 1; // not on the curve any more
        Assert.ThrowsAny<CryptographicException>(() => a.Agree(bad));
        Assert.ThrowsAny<CryptographicException>(() => a.Agree(new byte[65]));
    }

    [Theory]
    [InlineData("192.168.1.7", true)]
    [InlineData("10.2.3.4", true)]
    [InlineData("172.31.0.1", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("192.169.1.1", false)]
    public void Only_the_own_network_may_connect(string address, bool allowed) => Assert.Equal(allowed, CamServer.IsLocal(System.Net.IPAddress.Parse(address)));

    [Fact]
    public void Records_open_once_and_in_order()
    {
        using var a = new RecordCipher(Keys().ServerToClient);
        using var b = new RecordCipher(Keys().ServerToClient);
        var first = a.Seal(1, new byte[] { 1, 2 });
        Assert.Equal(new byte[] { 1, 1, 2 }, b.Open(first.AsSpan(4)));
        Assert.Throws<AuthenticationTagMismatchException>(() => b.Open(first.AsSpan(4)));
    }
}

public class MapperTests
{
    sealed class Sink : IInputSink
    {
        public int X, Y, Units; public bool Right; public readonly HashSet<Key> Down = []; public readonly List<string> Log = [];
        public void MoveMouse(int dx, int dy) { X += dx; Y += dy; Log.Add("move"); }
        public void Wheel(int n) => Units += n;
        public void RightButton(bool d) { Right = d; Log.Add(d ? "right" : "release"); }
        public void Key(Key k, bool d) { Assert.True(d ? Down.Add(k) : Down.Remove(k)); Log.Add((d ? "+" : "-") + k); }
    }
    readonly Sink _sink = new();
    readonly InputMapper _map;
    static readonly ControlState Aim = new() { Epoch = 1, Flags = ControlFlags.Aim | ControlFlags.HoldRight };
    public MapperTests() => _map = new InputMapper(_sink) { Traits = new(TiltRate: 90) }; // keeps its view as wide as it is asked to

    [Fact]
    public void Small_turns_add_up_without_rounding_loss()
    {
        _map.Apply(Aim);
        for (int i = 1; i <= 10000; i++) { _map.Apply(Aim with { Yaw = i * 0.036f }); _map.Glide(0.002); }
        Settle();
        Assert.InRange(_sink.X, 961, 962); // 360 degrees * 2.67
        Assert.Equal("right", _sink.Log[0]);
    }

    [Fact]
    public void First_packet_reconnect_and_glitches_never_jump()
    {
        _map.Apply(Aim with { Yaw = 500 });
        _map.Apply(Aim with { Epoch = 2, Yaw = -500 });
        _map.Apply(Aim with { Epoch = 2, Yaw = 500 });
        _map.ReleaseAll();
        _map.Apply(Aim with { Epoch = 2, Yaw = 50 });
        Settle();
        Assert.Equal(0, _sink.X);
    }

    void Settle() { for (int i = 0; i < 200; i++) _map.Glide(0.008); }
    /// <summary>Waits until the camera has been to the ground and back, as it does whenever a freecam starts.</summary>
    void Start() { _map.Apply(Aim); Settle(); Settle(); Assert.True(_map.KnowsPitch); (_sink.X, _sink.Y) = (0, 0); }

    /// <summary>The spring inside Roblox's freecam, fed the way a 60 fps game feeds it.</summary>
    static double[] ThroughFreecam(double[] mousePerFrame, double fps = 60)
    {
        double at = 0, speed = 0, target = 0, f = 2 * Math.PI, dt = 1 / fps;
        return [.. mousePerFrame.Select(m =>
        {
            target += m;
            double off = target - at, decay = Math.Exp(-f * dt);
            (at, speed) = (target + (speed * dt - off * (f * dt + 1)) * decay, (f * dt * (off * f - speed) + speed) * decay);
            return at;
        })];
    }

    /// <summary>Roblox's freecam adds up mouse times frame time, for turning as well as for zooming.</summary>
    [Theory]
    [InlineData(30)]
    [InlineData(94)]
    [InlineData(160)]
    [InlineData(240)]
    public void Turns_and_zooms_the_same_at_any_frame_rate(double fps)
    {
        double yaw = 0, pitch = 0, effort = 0;
        void Run(ControlState to, int steps, double rate)
        {
            _map.Fps = rate;
            for (int i = 1; i <= steps; i++)
            {
                var (x, y, w) = (_sink.X, _sink.Y, _sink.Units);
                _map.Apply(to with { Yaw = to.Yaw * i / steps, Pitch = to.Pitch * i / steps, Zoom = to.Zoom });
                _map.Glide(0.008);
                yaw += (_sink.X - x) / 2.67 * 60 / rate; pitch -= (_sink.Y - y) / 2.67 * 0.75 * 60 / rate; effort += (_sink.Units - w) / 120.0 * 2.5 * 60 / rate;
            }
        }
        Start();
        Run(Aim with { Yaw = 90, Pitch = -20 }, 125, fps);
        for (int i = 0; i < 200; i++) { int x = _sink.X, y = _sink.Y; _map.Glide(0.008); yaw += (_sink.X - x) / 2.67 * 60 / fps; pitch -= (_sink.Y - y) / 2.67 * 0.75 * 60 / fps; }
        Assert.InRange(yaw, 89.5, 90.5);
        Assert.InRange(pitch, -20.5, -19.5);
        // Zoom in, then out again after the game became faster: back where it began.
        Run(Aim with { Zoom = 1 }, 20, fps);
        Assert.InRange(effort, Tuning.Effort(Tuning.FovAt(1)) - 0.1, Tuning.Effort(Tuning.FovAt(1)) + 0.1);
        Run(Aim, 20, 120);
        Assert.InRange(effort, -0.1, 0.1);
    }

    [Fact]
    public void Knows_when_the_view_moves()
    {
        Start();
        void Turn(double degreesPerSecond) { for (int i = 1; i <= 60; i++) { _yaw += degreesPerSecond / 125; _map.Apply(Aim with { Yaw = (float)_yaw }); _map.Glide(0.008); } }
        Turn(2); // a hand that tries to hold still
        Assert.False(_map.Moving);
        Turn(40);
        Assert.True(_map.Moving);
        Turn(0);
        Assert.False(_map.Moving);
        for (int i = 0; i < 3; i++) _map.Apply(Aim with { Yaw = (float)_yaw, MoveY = 1 });
        Assert.True(_map.Moving);
        _map.ReleaseAll();
        Assert.False(_map.Moving);
    }
    double _yaw;

    [Theory]
    [InlineData(160, 0)]
    [InlineData(94, 0.004)]
    [InlineData(12, 0)]
    public void Counts_the_pictures_of_a_game(double fps, double jitter)
    {
        var r = new Random(3);
        var times = Enumerable.Range(0, (int)fps).Select(i => i / fps + r.NextDouble() * jitter).ToArray();
        Assert.InRange(FrameMeter.RateOf(times)!.Value, fps * 0.96, fps * 1.04);
        if (fps < 50) return;
        var hiccup = times.Select(t => t > times[^20] ? t + 0.25 : t).ToArray();
        Assert.InRange(FrameMeter.RateOf(hiccup)!.Value, fps * 0.9, fps * 1.1);
    }

    [Fact]
    public void Too_few_pictures_tell_nothing() => Assert.Null(FrameMeter.RateOf([0, 0.1]));

    [Fact]
    public void The_freecam_keeps_up_with_the_phone()
    {
        // Half a second at 90 degrees per second, then stop dead.
        const int frames = 90;
        double Turned(double i) => Math.Min(i / 60.0, 0.5) * 90;
        double Worst(bool lead)
        {
            var sink = new Sink();
            var map = new InputMapper(sink) { Traits = new(TiltRate: 90), Tuning = new(LagSeconds: lead ? 2 / (2 * Math.PI) : 0) };
            map.Apply(Aim);
            var mouse = new double[frames];
            for (int i = 0; i < frames; i++)
            {
                int before = sink.X;
                for (int part = 1; part <= 8; part++)
                {
                    if (part % 4 == 1) map.Apply(Aim with { Yaw = (float)Turned(i + (part + 3) / 8.0) });
                    map.Glide(1 / 480.0);
                }
                mouse[i] = (sink.X - before) / map.Tuning.CountsPerDegree;
            }
            return ThroughFreecam(mouse).Select((y, i) => Math.Abs(y - Turned(i + 1))).Max();
        }
        Assert.InRange(Worst(false), 20, 45);
        Assert.InRange(Worst(true), 0, 16);
    }

    [Fact]
    public void The_wheel_of_the_PC_moves_the_zoom_the_phone_shows()
    {
        _map.Apply(Aim);
        for (int i = 0; i < 3; i++) _map.Apply(Aim with { Zoom = 1 });
        int sent = _sink.Units;
        _map.WheelTurned(240); // the game did this by itself
        Assert.InRange(_map.ZoomShift, 0.1, 1);
        _map.Apply(Aim with { Zoom = 1 });
        Assert.InRange(_sink.Units - sent, -1, 1); // and the phone does not scroll it back
        _map.WheelTurned(-240);
        Assert.InRange(_map.ZoomShift, -0.001, 0.001);
        // Back to 1x from wherever the wheel went.
        _map.WheelTurned(360);
        for (int i = 0; i < 4; i++) _map.Apply(Aim with { Zoom = -(float)_map.ZoomShift });
        Assert.InRange(_sink.Units + 360, -2, 2);
    }

    [Fact]
    public void Never_shakes_the_mouse_to_and_fro()
    {
        // Looking up and down once a second, with the small tremor of a hand and packets that come unevenly.
        var r = new Random(5);
        Start();
        double sent = 0, needed = 0, before = 0;
        for (int i = 1; i <= 1000; i++)
        {
            double t = (i + r.NextDouble() - 0.5) * 0.008, pitch = 12 * Math.Sin(2 * Math.PI * t) + 0.05 * Math.Sin(2 * Math.PI * 9 * t);
            needed += Math.Abs(pitch - before) * 2.67 * 4 / 3; before = pitch;
            int y = _sink.Y;
            _map.Apply(Aim with { Pitch = (float)pitch });
            _map.Glide(0.008);
            sent += Math.Abs(_sink.Y - y);
        }
        Assert.InRange(sent / needed, 0.8, 2.5);
    }

    [Fact]
    public void A_freecam_that_counts_per_second_needs_no_correction()
    {
        _map.Tuning = new(PerPicture: false);
        _map.Fps = 160;
        _map.Apply(Aim);
        _map.Apply(Aim with { Yaw = 100 });
        Settle();
        Assert.InRange(_sink.X, 266, 268);
    }

    [Fact]
    public void Letting_go_waits_for_the_last_bit_of_movement()
    {
        Start();
        _map.Apply(Aim with { Yaw = 30 });
        _map.Apply(Aim with { Yaw = 30, Flags = 0 });
        _map.Glide(0.008);
        Assert.True(_sink.Right);
        Settle();
        Assert.False(_sink.Right);
        Assert.InRange(_sink.X, 80, 81);
    }

    [Fact]
    public void A_packet_is_sent_again_as_long_as_that_beats_a_fresh_start()
    {
        using var cipher = new UdpCipher(new byte[16], 7);
        var sent = new System.Collections.Concurrent.ConcurrentQueue<byte[]>();
        using var link = new VideoLink(cipher, sent.Enqueue);
        link.Send(new VideoFrame(true, 0, new byte[500]), 608, 1080);
        Assert.True(SpinWait.SpinUntil(() => sent.Count == 1, 2000));
        uint seq = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(sent.First().AsSpan(7));
        Thread.Sleep(400);
        link.Resend([seq]);
        Assert.Equal(2, sent.Count);
        Assert.Equal(sent.First(), sent.Last());
        Thread.Sleep(500);
        link.Resend([seq]);
        Assert.Equal(2, sent.Count);
    }

    [Fact]
    public void Zoom_made_while_the_connection_was_gone_still_arrives()
    {
        _map.Apply(Aim); _map.Apply(Aim);
        _map.ReleaseAll();
        for (int i = 0; i < 3; i++) _map.Apply(Aim with { Zoom = 1 });
        Assert.InRange(_sink.Units, 1200, 2400);
        _map.FreshFreecam(); // a new freecam starts at its normal view
        int before = _sink.Units;
        for (int i = 0; i < 3; i++) _map.Apply(Aim with { Epoch = 2 });
        Assert.Equal(before, _sink.Units);
    }

    [Fact]
    public void Zooming_in_and_out_again_scrolls_back_exactly()
    {
        _map.Apply(Aim);
        for (int i = 1; i <= 50; i++) _map.Apply(Aim with { Zoom = i / 50f });
        Assert.InRange(_sink.Units, 1200, 2400);
        Assert.InRange(Tuning.FovAt(1), 38, 39);
        for (int i = 0; i < 3; i++) _map.Apply(Aim);
        Assert.Equal(0, _sink.Units);
    }

    [Theory]
    [InlineData(0.03f, 0)]
    [InlineData(0.25f, 25)]
    [InlineData(-0.6f, 60)]
    [InlineData(1f, 100)]
    public void Stick_deflection_becomes_key_time(float stick, int percent)
    {
        _map.Apply(Aim with { MoveX = stick });
        int held = 0;
        for (int i = 0; i < 400; i++)
        {
            _map.Tick();
            if (_sink.Down.Contains(stick > 0 ? Key.D : Key.A)) held++;
            Assert.DoesNotContain(stick > 0 ? Key.A : Key.D, _sink.Down);
        }
        Assert.InRange(held / 4, percent - 2, percent + 2);
    }

    [Fact]
    public void Release_lets_go_of_everything()
    {
        _map.Apply(Aim with { MoveX = 1, MoveY = 1, MoveZ = -1 });
        _map.Tick();
        Assert.Equal(3, _sink.Down.Count);
        _map.ReleaseAll();
        Assert.Empty(_sink.Down);
        Assert.False(_sink.Right);
    }
}

public class FlvTests
{
    static byte[] Tag(byte[] data) => [0, 0, 0, 0, 9, (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length, 0, 0, 40, 0, 0, 0, 0, .. data];

    [Fact]
    public async Task Turns_flv_into_start_code_frames()
    {
        byte[] config = [0x17, 0, 0, 0, 0, 1, 100, 0, 31, 0xFF, 0xE1, 0, 2, 0x67, 9, 1, 0, 1, 0x68];
        byte[] key = [0x17, 1, 0, 0, 0, 0, 0, 0, 1, 0x67, 0, 0, 0, 2, 0x65, 5];
        byte[] delta = [0x27, 1, 0, 0, 0, 0, 0, 0, 2, 0x41, 7];
        var r = new FlvReader(new MemoryStream([.. "FLV"u8, 1, 1, 0, 0, 0, 9, .. Tag(config), .. Tag(key), .. Tag(delta)]));
        var a = await r.ReadAsync(default);
        Assert.True(a!.Value.IsKey);
        Assert.Equal(40_000, a.Value.PtsUs);
        Assert.Equal(new byte[] { 0, 0, 0, 1, 0x67, 9, 0, 0, 0, 1, 0x68, 0, 0, 0, 1, 0x65, 5 }, a.Value.AnnexB);
        var b = await r.ReadAsync(default);
        Assert.False(b!.Value.IsKey);
        Assert.Equal(new byte[] { 0, 0, 0, 1, 0x41, 7 }, b.Value.AnnexB);
        Assert.Null(await r.ReadAsync(default));
    }
}

public class GovernorTests
{
    [Fact]
    public void Follows_what_the_wifi_can_carry()
    {
        var g = new BitrateGovernor(30, 8);
        double t = 0;
        void Run(double seconds, Func<double> queue, double loss = 0) { for (double end = t + seconds; t < end; t += 0.05) g.Sample(t, queue(), loss, false); }
        Run(1, () => 5);
        Run(0.15, () => 200); Run(1, () => 5);
        Assert.InRange(g.Mbps, 8, 12); // one hiccup is not a slow link
        // A link that carries 15 Mbit/s: anything more piles up.
        double piled = 0;
        Run(60, () => piled = Math.Clamp(piled + (g.Mbps - 15) * 3, 0, 300));
        Assert.InRange(g.Mbps, 9, 16);
        Run(20, () => 5, 0.2);
        Assert.InRange(g.Mbps, 2, 5); // so many lost packets mean that the air is full
        Run(200, () => 5);
        Assert.Equal(30, g.Mbps);
    }
}

public class TiltTests
{
    /// <summary>A picture whose brightness says where each point came from: across in one, down in the other.</summary>
    static (byte[] Across, byte[] Down) Map(int w, int h)
    {
        byte[] x = new byte[w * h], y = new byte[w * h];
        for (int i = 0; i < w * h; i++) (x[i], y[i]) = ((byte)(i % w), (byte)(i / w));
        return (x, y);
    }

    static (byte[] X, byte[] Y) Draw(int allW, int allH, int w, int h, Pose p)
    {
        var (across, down) = Map(allW, allH);
        byte[] x = new byte[w * h], y = new byte[w * h];
        double e = Tilt.Enlarge(w, h, allW, allH, p);
        Tilt.Draw(across, 0, allW, allH, x, 0, w, h, 1, p, e);
        Tilt.Draw(down, 0, allW, allH, y, 0, w, h, 1, p, e);
        return (x, y);
    }

    [Fact]
    public void Level_changes_nothing()
    {
        var (x, y) = Draw(120, 160, 90, 160, default);
        for (int i = 0; i < x.Length; i++) Assert.Equal((15 + i % 90, i / 90), (x[i], y[i]));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(-25)]
    [InlineData(60)]
    [InlineData(180)]
    public void Leans_by_the_angle_and_the_right_way(float angle)
    {
        var (x, y) = Draw(120, 160, 90, 160, new(angle, 0, 0, 0));
        int middle = 80 * 90;
        // Going to the right in the picture of a camera that leans clockwise leads downwards in the scene.
        double seen = Math.Atan2(y[middle + 75] - y[middle + 15], x[middle + 75] - x[middle + 15]) * 180 / Math.PI;
        Assert.InRange(Math.Abs(Math.IEEERemainder(seen - angle, 360)), 0, 2.5);
    }

    [Fact]
    public void Never_shows_an_edge()
    {
        for (int angle = -180; angle <= 180; angle += 7)
            foreach (var (ow, oh) in new[] { (90, 160), (120, 160), (200, 160) })
            {
                var p = new Pose(angle, 0.04f, -0.04f, 0.04f);
                double e = Tilt.Enlarge(90, 160, ow, oh, p), a = angle * Math.PI / 180;
                foreach (var (cx, cy) in new[] { (-45, -80), (45, -80), (-45, 80), (45, 80) })
                {
                    double sx = (cx * Math.Cos(a) - cy * Math.Sin(a)) / e + 0.04 * 160, sy = (cx * Math.Sin(a) + cy * Math.Cos(a)) / e - 0.04 * 160;
                    Assert.InRange(sx, -ow / 2.0 - 0.01, ow / 2.0 + 0.01);
                    Assert.InRange(sy, -oh / 2.0 - 0.01, oh / 2.0 + 0.01);
                }
            }
    }

    [Fact]
    public void A_shake_moves_the_view()
    {
        var (x, y) = Draw(120, 160, 90, 160, new(0, 0.05f, 0.025f, 0.05f));
        int middle = 80 * 90 + 45;
        Assert.InRange(x[middle], 60 + 8 - 1.5, 60 + 8 + 1.5);
        Assert.InRange(y[middle], 80 + 4 - 1.5, 80 + 4 + 1.5);
    }

    /// <summary>For Ultra the game's window takes the phone's shape: more of what is filmed, and fewer pixels to draw in all.</summary>
    [Theory]
    [InlineData(2560, 1361, 764)] // a 1440p screen
    [InlineData(1920, 1001, 562)]
    [InlineData(1366, 690, 386)]
    [InlineData(3840, 2081, 1168)]
    public void A_window_in_the_phones_shape_gives_the_sharpest_picture(int w, int h, int atLeast)
    {
        var (gameW, gameH) = GameWindow.Fit(w, h, 9 / 16.0 * VideoPipeline.RoomToShake);
        Assert.InRange(gameW, 800, w);
        Assert.InRange(gameH, h - 2, h);
        var p = VideoPipeline.Picture.Of((gameW, gameH), Shape.Vertical, 1440, false, VideoPipeline.RoomToShake, true);
        Assert.InRange(p.ShownWidth, atLeast - 4, h);
        Assert.Equal(9 / 16.0, (double)p.ShownWidth / p.ShownHeight, 2);
    }

    [Fact]
    public void A_wide_picture_gets_a_wide_window()
    {
        var (w, h) = GameWindow.Fit(1920, 1040, 16 / 9.0);
        Assert.Equal(16 / 9.0, (double)w / h, 2);
        Assert.InRange(h, 1036, 1040);
        (w, h) = GameWindow.Fit(1000, 1900, 16 / 9.0); // a screen on its side
        Assert.Equal(1000, w);
        Assert.InRange(h, 558, 564);
    }

    /// <summary>Films a white bar on black, leans it with the real ffmpeg and measures the bar in what comes out.</summary>
    [Fact]
    public async Task A_finished_film_leans_and_a_straight_one_keeps_its_quality()
    {
        if (VideoPipeline.FindFfmpeg() is not { } ffmpeg) return;
        var folder = Directory.CreateTempSubdirectory("slopcam-test-").FullName;
        try
        {
            string raw = Path.Combine(folder, "raw.mp4"), leaned = Path.Combine(folder, "leaned.mp4"), trimmed = Path.Combine(folder, "trimmed.mp4");
            var s = new VideoSettings(ClipShort: 360, ClipFps: 30);
            var p = VideoPipeline.Picture.Of((1920, 1080), Shape.Vertical, 360, true, 1.6);
            await Ffmpeg($"-f lavfi -i color=black:s={p.Width}x{p.Height}:r=30:d=2,drawbox=x=0:y=ih/2-4:w=iw:h=8:color=white:t=fill -c:v libx264 -pix_fmt yuv420p \"{raw}\"");
            var track = new Track();
            for (int i = 0; i <= 200; i++) track.Add(100 + i * 0.01, new(i < 100 ? 0 : 20, 0, 0, 0));
            Assert.True(await ClipStudio.LeanAsync(ffmpeg, "libx264", raw, leaned, p, s, track, 100, default));
            Assert.True(await ClipStudio.TrimAsync(ffmpeg, raw, trimmed, p));
            Assert.InRange(await Slope(leaned, 0.5), -1, 1);
            Assert.InRange(await Slope(leaned, 1.5), -21, -19); // the camera leans clockwise, so the scene leans the other way
            Assert.InRange(await Slope(trimmed, 1.5), -1, 1);
        }
        finally { Directory.Delete(folder, true); }

        async Task<byte[]> Ffmpeg(string arguments)
        {
            using var r = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ffmpeg, "-hide_banner -loglevel error -nostdin -y " + arguments) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
            var all = new MemoryStream();
            await r.StandardOutput.BaseStream.CopyToAsync(all);
            await r.WaitForExitAsync();
            Assert.Equal(0, r.ExitCode);
            return all.ToArray();
        }
        async Task<double> Slope(string film, double at)
        {
            var b = await Ffmpeg(FormattableString.Invariant($"-ss {at} -i \"{film}\" -frames:v 1 -f rawvideo -pix_fmt gray pipe:1"));
            Assert.Equal(360 * 640, b.Length); // only what was meant to be seen
            double Middle(int x) { double sum = 0, n = 0; for (int y = 0; y < 640; y++) if (b[y * 360 + x] > 128) { sum += y; n++; } return sum / n; }
            return Math.Atan2(Middle(320) - Middle(40), 280) * 180 / Math.PI;
        }
    }

    [Fact]
    public void Remembers_when_the_camera_leaned()
    {
        var t = new Track();
        for (int i = 0; i <= 100; i++) t.Add(10 + i * 0.01, new(i < 50 ? 0 : i - 50, 0, 0, 0));
        Assert.False(t.IsLevel);
        Assert.Equal(0, t.At(9).Angle);
        Assert.Equal(0, t.At(10.2).Angle, 3);
        Assert.Equal(25.5, t.At(10.755).Angle, 2);
        Assert.Equal(50, t.At(99).Angle);
        Assert.Equal(10, t.At(10.6).Angle, 2); // and backwards
        var level = new Track();
        for (int i = 0; i < 1000; i++) level.Add(i, default);
        Assert.True(level.IsLevel);
    }
}

public class PictureTests
{
    [Theory]
    [InlineData(1920, 1080, Shape.Vertical, 1080, 608, 1080)]
    [InlineData(1920, 1080, Shape.Horizontal, 1080, 1920, 1080)]
    [InlineData(1920, 1080, Shape.Square, 720, 720, 720)]
    [InlineData(1920, 1080, Shape.Auto, 720, 1280, 720)]
    [InlineData(1080, 1920, Shape.Auto, 720, 720, 1280)]
    [InlineData(1080, 1920, Shape.Horizontal, 1080, 1920, 1080, true)]
    [InlineData(1920, 1080, Shape.Vertical, 1080, 1080, 1920, true)]
    public void Has_the_shape_that_was_asked_for(int w, int h, Shape shape, int side, int width, int height, bool enlarge = false)
    {
        var p = VideoPipeline.Picture.Of((w, h), shape, side, enlarge);
        Assert.Equal((width, height), (p.Width, p.Height));
        Assert.InRange((w - 2.0 * p.CropX) / (h - 2 * p.CropY) * p.Height / p.Width, 0.99, 1.01); // nothing is squashed
    }

    [Fact]
    public void Films_more_than_it_shows_where_there_is_more()
    {
        var live = VideoPipeline.Picture.Of((1920, 1080), Shape.Vertical, 1080, false, 1.35, true);
        Assert.InRange((double)live.Width / live.ShownWidth, 1.33, 1.37);
        Assert.Equal(live.Height, live.ShownHeight);
        Assert.InRange(live.Width * live.Height, 608 * 1080 * 1.27, 608 * 1080 * 1.35); // a third more to send
        Assert.InRange((1920 - 2.0 * live.CropX) / 1080 * live.Height / live.Width, 0.99, 1.01);
        var clip = VideoPipeline.Picture.Of((1920, 1080), Shape.Vertical, 1080, true, 1.6);
        Assert.Equal((1080, 1920, 1920), (clip.ShownWidth, clip.ShownHeight, clip.Height));
        Assert.InRange(clip.Width, 1720, 1736);
        var wide = VideoPipeline.Picture.Of((1920, 1080), Shape.Horizontal, 1080, false, 1.35, true);
        Assert.Equal((1920, 1080, 0, 0), (wide.Width, wide.Height, wide.CropX, wide.CropY));
    }
}

public class PointerTests
{
    static byte[,][] Look(bool pointer, bool traffic)
    {
        var r = new Random(3);
        var seen = new byte[2, 8][];
        for (int i = 0; i < 8; i++)
            for (int spot = 0; spot < 2; spot++)
            {
                var b = new byte[44 * 44 * 4];
                for (int p = 0; p < 44 * 44; p++)
                {
                    int v = 90 + p % 44 + r.Next(8);
                    if (traffic && p % 44 / 11 == (i * 7 + spot * 3) % 4) v = 230; // cars drive through
                    if (pointer && i % 2 == spot && p / 44 is > 21 and < 36 && p % 44 is > 21 && p % 44 - 21 < p / 44 - 20) v = 255;
                    b[p * 4] = b[p * 4 + 1] = b[p * 4 + 2] = (byte)v;
                }
                seen[spot, i] = b;
            }
        return seen;
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void Tells_a_pointer_from_a_moving_picture(bool pointer, bool traffic) => Assert.Equal(pointer, FreecamGate.Pointer(Look(pointer, traffic), 8));
}

public class CalibratorTests
{
    [Theory]
    [InlineData(0.96, 0)]
    [InlineData(0.36, 0)]
    [InlineData(2.9, 0)]
    [InlineData(1.1, 0.25)]
    [InlineData(2.2, 0.25)]
    public void Finds_how_long_one_turn_takes(double turn, double hitch)
    {
        // A panorama of smooth random hills, seen through a 100 degree window.
        var r = new Random(4);
        var waves = Enumerable.Range(1, 14).Select(k => (k, a: 30 * r.NextDouble() / Math.Sqrt(k), p: r.NextDouble() * 6.28)).ToArray();
        byte[] View(double degrees)
        {
            var b = new byte[Calibrator.W * Calibrator.H];
            for (int i = 0; i < b.Length; i++)
            {
                double a = (degrees + i % Calibrator.W * 100.0 / Calibrator.W) * Math.PI / 180;
                b[i] = (byte)Math.Clamp(128 + waves.Sum(w => w.a * Math.Sin(w.k * a + w.p)) + i / Calibrator.W + r.Next(6), 0, 255);
            }
            return b;
        }
        var times = Enumerable.Range(0, (int)((hitch > 0 ? 4.4 : turn + 0.9) * 55)).Select(i => i / 55.0 + r.NextDouble() * 0.004).ToArray();
        // A stuttering game shows an old picture for a while, twice a second.
        double Shown(double t) => hitch > 0 && t % 0.53 < hitch ? t - t % 0.53 : t;
        var frames = times.Select(t => (t, View(Shown(t) / turn * 360))).ToArray();
        Assert.InRange(Calibrator.FindPeriod(frames, 0.2, 4.4, hitch > 0)!.Value, turn * (hitch > 0 ? 0.95 : 0.98), turn * (hitch > 0 ? 1.05 : 1.02));
        if (hitch > 0) return;
        Assert.Null(Calibrator.FindPeriod([.. frames.TakeWhile(f => f.t < turn * 0.7)], 0.2, 4.4));
        Assert.Null(Calibrator.FindPeriod([.. frames.TakeWhile(f => f.t < turn * 0.7)], 0.2, 4.4, lastChance: true));
    }
}
