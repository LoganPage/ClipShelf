using System.Text.Json;
namespace ClipShelf.SyncTransport;

// Settings can inspect/remove trust while sync is off, without opening sockets or CNG keys.
public static class TransportCatalog
{
    public static IReadOnlyList<PairedDevice> ReadPeers(string directory)
    {
        string path = Path.Combine(directory, "sync-state.json");
        if (!File.Exists(path)) return Array.Empty<PairedDevice>();
        if (new FileInfo(path).Length > StateStore.MaxStateBytes) throw new InvalidDataException("State size limit exceeded.");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.GetProperty("PairedDevices").Deserialize<PairedDevice[]>() ?? [];
    }
    public static void RemovePeer(string directory, Guid peer)
    {
        if (!File.Exists(Path.Combine(directory, "sync-state.json"))) return;
        using var state = new StateStore(directory);
        state.RemovePeer(peer);
    }
}
