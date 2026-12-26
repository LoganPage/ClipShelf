using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ClipShelf;

internal sealed class PptPreviewProvider(PreviewCacheService cache) : IPreviewProvider
{
    static PptPreviewProvider() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private const ushort RtDocument = 0x03E8;
    private const ushort RtDocumentAtom = 0x03E9;
    private const ushort RtSlide = 0x03EE;
    private const ushort RtSlideAtom = 0x03EF;
    private const ushort RtEnvironment = 0x03F2;
    private const ushort RtSlidePersistAtom = 0x03F3;
    private const ushort RtMainMaster = 0x03F8;
    private const ushort RtDrawingGroup = 0x040B;
    private const ushort RtDrawing = 0x040C;
    private const ushort RtFontCollection = 0x07D5;
    private const ushort RtColorSchemeAtom = 0x07F0;
    private const ushort RtSlideListWithText = 0x0FF0;
    private const ushort RtUserEditAtom = 0x0FF5;
    private const ushort RtCurrentUserAtom = 0x0FF6;
    private const ushort RtFontEntityAtom = 0x0FB7;
    private const ushort RtOutlineTextRefAtom = 0x0F9E;
    private const ushort RtTextHeaderAtom = 0x0F9F;
    private const ushort RtTextCharsAtom = 0x0FA0;
    private const ushort RtStyleTextPropAtom = 0x0FA1;
    private const ushort RtTextBytesAtom = 0x0FA8;
    private const ushort RtPersistDirectoryAtom = 0x1772;
    private const ushort RtCryptSession10Container = 0x2F14;

    private const ushort RtDggContainer = 0xF000;
    private const ushort RtBStoreContainer = 0xF001;
    private const ushort RtDgContainer = 0xF002;
    private const ushort RtSpgrContainer = 0xF003;
    private const ushort RtSpContainer = 0xF004;
    private const ushort RtBse = 0xF007;
    private const ushort RtSpgr = 0xF009;
    private const ushort RtSp = 0xF00A;
    private const ushort RtOpt = 0xF00B;
    private const ushort RtClientTextbox = 0xF00D;
    private const ushort RtChildAnchor = 0xF00F;
    private const ushort RtClientAnchor = 0xF010;
    private const ushort RtTertiaryOpt = 0xF122;

    private readonly record struct RecordHeader(byte Version, ushort Instance, ushort Type, int DataOffset, int DataLength)
    {
        internal bool IsContainer => Version == 0x0F;
        internal int EndOffset => DataOffset + DataLength;
    }

    private sealed record TextBlockData(int TextType, string Text, byte[]? StyleBytes);
    private sealed record BseEntry(byte BlipType, uint FoDelay, int InlineOffset, int InlineLength);
    private sealed record SlideEntry(int SlideOffset, TextBlockData[] OutlineTexts);
    private sealed record PptMetadata(
        SlideEntry[] Slides,
        double Width,
        double Height,
        double MasterWidth,
        double MasterHeight,
        string[] Fonts,
        BseEntry[] Blips,
        string[] MasterScheme,
        string MasterBackground,
        string? MasterGradientEnd);

    private IPreviewProvider? delegated;
    private DocumentIdentity identity = null!;
    private PreviewDocumentInfo info = null!;
    private PptMetadata? metadata;
    private byte[]? docStream;
    private byte[]? picturesStream;

    public bool CanPreview(string file) => Path.GetExtension(file).Equals(".ppt", StringComparison.OrdinalIgnoreCase);

    public Task OpenAsync(DocumentIdentity file, CancellationToken token) => cache.Scheduler.Run(() =>
    {
        identity = file;
        byte[] header = SafeCompoundFile.PeekHeader(file.Path, 16);
        if (header.Length >= 4 && header[0] == (byte)'P' && header[1] == (byte)'K' && header[2] == 3 && header[3] == 4)
        {
            delegated = new PptxPreviewProvider(cache);
            return false;
        }
        if (!SafeCompoundFile.HasMagic(header))
            throw new PreviewException("InvalidPackage", "演示文稿结构损坏或不是有效的 PPT 文件，无法安全预览。");

        using var cfb = new SafeCompoundFile(file.Path, token);
        if (cfb.HasStream("EncryptedPackage") || cfb.HasStream("EncryptionInfo"))
            throw new PreviewException("Encrypted", "演示文稿已加密，请使用默认应用打开。");

        byte[]? currentUser = cfb.TryReadStream("Current User", token, 1024 * 1024);
        uint currentEditOffset = ParseCurrentUser(currentUser);

        if (!cfb.HasStream("PowerPoint Document"))
            throw new PreviewException("InvalidPackage", "复合文档缺少 PowerPoint Document 数据流。");

        docStream = cfb.ReadStream("PowerPoint Document", token);
        picturesStream = cfb.TryReadStream("Pictures", token);

        string metaKey = file.Id + ":ppt-legacy-meta";
        metadata = cache.Model<PptMetadata>(metaKey);
        if (metadata is null)
        {
            metadata = ParseMetadata(docStream, currentEditOffset, token);
            cache.Model(metaKey, metadata, metadata.Slides.Length * 512L + 4096);
        }

        info = new PreviewDocumentInfo(
            file.Id,
            "PPT",
            Path.GetFileName(file.Path),
            metadata.Slides.Length,
            metadata.Width,
            metadata.Height,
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

    public Task<int?> GetPageCountAsync(bool complete, CancellationToken token) =>
        delegated is not null ? delegated.GetPageCountAsync(complete, token) : Task.FromResult(info.PageCount);

    public Task<PreviewPageResult?> GetThumbnailAsync(CancellationToken token) =>
        delegated is not null ? delegated.GetThumbnailAsync(token) : Task.FromResult<PreviewPageResult?>(null);

    public async Task<PreviewPageResult> RenderPageAsync(int page, int width, double dpi, PreviewQuality quality, long version, CancellationToken token)
    {
        if (delegated is not null) return await delegated.RenderPageAsync(page, width, dpi, quality, version, token);
        var scene = await GetSceneAsync(page, token);
        var warnings = new HashSet<string>(scene.Warnings);
        var image = await cache.Scheduler.Run(() => PreviewSceneRenderer.Render(scene, width, token, warnings), token);
        int index = info.PageCount is int count ? Math.Clamp(page, 0, count - 1) : page;
        return new PreviewPageResult(identity.Id, index, version, image, image.PixelWidth, image.PixelHeight, quality, true, warnings.ToArray());
    }

    public async Task CloseAsync()
    {
        if (delegated is not null) { await delegated.CloseAsync(); delegated = null; }
        docStream = null;
        picturesStream = null;
        metadata = null;
    }

    public async ValueTask DisposeAsync() => await CloseAsync();

    private static bool TryReadHeader(byte[] data, int offset, int limit, out RecordHeader header)
    {
        header = default;
        if (offset < 0 || offset + 8 > limit || limit > data.Length) return false;
        ushort verInst = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, 2));
        ushort type = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + 2, 2));
        uint len = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset + 4, 4));
        if (len > (uint)(limit - (offset + 8))) return false;
        header = new RecordHeader((byte)(verInst & 0x0F), (ushort)(verInst >> 4), type, offset + 8, (int)len);
        return true;
    }

    private static IEnumerable<RecordHeader> Children(byte[] data, int start, int end)
    {
        int pos = start;
        while (pos + 8 <= end && TryReadHeader(data, pos, end, out var h))
        {
            yield return h;
            pos = h.EndOffset;
        }
    }

    private static uint ParseCurrentUser(byte[]? stream)
    {
        if (stream is null || stream.Length < 16) return uint.MaxValue;
        if (!TryReadHeader(stream, 0, stream.Length, out var h) || h.Type != RtCurrentUserAtom || h.DataLength < 12)
            return uint.MaxValue;
        uint token = BinaryPrimitives.ReadUInt32LittleEndian(stream.AsSpan(h.DataOffset + 4, 4));
        if (token == 0xF3D1C4DF)
            throw new PreviewException("Encrypted", "演示文稿已加密，请使用默认应用打开。");
        return BinaryPrimitives.ReadUInt32LittleEndian(stream.AsSpan(h.DataOffset + 8, 4));
    }

    private static PptMetadata ParseMetadata(byte[] data, uint currentEditOffset, CancellationToken token)
    {
        using var timing = PreviewMetrics.Measure("ppt-legacy-meta");
        var persistMap = new Dictionary<uint, int>();
        uint docPersistId = 0;

        if (currentEditOffset != uint.MaxValue && currentEditOffset < data.Length)
        {
            var visited = new HashSet<uint>();
            uint editOff = currentEditOffset;
            for (int step = 0; step < 1000 && editOff < data.Length && visited.Add(editOff); step++)
            {
                token.ThrowIfCancellationRequested();
                if (!TryReadHeader(data, (int)editOff, data.Length, out var ue) || ue.Type != RtUserEditAtom || ue.DataLength < 20)
                    break;
                uint offsetLastEdit = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(ue.DataOffset + 8, 4));
                uint offsetPersistDir = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(ue.DataOffset + 12, 4));
                uint docRef = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(ue.DataOffset + 16, 4));
                if (docPersistId == 0 && docRef != 0) docPersistId = docRef;

                if (offsetPersistDir < data.Length && TryReadHeader(data, (int)offsetPersistDir, data.Length, out var pd) && pd.Type == RtPersistDirectoryAtom)
                {
                    int p = pd.DataOffset;
                    while (p + 4 <= pd.EndOffset)
                    {
                        uint entry = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p, 4));
                        p += 4;
                        uint persistId = entry & 0x000FFFFF;
                        uint count = entry >> 20;
                        if (p + count * 4L > pd.EndOffset) break;
                        for (uint k = 0; k < count; k++)
                        {
                            uint objOff = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p, 4));
                            p += 4;
                            if (objOff < data.Length) persistMap.TryAdd(persistId + k, (int)objOff);
                        }
                    }
                }
                if (offsetLastEdit == 0 || offsetLastEdit >= data.Length) break;
                editOff = offsetLastEdit;
            }
        }

        // Locate DocumentContainer (0x03E8)
        int docOffset = -1;
        if (docPersistId != 0 && persistMap.TryGetValue(docPersistId, out int mappedDoc))
            docOffset = mappedDoc;
        if (docOffset < 0)
        {
            foreach (var top in Children(data, 0, data.Length))
            {
                if (top.Type == RtCryptSession10Container)
                    throw new PreviewException("Encrypted", "演示文稿已加密，请使用默认应用打开。");
                if (top.Type == RtDocument) docOffset = top.DataOffset - 8;
            }
        }

        double masterW = 5760, masterH = 4320;
        var fonts = new List<string>();
        var blips = new List<BseEntry>();
        var slides = new List<SlideEntry>();
        uint masterPersistId = 0;

        if (docOffset >= 0 && TryReadHeader(data, docOffset, data.Length, out var docRec) && docRec.Type == RtDocument)
        {
            foreach (var child in Children(data, docRec.DataOffset, docRec.EndOffset))
            {
                token.ThrowIfCancellationRequested();
                switch (child.Type)
                {
                    case RtCryptSession10Container:
                        throw new PreviewException("Encrypted", "演示文稿已加密，请使用默认应用打开。");
                    case RtDocumentAtom when child.DataLength >= 8:
                        int sx = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(child.DataOffset, 4));
                        int sy = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(child.DataOffset + 4, 4));
                        if (sx is > 100 and < 100000 && sy is > 100 and < 100000) { masterW = sx; masterH = sy; }
                        break;
                    case RtEnvironment:
                        foreach (var envChild in Children(data, child.DataOffset, child.EndOffset))
                        {
                            if (envChild.Type != RtFontCollection) continue;
                            foreach (var fontRec in Children(data, envChild.DataOffset, envChild.EndOffset))
                            {
                                if (fontRec.Type == RtFontEntityAtom && fontRec.DataLength >= 2)
                                {
                                    int nameBytes = Math.Min(64, fontRec.DataLength) & ~1;
                                    string name = Encoding.Unicode.GetString(data, fontRec.DataOffset, nameBytes);
                                    int nul = name.IndexOf('\0');
                                    if (nul >= 0) name = name[..nul];
                                    fonts.Add(string.IsNullOrWhiteSpace(name) ? "Segoe UI" : name);
                                }
                            }
                        }
                        break;
                    case RtDrawingGroup:
                        CollectBlips(data, child.DataOffset, child.EndOffset, blips);
                        break;
                    case RtSlideListWithText when child.Instance == 0:
                        ParseSlideListWithText(data, child.DataOffset, child.EndOffset, persistMap, slides, token);
                        break;
                    case RtSlideListWithText when child.Instance == 1:
                        foreach (var mc in Children(data, child.DataOffset, child.EndOffset))
                        {
                            if (mc.Type == RtSlidePersistAtom && mc.DataLength >= 4)
                            {
                                masterPersistId = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(mc.DataOffset, 4));
                                break;
                            }
                        }
                        break;
                }
            }
        }

        // Fallback if SlideListWithText was absent or had no valid slide offsets.
        if (slides.Count == 0)
        {
            foreach (var top in Children(data, 0, data.Length))
            {
                if (top.Type == RtSlide)
                    slides.Add(new SlideEntry(top.DataOffset - 8, Array.Empty<TextBlockData>()));
                if (slides.Count > 1000) throw SafeOoxmlPackage.Limit();
            }
        }

        if (slides.Count is 0 or > 1000) throw slides.Count == 0 ? new PreviewException("InvalidPackage", "演示文稿不包含可预览的幻灯片。") : SafeOoxmlPackage.Limit();

        string[] masterScheme = DefaultScheme();
        string masterBg = "#FFFFFF";
        string? masterGrad = null;
        if (masterPersistId != 0 && persistMap.TryGetValue(masterPersistId, out int masterOff) &&
            TryReadHeader(data, masterOff, data.Length, out var masterRec) && masterRec.Type == RtMainMaster)
        {
            var foundScheme = ReadColorScheme(data, masterRec.DataOffset, masterRec.EndOffset);
            if (foundScheme is not null) { masterScheme = foundScheme; masterBg = masterScheme[0]; }
            (masterBg, masterGrad) = ReadBackground(data, masterRec.DataOffset, masterRec.EndOffset, masterScheme, masterBg, null);
        }

        double widthPx = Math.Clamp(masterW / 6.0, 100, 5000);
        double heightPx = Math.Clamp(masterH / 6.0, 100, 5000);
        return new PptMetadata(slides.ToArray(), widthPx, heightPx, masterW, masterH, fonts.ToArray(), blips.ToArray(), masterScheme, masterBg, masterGrad);
    }

    private static void CollectBlips(byte[] data, int start, int end, List<BseEntry> blips)
    {
        foreach (var dgg in Children(data, start, end))
        {
            if (dgg.Type != RtDggContainer) continue;
            foreach (var bstore in Children(data, dgg.DataOffset, dgg.EndOffset))
            {
                if (bstore.Type != RtBStoreContainer) continue;
                foreach (var bse in Children(data, bstore.DataOffset, bstore.EndOffset))
                {
                    if (bse.Type != RtBse || bse.DataLength < 36) continue;
                    byte btWin32 = data[bse.DataOffset];
                    uint foDelay = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(bse.DataOffset + 28, 4));
                    byte cbName = data[bse.DataOffset + 33];
                    int inlineOff = bse.DataOffset + 36 + cbName;
                    int inlineLen = Math.Max(0, bse.EndOffset - inlineOff);
                    blips.Add(new BseEntry(btWin32, foDelay, inlineLen >= 8 ? inlineOff : -1, inlineLen));
                }
            }
        }
    }

    private static void ParseSlideListWithText(
        byte[] data,
        int start,
        int end,
        Dictionary<uint, int> persistMap,
        List<SlideEntry> slides,
        CancellationToken token)
    {
        int currentSlideOffset = -1;
        var currentTexts = new List<TextBlockData>();
        int? pendingType = null;
        string? pendingText = null;
        byte[]? pendingStyle = null;

        void FlushText()
        {
            if (pendingText is not null)
                currentTexts.Add(new TextBlockData(pendingType ?? 4, pendingText, pendingStyle));
            else if (pendingType is not null)
                currentTexts.Add(new TextBlockData(pendingType.Value, "", pendingStyle));
            pendingType = null;
            pendingText = null;
            pendingStyle = null;
        }

        void FlushSlide()
        {
            FlushText();
            if (currentSlideOffset >= 0)
            {
                slides.Add(new SlideEntry(currentSlideOffset, currentTexts.ToArray()));
                if (slides.Count > 1000) throw SafeOoxmlPackage.Limit();
            }
            currentSlideOffset = -1;
            currentTexts.Clear();
        }

        var cp1252 = Encoding.GetEncoding(1252);
        foreach (var rec in Children(data, start, end))
        {
            token.ThrowIfCancellationRequested();
            switch (rec.Type)
            {
                case RtSlidePersistAtom when rec.DataLength >= 4:
                    FlushSlide();
                    uint persistId = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(rec.DataOffset, 4));
                    currentSlideOffset = persistMap.TryGetValue(persistId, out int off) ? off : -1;
                    break;
                case RtTextHeaderAtom when rec.DataLength >= 4:
                    FlushText();
                    pendingType = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(rec.DataOffset, 4));
                    break;
                case RtTextCharsAtom:
                    pendingText = Encoding.Unicode.GetString(data, rec.DataOffset, rec.DataLength & ~1);
                    break;
                case RtTextBytesAtom:
                    pendingText = cp1252.GetString(data, rec.DataOffset, rec.DataLength);
                    break;
                case RtStyleTextPropAtom:
                    pendingStyle = data.AsSpan(rec.DataOffset, rec.DataLength).ToArray();
                    break;
            }
        }
        FlushSlide();
    }

    private Task<PreviewScene> GetSceneAsync(int page, CancellationToken token) => cache.Scheduler.Run(() =>
    {
        var meta = metadata!;
        page = Math.Clamp(page, 0, meta.Slides.Length - 1);
        string key = identity.Id + ":ppt-legacy-scene:" + page;
        if (cache.Model<PreviewScene>(key) is { } cached) return cached;

        using var timing = PreviewMetrics.Measure("ppt-legacy-scene");
        byte[] data = docStream!;
        var slideEntry = meta.Slides[page];
        var nodes = new List<SceneNode>();
        var warnings = new HashSet<string>();
        var consumedOutline = new HashSet<int>();

        string[] scheme = meta.MasterScheme;
        string background = meta.MasterBackground;
        string? gradientEnd = meta.MasterGradientEnd;

        if (slideEntry.SlideOffset >= 0 && TryReadHeader(data, slideEntry.SlideOffset, data.Length, out var slideRec) && slideRec.Type == RtSlide)
        {
            var slideScheme = ReadColorScheme(data, slideRec.DataOffset, slideRec.EndOffset);
            if (slideScheme is not null) scheme = slideScheme;
            (background, gradientEnd) = ReadBackground(data, slideRec.DataOffset, slideRec.EndOffset, scheme, background, gradientEnd);

            foreach (var child in Children(data, slideRec.DataOffset, slideRec.EndOffset))
            {
                token.ThrowIfCancellationRequested();
                if (child.Type != RtDrawing) continue;
                foreach (var dg in Children(data, child.DataOffset, child.EndOffset))
                {
                    if (dg.Type != RtDgContainer) continue;
                    foreach (var item in Children(data, dg.DataOffset, dg.EndOffset))
                    {
                        if (item.Type == RtSpgrContainer)
                            WalkGroup(data, item, null, null, meta, slideEntry, scheme, nodes, warnings, consumedOutline, 0, token);
                    }
                }
            }
        }

        // Fallback: if a slide had outline text blocks in SlideListWithText not referenced by any shape, place them cleanly.
        double fallbackY = 48;
        for (int i = 0; i < slideEntry.OutlineTexts.Length; i++)
        {
            if (consumedOutline.Contains(i)) continue;
            var block = slideEntry.OutlineTexts[i];
            if (string.IsNullOrWhiteSpace(block.Text)) continue;
            double h = block.TextType is 0 or 6 ? 110 : Math.Max(140, meta.Height - fallbackY - 40);
            var box = new SceneBox(56, fallbackY, Math.Max(100, meta.Width - 112), h);
            EmitTextNodes(box, block, meta, scheme, 0, 8, 8, 6, nodes);
            fallbackY += h + 16;
        }

        if (nodes.Count == 0 && slideEntry.OutlineTexts.Length == 0)
            warnings.Add("空白幻灯片");

        var scene = new PreviewScene(meta.Width, meta.Height, background, nodes.ToArray(), warnings.ToArray(), gradientEnd);
        long bytes = nodes.OfType<SceneImage>().Sum(i => (long)i.Bytes.Length)
            + nodes.OfType<SceneText>().Sum(t => t.Runs.Sum(r => r.Text.Length * 2L))
            + nodes.Count * 256L;
        cache.Model(key, scene, bytes);
        return scene;
    }, token);

    private readonly record struct RectD(double Left, double Top, double Right, double Bottom)
    {
        internal double Width => Right - Left;
        internal double Height => Bottom - Top;
    }

    private void WalkGroup(
        byte[] data,
        RecordHeader groupRec,
        RectD? parentCoordSpace,
        SceneBox? parentBox,
        PptMetadata meta,
        SlideEntry slideEntry,
        string[] scheme,
        List<SceneNode> nodes,
        HashSet<string> warnings,
        HashSet<int> consumedOutline,
        int depth,
        CancellationToken token)
    {
        if (depth > 16) return;
        token.ThrowIfCancellationRequested();

        var items = Children(data, groupRec.DataOffset, groupRec.EndOffset).ToArray();
        if (items.Length == 0) return;

        // First child of SpgrContainer is the group's own SpContainer with Spgr coordinate space and anchor.
        RectD? myCoordSpace = null;
        SceneBox? myBox = null;
        int startIndex = 0;

        if (items[0].Type == RtSpContainer)
        {
            startIndex = 1;
            var first = items[0];
            bool isGroupShape = false;
            foreach (var sub in Children(data, first.DataOffset, first.EndOffset))
            {
                if (sub.Type == RtSp && sub.DataLength >= 8)
                    isGroupShape = (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(sub.DataOffset + 4, 4)) & 0x0001) != 0;
                else if (sub.Type == RtSpgr && sub.DataLength >= 16)
                    myCoordSpace = ReadInt32Rect(data, sub.DataOffset);
                else if (sub.Type == RtClientAnchor)
                    myBox = ReadClientAnchor(data, sub, meta);
                else if (sub.Type == RtChildAnchor && sub.DataLength >= 16 && parentCoordSpace is { } pcs && parentBox is { } pb)
                    myBox = MapChildRect(ReadInt32Rect(data, sub.DataOffset), pcs, pb);
            }
            if (!isGroupShape) startIndex = 0;
        }

        if (depth == 0)
        {
            // Top-level patriarch SpgrContainer uses slide master units directly when myBox is absent.
            myCoordSpace = null;
            myBox = null;
        }

        for (int i = startIndex; i < items.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (nodes.Count > 5000) throw SafeOoxmlPackage.Limit();

            var item = items[i];
            if (item.Type == RtSpgrContainer)
            {
                WalkGroup(data, item, myCoordSpace ?? parentCoordSpace, myBox ?? parentBox, meta, slideEntry, scheme, nodes, warnings, consumedOutline, depth + 1, token);
            }
            else if (item.Type == RtSpContainer)
            {
                ProcessShape(data, item, myCoordSpace ?? parentCoordSpace, myBox ?? parentBox, meta, slideEntry, scheme, nodes, warnings, consumedOutline, token);
            }
        }
    }

    private void ProcessShape(
        byte[] data,
        RecordHeader shapeRec,
        RectD? coordSpace,
        SceneBox? groupBox,
        PptMetadata meta,
        SlideEntry slideEntry,
        string[] scheme,
        List<SceneNode> nodes,
        HashSet<string> warnings,
        HashSet<int> consumedOutline,
        CancellationToken token)
    {
        ushort shapeType = 1;
        uint spFlags = 0;
        SceneBox? box = null;
        var props = new Dictionary<ushort, uint>();
        RecordHeader? clientTextbox = null;

        foreach (var child in Children(data, shapeRec.DataOffset, shapeRec.EndOffset))
        {
            switch (child.Type)
            {
                case RtSp when child.DataLength >= 8:
                    shapeType = child.Instance;
                    spFlags = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(child.DataOffset + 4, 4));
                    break;
                case RtOpt:
                case RtTertiaryOpt:
                    ReadOptProperties(data, child, props);
                    break;
                case RtClientAnchor:
                    box = ReadClientAnchor(data, child, meta);
                    break;
                case RtChildAnchor when child.DataLength >= 16 && coordSpace is { } cs && groupBox is { } gb:
                    box = MapChildRect(ReadInt32Rect(data, child.DataOffset), cs, gb);
                    break;
                case RtClientTextbox:
                    clientTextbox = child;
                    break;
            }
        }

        if ((spFlags & 0x0400) != 0 || box is null) return; // Skip background or unpositioned shapes.

        double angle = props.TryGetValue(0x0004, out uint rot) ? (int)rot / 65536.0 : 0;

        // Embedded picture shape
        if (props.TryGetValue(0x0104, out uint pib) && pib > 0)
        {
            byte[]? imageBytes = DecodeBlip((int)pib - 1, meta);
            if (imageBytes is not null)
                nodes.Add(new SceneImage(box, imageBytes, angle));
            else
            {
                warnings.Add("旧版图片或矢量图无法直接渲染");
                nodes.Add(new ScenePlaceholder(box, "图片 / 矢量图"));
            }
            return;
        }

        // Shape fill and stroke
        bool isTextBox = shapeType is 202 or 0;
        bool hasFillFlag = props.TryGetValue(0x01BF, out uint fillFlags);
        bool isFilled = hasFillFlag
            ? ((fillFlags & 0x00100000) != 0 ? (fillFlags & 0x00000010) != 0 : !isTextBox)
            : (!isTextBox && props.ContainsKey(0x0181));
        string fill = "#00000000";
        string? gradEnd = null;
        if (isFilled)
        {
            fill = props.TryGetValue(0x0181, out uint fc) ? ResolveOfficeArtColor(fc, scheme, "#FFFFFF") : "#FFFFFF";
            if (props.TryGetValue(0x0180, out uint fillType) && fillType is >= 4 and <= 7 && props.TryGetValue(0x0183, out uint fbc))
                gradEnd = ResolveOfficeArtColor(fbc, scheme, fill);
        }

        bool hasLineFlag = props.TryGetValue(0x01FF, out uint lineFlags);
        bool hasLine = hasLineFlag
            ? ((lineFlags & 0x00080000) != 0 ? (lineFlags & 0x00000008) != 0 : !isTextBox)
            : (!isTextBox && (shapeType == 20 || props.ContainsKey(0x01C0)));
        string stroke = hasLine
            ? (props.TryGetValue(0x01C0, out uint lc) ? ResolveOfficeArtColor(lc, scheme, scheme[1]) : scheme[1])
            : "#00000000";
        double lineWidth = props.TryGetValue(0x01CB, out uint lw) ? Math.Clamp(lw / 9525.0, 0.5, 20) : 1.0;

        if (isFilled || hasLine)
        {
            string kind = shapeType switch
            {
                1 or 202 => "rect",
                2 => "roundRect",
                3 => "ellipse",
                5 => "triangle",
                20 => "line",
                _ => "rect"
            };
            if (shapeType is not (0 or 1 or 2 or 3 or 5 or 20 or 75 or 202))
                warnings.Add("高级形状简化为矩形");
            nodes.Add(new SceneShape(box, kind, fill, stroke, lineWidth, angle, gradEnd));
        }

        if (clientTextbox is { } tb)
        {
            double lIns = props.TryGetValue(0x0081, out uint li) ? Math.Clamp(li / 9525.0, 0, 100) : 8;
            double tIns = props.TryGetValue(0x0082, out uint ti) ? Math.Clamp(ti / 9525.0, 0, 100) : 5;
            double rIns = props.TryGetValue(0x0083, out uint ri) ? Math.Clamp(ri / 9525.0, 0, 100) : 8;

            TextBlockData? block = ReadClientTextbox(data, tb, slideEntry, consumedOutline);
            if (block is not null && block.Text.Length > 0)
                EmitTextNodes(box, block, meta, scheme, angle, lIns, rIns, tIns, nodes);
        }
    }

    private static TextBlockData? ReadClientTextbox(byte[] data, RecordHeader tb, SlideEntry slideEntry, HashSet<int> consumedOutline)
    {
        int? textType = null;
        string? text = null;
        byte[]? style = null;
        var cp1252 = Encoding.GetEncoding(1252);

        foreach (var child in Children(data, tb.DataOffset, tb.EndOffset))
        {
            switch (child.Type)
            {
                case RtOutlineTextRefAtom when child.DataLength >= 4:
                    int idx = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(child.DataOffset, 4));
                    if (idx >= 0 && idx < slideEntry.OutlineTexts.Length)
                    {
                        consumedOutline.Add(idx);
                        return slideEntry.OutlineTexts[idx];
                    }
                    break;
                case RtTextHeaderAtom when child.DataLength >= 4:
                    textType = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(child.DataOffset, 4));
                    break;
                case RtTextCharsAtom:
                    text = Encoding.Unicode.GetString(data, child.DataOffset, child.DataLength & ~1);
                    break;
                case RtTextBytesAtom:
                    text = cp1252.GetString(data, child.DataOffset, child.DataLength);
                    break;
                case RtStyleTextPropAtom:
                    style = data.AsSpan(child.DataOffset, child.DataLength).ToArray();
                    break;
            }
        }
        return text is null ? null : new TextBlockData(textType ?? 4, text, style);
    }

    private readonly record struct PfStyle(int Count, ushort IndentLevel, bool HasBullet, char BulletChar, string Align);
    private readonly record struct CfStyle(int Count, bool Bold, bool Italic, bool Underline, double? Size, string? Font, string? Color);

    private static void EmitTextNodes(
        SceneBox box,
        TextBlockData block,
        PptMetadata meta,
        string[] scheme,
        double angle,
        double leftIns,
        double rightIns,
        double topIns,
        List<SceneNode> nodes)
    {
        double defaultSize = block.TextType switch { 0 => 40, 6 => 44, 1 => 22, 5 => 20, _ => 18 };
        string defaultColor = block.TextType is 0 or 6 ? scheme[3] : scheme[1];
        bool defaultBold = block.TextType is 0 or 6;
        string defaultAlign = block.TextType == 6 ? "center" : "left";

        var pfRuns = new List<PfStyle>();
        var cfRuns = new List<CfStyle>();
        if (block.StyleBytes is { Length: > 0 } styleBytes)
            ParseStyleTextProps(styleBytes, block.Text.Length, meta.Fonts, scheme, pfRuns, cfRuns);

        string raw = block.Text;
        double y = box.Y + topIns;
        int pos = 0;
        while (pos <= raw.Length)
        {
            int nextCr = raw.IndexOf('\r', pos);
            int paraEnd = nextCr >= 0 ? nextCr : raw.Length;
            int paraLen = paraEnd - pos;

            var pf = FindPf(pfRuns, pos);
            string align = pf?.Align ?? defaultAlign;
            double indent = (pf?.IndentLevel ?? 0) * 18;
            var runs = new List<SceneRun>();

            if (pf is { HasBullet: true } pfVal && paraLen > 0)
            {
                char bullet = pfVal.BulletChar is '\0' or < ' ' ? '•' : pfVal.BulletChar;
                runs.Add(new SceneRun(bullet + " ", "Segoe UI", defaultSize, false, false, false, defaultColor));
            }

            int cursor = pos;
            while (cursor < paraEnd)
            {
                var (cf, spanEnd) = FindCf(cfRuns, cursor, paraEnd);
                string segment = raw[cursor..spanEnd].Replace('\v', '\n').Replace('\x0B', '\n');
                if (segment.Length > 0)
                {
                    runs.Add(new SceneRun(
                        segment,
                        cf?.Font ?? "Segoe UI",
                        cf?.Size ?? defaultSize,
                        cf?.Bold ?? defaultBold,
                        cf?.Italic ?? false,
                        cf?.Underline ?? false,
                        cf?.Color ?? defaultColor));
                }
                cursor = spanEnd;
            }

            if (runs.Count == 0) runs.Add(new SceneRun(" ", "Segoe UI", defaultSize));
            double textWidth = Math.Max(1, box.Width - leftIns - rightIns - indent);
            var formatted = PreviewSceneRenderer.Text(runs.ToArray(), textWidth, align);
            double maxBottom = Math.Max(box.Y + box.Height, meta.Height - 12);
            double h = Math.Min(formatted.Height + 4, Math.Max(1, maxBottom - y));
            nodes.Add(new SceneText(new SceneBox(box.X + leftIns + indent, y, textWidth, h), runs.ToArray(), align, RotationAngle: angle));
            y += h;

            if (nextCr < 0) break;
            pos = nextCr + 1;
            if (pos >= raw.Length) break;
        }
    }

    private static PfStyle? FindPf(List<PfStyle> runs, int charIndex)
    {
        int acc = 0;
        foreach (var run in runs)
        {
            if (charIndex < acc + run.Count) return run;
            acc += run.Count;
        }
        return null;
    }

    private static (CfStyle? Style, int End) FindCf(List<CfStyle> runs, int charIndex, int paraEnd)
    {
        int acc = 0;
        foreach (var run in runs)
        {
            int next = acc + run.Count;
            if (charIndex < next) return (run, Math.Min(paraEnd, next));
            acc = next;
        }
        return (null, paraEnd);
    }

    private static void ParseStyleTextProps(byte[] bytes, int textLen, string[] fonts, string[] scheme, List<PfStyle> pfRuns, List<CfStyle> cfRuns)
    {
        int pos = 0;
        int target = textLen + 1;

        // 1. TextPFRuns
        int covered = 0;
        while (covered < target && pos + 10 <= bytes.Length)
        {
            int count = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(pos, 4));
            ushort indentLevel = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(pos + 4, 2));
            uint mask = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(pos + 6, 4));
            pos += 10;
            if (count <= 0) break;

            bool hasBullet = false;
            char bulletChar = '•';
            string align = "left";

            if ((mask & 0x0000000F) != 0)
            {
                if (pos + 2 > bytes.Length) break;
                ushort bf = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(pos, 2));
                if ((mask & 0x00000001) != 0) hasBullet = (bf & 0x0001) != 0;
                pos += 2;
            }
            if ((mask & 0x00000080) != 0) { if (pos + 2 > bytes.Length) break; bulletChar = (char)BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(pos, 2)); pos += 2; }
            if ((mask & 0x00000010) != 0) { if (pos + 2 > bytes.Length) break; pos += 2; } // bulletFont
            if ((mask & 0x00000040) != 0) { if (pos + 2 > bytes.Length) break; pos += 2; } // bulletSize
            if ((mask & 0x00000020) != 0) { if (pos + 4 > bytes.Length) break; pos += 4; } // bulletColor
            if ((mask & 0x00000800) != 0)
            {
                if (pos + 2 > bytes.Length) break;
                ushort a = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(pos, 2));
                align = a switch { 1 => "center", 2 => "right", 3 => "both", _ => "left" };
                pos += 2;
            }
            if ((mask & 0x00001000) != 0) { if (pos + 2 > bytes.Length) break; pos += 2; } // lineSpacing
            if ((mask & 0x00002000) != 0) { if (pos + 2 > bytes.Length) break; pos += 2; } // spaceBefore
            if ((mask & 0x00004000) != 0) { if (pos + 2 > bytes.Length) break; pos += 2; } // spaceAfter
            if ((mask & 0x00000100) != 0) { if (pos + 2 > bytes.Length) break; pos += 2; } // leftMargin
            if ((mask & 0x00000400) != 0) { if (pos + 2 > bytes.Length) break; pos += 2; } // indent
            if ((mask & 0x00008000) != 0) { if (pos + 2 > bytes.Length) break; pos += 2; } // defaultTabSize
            if ((mask & 0x00100000) != 0)
            {
                if (pos + 2 > bytes.Length) break;
                ushort tabCount = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(pos, 2));
                pos += 2 + tabCount * 4;
                if (pos > bytes.Length) break;
            }
            if ((mask & 0x00010000) != 0) { if (pos + 2 > bytes.Length) break; pos += 2; } // fontAlign
            if ((mask & 0x000E0000) != 0) { if (pos + 2 > bytes.Length) break; pos += 2; } // wrapFlags
            if ((mask & 0x00200000) != 0) { if (pos + 2 > bytes.Length) break; pos += 2; } // textDirection

            pfRuns.Add(new PfStyle(count, indentLevel, hasBullet, bulletChar, align));
            covered += count;
        }

        // 2. TextCFRuns
        covered = 0;
        while (covered < target && pos + 8 <= bytes.Length)
        {
            int count = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(pos, 4));
            uint mask = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(pos + 4, 4));
            pos += 8;
            if (count <= 0) break;

            bool bold = false, italic = false, underline = false;
            double? size = null;
            string? font = null;
            string? color = null;

            if ((mask & 0x0000FFFF) != 0)
            {
                if (pos + 2 > bytes.Length) break;
                ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(pos, 2));
                bold = (mask & 0x0001) != 0 && (flags & 0x0001) != 0;
                italic = (mask & 0x0002) != 0 && (flags & 0x0002) != 0;
                underline = (mask & 0x0004) != 0 && (flags & 0x0004) != 0;
                pos += 2;
            }
            if ((mask & 0x00010000) != 0)
            {
                if (pos + 2 > bytes.Length) break;
                ushort fontRef = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(pos, 2));
                if (fontRef < fonts.Length) font = fonts[fontRef];
                pos += 2;
            }
            if ((mask & 0x00020000) != 0) { if (pos + 2 > bytes.Length) break; pos += 2; } // oldEAFontRef
            if ((mask & 0x00040000) != 0) { if (pos + 2 > bytes.Length) break; pos += 2; } // ansiFontRef
            if ((mask & 0x00080000) != 0) { if (pos + 2 > bytes.Length) break; pos += 2; } // symbolFontRef
            if ((mask & 0x00100000) != 0)
            {
                if (pos + 2 > bytes.Length) break;
                ushort pt = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(pos, 2));
                if (pt is >= 4 and <= 200) size = Math.Clamp(pt * 4.0 / 3.0, 4, 200);
                pos += 2;
            }
            if ((mask & 0x00200000) != 0)
            {
                if (pos + 4 > bytes.Length) break;
                color = ResolveColorIndexStruct(bytes.AsSpan(pos, 4), scheme);
                pos += 4;
            }
            if ((mask & 0x00400000) != 0) { if (pos + 2 > bytes.Length) break; pos += 2; } // position

            cfRuns.Add(new CfStyle(count, bold, italic, underline, size, font, color));
            covered += count;
        }
    }

    private byte[]? DecodeBlip(int index, PptMetadata meta)
    {
        if (index < 0 || index >= meta.Blips.Length) return null;
        var entry = meta.Blips[index];

        byte[]? source = null;
        int offset = -1;
        if (entry.InlineOffset >= 0 && docStream is not null && entry.InlineOffset + 8 <= docStream.Length)
        {
            source = docStream;
            offset = entry.InlineOffset;
        }
        else if (picturesStream is not null && entry.FoDelay < picturesStream.Length)
        {
            source = picturesStream;
            offset = (int)entry.FoDelay;
        }
        if (source is null || !TryReadHeader(source, offset, source.Length, out var blip)) return null;

        int skip = blip.Type switch
        {
            0xF01D => blip.Instance is 0x46B or 0x6E3 ? 33 : 17, // JPEG
            0xF01E => blip.Instance == 0x6E1 ? 33 : 17,          // PNG
            0xF01F => blip.Instance == 0x7A9 ? 33 : 17,          // DIB
            0xF029 => blip.Instance == 0x6E5 ? 33 : 17,          // TIFF
            _ => -1
        };
        if (skip < 0 || blip.DataLength <= skip) return null;

        var payload = source.AsSpan(blip.DataOffset + skip, blip.DataLength - skip);
        if (blip.Type == 0xF01F)
        {
            // DIB is a BITMAPINFOHEADER + pixels without the 14-byte BITMAPFILEHEADER; prepend it so WPF decodes BMP.
            if (payload.Length < 40) return null;
            uint headerSize = BinaryPrimitives.ReadUInt32LittleEndian(payload);
            ushort bpp = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(14, 2));
            uint clrUsed = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(32, 4));
            uint paletteBytes = bpp <= 8 ? (clrUsed == 0 ? (1u << bpp) * 4u : clrUsed * 4u) : 0u;
            uint pixelOffset = 14u + headerSize + paletteBytes;
            var bmp = new byte[14 + payload.Length];
            bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
            BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(2, 4), (uint)bmp.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(10, 4), pixelOffset);
            payload.CopyTo(bmp.AsSpan(14));
            return bmp;
        }
        return payload.ToArray();
    }

    private static void ReadOptProperties(byte[] data, RecordHeader rec, Dictionary<ushort, uint> props)
    {
        int count = rec.Instance;
        int pos = rec.DataOffset;
        for (int i = 0; i < count && pos + 6 <= rec.EndOffset; i++)
        {
            ushort rawId = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos, 2));
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 2, 4));
            props[(ushort)(rawId & 0x3FFF)] = value;
            pos += 6;
        }
    }

    private static SceneBox ReadClientAnchor(byte[] data, RecordHeader rec, PptMetadata meta)
    {
        double top, left, right, bottom;
        if (rec.DataLength == 8)
        {
            top = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(rec.DataOffset, 2));
            left = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(rec.DataOffset + 2, 2));
            right = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(rec.DataOffset + 4, 2));
            bottom = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(rec.DataOffset + 6, 2));
        }
        else if (rec.DataLength >= 16)
        {
            top = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(rec.DataOffset, 4));
            left = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(rec.DataOffset + 4, 4));
            right = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(rec.DataOffset + 8, 4));
            bottom = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(rec.DataOffset + 12, 4));
        }
        else
        {
            return new SceneBox(40, 40, meta.Width - 80, 80);
        }

        double sx = meta.Width / Math.Max(1, meta.MasterWidth);
        double sy = meta.Height / Math.Max(1, meta.MasterHeight);
        double x = Math.Clamp(Math.Min(left, right) * sx, -10000, 10000);
        double y = Math.Clamp(Math.Min(top, bottom) * sy, -10000, 10000);
        double w = Math.Clamp(Math.Abs(right - left) * sx, 1, 10000);
        double h = Math.Clamp(Math.Abs(bottom - top) * sy, 1, 10000);
        return new SceneBox(x, y, w, h);
    }

    private static RectD ReadInt32Rect(byte[] data, int offset) => new(
        BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset, 4)),
        BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset + 4, 4)),
        BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset + 8, 4)),
        BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset + 12, 4)));

    private static SceneBox MapChildRect(RectD child, RectD coordSpace, SceneBox groupBox)
    {
        double sx = groupBox.Width / Math.Max(1, Math.Abs(coordSpace.Width));
        double sy = groupBox.Height / Math.Max(1, Math.Abs(coordSpace.Height));
        double x = groupBox.X + (child.Left - coordSpace.Left) * sx;
        double y = groupBox.Y + (child.Top - coordSpace.Top) * sy;
        double w = Math.Clamp(Math.Abs(child.Width) * sx, 1, 10000);
        double h = Math.Clamp(Math.Abs(child.Height) * sy, 1, 10000);
        return new SceneBox(Math.Clamp(x, -10000, 10000), Math.Clamp(y, -10000, 10000), w, h);
    }

    private static string[] DefaultScheme() =>
        ["#FFFFFF", "#202020", "#808080", "#1F4E79", "#DCE6F2", "#4472C4", "#0563C1", "#954F72"];

    private static string[]? ReadColorScheme(byte[] data, int start, int end)
    {
        foreach (var child in Children(data, start, end))
        {
            if (child.Type == RtColorSchemeAtom && child.Instance == 1 && child.DataLength >= 32)
            {
                var colors = new string[8];
                for (int i = 0; i < 8; i++)
                    colors[i] = $"#{data[child.DataOffset + i * 4]:X2}{data[child.DataOffset + i * 4 + 1]:X2}{data[child.DataOffset + i * 4 + 2]:X2}";
                return colors;
            }
        }
        return null;
    }

    private static (string Background, string? GradientEnd) ReadBackground(
        byte[] data,
        int start,
        int end,
        string[] scheme,
        string fallbackBg,
        string? fallbackGrad)
    {
        foreach (var child in Children(data, start, end))
        {
            if (child.Type != RtDrawing) continue;
            foreach (var dg in Children(data, child.DataOffset, child.EndOffset))
            {
                if (dg.Type != RtDgContainer) continue;
                foreach (var item in Children(data, dg.DataOffset, dg.EndOffset))
                {
                    if (item.Type != RtSpContainer) continue;
                    var props = new Dictionary<ushort, uint>();
                    bool isBg = false;
                    foreach (var sub in Children(data, item.DataOffset, item.EndOffset))
                    {
                        if (sub.Type == RtSp && sub.DataLength >= 8)
                            isBg = (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(sub.DataOffset + 4, 4)) & 0x0400) != 0;
                        else if (sub.Type is RtOpt or RtTertiaryOpt)
                            ReadOptProperties(data, sub, props);
                    }
                    if (!isBg) continue;
                    if (props.TryGetValue(0x01BF, out uint f) && (f & 0x00100000) != 0 && (f & 0x00000010) == 0)
                        return (fallbackBg, fallbackGrad);
                    if (props.TryGetValue(0x0181, out uint fc))
                    {
                        string bg = ResolveOfficeArtColor(fc, scheme, fallbackBg);
                        string? grad = props.TryGetValue(0x0180, out uint ft) && ft is >= 4 and <= 7 && props.TryGetValue(0x0183, out uint fbc)
                            ? ResolveOfficeArtColor(fbc, scheme, bg)
                            : null;
                        return (bg, grad);
                    }
                }
            }
        }
        return (fallbackBg, fallbackGrad);
    }

    private static string ResolveColorIndexStruct(ReadOnlySpan<byte> bytes, string[] scheme)
    {
        byte r = bytes[0], g = bytes[1], b = bytes[2], index = bytes[3];
        if (index < scheme.Length) return scheme[index];
        return $"#{r:X2}{g:X2}{b:X2}";
    }

    private static string ResolveOfficeArtColor(uint value, string[] scheme, string fallback)
    {
        byte r = (byte)(value & 0xFF);
        byte g = (byte)((value >> 8) & 0xFF);
        byte b = (byte)((value >> 16) & 0xFF);
        byte flags = (byte)((value >> 24) & 0xFF);
        if ((flags & 0x08) != 0 && r < scheme.Length) return scheme[r];
        if ((flags & 0x10) != 0) return fallback; // SysIndex fallback
        return $"#{r:X2}{g:X2}{b:X2}";
    }
}
