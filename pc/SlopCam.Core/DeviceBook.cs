using System.Security.Cryptography;
using System.Text.Json;

namespace SlopCam.Core;

/// <summary>A phone that may connect without scanning the code again.</summary>
/// <param name="Key">Its own secret. Without it the phone is a stranger, so taking it away locks out this phone and no other.</param>
public sealed record Device(string Id, byte[] Key, string Name, string System, string Address, DateTime Added, DateTime Seen);

/// <summary>What a phone says about itself.</summary>
public record DeviceInfo(string? Name, string? System);

/// <summary>The phones that were paired with this PC.</summary>
public sealed class DeviceBook(IEnumerable<Device>? known = null)
{
    public const int IdSize = 16, Most = 30;
    readonly List<Device> _all = [.. known ?? []];

    /// <summary>Raised when something worth keeping changed.</summary>
    public event Action? Changed;

    public Device[] All { get { lock (_all) return [.. _all.OrderByDescending(d => d.Seen)]; } }
    public Device? Find(string id) { lock (_all) return _all.Find(d => d.Id == id); }

    internal void Put(Device d)
    {
        lock (_all)
        {
            _all.RemoveAll(o => o.Id == d.Id);
            _all.Add(d);
            if (_all.Count > Most) _all.Remove(_all.MinBy(o => o.Seen)!);
        }
        Changed?.Invoke();
    }

    /// <summary>This phone can no longer connect, unless somebody shows it a new code.</summary>
    internal bool Remove(string id)
    {
        lock (_all) if (_all.RemoveAll(o => o.Id == id) == 0) return false;
        Changed?.Invoke();
        return true;
    }

    /// <summary>What a phone calls itself goes on the PC's screen, so only ordinary characters and not too many.</summary>
    public static string Clean(string? s, string otherwise)
    {
        s = new string([.. (s ?? "").Where(c => !char.IsControl(c) && !char.IsSurrogate(c) && char.GetUnicodeCategory(c) != global::System.Globalization.UnicodeCategory.Format)]).Trim();
        return s.Length == 0 ? otherwise : s.Length > 40 ? s[..40] : s;
    }

    public byte[] Save() => ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(All), null, DataProtectionScope.CurrentUser);

    /// <summary>Only this Windows user can read it. Empty if it cannot be read.</summary>
    public static DeviceBook Load(byte[] saved)
    {
        try { return new(JsonSerializer.Deserialize<Device[]>(ProtectedData.Unprotect(saved, null, DataProtectionScope.CurrentUser))?.Where(d => d is { Id.Length: 32, Key.Length: 16 })); }
        catch (Exception e) when (e is CryptographicException or JsonException) { return new(); }
    }
}
