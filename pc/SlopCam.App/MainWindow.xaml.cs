using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using SlopCam.Core;
using QRCoder;

namespace SlopCam.App;

public partial class MainWindow : Window
{
    static readonly bool Indonesian = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "id";
    static readonly Brush Good = Frozen("#30D158"), Wait = Frozen("#FFD60A"), Bad = Frozen("#FF453A"), Idle = Frozen("#48484A");
    static string T(string english, string indonesian) => Indonesian ? indonesian : english;

    readonly CamServer _server;
    internal CamServer Server => _server;
    internal byte[] Code => _key;
    byte[] _key;
    PcWheel? _wheel;
    bool _addPhone; // show the code although a phone is connected
    bool _installing; // winget is fetching ffmpeg

    public MainWindow()
    {
        InitializeComponent();
        // --window NAME films another program instead of Roblox, for example the TestBench.
        var args = Environment.GetCommandLineArgs();
        int at = Array.IndexOf(args, "--window");
        string[] names = at > 0 && at + 1 < args.Length ? [args[at + 1]] : ["RobloxPlayerBeta", "RobloxStudioBeta"];

        _key = PairingKey.Load();
        var game = new GameWindow(names);
        var devices = SavedDevices.Load();
        devices.Changed += () => SavedDevices.Save(devices);
        try { _server = new CamServer(_key, game, devices: devices); }
        catch (SocketException) { _server = new CamServer(_key, game, 0, devices: devices); } // the usual port is taken; the QR carries the new one
        _server.CodeUsed = key => { PairingKey.Keep(key); Dispatcher.BeginInvoke(() => { _key = key; _addPhone = false; ShowQr(); ShowState(); }); };
        _server.Freecam.Usual = SavedLetter.Load();
        _server.Tuning = SavedTuning.Load();
        _server.Calibrated += SavedTuning.Save;
        _server.MeasureByItself = true;
        _server.KeepCopies = SavedKeep.Load();
        _server.Changed += () => Dispatcher.BeginInvoke(ShowState);
        _server.Freecam.Changed += () => SavedLetter.Save(_server.Freecam.Usual);
        _server.Start();

        Tagline.Text = T("Your phone is the camera. Your PC is the set.", "HP-mu jadi kamera, PC-mu jadi lokasi syuting.");
        Maker.Text = $"Rzn Team · {typeof(MainWindow).Assembly.GetName().Version!.ToString(2)}";
        DevicesTitle.Text = "Devices";
        NoDevices.Text = T("Phones that scan the code show up here. Each code lets in one phone.", "HP yang memindai kode muncul di sini. Satu kode untuk satu HP.");
        SourceLabel.Text = T("Show on the phone", "Tampilkan di HP");
        SourceGame.Content = T("Game only", "Game saja");
        SourceScreen.Content = T("Whole screen", "Seluruh layar");
        InputLabel.Text = T("Phone may move the camera", "HP boleh menggerakkan kamera");
        InputHint.Text = T("Ctrl+F8 switches this off at any time", "Ctrl+F8 mematikannya kapan saja");
        KeepLabel.Text = T("Keep photos on this PC too", "Simpan foto di PC ini juga");
        OpenFolderText.Text = T("Open the photos folder", "Buka folder foto");
        Keep.IsChecked = _server.KeepCopies;
        AutomationProperties.SetName(Keep, KeepLabel.Text);
        AutomationProperties.SetName(Input, InputLabel.Text);
        AutomationProperties.SetName(Qr, T("Pairing QR code", "Kode QR penghubung"));
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        ShowQr();
        ShowState();
        Loaded += async (_, _) => await InstallFfmpegAsync();
    }

    async Task InstallFfmpegAsync()
    {
        _installing = true;
        ShowState();
        try { await FfmpegSetup.EnsureAsync(); }
        finally { _installing = false; ShowState(); }
    }

    void OnNetworkChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(ShowQr);

    void ShowQr()
    {
        var addresses = LocalAddresses();
        var k = Convert.ToBase64String(_key).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var link = $"slopcam://pair?v=1&h={string.Join(',', addresses)}&p={_server.Port}&k={k}&n={Uri.EscapeDataString(Environment.MachineName)}";
        using var data = QRCodeGenerator.GenerateQrCode(link, QRCodeGenerator.ECCLevel.M);
        using var png = new MemoryStream(new PngByteQRCode(data).GetGraphic(12, drawQuietZones: false));
        var image = new BitmapImage();
        image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.StreamSource = png; image.EndInit();
        Qr.Source = image;
    }

    /// <summary>IPv4 addresses a phone could reach, the ones with a gateway (the real network) first.</summary>
    static List<string> LocalAddresses() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
        .Select(n => n.GetIPProperties())
        .OrderByDescending(p => p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
        .SelectMany(p => p.UnicastAddresses)
        .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !a.Address.ToString().StartsWith("169.254."))
        .Select(a => a.Address.ToString()).Distinct().Take(4).ToList();

    void ShowState()
    {
        var s = _server.Status();
        var phone = _server.PhoneAddress;
        _wheel?.Enable(phone != null);
        var all = _server.Devices.All;
        string? id = _server.PhoneId;
        var mine = all.FirstOrDefault(d => d.Id == id);
        Linked.Visibility = phone != null && !_addPhone ? Visibility.Visible : Visibility.Collapsed;
        LinkedTitle.Text = mine?.Name ?? T("Phone connected", "HP terhubung");
        LinkedAddress.Text = mine is null ? phone ?? "" : $"{mine.System}\n{phone}".Trim();
        NewCode.Content = phone is null ? T("Make a new code", "Buat kode baru") : _addPhone ? T("Back", "Kembali") : T("Add another phone", "Tambah HP lain");
        NewCode.ToolTip = phone is null ? T("The code on the screen stops working. Phones in the list stay paired.", "Kode yang tampil tidak berlaku lagi. HP di daftar tetap terhubung.") : null;
        var rows = all.Select(d => new DeviceRow(d.Id, d.Name, d.System.Length > 0 ? $"{d.System} · {d.Address}" : d.Address,
            d.Id == id ? T("Connected", "Terhubung") : T("Last seen ", "Terakhir ") + d.Seen.ToLocalTime().ToString("d MMM, HH:mm"), d.Id == id ? Good : Idle,
            T("Disconnects this phone. It cannot connect again until it scans a new code.", "Memutus HP ini. HP itu tidak bisa tersambung lagi sebelum memindai kode baru."), $"Remove {d.Name}")).ToArray();
        if (DeviceList.ItemsSource is not DeviceRow[] shown || !shown.SequenceEqual(rows)) DeviceList.ItemsSource = rows; // or a click would miss its button
        NoDevices.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Step(DotPhone, PhoneTitle, PhoneText, phone != null ? Good : Wait,
            phone != null ? T("Phone connected", "HP terhubung") : T("Scan the code with SlopCam on your phone", "Pindai kode dengan SlopCam di HP"),
            phone != null ? T("Video and controls are encrypted on your own network.", "Video dan kontrol terenkripsi di jaringanmu sendiri.")
                          : T("PC and phone must be on the same Wi-Fi.", "PC dan HP harus di WiFi yang sama."));

        bool found = s.GameFound;
        Step(DotGame, GameTitle, GameText, !found ? Idle : s.Focused ? Good : Wait,
            !found ? T("Open Roblox", "Buka Roblox") : s.Focused ? T("Roblox is ready", "Roblox siap") : T("Click the Roblox window", "Klik jendela Roblox"),
            !found ? T("Join a game that allows the freecam.", "Masuk ke game yang mengizinkan freecam.")
                   : s.Focused ? T("Its window is in front.", "Jendelanya sudah di depan.")
                               : T("The phone only controls Roblox while its window is in front.", "HP hanya mengendalikan Roblox saat jendelanya di depan."));

        var (fDot, fTitle, fText) = s.Freecam switch
        {
            "on" => (Good, T("Freecam is on, the phone steers", "Freecam menyala, HP memegang kendali"), _server.Meter.TooFast
                ? T("For the most exact camera, set Roblox's Maximum Frame Rate to 60 in its settings (Esc).", "Supaya kamera paling pas, atur Maximum Frame Rate Roblox ke 60 di pengaturannya (Esc).") : Features(s)),
            "checking" => (Wait, T("Scanning the game", "Memindai game"), s.ScanStep switch
            {
                "keys" => T($"Trying {s.ScanKey}", $"Mencoba {s.ScanKey}"),
                "features" => T("Trying out what its freecam can do", "Mencoba apa saja yang bisa dilakukan freecam-nya"),
                _ => T("Looking whether freecam is on already", "Melihat apakah freecam sudah menyala"),
            }),
            "missing" => (Bad, T("No freecam found in this game", "Freecam tidak ditemukan di game ini"), T("Turn it on yourself, then tap \"It's on already\" on the phone. Nothing is sent to the game until then.", "Nyalakan sendiri, lalu ketuk \"Sudah menyala\" di HP. Sebelum itu tidak ada yang dikirim ke game.")),
            _ => (Idle, T("The phone is locked", "HP masih terkunci"), T("Tap \"Turn on freecam\" on the phone. Until then it moves nothing here.", "Ketuk \"Nyalakan freecam\" di HP. Sebelum itu HP tidak menggerakkan apa pun.")),
        };
        Step(DotFreecam, FreecamTitle, FreecamText, fDot, fTitle, fText);

        bool noFfmpeg = VideoPipeline.FindFfmpeg() is null;
        var (dot, title, text) = noFfmpeg && _installing
            ? (Wait, T("Installing ffmpeg", "Memasang ffmpeg"), T("Wait until the terminal window closes.", "Tunggu sampai jendela terminal tertutup."))
            : noFfmpeg
            ? (Bad, T("ffmpeg is missing", "ffmpeg belum terpasang"), T("It could not be installed by itself. Run this in a terminal, then restart SlopCam: winget install yt-dlp.FFmpeg", "Gagal terpasang otomatis. Jalankan di terminal, lalu buka ulang SlopCam: winget install yt-dlp.FFmpeg"))
            : s.Video switch
            {
                _ when _server.Clips.Error is { } error && s.Recording == "off" => (Bad, T("The recording failed", "Rekaman gagal"), Short(error)),
                "live" => (Good, s.Recording == "off" ? T("Video is live", "Video tayang") : T("Recording", "Merekam"),
                    $"{_server.Video.Settings.Fps} fps, {_server.Video.Mbps} Mbps, {s.Encoder}"),
                "unsupported" => (Bad, "Device Not Supported", T("This PC has no working video encoder, so the game cannot be filmed.", "PC ini tidak punya encoder video yang berfungsi, jadi game tidak bisa direkam.")),
                "failed" => (Bad, T("Video could not start", "Video gagal dimulai"), Short(_server.Video.Error)),
                _ => (Idle, T("Video is off", "Video mati"), T("It starts when a phone connects.", "Mulai saat HP terhubung.")),
            };
        Step(DotVideo, VideoTitle, VideoText, dot, title, text);
        Input.IsChecked = s.InputEnabled;
    }

    /// <summary>What the scan found out.</summary>
    static string Features(CamStatus s)
    {
        string[] can = [s.Tilts ? "Tilt" : T("Tilt (in the picture)", "Tilt (di gambar)"), .. s.Slows ? ["Slow"] : Array.Empty<string>(), .. s.Faster ? ["Fast"] : Array.Empty<string>()];
        return string.Join(" · ", can) + (s.Toggle.Length == 0 ? "" : T($". {s.Toggle} leaves it and locks the phone.", $". {s.Toggle} menutupnya dan mengunci HP."));
    }

    static string Short(string? s) => s is null ? "" : s.Length > 160 ? s[..160] + "…" : s;

    static void Step(Ellipse dot, System.Windows.Controls.TextBlock title, System.Windows.Controls.TextBlock text, Brush colour, string a, string b)
    {
        dot.Fill = colour; title.Text = a; text.Text = b;
    }

    void OnSource(object sender, RoutedEventArgs e)
    {
        if (_server != null) _server.Video.Source = SourceScreen.IsChecked == true ? VideoSource.Screen : VideoSource.Game;
    }

    void OnInput(object sender, RoutedEventArgs e) => _server.InputEnabled = Input.IsChecked == true;

    void OnKeep(object sender, RoutedEventArgs e) => SavedKeep.Save(_server.KeepCopies = Keep.IsChecked == true);

    void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_server.Clips.Folder);
            Process.Start(new ProcessStartInfo(_server.Clips.Folder) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or Win32Exception) { }
    }

    void OnNewCode(object sender, RoutedEventArgs e)
    {
        if (_server.PhoneAddress != null) { _addPhone = !_addPhone; ShowState(); return; }
        _key = PairingKey.Create();
        _server.ResetPairing(_key);
        ShowQr();
    }

    void OnRemove(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DeviceRow row }) _server.Remove(row.Id);
    }

    record DeviceRow(string Id, string Name, string Address, string State, Brush Dot, string Hint, string RemoveName);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var window = new WindowInteropHelper(this).Handle;
        int dark = 1;
        DwmSetWindowAttribute(window, 20, ref dark, 4);
        RegisterHotKey(window, 1, 0x0002, 0x77); // Ctrl+F8
        _wheel = new PcWheel(window, _server.WheelTurned, _server.MouseMoved);
        HwndSource.FromHwnd(window)!.AddHook((nint _, int msg, nint _, nint data, ref bool handled) =>
        {
            if (msg == PcWheel.Message) _wheel.Read(data);
            if (msg == 0x0312) { _server.InputEnabled = !_server.InputEnabled; handled = true; }
            return 0;
        });
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        Task.Run(async () => await _server.DisposeAsync()).Wait(3000);
        base.OnClosing(e);
    }

    static Brush Frozen(string hex) { var b = (Brush)new BrushConverter().ConvertFromString(hex)!; b.Freeze(); return b; }

    [DllImport("user32.dll")] static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}

/// <summary>The measured freecam speed, kept so that nobody has to calibrate twice.</summary>
static class SavedTuning
{
    static string File => System.IO.Path.Combine(PairingKey.Folder, "tuning.json");

    public static Tuning? Load()
    {
        try { return JsonSerializer.Deserialize<Tuning>(System.IO.File.ReadAllText(File)) is { CountsPerDegree: > 0.1 and < 50, FovPerNotch: > 0.05 and < 50, LagSeconds: >= 0 and < 1 } t ? t : null; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    public static void Save(Tuning t)
    {
        try
        {
            Directory.CreateDirectory(PairingKey.Folder);
            System.IO.File.WriteAllText(File, JsonSerializer.Serialize(t));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // still works until the app closes
    }
}

/// <summary>Whether recordings stay on the PC once the phone has them.</summary>
static class SavedKeep
{
    static string File => System.IO.Path.Combine(PairingKey.Folder, "phone-only");

    public static bool Load() => !System.IO.File.Exists(File);

    public static void Save(bool keep)
    {
        try
        {
            Directory.CreateDirectory(PairingKey.Folder);
            if (keep) System.IO.File.Delete(File); else System.IO.File.WriteAllText(File, "");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>The phones that may connect, and their keys. Only this Windows user can read it.</summary>
static class SavedDevices
{
    static string File => System.IO.Path.Combine(PairingKey.Folder, "devices.bin");
    static readonly object Gate = new();

    public static DeviceBook Load()
    {
        try { return DeviceBook.Load(System.IO.File.ReadAllBytes(File)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(); }
    }

    public static void Save(DeviceBook book)
    {
        lock (Gate)
            try
            {
                Directory.CreateDirectory(PairingKey.Folder);
                System.IO.File.WriteAllBytes(File + ".new", book.Save());
                System.IO.File.Move(File + ".new", File, true); // never half a file
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException) { }
    }
}

/// <summary>The letter that turned on the last freecam, tried first the next time.</summary>
static class SavedLetter
{
    static string File => System.IO.Path.Combine(PairingKey.Folder, "freecam-key");

    public static Key Load()
    {
        try { return System.IO.File.ReadAllText(File) is { Length: 1 } s && Enum.TryParse<Key>(s, out var k) && Enum.IsDefined(k) ? k : Key.P; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Key.P; }
    }

    public static void Save(Key k)
    {
        try { if (Load() != k) { Directory.CreateDirectory(PairingKey.Folder); System.IO.File.WriteAllText(File, k.ToString()); } }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>The secret in the QR code, until a phone has used it. Only this Windows user can read it.</summary>
static class PairingKey
{
    /// <summary>Where SlopCam keeps its few settings. Tests use a folder of their own.</summary>
    public static string Folder => Environment.GetEnvironmentVariable("SLOPCAM_DATA") ?? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SlopCam");
    static string File => System.IO.Path.Combine(Folder, "pairing.bin");

    public static byte[] Load()
    {
        try
        {
            var key = ProtectedData.Unprotect(System.IO.File.ReadAllBytes(File), null, DataProtectionScope.CurrentUser);
            if (key.Length == 16) return key;
        }
        catch (Exception e) when (e is IOException or CryptographicException or UnauthorizedAccessException) { }
        return Create();
    }

    public static byte[] Create()
    {
        var key = RandomNumberGenerator.GetBytes(16);
        Keep(key);
        return key;
    }

    public static void Keep(byte[] key)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            System.IO.File.WriteAllBytes(File, ProtectedData.Protect(key, null, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // still works until the app closes
    }
}
