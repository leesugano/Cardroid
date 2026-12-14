using System.Security.Cryptography;
using System.Text;

namespace CardroidHost.Services;

/// <summary>
/// Passenger phones pair ONCE: the QR code on the car screen carries a pairing code, the phone trades it
/// for its own random device token (kept by the relay as a long-lived HttpOnly cookie) and from then on
/// reconnects by itself. Each phone can be revoked individually; rotating the pairing code stops new
/// pairings without logging anyone out.
///
/// Owner phones (IsOwner) get the full remote control over the internet. The first one pairs with a
/// separate one-time code that the car screen shows only while there is no owner yet; more owners are
/// promoted by an existing owner. setup-chuwi-carpc.ps1 -ResetOwner brings the setup QR back.
/// </summary>
public enum PairOutcome { Ok, BadCode, GuestsDisabled }

public sealed class GuestAccessService
{
    private const string CodeAlphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789"; // no 0/O, 1/I/L
    private const int CodeLength = 10;
    private const int MaxDevices = 40;
    private const int MaxNameLength = 24;
    private static readonly TimeSpan LastSeenSaveInterval = TimeSpan.FromMinutes(10);

    private readonly ConfigService _config;

    public GuestAccessService(ConfigService config)
    {
        _config = config;
        bool dirty = false;
        if (string.IsNullOrWhiteSpace(_config.Current.GuestPairingCode))
        {
            _config.Current.GuestPairingCode = NewPairingCode();
            dirty = true;
        }
        if (string.IsNullOrWhiteSpace(_config.Current.OwnerPairingCode))
        {
            _config.Current.OwnerPairingCode = NewPairingCode();
            dirty = true;
        }
        if (dirty) _config.Save();
    }

    public bool Enabled => _config.Current.GuestAccessEnabled;
    public string PublicUrl => (_config.Current.GuestPublicUrl ?? "").Trim().TrimEnd('/');

    // The code travels in the URL fragment (#), which browsers never send to any server or proxy log.
    public string PairingUrl => string.IsNullOrEmpty(PublicUrl) ? "" : $"{PublicUrl}/#p={_config.Current.GuestPairingCode}";

    public IReadOnlyList<GuestDevice> Devices => _config.Current.GuestDevices;

    public bool HasOwner => _config.Current.GuestDevices.Any(d => d.IsOwner);

    // Only while nobody owns the car yet; the code is single-use (rotated the moment an owner pairs).
    public string OwnerSetupUrl => HasOwner || string.IsNullOrEmpty(PublicUrl)
        ? ""
        : $"{PublicUrl}/#o={_config.Current.OwnerPairingCode}";

    public bool IsOwnerDevice(string deviceId) => _config.Current.GuestDevices.Any(d => d.Id == deviceId && d.IsOwner);

    public PairOutcome TryPair(string code, string rawName, bool allowGuests, out GuestDevice? device, out string token)
    {
        device = null;
        token = "";
        var presented = Encoding.UTF8.GetBytes((code ?? "").Trim().ToUpperInvariant());
        bool ownerMatch = !HasOwner && CodeMatches(_config.Current.OwnerPairingCode, presented);
        bool guestMatch = CodeMatches(_config.Current.GuestPairingCode, presented);
        if (!ownerMatch && !guestMatch) return PairOutcome.BadCode;
        if (!ownerMatch && !allowGuests) return PairOutcome.GuestsDisabled;

        token = Base64Url(RandomNumberGenerator.GetBytes(32));
        device = new GuestDevice
        {
            Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(),
            Name = CleanName(rawName),
            TokenHash = HashToken(token),
            CreatedUtc = DateTime.UtcNow,
            LastSeenUtc = DateTime.UtcNow,
            IsOwner = ownerMatch
        };
        if (ownerMatch) _config.Current.OwnerPairingCode = NewPairingCode();

        var list = _config.Current.GuestDevices;
        list.Add(device);
        if (list.Count > MaxDevices)
        {
            // Forget the passengers that have been away the longest (owners are never dropped)
            foreach (var old in list.Where(d => !d.IsOwner).OrderBy(d => d.LastSeenUtc).Take(list.Count - MaxDevices).ToList())
                list.Remove(old);
        }
        _config.Save();
        return PairOutcome.Ok;
    }

    /// <summary>Promotes a passenger phone to owner or back. The last owner cannot be demoted (no lock-out).</summary>
    public string SetOwner(string deviceId, bool owner)
    {
        var device = _config.Current.GuestDevices.FirstOrDefault(d => d.Id == deviceId);
        if (device == null) return "not_found";
        if (device.IsOwner == owner) return "ok";
        if (!owner && _config.Current.GuestDevices.Count(d => d.IsOwner) <= 1) return "last_owner";
        device.IsOwner = owner;
        _config.Save();
        return "ok";
    }

    public GuestDevice? Authenticate(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        var hash = Encoding.ASCII.GetBytes(HashToken(token));
        foreach (var d in _config.Current.GuestDevices)
        {
            if (CryptographicOperations.FixedTimeEquals(hash, Encoding.ASCII.GetBytes(d.TokenHash)))
            {
                Touch(d);
                return d;
            }
        }
        return null;
    }

    public bool IsValidDevice(string deviceId) => _config.Current.GuestDevices.Any(d => d.Id == deviceId);

    public void Touch(GuestDevice device)
    {
        var now = DateTime.UtcNow;
        bool persist = now - device.LastSeenUtc > LastSeenSaveInterval;
        device.LastSeenUtc = now;
        if (persist) _config.Save();
    }

    public bool Revoke(string deviceId)
    {
        int removed = _config.Current.GuestDevices.RemoveAll(d => d.Id == deviceId);
        if (removed > 0) _config.Save();
        return removed > 0;
    }

    /// <summary>Removes every passenger phone; owner phones stay.</summary>
    public void RevokeAllGuests()
    {
        _config.Current.GuestDevices.RemoveAll(d => !d.IsOwner);
        _config.Save();
    }

    public void RotatePairingCode()
    {
        _config.Current.GuestPairingCode = NewPairingCode();
        _config.Save();
    }

    public void SetEnabled(bool enabled)
    {
        _config.Current.GuestAccessEnabled = enabled;
        _config.Save();
    }

    public static string CleanName(string? raw)
    {
        var sb = new StringBuilder();
        bool lastSpace = false;
        foreach (var ch in (raw ?? "").Trim())
        {
            if (char.IsControl(ch) || char.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.Format)
                continue;
            if (char.IsWhiteSpace(ch))
            {
                if (lastSpace) continue;
                sb.Append(' ');
                lastSpace = true;
            }
            else
            {
                sb.Append(ch);
                lastSpace = false;
            }
        }
        var name = sb.ToString().Trim();
        if (name.Length > MaxNameLength)
        {
            int cut = MaxNameLength;
            if (char.IsHighSurrogate(name[cut - 1])) cut--; // never split an emoji in half
            name = name[..cut].Trim();
        }
        return string.IsNullOrEmpty(name) ? "Convidado" : name;
    }

    private static string NewPairingCode()
    {
        var chars = new char[CodeLength];
        for (int i = 0; i < chars.Length; i++)
            chars[i] = CodeAlphabet[RandomNumberGenerator.GetInt32(CodeAlphabet.Length)];
        return new string(chars);
    }

    private static bool CodeMatches(string? expected, byte[] presented)
    {
        var e = Encoding.UTF8.GetBytes(expected ?? "");
        return e.Length > 0 && CryptographicOperations.FixedTimeEquals(e, presented);
    }

    private static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
