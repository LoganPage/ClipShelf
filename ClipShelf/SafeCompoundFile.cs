using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace ClipShelf;

/// <summary>Read-only, bounded MS-CFB (OLE2 Compound File Binary Format, v3/v4) reader.</summary>
internal sealed class SafeCompoundFile : IDisposable
{
    internal static ReadOnlySpan<byte> Magic => [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];
    internal const long TotalLimit = SafeOoxmlPackage.TotalLimit;
    internal const long StreamLimit = SafeOoxmlPackage.EntryLimit;
    internal const int MaxDirectoryEntries = 10000;
    private const uint MaxRegSect = 0xFFFFFFFA;
    private const uint EndOfChain = 0xFFFFFFFE;
    private const uint FreeSect = 0xFFFFFFFF;

    internal sealed record Entry(string Name, byte ObjectType, uint StartSector, long Size, uint LeftSibling, uint RightSibling, uint Child);

    private readonly FileStream file;
    private readonly int majorVersion;
    private readonly int sectorSize;
    private readonly int miniSectorSize;
    private readonly uint miniSectorCutoff;
    private readonly uint[] fat;
    private readonly uint[] miniFat;
    private readonly List<Entry> entries;
    private readonly Dictionary<string, Entry> rootStreams = new(StringComparer.OrdinalIgnoreCase);
    private byte[]? miniStream;

    internal static bool HasMagic(ReadOnlySpan<byte> header) => header.Length >= 8 && header[..8].SequenceEqual(Magic);

    internal static byte[] PeekHeader(string path, int count = 16)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new byte[count];
        int read = stream.Read(buffer, 0, count);
        return read == count ? buffer : buffer[..read];
    }

    internal SafeCompoundFile(string path, CancellationToken token = default)
    {
        using var timing = PreviewMetrics.Measure("cfb-open");
        file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        try
        {
            if (file.Length < 512) throw Invalid("复合文档头不完整。");
            if (file.Length > TotalLimit) throw SafeOoxmlPackage.Limit();

            var header = new byte[512];
            file.ReadExactly(header);
            if (!HasMagic(header)) throw Invalid("文件不是有效的 OLE2 复合文档。");

            majorVersion = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(26, 2));
            ushort byteOrder = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(28, 2));
            ushort sectorShift = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(30, 2));
            ushort miniSectorShift = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(32, 2));
            if (byteOrder != 0xFFFE) throw Invalid("复合文档字节序不受支持。");
            if ((majorVersion == 3 && sectorShift != 9) || (majorVersion == 4 && sectorShift != 12) || sectorShift is < 7 or > 16)
                throw Invalid("复合文档扇区大小无效。");
            if (miniSectorShift is < 4 or > 12 || miniSectorShift > sectorShift)
                throw Invalid("复合文档迷你扇区大小无效。");

            sectorSize = 1 << sectorShift;
            miniSectorSize = 1 << miniSectorShift;
            uint fatSectorCount = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(44, 4));
            uint firstDirSector = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(48, 4));
            miniSectorCutoff = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(56, 4));
            uint firstMiniFatSector = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(60, 4));
            uint miniFatSectorCount = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(64, 4));
            uint firstDifatSector = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(68, 4));
            uint difatSectorCount = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(72, 4));

            long maxSectors = Math.Max(1, (file.Length + sectorSize - 1) / sectorSize);
            if (fatSectorCount == 0 || fatSectorCount > maxSectors || difatSectorCount > maxSectors)
                throw Invalid("复合文档分配表数量异常。");

            var fatSectors = new List<uint>((int)Math.Min(fatSectorCount, 4096));
            for (int i = 0; i < 109 && fatSectors.Count < fatSectorCount; i++)
            {
                uint sect = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(76 + i * 4, 4));
                if (sect <= MaxRegSect) fatSectors.Add(sect);
            }

            uint difatSect = firstDifatSector;
            var visitedDifat = new HashSet<uint>();
            int difatEntriesPerSector = (sectorSize / 4) - 1;
            var sectorBuffer = new byte[sectorSize];
            for (uint d = 0; d < difatSectorCount && difatSect <= MaxRegSect && fatSectors.Count < fatSectorCount; d++)
            {
                token.ThrowIfCancellationRequested();
                if (!visitedDifat.Add(difatSect)) throw Invalid("复合文档 DIFAT 链存在循环。");
                ReadSector(difatSect, sectorBuffer);
                for (int i = 0; i < difatEntriesPerSector && fatSectors.Count < fatSectorCount; i++)
                {
                    uint sect = BinaryPrimitives.ReadUInt32LittleEndian(sectorBuffer.AsSpan(i * 4, 4));
                    if (sect <= MaxRegSect) fatSectors.Add(sect);
                }
                difatSect = BinaryPrimitives.ReadUInt32LittleEndian(sectorBuffer.AsSpan(difatEntriesPerSector * 4, 4));
            }

            int entriesPerFatSector = sectorSize / 4;
            long totalFatEntries = (long)fatSectors.Count * entriesPerFatSector;
            if (totalFatEntries <= 0 || totalFatEntries > 4_000_000) throw SafeOoxmlPackage.Limit();
            fat = new uint[totalFatEntries];
            for (int i = 0; i < fatSectors.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                ReadSector(fatSectors[i], sectorBuffer);
                int baseIndex = i * entriesPerFatSector;
                for (int j = 0; j < entriesPerFatSector; j++)
                    fat[baseIndex + j] = BinaryPrimitives.ReadUInt32LittleEndian(sectorBuffer.AsSpan(j * 4, 4));
            }

            if (firstMiniFatSector <= MaxRegSect && miniFatSectorCount > 0)
            {
                long miniFatLimit = Math.Min(StreamLimit, (long)miniFatSectorCount * sectorSize);
                byte[] miniFatBytes = ReadRegularChain(firstMiniFatSector, miniFatLimit, StreamLimit, token);
                miniFat = new uint[miniFatBytes.Length / 4];
                for (int i = 0; i < miniFat.Length; i++)
                    miniFat[i] = BinaryPrimitives.ReadUInt32LittleEndian(miniFatBytes.AsSpan(i * 4, 4));
            }
            else
            {
                miniFat = Array.Empty<uint>();
            }

            byte[] dirBytes = ReadRegularChain(firstDirSector, -1, (long)MaxDirectoryEntries * 128, token);
            int dirCount = dirBytes.Length / 128;
            if (dirCount == 0) throw Invalid("复合文档缺少目录项。");
            entries = new List<Entry>(dirCount);
            for (int i = 0; i < dirCount; i++)
            {
                int off = i * 128;
                byte objType = dirBytes[off + 66];
                ushort nameLen = BinaryPrimitives.ReadUInt16LittleEndian(dirBytes.AsSpan(off + 64, 2));
                string name = "";
                if (objType != 0 && nameLen >= 2 && nameLen <= 64)
                {
                    int charBytes = Math.Min(64, (int)nameLen) - 2;
                    if (charBytes > 0) name = Encoding.Unicode.GetString(dirBytes, off, charBytes).TrimEnd('\0');
                }
                uint left = BinaryPrimitives.ReadUInt32LittleEndian(dirBytes.AsSpan(off + 68, 4));
                uint right = BinaryPrimitives.ReadUInt32LittleEndian(dirBytes.AsSpan(off + 72, 4));
                uint child = BinaryPrimitives.ReadUInt32LittleEndian(dirBytes.AsSpan(off + 76, 4));
                uint startSect = BinaryPrimitives.ReadUInt32LittleEndian(dirBytes.AsSpan(off + 116, 4));
                long size = majorVersion == 3
                    ? BinaryPrimitives.ReadUInt32LittleEndian(dirBytes.AsSpan(off + 120, 4))
                    : checked((long)BinaryPrimitives.ReadUInt64LittleEndian(dirBytes.AsSpan(off + 120, 8)));
                entries.Add(new Entry(name, objType, startSect, size, left, right, child));
            }

            if (entries[0].ObjectType != 5) throw Invalid("复合文档缺少根存储。");
            IndexRootChildren();
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    private void IndexRootChildren()
    {
        uint child = entries[0].Child;
        if (child < entries.Count)
        {
            var stack = new Stack<uint>();
            var visited = new HashSet<uint>();
            stack.Push(child);
            while (stack.Count > 0)
            {
                uint id = stack.Pop();
                if (id >= entries.Count || !visited.Add(id)) continue;
                var entry = entries[(int)id];
                if (entry.ObjectType == 2 && entry.Name.Length > 0)
                    rootStreams.TryAdd(entry.Name, entry);
                if (entry.LeftSibling < entries.Count) stack.Push(entry.LeftSibling);
                if (entry.RightSibling < entries.Count) stack.Push(entry.RightSibling);
            }
        }
        // Fallback: if a quirky writer omitted sibling links, still index top-level stream names not yet seen.
        for (int i = 1; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.ObjectType == 2 && entry.Name.Length > 0)
                rootStreams.TryAdd(entry.Name, entry);
        }
    }

    internal bool HasStream(string name) => rootStreams.ContainsKey(name);

    internal long StreamSize(string name) => rootStreams.TryGetValue(name, out var e) ? e.Size : 0;

    internal byte[] ReadStream(string name, CancellationToken token, long maxBytes = StreamLimit)
    {
        if (!rootStreams.TryGetValue(name, out var entry))
            throw new PreviewException("MissingRelationship", $"文档缺少必需数据流：{name}。");
        return ReadEntry(entry, token, maxBytes);
    }

    internal byte[]? TryReadStream(string name, CancellationToken token, long maxBytes = StreamLimit) =>
        rootStreams.TryGetValue(name, out var entry) ? ReadEntry(entry, token, maxBytes) : null;

    private byte[] ReadEntry(Entry entry, CancellationToken token, long maxBytes)
    {
        token.ThrowIfCancellationRequested();
        if (entry.Size == 0) return Array.Empty<byte>();
        if (entry.Size < 0 || entry.Size > maxBytes || entry.Size > StreamLimit) throw SafeOoxmlPackage.Limit();
        if (entry.Size < miniSectorCutoff && entry.ObjectType == 2)
            return ReadMiniChain(entry.StartSector, entry.Size, token);
        return ReadRegularChain(entry.StartSector, entry.Size, maxBytes, token);
    }

    private void ReadSector(uint sector, byte[] buffer)
    {
        long offset = (long)(sector + 1) * sectorSize;
        if (offset < 0 || offset >= file.Length) throw Invalid("复合文档扇区越界。");
        file.Position = offset;
        int read = 0;
        while (read < buffer.Length)
        {
            int n = file.Read(buffer, read, buffer.Length - read);
            if (n == 0) break;
            read += n;
        }
        if (read < buffer.Length) Array.Clear(buffer, read, buffer.Length - read);
    }

    private byte[] ReadRegularChain(uint startSector, long expectedLength, long maxBytes, CancellationToken token)
    {
        if (startSector is EndOfChain or FreeSect)
            return expectedLength > 0 ? throw Invalid("复合文档数据流起始扇区无效。") : Array.Empty<byte>();

        long cap = expectedLength >= 0 ? Math.Min(expectedLength, maxBytes) : maxBytes;
        using var output = new MemoryStream((int)Math.Min(Math.Max(cap, 0), 1024 * 1024));
        var buffer = new byte[sectorSize];
        var visited = new HashSet<uint>();
        uint current = startSector;
        while (current <= MaxRegSect)
        {
            token.ThrowIfCancellationRequested();
            if (current >= fat.Length) throw Invalid("复合文档 FAT 索引越界。");
            if (!visited.Add(current)) throw Invalid("复合文档扇区链存在循环。");
            ReadSector(current, buffer);
            long remaining = cap - output.Length;
            if (remaining <= 0)
            {
                if (expectedLength < 0) throw SafeOoxmlPackage.Limit();
                break;
            }
            int take = (int)Math.Min(sectorSize, remaining);
            output.Write(buffer, 0, take);
            if (expectedLength >= 0 && output.Length >= expectedLength) break;
            current = fat[current];
        }
        return output.ToArray();
    }

    private byte[] ReadMiniChain(uint startSector, long expectedLength, CancellationToken token)
    {
        if (miniStream is null)
        {
            var root = entries[0];
            if (root.Size <= 0 || root.StartSector > MaxRegSect) throw Invalid("复合文档缺少迷你流。");
            if (root.Size > StreamLimit) throw SafeOoxmlPackage.Limit();
            miniStream = ReadRegularChain(root.StartSector, root.Size, StreamLimit, token);
        }
        if (startSector is EndOfChain or FreeSect)
            return expectedLength > 0 ? throw Invalid("复合文档迷你流起始扇区无效。") : Array.Empty<byte>();

        var output = new byte[expectedLength];
        int written = 0;
        var visited = new HashSet<uint>();
        uint current = startSector;
        while (current <= MaxRegSect && written < expectedLength)
        {
            token.ThrowIfCancellationRequested();
            if (current >= miniFat.Length) throw Invalid("复合文档 MiniFAT 索引越界。");
            if (!visited.Add(current)) throw Invalid("复合文档迷你扇区链存在循环。");
            long offset = (long)current * miniSectorSize;
            if (offset < 0 || offset >= miniStream.Length) throw Invalid("复合文档迷你扇区越界。");
            int take = (int)Math.Min(miniSectorSize, Math.Min(expectedLength - written, miniStream.Length - offset));
            Buffer.BlockCopy(miniStream, (int)offset, output, written, take);
            written += take;
            current = miniFat[current];
        }
        return output;
    }

    private static PreviewException Invalid(string message) => new("InvalidPackage", message);

    public void Dispose() => file.Dispose();
}
