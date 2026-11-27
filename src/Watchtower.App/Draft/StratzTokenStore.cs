using System.Security.Cryptography;
using System.Text;
using Watchtower.Core.Configuration;

namespace Watchtower.App.Draft;

/// <summary>
/// Keeps the user's STRATZ token encrypted at rest with Windows DPAPI (current user only), in
/// settings.json. The plain token exists only in memory, is sent only to api.stratz.com (enforced by
/// MetaHttpPolicy) and is never logged or exported.
/// </summary>
internal sealed class StratzTokenStore(AppSettings settings, Action saveSettings)
{
    public const int MaxLength = 4096;
    private static readonly byte[] Entropy = "Watchtower.STRATZ.token.v1"u8.ToArray();

    public bool HasToken => settings.Data.StratzTokenProtected is not null;

    /// <summary>Trims a pasted token and drops a leading "Bearer "; null if it cannot be a token.</summary>
    public static string? Normalize(string? token)
    {
        var text = token?.Trim();
        if (text is not null && text.StartsWith("Bearer", StringComparison.OrdinalIgnoreCase) && (text.Length == 6 || char.IsWhiteSpace(text[6])))
        {
            text = text[6..].Trim();
        }

        return string.IsNullOrEmpty(text) || text.Length > MaxLength || text.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) ? null : text;
    }

    public static string Protect(string token) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Entropy, DataProtectionScope.CurrentUser));

    public static string? Unprotect(string? protectedToken)
    {
        if (string.IsNullOrEmpty(protectedToken))
        {
            return null;
        }

        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protectedToken), Entropy, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null; // another Windows user or PC: the token has to be entered again
        }
    }

    /// <summary>Stores the token; returns false when it does not look like a token.</summary>
    public bool Save(string? token)
    {
        if (Normalize(token) is not { } normalized)
        {
            return false;
        }

        settings.Data.StratzTokenProtected = Protect(normalized);
        saveSettings();
        return true;
    }

    public string? Load() => Unprotect(settings.Data.StratzTokenProtected);

    public void Clear()
    {
        settings.Data.StratzTokenProtected = null;
        saveSettings();
    }
}
