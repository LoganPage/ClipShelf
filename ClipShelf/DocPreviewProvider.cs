using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ClipShelf;

internal sealed class DocPreviewProvider(PreviewCacheService cache) : IPreviewProvider
{
    static DocPreviewProvider() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private IPreviewProvider? delegated;
    private DocumentIdentity identity = null!;
    private PreviewDocumentInfo info = null!;
    private DocPaginationStateWrapper? local;

    private sealed class DocPaginationStateWrapper(DocDocumentModel model, DocxPaginationState state)
    {
        internal DocDocumentModel Model { get; } = model;
        internal DocxPaginationState State { get; } = state;
        internal DocxPaginator Paginator { get; } = new(model, state);
    }

    public bool CanPreview(string file) => Path.GetExtension(file).Equals(".doc", StringComparison.OrdinalIgnoreCase);

    public Task OpenAsync(DocumentIdentity file, CancellationToken token) => cache.Scheduler.Run(() =>
    {
        identity = file;
        byte[] header = SafeCompoundFile.PeekHeader(file.Path, 16);
        if (header.Length >= 4 && header[0] == (byte)'P' && header[1] == (byte)'K' && header[2] == 3 && header[3] == 4)
        {
            delegated = new DocxPreviewProvider(cache);
            return false;
        }

        var state = cache.Model<DocxPaginationState>(file.Id + ":doc-checkpoints") ?? new DocxPaginationState();
        DocDocumentModel model;
        if (SafeCompoundFile.HasMagic(header))
        {
            using var cfb = new SafeCompoundFile(file.Path, token);
            model = DocDocumentModel.FromCompoundFile(cfb, token);
        }
        else if (IsRtfHeader(header))
        {
            model = DocDocumentModel.FromRtfFile(file.Path, token);
        }
        else
        {
            throw new PreviewException("InvalidPackage", "文档结构损坏或不是有效的 DOC 文件，无法安全预览。");
        }

        local = new DocPaginationStateWrapper(model, state);
        info = new PreviewDocumentInfo(
            file.Id,
            "DOC",
            Path.GetFileName(file.Path),
            state.Complete ? state.Pages.Count : null,
            model.Width,
            model.Height,
            false,
            PreviewProviderRegistry.Version);
        return true;
    }, token).ContinueWith(t =>
    {
        if (t.IsFaulted) throw t.Exception!.InnerException!;
        if (t.IsCanceled) throw new OperationCanceledException(token);
        if (delegated is not null) return delegated.OpenAsync(file, token);
        return Task.CompletedTask;
    }, token, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default).Unwrap();

    public Task<PreviewDocumentInfo> GetDocumentInfoAsync(CancellationToken token) =>
        delegated is not null ? delegated.GetDocumentInfoAsync(token) : Task.FromResult(info);

    public async Task<int?> GetPageCountAsync(bool complete, CancellationToken token)
    {
        if (delegated is not null) return await delegated.GetPageCountAsync(complete, token);
        var state = local!.State;
        while (complete && !state.Complete)
        {
            await cache.Scheduler.Run(() => { Step(token); return true; }, token, 2);
            await Task.Delay(1, token);
        }
        return state.Complete ? state.Pages.Count : null;
    }

    public Task<PreviewPageResult?> GetThumbnailAsync(CancellationToken token) =>
        delegated is not null ? delegated.GetThumbnailAsync(token) : Task.FromResult<PreviewPageResult?>(null);

    public async Task<PreviewPageResult> RenderPageAsync(int page, int width, double dpi, PreviewQuality quality, long version, CancellationToken token)
    {
        if (delegated is not null) return await delegated.RenderPageAsync(page, width, dpi, quality, version, token);
        var state = local!.State;
        while (state.Pages.Count <= page && !state.Complete)
            await cache.Scheduler.Run(() => { Step(token); return true; }, token);

        var scene = state.Pages[Math.Clamp(page, 0, state.Pages.Count - 1)];
        var warnings = new HashSet<string>(scene.Warnings);
        var image = await cache.Scheduler.Run(() => PreviewSceneRenderer.Render(scene, width, token, warnings), token);
        int index = info.PageCount is int count ? Math.Clamp(page, 0, count - 1) : page;
        return new PreviewPageResult(identity.Id, index, version, image, image.PixelWidth, image.PixelHeight, quality, true, warnings.ToArray());
    }

    private void Step(CancellationToken token)
    {
        var wrap = local!;
        wrap.Paginator.Next(token);
        info = info with { PageCount = wrap.State.Complete ? wrap.State.Pages.Count : null };
        long cost = wrap.State.Pages.Sum(p => p.Nodes.Length * 128L + p.Nodes.OfType<SceneText>().Sum(t => t.Runs.Sum(r => r.Text.Length * 2L)))
            + wrap.State.Pages.SelectMany(p => p.Nodes.OfType<SceneImage>()).Select(i => i.Bytes).Distinct().Sum(bytes => bytes.LongLength);
        cache.Model(identity.Id + ":doc-checkpoints", wrap.State, cost + 4096);
        if (cost > PreviewCacheService.MemoryLimit) throw SafeOoxmlPackage.Limit();
    }

    public async Task CloseAsync()
    {
        if (delegated is not null) { await delegated.CloseAsync(); delegated = null; }
        local = null;
    }

    public async ValueTask DisposeAsync() => await CloseAsync();

    private static bool IsRtfHeader(byte[] header)
    {
        int start = header.Length >= 3 && header[0] == 0xEF && header[1] == 0xBB && header[2] == 0xBF ? 3 : 0;
        while (start < header.Length && header[start] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') start++;
        return start + 5 <= header.Length
            && header[start] == (byte)'{'
            && header[start + 1] == (byte)'\\'
            && header[start + 2] == (byte)'r'
            && header[start + 3] == (byte)'t'
            && header[start + 4] == (byte)'f';
    }
}

internal sealed class DocDocumentModel : IDocPaginationSource
{
    static DocDocumentModel() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    private const int MaxBodyBlocks = 20000;
    private const int MaxTextChars = 2_000_000;

    private readonly DocBlock[] blocks;
    public int BodyCount => blocks.Length;
    public double Width { get; } = 794;
    public double Height { get; } = 1123;
    public double Left { get; } = 96;
    public double Right { get; } = 96;
    public double Top { get; } = 96;
    public double Bottom { get; } = 96;
    public SceneRun[] Header { get; } = Array.Empty<SceneRun>();
    public SceneRun[] Footer { get; } = Array.Empty<SceneRun>();
    public HashSet<string> Warnings { get; } = new();

    private DocDocumentModel(DocBlock[] blocks, IEnumerable<string> warnings)
    {
        this.blocks = blocks;
        foreach (string warning in warnings) Warnings.Add(warning);
    }

    public DocBlock[] Parse(int index, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return [blocks[index]];
    }

    private readonly record struct CharFormat(bool Bold, bool Italic, bool Underline, double? Size, string? Color, bool Deleted)
    {
        internal static readonly CharFormat Default = new(false, false, false, null, null, false);
    }

    private readonly record struct ParaFormat(ushort Istd, string Align, double Left, double Right, double First, double Before, double After, bool PageBreakBefore, bool InTable, bool RowEnd)
    {
        internal static readonly ParaFormat Default = new(0, "left", 0, 0, 0, 0, 8, false, false, false);
    }

    private readonly record struct FcSpan<T>(uint Start, uint End, T Value);
    private readonly record struct TextPiece(string Text, uint FcStart, int ByteStep);

    private static readonly string[] LegacyIcoColors =
    [
        "#202020", "#000000", "#0000FF", "#00FFFF", "#008000", "#FF00FF", "#FF0000", "#FFFF00",
        "#FFFFFF", "#000080", "#008080", "#006400", "#800080", "#800000", "#808000", "#808080", "#C0C0C0"
    ];

    internal static DocDocumentModel FromCompoundFile(SafeCompoundFile cfb, CancellationToken token)
    {
        using var timing = PreviewMetrics.Measure("doc-parse");
        if (cfb.HasStream("EncryptedPackage") || cfb.HasStream("EncryptionInfo"))
            throw new PreviewException("Encrypted", "文档已加密，请使用默认应用打开。");
        if (!cfb.HasStream("WordDocument"))
            throw new PreviewException("InvalidPackage", "复合文档缺少 WordDocument 数据流。");

        byte[] wordDoc = cfb.ReadStream("WordDocument", token);
        if (wordDoc.Length < 68)
            throw new PreviewException("InvalidPackage", "Word 二进制文件头不完整。");

        ushort wIdent = BinaryPrimitives.ReadUInt16LittleEndian(wordDoc.AsSpan(0, 2));
        if (wIdent is not (0xA5EC or 0xA5DC))
            throw new PreviewException("InvalidPackage", "文档不是受支持的 Word 二进制格式。");

        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(wordDoc.AsSpan(0x0A, 2));
        if ((flags & 0x0100) != 0)
            throw new PreviewException("Encrypted", "文档已加密，请使用默认应用打开。");

        bool use1Table = (flags & 0x0200) != 0;
        var warnings = new HashSet<string>();

        List<TextPiece> pieces;
        List<FcSpan<CharFormat>> chpxSpans = new();
        List<FcSpan<ParaFormat>> papxSpans = new();

        if (wIdent == 0xA5EC)
        {
            ushort csw = BinaryPrimitives.ReadUInt16LittleEndian(wordDoc.AsSpan(0x20, 2));
            int cslwOff = 0x22 + csw * 2;
            if (cslwOff + 2 > wordDoc.Length) throw new PreviewException("InvalidPackage", "Word FIB 结构越界。");
            ushort cslw = BinaryPrimitives.ReadUInt16LittleEndian(wordDoc.AsSpan(cslwOff, 2));
            int rgLwStart = cslwOff + 2;
            int cbRgFcLcbOff = rgLwStart + cslw * 4;
            if (cbRgFcLcbOff + 2 > wordDoc.Length) throw new PreviewException("InvalidPackage", "Word FIB 长度表越界。");

            uint ccpText = cslw > 3 ? BinaryPrimitives.ReadUInt32LittleEndian(wordDoc.AsSpan(rgLwStart + 12, 4)) : 0;
            ushort cbRgFcLcb = BinaryPrimitives.ReadUInt16LittleEndian(wordDoc.AsSpan(cbRgFcLcbOff, 2));
            int rgFcLcbStart = cbRgFcLcbOff + 2;
            if (rgFcLcbStart + cbRgFcLcb * 8 > wordDoc.Length)
                throw new PreviewException("InvalidPackage", "Word FIB 偏移表越界。");

            (uint fc, uint lcb) Pair(int idx) => idx < cbRgFcLcb
                ? (BinaryPrimitives.ReadUInt32LittleEndian(wordDoc.AsSpan(rgFcLcbStart + idx * 8, 4)),
                   BinaryPrimitives.ReadUInt32LittleEndian(wordDoc.AsSpan(rgFcLcbStart + idx * 8 + 4, 4)))
                : (0u, 0u);

            var (fcClx, lcbClx) = Pair(33);
            var (fcChpx, lcbChpx) = Pair(12);
            var (fcPapx, lcbPapx) = Pair(13);

            string tableName = use1Table ? "1Table" : "0Table";
            byte[]? table = cfb.TryReadStream(tableName, token) ?? cfb.TryReadStream(use1Table ? "0Table" : "1Table", token);

            if (table is not null && lcbClx > 0)
            {
                pieces = ReadPieceTable(wordDoc, table, fcClx, lcbClx, ccpText, token);
                if (lcbChpx > 0) chpxSpans = ReadChpxTable(wordDoc, table, fcChpx, lcbChpx, token);
                if (lcbPapx > 0) papxSpans = ReadPapxTable(wordDoc, table, fcPapx, lcbPapx, token);
            }
            else
            {
                pieces = ReadFallbackText(wordDoc, token);
            }
        }
        else
        {
            pieces = ReadFallbackText(wordDoc, token);
        }

        var blocks = BuildBlocks(pieces, chpxSpans, papxSpans, warnings, token);
        if (blocks.Count == 0) blocks.Add(new DocParagraph(Array.Empty<SceneRun>(), "left", 0, 0, 0, 0, 8, 0));
        return new DocDocumentModel(blocks.ToArray(), warnings);
    }

    private static List<TextPiece> ReadFallbackText(byte[] wordDoc, CancellationToken token)
    {
        uint fcMin = BinaryPrimitives.ReadUInt32LittleEndian(wordDoc.AsSpan(0x18, 4));
        uint fcMac = BinaryPrimitives.ReadUInt32LittleEndian(wordDoc.AsSpan(0x1C, 4));
        if (fcMin >= fcMac || fcMac > wordDoc.Length)
            throw new PreviewException("InvalidPackage", "Word 文档缺少有效的正文区段。");
        int len = (int)Math.Min(fcMac - fcMin, MaxTextChars);
        token.ThrowIfCancellationRequested();
        string text = Encoding.GetEncoding(1252).GetString(wordDoc, (int)fcMin, len);
        return [new TextPiece(text, fcMin, 1)];
    }

    private static List<TextPiece> ReadPieceTable(byte[] wordDoc, byte[] table, uint fcClx, uint lcbClx, uint ccpText, CancellationToken token)
    {
        if ((long)fcClx + lcbClx > table.Length)
            throw new PreviewException("InvalidPackage", "Word 文本片段表（Clx）越界。");

        int pos = (int)fcClx;
        int end = pos + (int)lcbClx;
        int pcdtStart = -1;
        int pcdtLen = 0;

        while (pos < end)
        {
            token.ThrowIfCancellationRequested();
            byte clxt = table[pos++];
            if (clxt == 0x01)
            {
                if (pos + 2 > end) break;
                short cbGrpprl = BinaryPrimitives.ReadInt16LittleEndian(table.AsSpan(pos, 2));
                if (cbGrpprl < 0 || pos + 2 + cbGrpprl > end) break;
                pos += 2 + cbGrpprl;
            }
            else if (clxt == 0x02)
            {
                if (pos + 4 > end) throw new PreviewException("InvalidPackage", "Word 片段表头不完整。");
                pcdtLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(pos, 4));
                pcdtStart = pos + 4;
                break;
            }
            else
            {
                break;
            }
        }

        if (pcdtStart < 0 || pcdtLen < 4 || pcdtStart + pcdtLen > table.Length)
            throw new PreviewException("InvalidPackage", "Word 文档缺少有效的文本片段表。");

        int count = (pcdtLen - 4) / 12;
        if (count <= 0 || count > 200_000) throw SafeOoxmlPackage.Limit();

        var cp1252 = Encoding.GetEncoding(1252);
        var result = new List<TextPiece>(Math.Min(count, 1024));
        long totalChars = 0;
        long limitChars = ccpText > 0 ? Math.Min((long)ccpText, MaxTextChars) : MaxTextChars;

        for (int i = 0; i < count && totalChars < limitChars; i++)
        {
            token.ThrowIfCancellationRequested();
            uint cpStart = BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(pcdtStart + i * 4, 4));
            uint cpEnd = BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(pcdtStart + (i + 1) * 4, 4));
            if (cpEnd <= cpStart) continue;
            if (ccpText > 0 && cpStart >= ccpText) break;

            long pieceChars = cpEnd - cpStart;
            if (ccpText > 0 && cpStart + pieceChars > ccpText) pieceChars = ccpText - cpStart;
            if (totalChars + pieceChars > limitChars) pieceChars = limitChars - totalChars;

            int pcdOff = pcdtStart + (count + 1) * 4 + i * 8;
            if (pcdOff + 8 > pcdtStart + pcdtLen) break;
            uint fcCompressed = BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(pcdOff + 2, 4));
            bool compressed = (fcCompressed & 0x40000000) != 0;
            uint rawFc = fcCompressed & 0x3FFFFFFF;

            if (compressed)
            {
                long byteOff = rawFc / 2;
                long byteLen = pieceChars;
                if (byteOff < 0 || byteOff >= wordDoc.Length) continue;
                int safeLen = (int)Math.Min(byteLen, wordDoc.Length - byteOff);
                if (safeLen <= 0) continue;
                result.Add(new TextPiece(cp1252.GetString(wordDoc, (int)byteOff, safeLen), (uint)byteOff, 1));
                totalChars += safeLen;
            }
            else
            {
                long byteOff = rawFc;
                long byteLen = pieceChars * 2;
                if (byteOff < 0 || byteOff >= wordDoc.Length) continue;
                int safeBytes = (int)Math.Min(byteLen, wordDoc.Length - byteOff) & ~1;
                if (safeBytes <= 0) continue;
                result.Add(new TextPiece(Encoding.Unicode.GetString(wordDoc, (int)byteOff, safeBytes), (uint)byteOff, 2));
                totalChars += safeBytes / 2;
            }
        }
        return result;
    }

    private static List<FcSpan<CharFormat>> ReadChpxTable(byte[] wordDoc, byte[] table, uint fc, uint lcb, CancellationToken token)
    {
        var spans = new List<FcSpan<CharFormat>>();
        if ((long)fc + lcb > table.Length || lcb < 12) return spans;
        int n = (int)((lcb - 4) / 8);
        if (n <= 0 || n > 10000) return spans;

        int pnBase = (int)fc + (n + 1) * 4;
        for (int i = 0; i < n; i++)
        {
            token.ThrowIfCancellationRequested();
            uint pn = BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(pnBase + i * 4, 4)) & 0x003FFFFF;
            long pageOff = (long)pn * 512;
            if (pageOff < 0 || pageOff + 512 > wordDoc.Length) continue;

            int crun = wordDoc[pageOff + 511];
            if (crun == 0 || (crun + 1) * 4 + crun > 511) continue;
            int rgbBase = (int)pageOff + (crun + 1) * 4;
            for (int r = 0; r < crun; r++)
            {
                uint s = BinaryPrimitives.ReadUInt32LittleEndian(wordDoc.AsSpan((int)pageOff + r * 4, 4));
                uint e = BinaryPrimitives.ReadUInt32LittleEndian(wordDoc.AsSpan((int)pageOff + (r + 1) * 4, 4));
                if (e <= s) continue;
                byte bOffset = wordDoc[rgbBase + r];
                if (bOffset == 0) continue;
                int chpxOff = (int)pageOff + bOffset * 2;
                if (chpxOff >= pageOff + 511) continue;
                int cb = wordDoc[chpxOff];
                if (chpxOff + 1 + cb > pageOff + 512) continue;
                var fmt = ParseChpxSprms(wordDoc.AsSpan(chpxOff + 1, cb));
                spans.Add(new FcSpan<CharFormat>(s, e, fmt));
            }
        }
        spans.Sort((a, b) => a.Start.CompareTo(b.Start));
        return spans;
    }

    private static List<FcSpan<ParaFormat>> ReadPapxTable(byte[] wordDoc, byte[] table, uint fc, uint lcb, CancellationToken token)
    {
        var spans = new List<FcSpan<ParaFormat>>();
        if ((long)fc + lcb > table.Length || lcb < 12) return spans;
        int n = (int)((lcb - 4) / 8);
        if (n <= 0 || n > 10000) return spans;

        int pnBase = (int)fc + (n + 1) * 4;
        for (int i = 0; i < n; i++)
        {
            token.ThrowIfCancellationRequested();
            uint pn = BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(pnBase + i * 4, 4)) & 0x003FFFFF;
            long pageOff = (long)pn * 512;
            if (pageOff < 0 || pageOff + 512 > wordDoc.Length) continue;

            int crun = wordDoc[pageOff + 511];
            if (crun == 0 || (crun + 1) * 4 + crun * 13 > 511) continue;
            int bxBase = (int)pageOff + (crun + 1) * 4;
            for (int r = 0; r < crun; r++)
            {
                uint s = BinaryPrimitives.ReadUInt32LittleEndian(wordDoc.AsSpan((int)pageOff + r * 4, 4));
                uint e = BinaryPrimitives.ReadUInt32LittleEndian(wordDoc.AsSpan((int)pageOff + (r + 1) * 4, 4));
                if (e <= s) continue;
                byte bOffset = wordDoc[bxBase + r * 13];
                if (bOffset == 0) continue;
                int papxOff = (int)pageOff + bOffset * 2;
                if (papxOff + 2 > pageOff + 511) continue;
                byte cw = wordDoc[papxOff];
                int dataStart, dataLen;
                if (cw == 0)
                {
                    if (papxOff + 2 > pageOff + 511) continue;
                    byte cw2 = wordDoc[papxOff + 1];
                    dataStart = papxOff + 2;
                    dataLen = cw2 * 2;
                }
                else
                {
                    dataStart = papxOff + 1;
                    dataLen = cw * 2 - 1;
                }
                if (dataLen < 2 || dataStart + dataLen > pageOff + 512) continue;
                ushort istd = BinaryPrimitives.ReadUInt16LittleEndian(wordDoc.AsSpan(dataStart, 2));
                var fmt = ParsePapxSprms(istd, wordDoc.AsSpan(dataStart + 2, dataLen - 2));
                spans.Add(new FcSpan<ParaFormat>(s, e, fmt));
            }
        }
        spans.Sort((a, b) => a.Start.CompareTo(b.Start));
        return spans;
    }

    private static int SprmOperandLength(ushort sprm, ReadOnlySpan<byte> rest)
    {
        int spra = (sprm >> 13) & 0x07;
        return spra switch
        {
            0 or 1 => 1,
            2 or 4 or 5 => 2,
            3 => 4,
            7 => 3,
            6 => sprm == 0xD608
                ? (rest.Length >= 2 ? BinaryPrimitives.ReadUInt16LittleEndian(rest) + 1 : -1)
                : (rest.Length >= 1 ? (sprm == 0xC615 && rest[0] == 255 ? -1 : 1 + rest[0]) : -1),
            _ => -1
        };
    }

    private static CharFormat ParseChpxSprms(ReadOnlySpan<byte> grpprl)
    {
        bool bold = false, italic = false, underline = false, deleted = false;
        double? size = null;
        string? color = null;
        int pos = 0;
        while (pos + 2 <= grpprl.Length)
        {
            ushort sprm = BinaryPrimitives.ReadUInt16LittleEndian(grpprl.Slice(pos, 2));
            pos += 2;
            int opLen = SprmOperandLength(sprm, grpprl[pos..]);
            if (opLen < 0 || pos + opLen > grpprl.Length) break;
            var op = grpprl.Slice(pos, opLen);
            switch (sprm)
            {
                case 0x0800: deleted = op[0] != 0; break;
                case 0x0835: bold = op[0] != 0; break;
                case 0x0836: italic = op[0] != 0; break;
                case 0x2A3E: underline = op[0] != 0; break;
                case 0x4A43:
                    ushort hps = BinaryPrimitives.ReadUInt16LittleEndian(op);
                    if (hps is >= 6 and <= 300) size = Math.Clamp(hps * 2.0 / 3.0, 4, 200);
                    break;
                case 0x2A42:
                    if (op[0] < LegacyIcoColors.Length) color = LegacyIcoColors[op[0]];
                    break;
                case 0x6870:
                    color = $"#{op[0]:X2}{op[1]:X2}{op[2]:X2}";
                    break;
            }
            pos += opLen;
        }
        return new CharFormat(bold, italic, underline, size, color, deleted);
    }

    private static ParaFormat ParsePapxSprms(ushort istd, ReadOnlySpan<byte> grpprl)
    {
        string align = "left";
        double left = 0, right = 0, first = 0, before = 0, after = 8;
        bool pageBreakBefore = false, inTable = false, rowEnd = false;
        int pos = 0;
        while (pos + 2 <= grpprl.Length)
        {
            ushort sprm = BinaryPrimitives.ReadUInt16LittleEndian(grpprl.Slice(pos, 2));
            pos += 2;
            int opLen = SprmOperandLength(sprm, grpprl[pos..]);
            if (opLen < 0 || pos + opLen > grpprl.Length) break;
            var op = grpprl.Slice(pos, opLen);
            switch (sprm)
            {
                case 0x2403:
                case 0x2461:
                    align = op[0] switch { 1 => "center", 2 => "right", 3 => "both", _ => "left" };
                    break;
                case 0x2407: pageBreakBefore = op[0] != 0; break;
                case 0x2416: inTable = op[0] != 0; break;
                case 0x2417: rowEnd = op[0] != 0; break;
                case 0x840F:
                case 0x845E:
                    left = BinaryPrimitives.ReadInt16LittleEndian(op) / 15.0;
                    break;
                case 0x840E:
                case 0x845D:
                    right = BinaryPrimitives.ReadInt16LittleEndian(op) / 15.0;
                    break;
                case 0x8411:
                case 0x8460:
                    first = BinaryPrimitives.ReadInt16LittleEndian(op) / 15.0;
                    break;
                case 0xA413:
                    before = BinaryPrimitives.ReadUInt16LittleEndian(op) / 15.0;
                    break;
                case 0xA414:
                    after = BinaryPrimitives.ReadUInt16LittleEndian(op) / 15.0;
                    break;
            }
            pos += opLen;
        }
        return new ParaFormat(istd, align, left, right, first, before, after, pageBreakBefore, inTable, rowEnd);
    }

    private static T LookupSpan<T>(List<FcSpan<T>> spans, uint fc, T fallback)
    {
        if (spans.Count == 0) return fallback;
        int lo = 0, hi = spans.Count - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            var span = spans[mid];
            if (fc < span.Start) hi = mid - 1;
            else if (fc >= span.End) lo = mid + 1;
            else return span.Value;
        }
        return fallback;
    }

    private static List<DocBlock> BuildBlocks(
        List<TextPiece> pieces,
        List<FcSpan<CharFormat>> chpx,
        List<FcSpan<ParaFormat>> papx,
        HashSet<string> warnings,
        CancellationToken token)
    {
        var blocks = new List<DocBlock>();
        var currentRuns = new List<(string Text, CharFormat Format)>();
        var runBuffer = new StringBuilder();
        CharFormat runFormat = CharFormat.Default;
        bool hasRunFormat = false;

        // Field state stack: false = inside instruction (hide), true = inside result (show).
        var fieldStates = new Stack<bool>();
        bool InFieldInstruction() => fieldStates.Any(show => !show);

        // Table accumulation
        var pendingTableRows = new List<DocParagraph[]>();
        var currentRowCells = new List<DocParagraph>();
        var currentCellParagraphs = new List<DocParagraph>();
        bool inImplicitTable = false;

        void FlushRun()
        {
            if (runBuffer.Length == 0) return;
            currentRuns.Add((runBuffer.ToString(), runFormat));
            runBuffer.Clear();
        }

        SceneRun[] MaterializeRuns(ushort istd)
        {
            FlushRun();
            if (currentRuns.Count == 0) return Array.Empty<SceneRun>();
            double defaultSize = istd switch { 1 => 24, 2 => 20, 3 => 18, >= 4 and <= 9 => 16, _ => 14.7 };
            bool headingBold = istd is >= 1 and <= 9;
            var result = new SceneRun[currentRuns.Count];
            for (int r = 0; r < currentRuns.Count; r++)
            {
                var (text, fmt) = currentRuns[r];
                result[r] = new SceneRun(
                    text,
                    "Segoe UI",
                    fmt.Size ?? defaultSize,
                    fmt.Bold || headingBold,
                    fmt.Italic,
                    fmt.Underline,
                    fmt.Color ?? "#202020");
            }
            currentRuns.Clear();
            return result;
        }

        void FlushTable()
        {
            if (pendingTableRows.Count == 0) return;
            int cols = Math.Min(50, pendingTableRows.Max(r => Math.Max(1, r.Length)));
            var rows = pendingTableRows.Take(2000).Select(r => r.Length <= cols ? r : r[..cols]).ToArray();
            blocks.Add(new DocTable(rows, cols));
            pendingTableRows.Clear();
            currentRowCells.Clear();
            currentCellParagraphs.Clear();
            inImplicitTable = false;
        }

        void AppendChar(char ch, CharFormat fmt)
        {
            if (!hasRunFormat) { runFormat = fmt; hasRunFormat = true; }
            else if (runFormat != fmt) { FlushRun(); runFormat = fmt; }
            runBuffer.Append(ch);
        }

        foreach (var piece in pieces)
        {
            for (int i = 0; i < piece.Text.Length; i++)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                char c = piece.Text[i];
                uint fc = piece.FcStart + (uint)(i * piece.ByteStep);

                if (c == '\x13') { fieldStates.Push(false); warnings.Add("复杂域显示保存时文字"); continue; }
                if (c == '\x14') { if (fieldStates.Count > 0) { fieldStates.Pop(); fieldStates.Push(true); } continue; }
                if (c == '\x15') { if (fieldStates.Count > 0) fieldStates.Pop(); continue; }
                if (InFieldInstruction()) continue;

                var cf = LookupSpan(chpx, fc, CharFormat.Default);
                if (cf.Deleted) { warnings.Add("修订删除内容未显示"); continue; }

                if (c == '\x07')
                {
                    var pf = LookupSpan(papx, fc, ParaFormat.Default);
                    var runs = MaterializeRuns(pf.Istd);
                    bool emptySegment = runs.Length == 0 && currentCellParagraphs.Count == 0;
                    bool isRowEnd = pf.RowEnd || (emptySegment && currentRowCells.Count > 0);
                    if (isRowEnd)
                    {
                        if (currentRowCells.Count > 0)
                        {
                            pendingTableRows.Add(currentRowCells.ToArray());
                            currentRowCells.Clear();
                        }
                        currentCellParagraphs.Clear();
                        inImplicitTable = false;
                    }
                    else
                    {
                        inImplicitTable = true;
                        currentCellParagraphs.Add(new DocParagraph(runs, pf.Align, 0, 0, 0, 0, 0, 0));
                        var merged = currentCellParagraphs.SelectMany((p, idx) => idx + 1 < currentCellParagraphs.Count ? p.Runs.Append(new SceneRun("\n")) : p.Runs).ToArray();
                        currentRowCells.Add(new DocParagraph(merged, "left", 0, 0, 0, 0, 0, 0));
                        currentCellParagraphs.Clear();
                    }
                    hasRunFormat = false;
                    continue;
                }

                if (c == '\r')
                {
                    var pf = LookupSpan(papx, fc, ParaFormat.Default);
                    var runs = MaterializeRuns(pf.Istd);
                    if (pf.InTable || inImplicitTable)
                    {
                        currentCellParagraphs.Add(new DocParagraph(runs, pf.Align, 0, 0, 0, 0, 0, 0));
                        hasRunFormat = false;
                        continue;
                    }
                    FlushTable();
                    if (pf.PageBreakBefore) blocks.Add(new DocPageBreak());
                    blocks.Add(new DocParagraph(runs, pf.Align, pf.Left, pf.Right, pf.First, pf.Before, pf.After, 0, pf.Istd is >= 1 and <= 9));
                    hasRunFormat = false;
                    if (blocks.Count >= MaxBodyBlocks) { warnings.Add("文档过长，仅预览前 20,000 段"); return blocks; }
                    continue;
                }

                if (c == '\f')
                {
                    var pf = LookupSpan(papx, fc, ParaFormat.Default);
                    var runs = MaterializeRuns(pf.Istd);
                    FlushTable();
                    if (runs.Length > 0)
                        blocks.Add(new DocParagraph(runs, pf.Align, pf.Left, pf.Right, pf.First, pf.Before, pf.After, 0));
                    blocks.Add(new DocPageBreak());
                    hasRunFormat = false;
                    continue;
                }

                if (c == '\x01')
                {
                    var pf = LookupSpan(papx, fc, ParaFormat.Default);
                    var runs = MaterializeRuns(pf.Istd);
                    if (runs.Length > 0)
                        blocks.Add(new DocParagraph(runs, pf.Align, pf.Left, pf.Right, pf.First, pf.Before, pf.After, 0));
                    warnings.Add("旧版 DOC 嵌入对象以占位符显示");
                    blocks.Add(new DocPlaceholder("图片 / 嵌入对象"));
                    hasRunFormat = false;
                    continue;
                }

                if (c == '\v') { AppendChar('\n', cf); continue; }
                if (c == '\t') { foreach (char sp in "    ") AppendChar(sp, cf); continue; }
                if (c == '\x1E') { AppendChar('-', cf); continue; }
                if (c < 0x20) continue;

                AppendChar(c, cf);
            }
        }

        var trailing = MaterializeRuns(0);
        if (currentRowCells.Count > 0) pendingTableRows.Add(currentRowCells.ToArray());
        FlushTable();
        if (trailing.Length > 0)
            blocks.Add(new DocParagraph(trailing, "left", 0, 0, 0, 0, 8, 0));
        return blocks;
    }

    internal static DocDocumentModel FromRtfFile(string path, CancellationToken token)
    {
        using var timing = PreviewMetrics.Measure("doc-rtf-parse");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > SafeCompoundFile.StreamLimit) throw SafeOoxmlPackage.Limit();
        var raw = new byte[stream.Length];
        stream.ReadExactly(raw);

        string text = Encoding.Latin1.GetString(raw);
        var warnings = new HashSet<string> { "RTF 兼容文档近似预览" };
        var blocks = new List<DocBlock>();
        var runs = new List<SceneRun>();
        var buf = new StringBuilder();

        int codePage = 1252;
        Encoding ansi = Encoding.GetEncoding(1252);
        var pendingAnsiBytes = new List<byte>();

        var stack = new Stack<(bool Bold, bool Italic, bool Underline, double Size, int Uc, bool Skip)>();
        bool bold = false, italic = false, underline = false, skip = false;
        double size = 14.7;
        int uc = 1;
        string align = "left";

        void FlushAnsi()
        {
            if (pendingAnsiBytes.Count == 0) return;
            buf.Append(ansi.GetString(pendingAnsiBytes.ToArray()));
            pendingAnsiBytes.Clear();
        }

        void FlushRun()
        {
            FlushAnsi();
            if (buf.Length == 0) return;
            runs.Add(new SceneRun(buf.ToString(), "Segoe UI", size, bold, italic, underline, "#202020"));
            buf.Clear();
        }

        void FlushParagraph()
        {
            FlushRun();
            blocks.Add(new DocParagraph(runs.ToArray(), align, 0, 0, 0, 0, 8, 0));
            runs.Clear();
        }

        var skipDestinations = new HashSet<string>(StringComparer.Ordinal)
        {
            "fonttbl", "colortbl", "stylesheet", "info", "pict", "object", "header", "footer",
            "headerl", "headerr", "headerf", "footerl", "footerr", "footerf", "listtable",
            "listoverridetable", "revtbl", "rsidtbl", "generator", "themedata", "colorschememapping",
            "datastore", "latentstyles", "xmlnstbl", "mmathPr", "fldinst"
        };

        int i = 0;
        while (i < text.Length && blocks.Count < MaxBodyBlocks)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            char c = text[i++];
            if (c == '{')
            {
                FlushRun();
                stack.Push((bold, italic, underline, size, uc, skip));
                if (i + 1 < text.Length && text[i] == '\\' && text[i + 1] == '*') { skip = true; i += 2; }
                continue;
            }
            if (c == '}')
            {
                FlushRun();
                if (stack.Count > 0) (bold, italic, underline, size, uc, skip) = stack.Pop();
                continue;
            }
            if (c is '\r' or '\n') continue;
            if (c != '\\')
            {
                if (!skip) { FlushAnsi(); buf.Append(c); }
                continue;
            }
            if (i >= text.Length) break;
            char next = text[i++];
            if (next is '\\' or '{' or '}')
            {
                if (!skip) { FlushAnsi(); buf.Append(next); }
                continue;
            }
            if (next == '~') { if (!skip) { FlushAnsi(); buf.Append(' '); } continue; }
            if (next == '-') { continue; }
            if (next == '_') { if (!skip) { FlushAnsi(); buf.Append('-'); } continue; }
            if (next == '\n' || next == '\r') { if (!skip) FlushParagraph(); continue; }
            if (next == '\'')
            {
                if (i + 1 < text.Length && byte.TryParse(text.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
                {
                    i += 2;
                    if (!skip) pendingAnsiBytes.Add(b);
                }
                continue;
            }
            if (!char.IsLetter(next)) continue;

            int wordStart = i - 1;
            while (i < text.Length && char.IsLetter(text[i])) i++;
            string word = text[wordStart..i];

            int? param = null;
            if (i < text.Length && (text[i] == '-' || char.IsDigit(text[i])))
            {
                int numStart = i;
                if (text[i] == '-') i++;
                while (i < text.Length && char.IsDigit(text[i])) i++;
                if (int.TryParse(text[numStart..i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)) param = v;
            }
            if (i < text.Length && text[i] == ' ') i++;

            if (word == "ansicpg" && param is > 0)
            {
                codePage = param.Value;
                try { ansi = Encoding.GetEncoding(codePage); } catch { ansi = Encoding.GetEncoding(1252); }
                continue;
            }
            if (skipDestinations.Contains(word)) { skip = true; continue; }
            if (skip) continue;

            switch (word)
            {
                case "par": FlushParagraph(); break;
                case "line": FlushAnsi(); buf.Append('\n'); break;
                case "tab": FlushAnsi(); buf.Append("    "); break;
                case "page": FlushParagraph(); blocks.Add(new DocPageBreak()); break;
                case "pard": FlushRun(); align = "left"; break;
                case "ql": align = "left"; break;
                case "qc": align = "center"; break;
                case "qr": align = "right"; break;
                case "qj": align = "both"; break;
                case "b": FlushRun(); bold = param != 0; break;
                case "i": FlushRun(); italic = param != 0; break;
                case "ul": FlushRun(); underline = param != 0; break;
                case "ulnone": FlushRun(); underline = false; break;
                case "fs": FlushRun(); if (param is >= 6 and <= 300) size = Math.Clamp(param.Value * 2.0 / 3.0, 4, 200); break;
                case "uc": uc = Math.Clamp(param ?? 1, 0, 16); break;
                case "u":
                    if (param is int code)
                    {
                        FlushAnsi();
                        int u = code < 0 ? code + 65536 : code;
                        if (u is >= 0 and <= 0xFFFF) buf.Append((char)u);
                        // Skip replacement chars after \uN.
                        for (int s = 0; s < uc && i < text.Length; s++)
                        {
                            if (text[i] == '\\' && i + 3 < text.Length && text[i + 1] == '\'') i += 4;
                            else if (text[i] is '{' or '}') break;
                            else i++;
                        }
                    }
                    break;
            }
        }

        FlushRun();
        if (runs.Count > 0) blocks.Add(new DocParagraph(runs.ToArray(), align, 0, 0, 0, 0, 8, 0));
        if (blocks.Count == 0) blocks.Add(new DocParagraph(Array.Empty<SceneRun>(), "left", 0, 0, 0, 0, 8, 0));
        return new DocDocumentModel(blocks.ToArray(), warnings);
    }
}
