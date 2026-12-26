using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace ClipShelf;

/// <summary>A folder whose new files enter the history, with what it takes in and what happens to them.</summary>
public sealed class WatchedFolder
{
    /// <summary>Screenshot-named images only.</summary>
    public const string Screenshots = "Screenshots";
    /// <summary>Any image.</summary>
    public const string Images = "Images";
    /// <summary>Any file: images become image records, the rest file records.</summary>
    public const string Files = "Files";
    /// <summary>How many folders can be watched at once, as on the Mac.</summary>
    public const int Maximum = 8;

    public string Path { get; set; } = "";
    /// <summary>Shown instead of the folder's own name; null or empty keeps that name.</summary>
    public string? Name { get; set; }
    /// <summary>Off keeps the folder and its rules in the list but takes nothing in.</summary>
    public bool Enabled { get; set; } = true;
    public string Content { get; set; } = Images;
    /// <summary>Also put each new record on the clipboard, as screenshots always did.</summary>
    public bool CopyToClipboard { get; set; }
    /// <summary>Also take files that land in folders inside this one.</summary>
    public bool IncludeSubfolders { get; set; }
    /// <summary>Periodically scan directory metadata for folders whose provider does not reliably raise FileSystemWatcher events.</summary>
    public bool PollForChanges { get; set; }

    internal WatchedFolder Clone() => new() { Path = Path, Name = Name, Enabled = Enabled, Content = Content, CopyToClipboard = CopyToClipboard, IncludeSubfolders = IncludeSubfolders, PollForChanges = PollForChanges };

    internal static string NormalizeContent(string? value) =>
        string.Equals(value, Screenshots, StringComparison.OrdinalIgnoreCase) ? Screenshots
        : string.Equals(value, Files, StringComparison.OrdinalIgnoreCase) ? Files : Images;

    /// <summary>The full path without a trailing separator, or null when the text is not a usable path.</summary>
    internal static string? NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path)); }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException) { return null; }
    }

    private static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff", ".heic", ".heif" };
    // Names browsers and downloaders give files still on their way; the finished file turns up under its own name.
    private static readonly string[] UnfinishedExtensions = { ".crdownload", ".download", ".part", ".partial", ".tmp", ".opdownload", ".filepart", ".aria2", ".!ut" };
    private static readonly string[] ScreenshotPrefixes = { "屏幕截图", "截图", "截屏", "屏幕快照", "screenshot", "screen shot" };

    internal static bool IsImage(string path) => ImageExtensions.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>iPhone images. Windows decodes 8-bit ones; HDR screenshots (10-bit 4:4:4) have no system decoder.</summary>
    internal static bool IsHeic(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() is ".heic" or ".heif";

    internal static bool IsUnfinished(string path) => UnfinishedExtensions.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    internal static bool IsImportable(string path, string content)
    {
        string name = System.IO.Path.GetFileName(path);
        return NormalizeContent(content) switch
        {
            Screenshots => IsImage(path) && ScreenshotPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)),
            Images => IsImage(path),
            // Not Office's "~$" lock files either.
            _ => !UnfinishedExtensions.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)
                && !name.StartsWith("~$", StringComparison.Ordinal)
        };
    }

    /// <summary>
    /// Tells copies of one file apart from different files without reading all of a large one:
    /// its size and the first and last 64 KB. Null when the file cannot be read.
    /// </summary>
    internal static string? Fingerprint(string path)
    {
        const int chunk = 64 * 1024;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            long size = stream.Length;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[chunk];
            hash.AppendData(buffer, 0, stream.ReadAtLeast(buffer, chunk, throwOnEndOfStream: false));
            if (size > chunk)
            {
                stream.Seek(Math.Max(chunk, size - chunk), SeekOrigin.Begin);
                hash.AppendData(buffer, 0, stream.ReadAtLeast(buffer, chunk, throwOnEndOfStream: false));
            }
            return size + "-" + Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }
}
