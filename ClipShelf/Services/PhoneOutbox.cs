using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ClipShelf;

/// <summary>One image waiting for the phone: the bytes of a clipboard image, or a copied file read when it is fetched.</summary>
internal sealed record PhoneImage(string Name, byte[]? Bytes, string? Path)
{
    internal const int MaximumCount = 50;
    private const long MaxFileBytes = 100L * 1024 * 1024;
    // Photos takes these as they are; anything else Windows can decode goes out as PNG.
    private static readonly Dictionary<string, string> Native = new(StringComparer.OrdinalIgnoreCase)
    { [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".gif"] = "image/gif", [".heic"] = "image/heic", [".heif"] = "image/heif" };

    internal string ContentType => Native[System.IO.Path.GetExtension(Name)];

    private static string NewName(string extension) => Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant() + extension;
    internal static PhoneImage FromPng(byte[] png) => new(NewName(".png"), png, null);

    internal static PhoneImage? FromFile(string path)
    {
        try
        {
            if (!WatchedFolder.IsImage(path) || new FileInfo(path) is not { Exists: true, Length: > 0 and <= MaxFileBytes }) return null;
            string extension = System.IO.Path.GetExtension(path).ToLowerInvariant();
            return new(NewName(Native.ContainsKey(extension) ? extension : ".png"), null, path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    internal byte[] Read()
    {
        byte[] bytes = Bytes ?? File.ReadAllBytes(Path!);
        return Path is null || Native.ContainsKey(System.IO.Path.GetExtension(Path)) ? bytes : NativeClipboard.EncodePng(NativeClipboard.DecodeImage(bytes));
    }

    /// <summary>
    /// Size plus coarse brightness. A PC image put on the phone's clipboard comes back re-encoded as JPEG on the
    /// next trigger; this recognizes it so it is not taken for a new copy.
    /// </summary>
    internal static string? Signature(byte[] bytes)
    {
        try
        {
            const int cells = 32;
            BitmapSource image = NativeClipboard.DecodeImage(bytes);
            image = TextImagePreviewService.ApplyExifOrientation(image, TextImagePreviewService.ReadExifOrientation(image.Metadata as BitmapMetadata));
            var gray = new FormatConvertedBitmap(image, PixelFormats.Gray8, null, 0);
            int width = gray.PixelWidth, height = gray.PixelHeight, stride = (width + 3) & ~3;
            var pixels = new byte[checked(stride * height)]; gray.CopyPixels(pixels, stride, 0);
            var sums = new long[cells * cells]; var counts = new int[cells * cells];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                { int cell = (int)((long)y * cells / height) * cells + (int)((long)x * cells / width); sums[cell] += pixels[y * stride + x]; counts[cell]++; }
            return $"{width}x{height}:" + Convert.ToBase64String(sums.Select((sum, i) => (byte)(counts[i] == 0 ? 0 : sum / counts[i])).ToArray());
        }
        catch (Exception error) when (error is IOException or NotSupportedException or ArgumentException or InvalidOperationException or FormatException or OverflowException or System.Runtime.InteropServices.ExternalException) { return null; }
    }

    internal static bool Matches(string? left, string? right)
    {
        const int tolerance = 12;
        if (left?.Split(':') is not [var leftSize, var leftCells] || right?.Split(':') is not [var rightSize, var rightCells] || leftSize != rightSize) return false;
        return Convert.FromBase64String(leftCells).Zip(Convert.FromBase64String(rightCells)).All(pair => Math.Abs(pair.First - pair.Second) <= tolerance);
    }
}

/// <summary>The latest copy on the PC, waiting for the phone's next trigger. Several images go to the album, one to the clipboard.</summary>
internal sealed record PcCopy(string? Text, IReadOnlyList<PhoneImage> Images, bool Album)
{
    /// <summary>Stands in for the text when deciding; unique, so an image is never mistaken for known content.</summary>
    internal string Key { get; } = Text ?? "\u0001image:" + Guid.NewGuid();
    internal static PcCopy FromText(string text) => new(text, Array.Empty<PhoneImage>(), false);
    internal static PcCopy FromImages(IReadOnlyList<PhoneImage> images) => new(null, images, images.Count > 1);
}

/// <summary>Images announced to the phone, with the clipboard state from before in case they are never fetched.</summary>
internal sealed record PhoneHandover(PcCopy Copy, string? Known, string? DeliveredOver, string? DeliveredImage)
{
    internal HashSet<string> Left { get; } = Copy.Images.Select(image => image.Name).ToHashSet();
    internal DateTime Announced { get; } = DateTime.UtcNow;
}
