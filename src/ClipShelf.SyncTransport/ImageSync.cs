using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using SyncProtocolContract;

namespace ClipShelf.SyncTransport;

// sync-image-and-selective-v1 §2. Kept outside the frozen protocol v1 contract: these
// messages exist only between peers whose Hello declares the "image" capability.
internal sealed record ImageEventMessage(Guid MessageId, DateTimeOffset SentAtUtc, Guid EventId, Guid OriginDeviceId, ulong Sequence,
    DateTimeOffset CapturedAtUtc, string ContentHash, int ByteLength, int ChunkCount, int Width, int Height) : ProtocolMessage(MessageId, SentAtUtc)
{
    public override string MessageType => "imageEvent";
    // Sequencing, dedup and conflicts use only origin/sequence/eventId/contentHash, shared with text.
    public TextEventMessage SequenceKey => new(MessageId, SentAtUtc, EventId, OriginDeviceId, Sequence, CapturedAtUtc, ContentHash, "");
}

internal sealed record ImageChunkMessage(Guid MessageId, DateTimeOffset SentAtUtc, Guid EventId, int Index, byte[] Data) : ProtocolMessage(MessageId, SentAtUtc)
{
    public override string MessageType => "imageChunk";
}

public sealed record IncomingImage(Guid OriginDeviceId, string DeviceName, ulong Sequence, Guid EventId, string ContentHash, byte[] Png, int Width, int Height, DateTimeOffset CapturedAtUtc);

internal static class ImageCodec
{
    public const int ChunkBytes = 786_432;
    public const int MaxBytes = 33_554_432;
    public const int MaxDimension = 16_384;
    // draft-2 §2.1 / §4.1: also width × height ≤ 50,000,000.
    public const long MaxPixels = 50_000_000;
    public static bool WithinLimits(long byteLength, int width, int height) =>
        byteLength is >= 1 and <= MaxBytes && width is >= 1 and <= MaxDimension && height is >= 1 and <= MaxDimension && (long)width * height <= MaxPixels;
    // draft-2 §2.1: at most one image is decoded at a time.
    private static readonly SemaphoreSlim DecodeGate = new(1, 1);
    public const string Capability = "image";
    private static readonly byte[] Prefix = Encoding.ASCII.GetBytes("image\0");
    private static readonly JsonWriterOptions Writer = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Hash(ReadOnlySpan<byte> png)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(Prefix); sha.AppendData(png);
        return "sha256:" + Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }
    public static int ChunkCount(long byteLength) => checked((int)((byteLength + ChunkBytes - 1) / ChunkBytes));
    public static ReadOnlyMemory<byte> Chunk(ReadOnlyMemory<byte> png, int index) =>
        png.Slice(index * ChunkBytes, Math.Min(ChunkBytes, png.Length - index * ChunkBytes));

    public static bool IsImageType(ReadOnlySpan<byte> utf8, out string? type)
    {
        type = null;
        try
        {
            var reader = new Utf8JsonReader(utf8);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return false;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (reader.ValueTextEquals("messageType"))
                {
                    reader.Read();
                    if (reader.TokenType != JsonTokenType.String) return false;
                    type = reader.GetString();
                    return type is "imageEvent" or "imageChunk";
                }
                reader.Skip();
            }
        }
        catch (JsonException) { }
        return false;
    }

    public static byte[] Encode(ImageEventMessage message) => Envelope(message, w =>
    {
        w.WriteString("eventId", message.EventId.ToString("D"));
        w.WriteString("originDeviceId", message.OriginDeviceId.ToString("D"));
        w.WriteNumber("sequence", message.Sequence);
        w.WriteString("capturedAtUtc", Timestamp(message.CapturedAtUtc));
        w.WriteString("contentHash", message.ContentHash);
        w.WriteStartObject("payload");
        w.WriteString("format", "png"); w.WriteNumber("byteLength", message.ByteLength); w.WriteNumber("chunkCount", message.ChunkCount);
        w.WriteNumber("width", message.Width); w.WriteNumber("height", message.Height);
        w.WriteEndObject();
    });

    public static byte[] Encode(Guid messageId, DateTimeOffset sentAt, Guid eventId, int index, ReadOnlySpan<byte> data)
    {
        var message = new ImageChunkMessage(messageId, sentAt, eventId, index, []);
        string base64 = Convert.ToBase64String(data);
        return Envelope(message, w => { w.WriteString("eventId", eventId.ToString("D")); w.WriteNumber("index", index); w.WriteString("data", base64); });
    }

    private static byte[] Envelope(ProtocolMessage message, Action<Utf8JsonWriter> body)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, Writer))
        {
            w.WriteStartObject();
            w.WriteNumber("protocolVersion", ProtocolConstants.ProtocolVersion);
            w.WriteString("messageType", message.MessageType);
            w.WriteString("messageId", message.MessageId.ToString("D"));
            w.WriteString("sentAtUtc", Timestamp(message.SentAtUtc));
            w.WriteStartObject("body"); body(w); w.WriteEndObject();
            w.WriteEndObject();
        }
        byte[] bytes = stream.ToArray();
        if (bytes.Length > ProtocolConstants.MaxFrameBytes) throw new ProtocolException("frame_too_large", "Image frame exceeds the v1 frame limit.");
        return bytes;
    }

    public static ProtocolMessage Decode(ReadOnlySpan<byte> utf8, bool imageAllowed = true)
    {
        if (utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF)
            throw Invalid("UTF-8 BOM is not allowed.");
        try { _ = new UTF8Encoding(false, true).GetString(utf8); }
        catch (DecoderFallbackException) { throw new ProtocolException("invalid_frame", "Image message is not valid UTF-8."); }
        JsonDocument document;
        try { document = JsonDocument.Parse(utf8.ToArray(), new JsonDocumentOptions { MaxDepth = 64 }); }
        catch (JsonException) { throw Invalid("Image message is not valid JSON."); }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw Invalid("Envelope must be an object.");
            if (!root.TryGetProperty("protocolVersion", out var version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int v))
                throw Invalid("protocolVersion must be an integer.");
            if (v != ProtocolConstants.ProtocolVersion) throw new ProtocolException("unsupported_protocol_version", "Only protocol version 1 is supported.");
            string type = String(root, "messageType");
            Guid messageId = CanonicalGuid(root, "messageId");
            DateTimeOffset sentAt = Time(root, "sentAtUtc");
            if (!root.TryGetProperty("body", out var body) || body.ValueKind != JsonValueKind.Object) throw Invalid("body must be an object.");
            if (!imageAllowed && type is "imageEvent" or "imageChunk")
                throw new ProtocolException("unsupported_message_type", "Image sync is not enabled on this device.");
            return type switch
            {
                "imageEvent" => DecodeEvent(messageId, sentAt, body),
                "imageChunk" => DecodeChunk(messageId, sentAt, body),
                _ => throw new ProtocolException("unsupported_message_type", "Not an image message.")
            };
        }
    }

    private static ImageEventMessage DecodeEvent(Guid messageId, DateTimeOffset sentAt, JsonElement body)
    {
        Guid eventId = CanonicalGuid(body, "eventId"), origin = CanonicalGuid(body, "originDeviceId");
        if (!body.TryGetProperty("sequence", out var s) || s.ValueKind != JsonValueKind.Number || !s.TryGetUInt64(out ulong sequence) || sequence == 0)
            throw Invalid("sequence must be a positive integer.");
        DateTimeOffset captured = Time(body, "capturedAtUtc");
        string hash = String(body, "contentHash");
        if (!ContentHash.IsCanonical(hash)) throw Invalid("contentHash format is invalid.");
        if (!body.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Object) throw Invalid("payload must be an object.");
        if (String(payload, "format") != "png") throw Invalid("format must be png.");
        int length = Int(payload, "byteLength", 1, MaxBytes);
        int count = Int(payload, "chunkCount", 1, int.MaxValue);
        if (count != ChunkCount(length)) throw Invalid("chunkCount does not match byteLength.");
        int width = Int(payload, "width", 1, MaxDimension), height = Int(payload, "height", 1, MaxDimension);
        // Checked on the header, before any chunk is accepted.
        if ((long)width * height > MaxPixels) throw Invalid("width × height exceeds 50,000,000 pixels.");
        return new(messageId, sentAt, eventId, origin, sequence, captured, hash, length, count, width, height);
    }

    private static ImageChunkMessage DecodeChunk(Guid messageId, DateTimeOffset sentAt, JsonElement body)
    {
        Guid eventId = CanonicalGuid(body, "eventId");
        int index = Int(body, "index", 0, int.MaxValue);
        string data = String(body, "data", allowEmpty: false);
        // RFC 4648 §4 with padding, no whitespace: only the canonical encoding round-trips.
        if (data.Length % 4 != 0 || data.AsSpan().IndexOfAnyExcept("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/=") >= 0)
            throw Invalid("Chunk data is not standard padded Base64.");
        byte[] bytes;
        try { bytes = Convert.FromBase64String(data); } catch (FormatException) { throw Invalid("Chunk data is not Base64."); }
        if (Convert.ToBase64String(bytes) != data) throw Invalid("Chunk data is not canonical Base64.");
        return new(messageId, sentAt, eventId, index, bytes);
    }

    internal static ProtocolException Invalid(string message) => new("invalid_message", message);
    private static string String(JsonElement parent, string name, bool allowEmpty = false)
    {
        if (!parent.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String || (!allowEmpty && string.IsNullOrEmpty(value.GetString())))
            throw Invalid(name + " must be a non-empty string.");
        return value.GetString()!;
    }
    private static int Int(JsonElement parent, string name, int min, int max)
    {
        if (!parent.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out long n) || n < min || n > max)
            throw Invalid(name + " is out of range.");
        return (int)n;
    }
    private static Guid CanonicalGuid(JsonElement parent, string name)
    {
        string text = String(parent, name);
        if (!Guid.TryParseExact(text, "D", out Guid id) || id == Guid.Empty || text != id.ToString("D")) throw Invalid(name + " must be a lowercase canonical UUID.");
        return id;
    }
    private static DateTimeOffset Time(JsonElement parent, string name)
    {
        if (!DateTimeOffset.TryParseExact(String(parent, name), ProtocolConstants.TimestampFormat, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
            throw new ProtocolException("invalid_timestamp", name + " must be UTC with Z and milliseconds.");
        return parsed;
    }
    private static string Timestamp(DateTimeOffset value) => value.ToUniversalTime().ToString(ProtocolConstants.TimestampFormat, CultureInfo.InvariantCulture);

    // draft-2 §2.3: only the PNG default image must decode fully (APNG is accepted and shown static);
    // the bytes are never rewritten. Returns the decoded size; throws invalid_message when not decodable.
    public static async Task<(int Width, int Height)> DecodePngAsync(byte[] png, CancellationToken ct)
    {
        await DecodeGate.WaitAsync(ct);
        try
        {
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            await stream.WriteAsync(png.AsBuffer()).AsTask(ct);
            stream.Seek(0);
            var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(Windows.Graphics.Imaging.BitmapDecoder.PngDecoderId, stream).AsTask(ct);
            _ = await decoder.GetPixelDataAsync().AsTask(ct);
            return ((int)decoder.PixelWidth, (int)decoder.PixelHeight);
        }
        catch (Exception e) when (e is not OperationCanceledException) { throw Invalid("Image is not a decodable PNG."); }
        finally { DecodeGate.Release(); }
    }
}

// Receiver side of §2.3: the frames after an imageEvent must be exactly its chunks, in order.
// Partial bytes live in a temporary file under the sync directory and are deleted on any failure.
internal sealed class ImageAssembler : IDisposable
{
    private readonly ImageEventMessage header;
    private readonly string path;
    private readonly FileStream file;
    private int next;
    public ImageEventMessage Header => header;
    public bool Complete => next == header.ChunkCount;

    public ImageAssembler(ImageEventMessage header, string temporaryDirectory)
    {
        this.header = header;
        Directory.CreateDirectory(temporaryDirectory);
        path = Path.Combine(temporaryDirectory, $"{header.EventId:N}.{Guid.NewGuid():N}.part");
        file = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose);
    }

    // Rejects anything other than the next chunk of this event (§2.3, §6.1 must-reject cases).
    public void Add(object frame)
    {
        if (frame is not ImageChunkMessage chunk) throw ImageCodec.Invalid("Another frame arrived inside an image transfer.");
        if (chunk.EventId != header.EventId) throw ImageCodec.Invalid("Chunk belongs to a different image event.");
        if (Complete || chunk.Index != next) throw ImageCodec.Invalid("Chunk index skipped or repeated.");
        int expected = next == header.ChunkCount - 1 ? header.ByteLength - next * ImageCodec.ChunkBytes : ImageCodec.ChunkBytes;
        if (chunk.Data.Length != expected) throw ImageCodec.Invalid("Chunk length does not match its position.");
        file.Write(chunk.Data); next++;
    }

    public byte[] Finish()
    {
        if (!Complete || file.Length != header.ByteLength) throw ImageCodec.Invalid("Image transfer is incomplete.");
        byte[] png = new byte[header.ByteLength];
        file.Position = 0; file.ReadExactly(png);
        if (!ContentHash.FixedTimeEquals(ImageCodec.Hash(png), header.ContentHash))
            throw new ProtocolException("content_hash_mismatch", "Image bytes do not match contentHash.");
        return png;
    }

    public void Dispose() { file.Dispose(); try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}
