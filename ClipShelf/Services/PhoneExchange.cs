using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ClipShelf;

internal enum PhoneAction { None, Import, Deliver }
internal readonly record struct PhoneDecision(PhoneAction Action, string? Text, PhoneExchangeState Next);

/// <summary>
/// What the phone's clipboard was last known to hold, as hashes. DeliveredOver is what it held before
/// the last delivery; it is null when the phone's current content came from the phone itself.
/// </summary>
internal sealed record PhoneExchangeState(string? Known = null, string? DeliveredOver = null);

/// <summary>
/// Decides one clipboard exchange. The phone reports its clipboard on every trigger, so a report that
/// differs from the last known content is a new copy on the phone and always wins over pending PC text.
/// </summary>
internal static class PhoneExchange
{
    internal const string NonText = "non-text";
    private static readonly TimeSpan ScreenshotAge = TimeSpan.FromMinutes(3);
    private static readonly string[] ImageTypes = { "image", "photo", "图像", "图片", "照片", "影像", "圖像" };
    private static readonly string[] OtherTypes = { "pdf", "file", "文件", "檔案", "video", "视频", "影片", "contact", "联系人", "location", "位置" };

    /// <summary>The newest screenshot is asked for only right after it was taken, and only once.</summary>
    internal static bool WantsScreenshot(string? taken, string? last, DateTimeOffset now) =>
        !string.IsNullOrWhiteSpace(taken) && taken != last
        && DateTimeOffset.TryParse(taken, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeLocal, out var time)
        && now - time < ScreenshotAge && time - now < ScreenshotAge;

    /// <summary>Whether the phone's clipboard holds an image. Shortcuts may turn an image into its file name when asked for text.</summary>
    internal static bool IsClipboardImage(string? type, string? text, bool hasItems)
    {
        bool Has(string[] words) => type is not null && words.Any(word => type.Contains(word, StringComparison.OrdinalIgnoreCase));
        return hasItems && (Has(ImageTypes) || string.IsNullOrWhiteSpace(text) && !Has(OtherTypes));
    }

    internal static PhoneDecision Decide(PhoneExchangeState state, string? reported, bool hasNonText, string? pending)
    {
        string? current = !string.IsNullOrWhiteSpace(reported) ? Hash(reported) : hasNonText ? NonText : null;
        if (current is not null && current != state.Known)
        {
            // The last delivery never reached the phone's clipboard: this is old content, not a new copy.
            if (current == state.DeliveredOver) return new(PhoneAction.None, null, new(current));
            if (current == NonText || pending is not null && current == Hash(pending)) return new(PhoneAction.None, null, new(current));
            return new(PhoneAction.Import, reported, new(current));
        }
        if (pending is null || Hash(pending) == state.Known) return new(PhoneAction.None, null, state);
        return new(PhoneAction.Deliver, pending, new(Hash(pending), state.Known));
    }

    /// <summary>Line endings and outer whitespace can change on the way through Shortcuts.</summary>
    internal static string Hash(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n").Replace('\r', '\n').Trim())));
}

/// <summary>The access token and exchange state, kept apart from settings.json so older builds cannot drop them.</summary>
internal sealed class PhoneLinkFile
{
    public string Token { get; set; } = NewToken();
    public string? Known { get; set; }
    public string? DeliveredOver { get; set; }
    /// <summary>When the last received screenshot was taken, as the phone wrote it.</summary>
    public string? LastShot { get; set; }
    /// <summary>Hash of the last image received from the phone's clipboard.</summary>
    public string? ClipImage { get; set; }
    /// <summary>Signature of the last PC image put on the phone's clipboard.</summary>
    public string? DeliveredImage { get; set; }

    internal static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    internal static PhoneLinkFile Load(string path)
    {
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<PhoneLinkFile>(File.ReadAllText(path)) is { Token.Length: 32 } saved) return saved;
        }
        catch (JsonException) { }
        var created = new PhoneLinkFile();
        created.Save(path);
        return created;
    }

    internal void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this));
        File.Move(path + ".tmp", path, true);
    }
}
