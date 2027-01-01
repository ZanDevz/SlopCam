namespace SlopCam.Core;

/// <summary>
/// Writes down how following goes, for finding out why a camera swings in somebody's game. Silent unless the program was
/// started with SLOPCAM_TRACE set to a file. Only numbers: no pictures, no keys, nothing about the phone or its owner.
/// </summary>
static class Trace
{
    static readonly string? File = Environment.GetEnvironmentVariable("SLOPCAM_TRACE");
    static readonly object Gate = new();
    public static bool On => File is not null;

    public static void Write(FormattableString line)
    {
        if (File is null) return;
        try { lock (Gate) System.IO.File.AppendAllText(File, $"{DateTime.Now:HH:mm:ss.fff} {FormattableString.Invariant(line)}{Environment.NewLine}"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
