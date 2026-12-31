using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace TestBench;

/// <summary>
/// Stands between a phone and the server and behaves like bad Wi-Fi: a limited speed that both directions share, a queue
/// that overflows, lost packets, and now and then a moment in which nothing gets through.
/// </summary>
public sealed class WeakWifi : IDisposable
{
    readonly TcpListener _tcp = new(IPAddress.Loopback, 0);
    readonly Socket _udp = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ReceiveBufferSize = 1 << 20 };
    readonly Socket _toServer = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ReceiveBufferSize = 1 << 20 };
    readonly Random _random = new(7);
    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly object _air = new();
    readonly double _bytesPerSecond, _loss, _stall, _every;
    readonly PriorityQueue<Action, double> _flying = new();
    double _busyUntil, _arrived;
    volatile bool _open = true;
    EndPoint? _phone;

    public int Port { get; }
    public int Lost, Passed;

    /// <param name="stall">Seconds without any traffic, once every <paramref name="every"/> seconds.</param>
    public WeakWifi(int serverPort, double mbps, double loss, double stall = 0.15, double every = 3)
    {
        (_bytesPerSecond, _loss, _stall, _every) = (mbps * 1e6 / 8, loss, stall, every);
        _tcp.Start();
        Port = ((IPEndPoint)_tcp.LocalEndpoint).Port;
        _udp.Bind(new IPEndPoint(IPAddress.Loopback, Port));
        _toServer.Connect(IPAddress.Loopback, serverPort);
        _ = AcceptAsync(serverPort);
        new Thread(() => Pump(_udp, true)) { IsBackground = true }.Start();
        new Thread(() => Pump(_toServer, false)) { IsBackground = true }.Start();
        new Thread(Deliver) { IsBackground = true, Priority = ThreadPriority.Highest }.Start();
    }

    double Now => _clock.Elapsed.TotalSeconds;

    /// <summary>When something of this size arrives at the other side, or null if the queue is full.</summary>
    double? Send(int size, bool mayDrop)
    {
        lock (_air)
        {
            double start = Math.Max(Now, _busyUntil);
            if (mayDrop && start - Now > 0.25) return null;
            double phase = start % _every;
            if (phase < _stall) start += _stall - phase;
            _busyUntil = start + (size + 60) / _bytesPerSecond;
            return _arrived = Math.Max(_arrived + 1e-6, _busyUntil + 0.002 + _random.NextDouble() * 0.003); // Wi-Fi keeps the order
        }
    }

    void Pump(Socket from, bool up)
    {
        var buffer = new byte[2048];
        while (_open)
        {
            int n;
            try { if (up) { EndPoint e = new IPEndPoint(IPAddress.Any, 0); n = from.ReceiveFrom(buffer, ref e); _phone = e; } else n = from.Receive(buffer); }
            catch (SocketException) { continue; }
            catch (ObjectDisposedException) { return; }
            bool lost; lock (_air) lost = _random.NextDouble() < _loss;
            if (lost || Send(n, true) is not { } at) { Interlocked.Increment(ref Lost); continue; }
            Interlocked.Increment(ref Passed);
            var copy = buffer[..n];
            lock (_flying) _flying.Enqueue(() => { try { if (up) _toServer.Send(copy); else if (_phone is { } p) _udp.SendTo(copy, p); } catch (Exception e) when (e is SocketException or ObjectDisposedException) { } }, at);
        }
    }

    void Deliver()
    {
        while (_open)
        {
            Action? go = null;
            lock (_flying) if (_flying.TryPeek(out _, out double at) && at <= Now) go = _flying.Dequeue();
            if (go != null) go(); else Thread.Sleep(TimeSpan.FromMicroseconds(300));
        }
    }

    async Task AcceptAsync(int serverPort)
    {
        try
        {
            while (true)
            {
                var a = await _tcp.AcceptTcpClientAsync();
                var b = new TcpClient();
                await b.ConnectAsync(IPAddress.Loopback, serverPort);
                a.NoDelay = b.NoDelay = true;
                _ = Copy(a, b); _ = Copy(b, a);
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
    }

    async Task Copy(TcpClient from, TcpClient to)
    {
        var buffer = new byte[4096];
        try
        {
            int n;
            while ((n = await from.GetStream().ReadAsync(buffer)) > 0)
            {
                double wait = Send(n, false)!.Value - Now;
                if (wait > 0) await Task.Delay(TimeSpan.FromSeconds(wait));
                await to.GetStream().WriteAsync(buffer.AsMemory(0, n));
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
        from.Close(); to.Close();
    }

    public void Dispose() { _open = false; _tcp.Stop(); _udp.Dispose(); _toServer.Dispose(); }
}
