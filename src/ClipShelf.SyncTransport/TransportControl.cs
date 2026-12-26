using System.Text;
using System.Text.Json;
using SyncProtocolContract;
namespace ClipShelf.SyncTransport;

internal sealed record SequenceFloor(Guid OriginDeviceId, ulong Floor);
internal static class TransportControl
{
    public static object Decode(byte[] bytes, bool imageAllowed = true)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            throw new ProtocolException("invalid_message", "UTF-8 BOM is not allowed.");
        try { _ = new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException) { throw new ProtocolException("invalid_frame", "Frame is not valid UTF-8."); }
        JsonDocument json;
        try { json = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 64 }); }
        catch (JsonException) { throw new ProtocolException("invalid_message", "Frame is not valid JSON."); }
        using (json)
        {
            var root = json.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("transport", out var version) && !root.TryGetProperty("protocolVersion", out _))
            {
                if (bytes.Length > 4096 || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int v) || v != 1 ||
                    !root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String || type.GetString() != "sequence-floor" ||
                    !root.TryGetProperty("originDeviceId", out var id) || id.ValueKind != JsonValueKind.String ||
                    !Guid.TryParseExact(id.GetString(), "D", out Guid origin) || origin == Guid.Empty || id.GetString() != origin.ToString("D") ||
                    !root.TryGetProperty("floor", out var floor) || floor.ValueKind != JsonValueKind.Number || !floor.TryGetUInt64(out ulong value))
                    throw new AuthenticationFailure("Invalid transport control frame.");
                return new SequenceFloor(origin, value);
            }
        }
        if (ImageCodec.IsImageType(bytes, out _)) return ImageCodec.Decode(bytes, imageAllowed);
        return ProtocolCodec.Decode(bytes);
    }
    public static byte[] Encode(Guid origin, ulong floor) => JsonSerializer.SerializeToUtf8Bytes(new { transport = 1, type = "sequence-floor", originDeviceId = origin.ToString("D"), floor });
}
