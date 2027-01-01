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
    byte[] _key;
    PcWheel? _wheel;

    public MainWindow()
    {
        InitializeComponent();
        // --window NAME films another program instead of Roblox, for example the TestBench.
        var args = Environment.GetCommandLineArgs();
        int at = Array.IndexOf(args, "--window");
        string[] names = at > 0 && at + 1 < args.Length ? [args[at + 1]] : ["RobloxPlayerBeta", "RobloxStudioBeta"];

        _key = PairingKey.Load();
        var game = new GameWindow(names);
        try { _server = new CamServer(_key, game); }
        catch (SocketException) { _server = new CamServer(_key, game, 0); } // the usual port is taken; the QR carries the new one
        _server.Tuning = SavedTuning.Load();
        _server.Calibrated += SavedTuning.Save;
        _server.KeepCopies = SavedKeep.Load();
        _server.Changed += () => Dispatcher.BeginInvoke(ShowState);
        _server.Start();

        Tagline.Text = T("Your phone is the camera. Your PC is the set.", "HP-mu jadi kamera, PC-mu jadi lokasi syuting.");
        Maker.Text = $"Rzn Team · {typeof(MainWindow).Assembly.GetName().Version!.ToString(2)}";
        NewCode.Content = T("Make a new code", "Buat kode baru");
        NewCode.ToolTip = T("Disconnects every phone that used the old code", "Memutus semua HP yang memakai kode lama");
        LinkedTitle.Text = T("Phone connected", "HP terhubung");
        SourceLabel.Text = T("Show on the phone", "Tampilkan di HP");
        SourceGame.Content = T("Game only", "Game saja");
        SourceScreen.Content = T("Whole screen", "Seluruh layar");
        InputLabel.Text = T("Phone may move the camera", "HP boleh menggerakkan kamera");
        InputHint.Text = T("Ctrl+F8 switches this off at any time", "Ctrl+F8 mematikannya kapan saja");
        KeepLabel.Text = T("Keep recordings on this PC too", "Simpan rekaman di PC ini juga");
        OpenFolderText.Text = T("Open the recordings folder", "Buka folder rekaman");
        Keep.IsChecked = _server.KeepCopies;
        AutomationProperties.SetName(Keep, KeepLabel.Text);
        AutomationProperties.SetName(Input, InputLabel.Text);
        AutomationProperties.SetName(Qr, T("Pairing QR code", "Kode QR penghubung"));
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        ShowQr();
        ShowState();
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
        Linked.Visibility = phone != null ? Visibility.Visible : Visibility.Collapsed;
        LinkedAddress.Text = phone ?? "";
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
                ? T("For the most exact camera, set Roblox's Maximum Frame Rate to 60 in its settings (Esc).", "Supaya kamera paling pas, atur Maximum Frame Rate Roblox ke 60 di pengaturannya (Esc).") : T("Shift+P leaves the freecam and locks the phone again.", "Shift+P menutup freecam dan mengunci HP lagi.")),
            "checking" => (Wait, T("Checking the freecam", "Memeriksa freecam"), ""),
            "missing" => (Bad, T("This game did not open its freecam", "Game ini tidak membuka freecam-nya"), T("Only games that allow it have one. Nothing is sent to the game.", "Hanya game yang mengizinkan yang punya. Tidak ada yang dikirim ke game.")),
            _ => (Idle, T("The phone is locked", "HP masih terkunci"), T("Tap \"Turn on freecam\" on the phone. Until then it moves nothing here.", "Ketuk \"Nyalakan freecam\" di HP. Sebelum itu HP tidak menggerakkan apa pun.")),
        };
        Step(DotFreecam, FreecamTitle, FreecamText, fDot, fTitle, fText);

        bool noFfmpeg = VideoPipeline.FindFfmpeg() is null;
        var (dot, title, text) = noFfmpeg
            ? (Bad, T("ffmpeg is missing", "ffmpeg belum terpasang"), T("Run this in a terminal, then restart SlopCam: winget install yt-dlp.FFmpeg", "Jalankan di terminal, lalu buka ulang SlopCam: winget install yt-dlp.FFmpeg"))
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
        _key = PairingKey.Create();
        _server.ResetPairing(_key);
        ShowQr();
    }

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

/// <summary>The secret in the QR code, kept so a phone can reconnect without scanning again. Only this Windows user can read it.</summary>
static class PairingKey
{
    public static string Folder => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SlopCam");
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
        try
        {
            Directory.CreateDirectory(Folder);
            System.IO.File.WriteAllBytes(File, ProtectedData.Protect(key, null, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // still works until the app closes
        return key;
    }
}
