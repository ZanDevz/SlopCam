using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using SlopCam.Core;

namespace SlopCam.App;

// What the PC needs before a phone can connect: the firewall's permission, and ffmpeg.

/// <summary>Lets the phone through Windows Firewall. Without this permission the program is of no use, so it closes.</summary>
static class FirewallSetup
{
    static bool Indonesian => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "id";
    static string T(string english, string indonesian) => Indonesian ? indonesian : english;

    /// <summary>Call before the server starts listening, or Windows asks its own question first.</summary>
    public static bool Ensure()
    {
        var program = Environment.ProcessPath!;
        // One rule for each place the program is run from.
        var name = "SlopCam " + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(program.ToUpperInvariant())))[..8];
        var netsh = Path.Combine(Environment.SystemDirectory, "netsh.exe");
        // Asked at every start. Windows' administrator question only follows while the rule is still missing.
        var ask = T("Allow your phone to connect to SlopCam over private and public networks?\n\nOK: allow. Cancel: SlopCam closes.",
                    "Izinkan HP tersambung ke SlopCam lewat jaringan private dan public?\n\nOK: izinkan. Cancel: SlopCam ditutup.");
        if (MessageBox.Show(ask, "SlopCam", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return false;
        if (Run(new(netsh, $"advfirewall firewall show rule name=\"{name}\"") { UseShellExecute = false, CreateNoWindow = true }) == 0) return true;

        // Removes what an earlier "Cancel" left behind, as a rule that blocks wins over one that allows.
        var quoted = program.Replace("'", "''");
        var script = $"""
            $ErrorActionPreference = 'Stop'
            Get-NetFirewallApplicationFilter -Program '{quoted}' -ErrorAction SilentlyContinue | Get-NetFirewallRule | Where-Object Direction -eq 'Inbound' | Remove-NetFirewallRule
            New-NetFirewallRule -DisplayName '{name}' -Direction Inbound -Program '{quoted}' -Action Allow -Profile Private,Public -RemoteAddress LocalSubnet | Out-Null
            """;
        var powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var add = new ProcessStartInfo(powershell, "-NoProfile -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)))
        { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        if (Run(add) == 0) return true;

        MessageBox.Show(T("The permission was not given, so SlopCam closes. Open it again to try once more.",
                          "Izin tidak diberikan, jadi SlopCam ditutup. Buka lagi untuk mencoba ulang."), "SlopCam", MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    /// <summary>The exit code, or -1 if it did not start, for example because the user said no to Windows.</summary>
    static int Run(ProcessStartInfo start)
    {
        try
        {
            using var p = Process.Start(start);
            if (p is null) return -1;
            p.WaitForExit();
            return p.ExitCode;
        }
        catch (Win32Exception) { return -1; }
    }
}

/// <summary>Installs ffmpeg with winget, in a terminal window that the user can watch.</summary>
static class FfmpegSetup
{
    /// <summary>True once ffmpeg can be found.</summary>
    public static async Task<bool> EnsureAsync()
    {
        RefreshPath(); // it may be installed already, but after Windows Explorer read the PATH
        if (VideoPipeline.FindFfmpeg() != null) return true;

        // Full paths only: this program often lies in Downloads, where somebody else's winget.exe or cmd.exe may lie too.
        var winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
        if (!File.Exists(winget)) return false;

        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var start = new ProcessStartInfo(cmd,
            $"/c \"\"{winget}\" install --id yt-dlp.FFmpeg --exact --accept-source-agreements --accept-package-agreements || pause\"")
        { UseShellExecute = true, WorkingDirectory = Environment.SystemDirectory };
        try
        {
            using var terminal = Process.Start(start);
            if (terminal != null) await terminal.WaitForExitAsync();
        }
        catch (Win32Exception) { return false; }

        RefreshPath();
        return VideoPipeline.FindFfmpeg() != null;
    }

    /// <summary>Takes over what installers added to the PATH since this program started.</summary>
    static void RefreshPath()
    {
        var all = new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.Machine, EnvironmentVariableTarget.User }
            .SelectMany(t => (Environment.GetEnvironmentVariable("PATH", t) ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        Environment.SetEnvironmentVariable("PATH", string.Join(';', all));
    }
}