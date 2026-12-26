using System.Text.RegularExpressions;

namespace ClipShelf.SyncTransport;

public sealed record SyncFilterSettings(bool SyncText, bool SyncImages, bool SkipSensitive, bool SkipNumericCodes, IReadOnlyCollection<string> ExcludedApps);

// sync-image-and-selective-v1 §4.2 and §5. Filtering happens before an event is created:
// filtered content stays in local history, gets no sequence and needs no floor notice.
public static class SyncContentFilter
{
    public static readonly string[] DefaultExcludedApps = ["1Password.exe", "Bitwarden.exe", "KeePassXC.exe", "KeePass.exe"];
    private const string B = "(?<![A-Za-z0-9_-])", E = "(?![A-Za-z0-9_-])";
    // Case-sensitive, ASCII classes only; CultureInvariant and never IgnoreCase (§5).
    private const RegexOptions Options = RegexOptions.CultureInvariant;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);
    private static readonly (string Name, Regex Pattern)[] Rules =
    [
        ("private-key", new(@"-----BEGIN [A-Z0-9 ]{0,40}PRIVATE KEY-----", Options, Timeout)),
        ("aws-key", new(B + "(?:AKIA|ASIA)[0-9A-Z]{16}" + E, Options, Timeout)),
        ("github-token", new(B + "(?:gh[pousr]_[A-Za-z0-9]{36,255}|github_pat_[A-Za-z0-9_]{22,255})" + E, Options, Timeout)),
        ("secret-key", new(B + "sk-[A-Za-z0-9_-]{20,255}" + E, Options, Timeout)),
        ("stripe-key", new(B + "(?:sk|rk)_live_[A-Za-z0-9]{16,255}" + E, Options, Timeout)),
        ("slack-token", new(B + "xox[abprs]-[A-Za-z0-9-]{10,255}" + E, Options, Timeout)),
        ("jwt", new(B + @"eyJ[A-Za-z0-9_-]{8,}\.eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}" + E, Options, Timeout)),
    ];
    private static readonly Regex Card = new("^[0-9][0-9 -]{11,22}[0-9]$", Options, Timeout);
    private static readonly Regex NumericCode = new("^[0-9]{4,8}$", Options, Timeout);

    // The §5 rule name the text hits, "numeric-code" when that option is on, or null.
    // Never returns or logs the matched fragment.
    public static string? SensitiveRule(string text, bool skipNumericCodes = false)
    {
        foreach (var (name, pattern) in Rules)
        {
            try { if (pattern.IsMatch(text)) return name; }
            catch (RegexMatchTimeoutException) { return name; } // Fail closed: treat as sensitive.
        }
        string trimmed = text.Trim();
        if (Card.IsMatch(trimmed))
        {
            string digits = trimmed.Replace(" ", "").Replace("-", "");
            if (digits.Length is >= 13 and <= 19 && Luhn(digits)) return "card";
        }
        if (skipNumericCodes && NumericCode.IsMatch(trimmed)) return "numeric-code";
        return null;
    }

    private static bool Luhn(string digits)
    {
        int sum = 0;
        for (int i = 0; i < digits.Length; i++)
        {
            int d = digits[digits.Length - 1 - i] - '0';
            if (i % 2 == 1) { d *= 2; if (d > 9) d -= 9; }
            sum += d;
        }
        return sum % 10 == 0;
    }

    // Windows: the executable file name of the foreground window's process, compared case-insensitively.
    // An unknown foreground app counts as not listed.
    public static bool IsExcludedApp(string? foregroundExe, IEnumerable<string> excluded) =>
        !string.IsNullOrEmpty(foregroundExe) && excluded.Any(e => string.Equals(e, foregroundExe, StringComparison.OrdinalIgnoreCase));

    // Reason the text must not be sent, or null to send it.
    public static string? TextBlockedReason(string text, string? foregroundExe, SyncFilterSettings settings)
    {
        if (!settings.SyncText) return "text-off";
        if (IsExcludedApp(foregroundExe, settings.ExcludedApps)) return "excluded-app";
        if (settings.SkipSensitive && SensitiveRule(text) is { } rule) return rule;
        if (settings.SkipNumericCodes && SensitiveRule(text, true) == "numeric-code") return "numeric-code";
        return null;
    }

    public static string? ImageBlockedReason(int byteLength, int width, int height, string? foregroundExe, SyncFilterSettings settings)
    {
        if (!settings.SyncImages) return "images-off";
        if (IsExcludedApp(foregroundExe, settings.ExcludedApps)) return "excluded-app";
        if (!ImageCodec.WithinLimits(byteLength, width, height)) return "too-large";
        return null;
    }
}
