using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ClipShelf;

internal sealed record TextPreviewResult(string RecordId, string Text, bool Truncated, bool IsFile = false,
    bool IsLarge = false, bool HasPrevious = false, bool HasNext = false, int SegmentIndex = 0,
    int FirstLineNumber = 1, string EncodingName = "", bool Monospace = false, string Notice = "");

// Text and raster images share the session's cancellation/version boundary, not the Office pipeline.
internal sealed class TextImagePreviewService(PreviewCacheService cache)
{
    internal const int TextLimit = 100_000;
    internal static Task<TextPreviewResult> ReadTextAsync(ClipItem item, CancellationToken token) => Task.Run(() => {
        token.ThrowIfCancellationRequested();
        string text = item.Text ?? item.Title;
        int length = Math.Min(text.Length, TextLimit);
        if (length < text.Length && length > 0 && char.IsHighSurrogate(text[length - 1])) length--;
        return new TextPreviewResult(item.Id.ToString(), text[..length], length < text.Length);
    }, token);

    internal Task<RenderedPage> RenderImageAsync(DocumentIdentity identity, int width, CancellationToken token, double zoom = 1) => Task.Run(() => {
        token.ThrowIfCancellationRequested();
        width = Math.Clamp(width, 240, 4096);
        string key = $"image-v1:{identity.Id}:{width}:z{Math.Round(Math.Clamp(zoom, .5, 4) * 1000)}";
        if (cache.Get(key) is { } cached) return new RenderedPage(identity.Id, 0, 1, cached);
        try {
            if (identity.Size > 256L * 1024 * 1024) throw new PreviewException("ImageTooLarge", "图片文件超过 256 MB，无法安全生成快速预览。");
            using var stream = new FileStream(identity.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            var frame = decoder.Frames[0];
            if ((long)frame.PixelWidth * frame.PixelHeight > 200_000_000) throw new PreviewException("ImageTooLarge", "图片像素尺寸过大，无法安全生成快速预览。");
            ushort orientation = ReadExifOrientation(frame.Metadata as BitmapMetadata);
            double scale = Math.Min(1, Math.Min((double)width / frame.PixelWidth, Math.Min(5600d / frame.PixelHeight, Math.Sqrt(14_000_000d / ((double)frame.PixelWidth * frame.PixelHeight)))));
            int targetWidth = Math.Max(1, (int)(frame.PixelWidth * scale));
            token.ThrowIfCancellationRequested();
            stream.Position = 0;
            var decoded = new BitmapImage(); decoded.BeginInit(); decoded.CacheOption = BitmapCacheOption.OnLoad;
            decoded.DecodePixelWidth = targetWidth; decoded.StreamSource = stream; decoded.EndInit(); decoded.Freeze();
            BitmapSource image = ApplyExifOrientation(decoded, orientation);
            token.ThrowIfCancellationRequested();
            cache.Put(key, image);
            return new RenderedPage(identity.Id, 0, 1, image);
        } catch (OperationCanceledException) { throw; }
        catch (FileNotFoundException) { throw; } catch (DirectoryNotFoundException) { throw; }
        catch (UnauthorizedAccessException) { throw; } catch (IOException) { throw; }
        catch (PreviewException) { throw; }
        catch (Exception) { throw new PreviewException("InvalidImage", "图片损坏或系统不支持此图片编码，无法生成预览。"); }
    }, token);

    internal static ushort ReadExifOrientation(BitmapMetadata? metadata)
    {
        if (metadata is null) return 1;
        try
        {
            if (metadata.ContainsQuery("/app1/ifd/{ushort=274}") && metadata.GetQuery("/app1/ifd/{ushort=274}") is ushort value) return value;
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or IOException) { }
        return 1;
    }

    internal static BitmapSource ApplyExifOrientation(BitmapSource source, ushort orientation)
    {
        Transform? transform = orientation switch
        {
            2 => new ScaleTransform(-1, 1),
            3 => new RotateTransform(180),
            4 => new ScaleTransform(1, -1),
            5 => new TransformGroup { Children = { new RotateTransform(90), new ScaleTransform(-1, 1) } },
            6 => new RotateTransform(90),
            7 => new TransformGroup { Children = { new RotateTransform(270), new ScaleTransform(-1, 1) } },
            8 => new RotateTransform(270),
            _ => null
        };
        if (transform is null) return source;
        var oriented = new TransformedBitmap(source, transform);
        oriented.Freeze();
        return oriented;
    }
}
