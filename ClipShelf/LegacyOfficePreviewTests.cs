using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ClipShelf;

internal static class LegacyOfficePreviewTests
{
    internal static async Task RunAsync(string root, PreviewCacheService cache, Action<bool, string> check)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        // 1. Registry checks
        check(PreviewFormatRegistry.Get("report.doc") == PreviewFormat.Word && PreviewFormatRegistry.Get("REPORT.DOC") == PreviewFormat.Word, "Registry maps .doc to Word");
        check(PreviewFormatRegistry.Get("deck.ppt") == PreviewFormat.PowerPoint && PreviewFormatRegistry.Get("DECK.PPT") == PreviewFormat.PowerPoint, "Registry maps .ppt to PowerPoint");

        // 2. Binary OLE2 .doc with UTF-16LE + compressed ANSI pieces, CHPX bold/size/color, PAPX heading/align, field codes, table, page break
        string docPath = Path.Combine(root, "legacy-sample.doc");
        WriteSyntheticDoc(docPath, encrypted: false);
        var docId = DocumentIdentity.Read(docPath);
        await using (var provider = new DocPreviewProvider(cache))
        {
            await provider.OpenAsync(docId, default);
            var info = await provider.GetDocumentInfoAsync(default);
            check(info.FileType == "DOC", "DOC provider reports DOC document info");
            check(await provider.GetPageCountAsync(false, default) is null, "DOC first page does not block on complete pagination");

            var page0 = await provider.RenderPageAsync(0, 1000, 96, PreviewQuality.Normal, 1, default);
            check(page0.IsApproximate && page0.RenderedBitmap.IsFrozen && page0.Width <= 1001, "DOC renders approximate frozen page bitmap");

            int totalPages = (await provider.GetPageCountAsync(true, default))!.Value;
            check(totalPages >= 2, $"DOC explicit page break produces multiple pages (got {totalPages})");

            var state = cache.Model<DocxPaginationState>(docId.Id + ":doc-checkpoints")!;
            string allText = string.Join("\n", state.Pages.SelectMany(p => p.Nodes).OfType<SceneText>().Select(t => string.Concat(t.Runs.Select(r => r.Text))));
            check(allText.Contains("旧版 DOC 标题") && allText.Contains("ASCII compressed piece") && allText.Contains("可见链接文字"), "DOC decodes UTF-16LE, compressed ANSI, and field results");
            check(!allText.Contains("HYPERLINK"), "DOC hides raw field instruction codes");
            check(allText.Contains("单元格A") && allText.Contains("单元格B") && allText.Contains("第二页正文"), "DOC parses table cells and post-page-break text");
            check(state.Pages.SelectMany(p => p.Nodes).OfType<SceneText>().Any(t => t.Runs.Any(r => r.Bold && r.Size >= 20)), "DOC preserves heading / CHPX bold & font size");
            check(state.Pages.SelectMany(p => p.Nodes).OfType<SceneShape>().Any(), "DOC table cells render bordered rectangles");
        }

        // 3. RTF disguised as .doc
        string rtfDocPath = Path.Combine(root, "rtf-disguised.doc");
        File.WriteAllText(rtfDocPath, @"{\rtf1\ansi\ansicpg936{\fonttbl{\f0 Segoe UI;}}\pard\qc\b\fs32 \u26087?\u29256? RTF DOC\par\pard\b0\fs22 Body line 1\line Body line 2\par}", Encoding.ASCII);
        await using (var rtfProvider = new DocPreviewProvider(cache))
        {
            var rtfId = DocumentIdentity.Read(rtfDocPath);
            await rtfProvider.OpenAsync(rtfId, default);
            var rtfPage = await rtfProvider.RenderPageAsync(0, 900, 96, PreviewQuality.Normal, 2, default);
            var rtfState = cache.Model<DocxPaginationState>(rtfId.Id + ":doc-checkpoints")!;
            string rtfText = string.Join("\n", rtfState.Pages.SelectMany(p => p.Nodes).OfType<SceneText>().Select(t => string.Concat(t.Runs.Select(r => r.Text))));
            check(rtfPage.RenderedBitmap.IsFrozen && rtfText.Contains("旧版 RTF DOC") && rtfText.Contains("Body line 2"), "RTF-disguised .doc renders Unicode and paragraphs");
        }

        // 4. OOXML disguised as .doc
        string ooxmlAsDoc = Path.Combine(root, "renamed-ooxml.doc");
        NativePreviewTests.Docx(ooxmlAsDoc, 3);
        await using (var renamedDoc = new DocPreviewProvider(cache))
        {
            await renamedDoc.OpenAsync(DocumentIdentity.Read(ooxmlAsDoc), default);
            var page = await renamedDoc.RenderPageAsync(0, 900, 96, PreviewQuality.Normal, 3, default);
            check(page.RenderedBitmap.IsFrozen && page.Width > 100, "OOXML file renamed to .doc delegates cleanly");
        }

        // 5. Binary OLE2 .ppt with Current User, UserEditAtom, PersistDirectoryAtom, OutlineTextRefAtom, StyleTextPropAtom, shapes, and embedded PNG in Pictures stream
        string pptPath = Path.Combine(root, "legacy-deck.ppt");
        WriteSyntheticPpt(pptPath, slideCount: 3, encrypted: false);
        var pptId = DocumentIdentity.Read(pptPath);
        await using (var pptProvider = new PptPreviewProvider(cache))
        {
            await pptProvider.OpenAsync(pptId, default);
            var info = await pptProvider.GetDocumentInfoAsync(default);
            check(info.FileType == "PPT" && info.PageCount == 3, $"PPT metadata reports 3 slides (got {info.PageCount})");

            var slide0 = await pptProvider.RenderPageAsync(0, 1000, 96, PreviewQuality.Normal, 4, default);
            check(slide0.IsApproximate && slide0.RenderedBitmap.IsFrozen && slide0.Width <= 1001, "PPT renders approximate frozen slide bitmap");
            var scene0 = cache.Model<PreviewScene>(pptId.Id + ":ppt-legacy-scene:0")!;
            string slide0Text = string.Join("\n", scene0.Nodes.OfType<SceneText>().Select(t => string.Concat(t.Runs.Select(r => r.Text))));
            check(slide0Text.Contains("第 1 页 · 旧版 PPT") && slide0Text.Contains("中文大纲正文"), "PPT resolves OutlineTextRefAtom and UTF-16LE slide text");
            check(scene0.Nodes.OfType<SceneImage>().Any() && scene0.Nodes.OfType<SceneShape>().Any(), "PPT renders shapes and embedded Pictures stream PNG");
            check(cache.Model<PreviewScene>(pptId.Id + ":ppt-legacy-scene:1") is null, "PPT opening does not eagerly parse every slide");

            var slide2 = await pptProvider.RenderPageAsync(2, 1000, 96, PreviewQuality.Normal, 5, default);
            check(slide2.PageIndex == 2 && slide2.RenderedBitmap.IsFrozen, "PPT navigates to last slide");
            var scene2 = cache.Model<PreviewScene>(pptId.Id + ":ppt-legacy-scene:2")!;
            string slide2Text = string.Join("\n", scene2.Nodes.OfType<SceneText>().Select(t => string.Concat(t.Runs.Select(r => r.Text))));
            check(slide2Text.Contains("第 3 页 · 旧版 PPT"), "PPT last slide content matches slide order");
        }

        // 6. OOXML disguised as .ppt
        string ooxmlAsPpt = Path.Combine(root, "renamed-ooxml.ppt");
        NativePreviewTests.Pptx(ooxmlAsPpt, 2);
        await using (var renamedPpt = new PptPreviewProvider(cache))
        {
            await renamedPpt.OpenAsync(DocumentIdentity.Read(ooxmlAsPpt), default);
            var info = await renamedPpt.GetDocumentInfoAsync(default);
            var page = await renamedPpt.RenderPageAsync(0, 900, 96, PreviewQuality.Normal, 6, default);
            check(info.PageCount == 2 && page.RenderedBitmap.IsFrozen, "OOXML file renamed to .ppt delegates cleanly");
        }

        // 7. Encrypted and corrupt safety checks
        string encDoc = Path.Combine(root, "encrypted.doc");
        WriteSyntheticDoc(encDoc, encrypted: true);
        await ExpectError(encDoc, "Encrypted", "Encrypted .doc fails with Encrypted");

        string encPpt = Path.Combine(root, "encrypted.ppt");
        WriteSyntheticPpt(encPpt, slideCount: 1, encrypted: true);
        await ExpectError(encPpt, "Encrypted", "Encrypted .ppt fails with Encrypted");

        string badDoc = Path.Combine(root, "corrupt.doc");
        File.WriteAllText(badDoc, "not a valid doc");
        await ExpectError(badDoc, "InvalidPackage", "Corrupt .doc fails safely with InvalidPackage");

        string badPpt = Path.Combine(root, "corrupt.ppt");
        File.WriteAllText(badPpt, "not a valid ppt");
        await ExpectError(badPpt, "InvalidPackage", "Corrupt .ppt fails safely with InvalidPackage");

        // 8. End-to-end PreviewSession navigation between .doc, .ppt, and unsupported file
        var sessionRecords = new[]
        {
            FilePreviewTests.Item(docPath),
            FilePreviewTests.Item(pptPath),
            FilePreviewTests.Item(Path.Combine(root, "unsupported-legacy.xls"))
        };
        File.WriteAllText(sessionRecords[2].FilePaths[0], "legacy xls placeholder");
        await using (var session = new PreviewSession(sessionRecords, 0, cache))
        {
            session.Start();
            await session.Pending;
            check(session.Error is null && session.Presented is not null, "PreviewSession opens .doc record");
            session.NavigateRecord(1);
            await session.Pending;
            check(session.Index == 1 && session.Error is null && session.Count == 3, "PreviewSession switches to .ppt record with 3 slides");
            session.NavigatePage(2);
            await session.Pending;
            check(session.Page == 2 && session.Error is null, "PreviewSession navigates .ppt slides");
            session.NavigateRecord(1);
            await session.Pending;
            check(session.Index == 2 && session.Error?.Code == "Unsupported", "PreviewSession keeps .xls unsupported");
        }

        async Task ExpectError(string path, string code, string label)
        {
            await using var session = new PreviewSession(new[] { FilePreviewTests.Item(path) }, 0, cache);
            session.Start();
            await session.Pending;
            check(session.Error?.Code == code, $"{label} (got {session.Error?.Code ?? "null"})");
        }
    }

    /// <summary>Builds a minimal valid MS-CFB v3 file (supporting both mini-streams < 4096 and regular streams >= 4096).</summary>
    internal static void WriteCompoundFile(string path, IReadOnlyList<(string Name, byte[] Data)> streams)
    {
        const int sectorSize = 512;
        const int miniSectorSize = 64;
        const int miniCutoff = 4096;
        const uint endOfChain = 0xFFFFFFFE;
        const uint fatSect = 0xFFFFFFFD;
        const uint freeSect = 0xFFFFFFFF;

        var dataSectors = new List<byte[]>();
        var fatEntries = new List<uint>();

        uint AllocRegularChain(byte[] bytes)
        {
            if (bytes.Length == 0) return endOfChain;
            int count = (bytes.Length + sectorSize - 1) / sectorSize;
            uint first = (uint)dataSectors.Count;
            for (int i = 0; i < count; i++)
            {
                var sector = new byte[sectorSize];
                int copy = Math.Min(sectorSize, bytes.Length - i * sectorSize);
                Buffer.BlockCopy(bytes, i * sectorSize, sector, 0, copy);
                dataSectors.Add(sector);
                fatEntries.Add(i + 1 < count ? first + (uint)i + 1 : endOfChain);
            }
            return first;
        }

        // Pack streams < 4096 into the mini-stream.
        using var miniStreamBuf = new MemoryStream();
        var miniFatEntries = new List<uint>();
        var entryMeta = new List<(string Name, uint Start, int Size)>();

        foreach (var (name, bytes) in streams)
        {
            if (bytes.Length > 0 && bytes.Length < miniCutoff)
            {
                int miniCount = (bytes.Length + miniSectorSize - 1) / miniSectorSize;
                uint firstMini = (uint)miniFatEntries.Count;
                for (int i = 0; i < miniCount; i++)
                {
                    var mini = new byte[miniSectorSize];
                    int copy = Math.Min(miniSectorSize, bytes.Length - i * miniSectorSize);
                    Buffer.BlockCopy(bytes, i * miniSectorSize, mini, 0, copy);
                    miniStreamBuf.Write(mini, 0, miniSectorSize);
                    miniFatEntries.Add(i + 1 < miniCount ? firstMini + (uint)i + 1 : endOfChain);
                }
                entryMeta.Add((name, firstMini, bytes.Length));
            }
            else
            {
                uint first = AllocRegularChain(bytes);
                entryMeta.Add((name, first, bytes.Length));
            }
        }

        byte[] miniStreamBytes = miniStreamBuf.ToArray();
        uint miniStreamStart = miniStreamBytes.Length > 0 ? AllocRegularChain(miniStreamBytes) : endOfChain;

        uint miniFatStart = endOfChain;
        uint miniFatSectorCount = 0;
        if (miniFatEntries.Count > 0)
        {
            var rawMiniFat = new byte[miniFatEntries.Count * 4];
            for (int i = 0; i < miniFatEntries.Count; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(rawMiniFat.AsSpan(i * 4, 4), miniFatEntries[i]);
            miniFatStart = AllocRegularChain(rawMiniFat);
            miniFatSectorCount = (uint)((rawMiniFat.Length + sectorSize - 1) / sectorSize);
        }

        // Build Directory entries (Root + streams)
        int dirEntriesCount = 1 + entryMeta.Count;
        int dirSectorsNeeded = (dirEntriesCount * 128 + sectorSize - 1) / sectorSize;
        var dirBytes = new byte[dirSectorsNeeded * sectorSize];

        void WriteDirEntry(int idx, string name, byte type, uint left, uint right, uint child, uint start, int size)
        {
            int off = idx * 128;
            byte[] nameUtf16 = Encoding.Unicode.GetBytes(name + "\0");
            Buffer.BlockCopy(nameUtf16, 0, dirBytes, off, Math.Min(64, nameUtf16.Length));
            BinaryPrimitives.WriteUInt16LittleEndian(dirBytes.AsSpan(off + 64, 2), (ushort)Math.Min(64, nameUtf16.Length));
            dirBytes[off + 66] = type;
            dirBytes[off + 67] = 1; // black
            BinaryPrimitives.WriteUInt32LittleEndian(dirBytes.AsSpan(off + 68, 4), left);
            BinaryPrimitives.WriteUInt32LittleEndian(dirBytes.AsSpan(off + 72, 4), right);
            BinaryPrimitives.WriteUInt32LittleEndian(dirBytes.AsSpan(off + 76, 4), child);
            BinaryPrimitives.WriteUInt32LittleEndian(dirBytes.AsSpan(off + 116, 4), start);
            BinaryPrimitives.WriteUInt32LittleEndian(dirBytes.AsSpan(off + 120, 4), (uint)size);
        }

        WriteDirEntry(0, "Root Entry", 5, freeSect, freeSect, entryMeta.Count > 0 ? 1u : freeSect, miniStreamStart, miniStreamBytes.Length);
        for (int i = 0; i < entryMeta.Count; i++)
        {
            uint right = i + 1 < entryMeta.Count ? (uint)(i + 2) : freeSect;
            WriteDirEntry(i + 1, entryMeta[i].Name, 2, freeSect, right, freeSect, entryMeta[i].Start, entryMeta[i].Size);
        }
        uint firstDirSector = AllocRegularChain(dirBytes);

        // Allocate FAT sectors themselves
        int entriesPerFat = sectorSize / 4;
        int fatSectorsCount = 1;
        while ((fatEntries.Count + fatSectorsCount) > fatSectorsCount * entriesPerFat) fatSectorsCount++;

        var fatSectorIds = new uint[fatSectorsCount];
        for (int i = 0; i < fatSectorsCount; i++)
        {
            fatSectorIds[i] = (uint)dataSectors.Count;
            dataSectors.Add(new byte[sectorSize]);
            fatEntries.Add(fatSect);
        }

        // Fill FAT sectors
        for (int i = 0; i < fatSectorsCount; i++)
        {
            var sec = dataSectors[(int)fatSectorIds[i]];
            for (int j = 0; j < entriesPerFat; j++)
            {
                int idx = i * entriesPerFat + j;
                uint val = idx < fatEntries.Count ? fatEntries[idx] : freeSect;
                BinaryPrimitives.WriteUInt32LittleEndian(sec.AsSpan(j * 4, 4), val);
            }
        }

        // Write 512-byte CFBF v3 header
        var header = new byte[sectorSize];
        SafeCompoundFile.Magic.CopyTo(header);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(24, 2), 0x003E); // MinorVersion
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(26, 2), 3);      // MajorVersion 3
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(28, 2), 0xFFFE); // Little-endian
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(30, 2), 9);      // 512-byte sectors
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(32, 2), 6);      // 64-byte mini sectors
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(44, 4), (uint)fatSectorsCount);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(48, 4), firstDirSector);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(56, 4), miniCutoff);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(60, 4), miniFatStart);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(64, 4), miniFatSectorCount);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(68, 4), endOfChain);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(72, 4), 0);
        for (int i = 0; i < 109; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(76 + i * 4, 4), i < fatSectorIds.Length ? fatSectorIds[i] : freeSect);

        using var fs = File.Create(path);
        fs.Write(header);
        foreach (var sec in dataSectors) fs.Write(sec);
    }

    private static void WriteSyntheticDoc(string path, bool encrypted)
    {
        // Build WordDocument stream:
        // Sector 0 (0..511): FIB (with csw=14, cslw=22, cbRgFcLcb=93 -> ends at 0x0382, so reserve 2 sectors = 1024 bytes)
        // Sector 2 (1024..): Piece 1 (UTF-16LE), Piece 2 (compressed ANSI), Piece 3 (UTF-16LE with field, table, page break)
        // Sector 4 (2048..2559): CHPX FKP (pn=4)
        // Sector 5 (2560..3071): PAPX FKP (pn=5)
        string p1 = "旧版 DOC 标题\r";
        string p2 = "ASCII compressed piece with normal text.\r";
        string p3 = "包含域：\x13 HYPERLINK \"https://example.invalid\" \x14可见链接文字\x15\r单元格A\x07单元格B\x07\x07\f第二页正文。\r";

        byte[] p1Bytes = Encoding.Unicode.GetBytes(p1);
        byte[] p2Bytes = Encoding.GetEncoding(1252).GetBytes(p2);
        byte[] p3Bytes = Encoding.Unicode.GetBytes(p3);

        int textBase = 1024;
        uint fc1 = (uint)textBase;
        uint fc2 = fc1 + (uint)p1Bytes.Length;
        uint fc3 = fc2 + (uint)p2Bytes.Length;
        uint fcEnd = fc3 + (uint)p3Bytes.Length;

        var wordDoc = new byte[4096];
        Buffer.BlockCopy(p1Bytes, 0, wordDoc, (int)fc1, p1Bytes.Length);
        Buffer.BlockCopy(p2Bytes, 0, wordDoc, (int)fc2, p2Bytes.Length);
        Buffer.BlockCopy(p3Bytes, 0, wordDoc, (int)fc3, p3Bytes.Length);

        // CHPX FKP at sector 4 (offset 2048): make piece 1 bold, 36 half-points (24px), blue #2255AA
        int chpxPage = 4 * 512;
        BinaryPrimitives.WriteUInt32LittleEndian(wordDoc.AsSpan(chpxPage, 4), fc1);
        BinaryPrimitives.WriteUInt32LittleEndian(wordDoc.AsSpan(chpxPage + 4, 4), fc2);
        wordDoc[chpxPage + 8] = 10; // bOffset = 10 -> byte 20 inside page
        int chpxData = chpxPage + 20;
        byte[] chpxGrpprl =
        [
            0x35, 0x08, 0x01,             // sprmCFBold = 1
            0x43, 0x4A, 0x24, 0x00,       // sprmCHps = 36 (18pt = 24px)
            0x70, 0x68, 0x22, 0x55, 0xAA, 0x00 // sprmCCv = #2255AA
        ];
        wordDoc[chpxData] = (byte)chpxGrpprl.Length;
        Buffer.BlockCopy(chpxGrpprl, 0, wordDoc, chpxData + 1, chpxGrpprl.Length);
        wordDoc[chpxPage + 511] = 1; // crun = 1

        // PAPX FKP at sector 5 (offset 2560): piece 1 is Heading 1 (istd=1) + centered
        int papxPage = 5 * 512;
        BinaryPrimitives.WriteUInt32LittleEndian(wordDoc.AsSpan(papxPage, 4), fc1);
        BinaryPrimitives.WriteUInt32LittleEndian(wordDoc.AsSpan(papxPage + 4, 4), fc2);
        wordDoc[papxPage + 8] = 16; // bOffset = 16 -> byte 32 inside page
        int papxData = papxPage + 32;
        // cw = 3 (5 bytes data: 2-byte istd + 3-byte sprmPJc80)
        wordDoc[papxData] = 3;
        BinaryPrimitives.WriteUInt16LittleEndian(wordDoc.AsSpan(papxData + 1, 2), 1); // istd = 1 (Heading 1)
        wordDoc[papxData + 3] = 0x03; wordDoc[papxData + 4] = 0x24; wordDoc[papxData + 5] = 0x01; // sprmPJc80 = center
        wordDoc[papxPage + 511] = 1; // crun = 1

        // Build 1Table stream: Clx + PlcfBteChpx + PlcfBtePapx
        using var tbl = new MemoryStream();
        void WriteU32(Stream s, uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); s.Write(b); }
        void WriteU16(Stream s, ushort v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(b, v); s.Write(b); }

        uint fcClx = 0;
        tbl.WriteByte(0x02); // Pcdt
        uint plcPcdLen = 4 * 4 + 3 * 8; // 3 pieces: 4 CPs + 3 PCDs
        WriteU32(tbl, plcPcdLen);
        uint cp0 = 0, cp1 = (uint)p1.Length, cp2 = cp1 + (uint)p2.Length, cp3 = cp2 + (uint)p3.Length;
        WriteU32(tbl, cp0); WriteU32(tbl, cp1); WriteU32(tbl, cp2); WriteU32(tbl, cp3);
        // PCD 0 (UTF-16LE)
        WriteU16(tbl, 0); WriteU32(tbl, fc1); WriteU16(tbl, 0);
        // PCD 1 (Compressed ANSI: bit 30 set, rawFc = byteOffset * 2)
        WriteU16(tbl, 0); WriteU32(tbl, 0x40000000u | (fc2 * 2)); WriteU16(tbl, 0);
        // PCD 2 (UTF-16LE)
        WriteU16(tbl, 0); WriteU32(tbl, fc3); WriteU16(tbl, 0);
        uint lcbClx = (uint)tbl.Length;

        uint fcChpx = (uint)tbl.Length;
        WriteU32(tbl, fc1); WriteU32(tbl, fcEnd); WriteU32(tbl, 4); // pn = 4
        uint lcbChpx = (uint)tbl.Length - fcChpx;

        uint fcPapx = (uint)tbl.Length;
        WriteU32(tbl, fc1); WriteU32(tbl, fcEnd); WriteU32(tbl, 5); // pn = 5
        uint lcbPapx = (uint)tbl.Length - fcPapx;

        // Fill FIB in wordDoc
        BinaryPrimitives.WriteUInt16LittleEndian(wordDoc.AsSpan(0x00, 2), 0xA5EC);
        BinaryPrimitives.WriteUInt16LittleEndian(wordDoc.AsSpan(0x02, 2), 0x00C1);
        ushort flags = (ushort)(0x0200 | (encrypted ? 0x0100 : 0)); // fWhichTblStm=1 (1Table)
        BinaryPrimitives.WriteUInt16LittleEndian(wordDoc.AsSpan(0x0A, 2), flags);
        BinaryPrimitives.WriteUInt16LittleEndian(wordDoc.AsSpan(0x20, 2), 14); // csw = 14
        BinaryPrimitives.WriteUInt16LittleEndian(wordDoc.AsSpan(0x3E, 2), 22); // cslw = 22
        BinaryPrimitives.WriteUInt32LittleEndian(wordDoc.AsSpan(0x4C, 4), cp3); // ccpText
        BinaryPrimitives.WriteUInt16LittleEndian(wordDoc.AsSpan(0x98, 2), 93); // cbRgFcLcb = 93
        void SetPair(int idx, uint fc, uint lcb)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(wordDoc.AsSpan(0x9A + idx * 8, 4), fc);
            BinaryPrimitives.WriteUInt32LittleEndian(wordDoc.AsSpan(0x9A + idx * 8 + 4, 4), lcb);
        }
        SetPair(12, fcChpx, lcbChpx);
        SetPair(13, fcPapx, lcbPapx);
        SetPair(33, fcClx, lcbClx);

        WriteCompoundFile(path, [("WordDocument", wordDoc), ("1Table", tbl.ToArray())]);
    }

    private static void WriteSyntheticPpt(string path, int slideCount, bool encrypted)
    {
        byte[] Rec(byte ver, ushort inst, ushort type, byte[] payload)
        {
            var buf = new byte[8 + payload.Length];
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(0, 2), (ushort)((inst << 4) | (ver & 0x0F)));
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(2, 2), type);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), (uint)payload.Length);
            Buffer.BlockCopy(payload, 0, buf, 8, payload.Length);
            return buf;
        }
        byte[] Concat(params byte[][] parts)
        {
            var ms = new MemoryStream();
            foreach (var p in parts) ms.Write(p);
            return ms.ToArray();
        }
        byte[] U32(params uint[] vals)
        {
            var b = new byte[vals.Length * 4];
            for (int i = 0; i < vals.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(i * 4, 4), vals[i]);
            return b;
        }
        byte[] Anchor(short top, short left, short right, short bottom)
        {
            var b = new byte[8];
            BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(0, 2), top);
            BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(2, 2), left);
            BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(4, 2), right);
            BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(6, 2), bottom);
            return Rec(0, 0, 0xF010, b);
        }
        byte[] Opt(params (ushort Id, uint Value)[] entries)
        {
            var b = new byte[entries.Length * 6];
            for (int i = 0; i < entries.Length; i++)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(i * 6, 2), entries[i].Id);
                BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(i * 6 + 2, 4), entries[i].Value);
            }
            return Rec(3, (ushort)entries.Length, 0xF00B, b);
        }

        // Pictures stream: 1 PNG BLIP at offset 0
        byte[] pngBytes = NativePreviewTests.ImageFixture();
        var blipPayload = new byte[17 + pngBytes.Length];
        blipPayload[16] = 0xFF;
        Buffer.BlockCopy(pngBytes, 0, blipPayload, 17, pngBytes.Length);
        byte[] picturesStream = Rec(0, 0x6E0, 0xF01E, blipPayload);

        // Build PowerPoint Document stream
        using var doc = new MemoryStream();
        var persistOffsets = new Dictionary<uint, uint>();

        // 1. DocumentContainer (persistId = 1)
        var docAtom = new byte[40];
        BinaryPrimitives.WriteInt32LittleEndian(docAtom.AsSpan(0, 4), 5760); // 960px
        BinaryPrimitives.WriteInt32LittleEndian(docAtom.AsSpan(4, 4), 4320); // 720px

        // BSE referencing PNG at foDelay = 0
        var bsePayload = new byte[36];
        bsePayload[0] = 6; // PNG
        BinaryPrimitives.WriteUInt32LittleEndian(bsePayload.AsSpan(20, 4), (uint)picturesStream.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bsePayload.AsSpan(28, 4), 0); // foDelay = 0
        byte[] drawingGroup = Rec(0xF, 0, 0x040B, Rec(0xF, 0, 0xF000, Rec(0xF, 1, 0xF001, Rec(2, 6, 0xF007, bsePayload))));

        // SlideListWithText (instance 0) with SlidePersistAtom + OutlineText blocks
        var slwtParts = new List<byte[]>();
        for (int i = 1; i <= slideCount; i++)
        {
            slwtParts.Add(Rec(0, 0, 0x03F3, U32((uint)(10 + i), 0, 2, (uint)(255 + i))));
            slwtParts.Add(Rec(0, 0, 0x0F9F, U32(0))); // Title
            slwtParts.Add(Rec(0, 0, 0x0FA0, Encoding.Unicode.GetBytes($"第 {i} 页 · 旧版 PPT")));
            slwtParts.Add(Rec(0, 0, 0x0F9F, U32(1))); // Body
            slwtParts.Add(Rec(0, 0, 0x0FA0, Encoding.Unicode.GetBytes($"中文大纲正文 · Slide {i}\r第二行项目符号")));
        }
        byte[] slwt = Rec(0xF, 0, 0x0FF0, Concat(slwtParts.ToArray()));
        byte[] documentContainer = Rec(0xF, 0, 0x03E8, Concat(Rec(1, 0, 0x03E9, docAtom), drawingGroup, slwt));

        persistOffsets[1] = (uint)doc.Position;
        doc.Write(documentContainer);

        // 2. SlideContainers (persistId = 11 .. 10+slideCount)
        for (int i = 1; i <= slideCount; i++)
        {
            // Group patriarch shape + Title textbox (OutlineTextRef=0) + Body textbox (OutlineTextRef=1) + Rounded rect + Picture (pib=1)
            byte[] patriarch = Rec(0xF, 0, 0xF004, Concat(Rec(1, 0, 0xF009, new byte[16]), Rec(2, 0, 0xF00A, U32(1024, 5))));
            byte[] titleShape = Rec(0xF, 0, 0xF004, Concat(
                Rec(2, 202, 0xF00A, U32(1025, 0xA00)),
                Anchor(300, 400, 5360, 1000),
                Rec(0xF, 0, 0xF00D, Rec(0, 0, 0x0F9E, U32(0)))));
            byte[] bodyShape = Rec(0xF, 0, 0xF004, Concat(
                Rec(2, 202, 0xF00A, U32(1026, 0xA00)),
                Anchor(1200, 400, 3000, 3400),
                Rec(0xF, 0, 0xF00D, Rec(0, 0, 0x0F9E, U32(1)))));
            byte[] rectShape = Rec(0xF, 0, 0xF004, Concat(
                Rec(2, 2, 0xF00A, U32(1027, 0xA00)),
                Opt((0x0181, 0x00CC9944), (0x01BF, 0x00100010), (0x01C0, 0x00332211), (0x01FF, 0x00080008)),
                Anchor(3500, 400, 2800, 4000)));
            byte[] picShape = Rec(0xF, 0, 0xF004, Concat(
                Rec(2, 75, 0xF00A, U32(1028, 0xA00)),
                Opt((0x0104, 1)),
                Anchor(1200, 3200, 5360, 3000)));

            byte[] drawing = Rec(0xF, 0, 0x040C, Rec(0xF, 0, 0xF002, Rec(0xF, 0, 0xF003, Concat(patriarch, titleShape, bodyShape, rectShape, picShape))));
            byte[] slide = Rec(0xF, 0, 0x03EE, drawing);
            persistOffsets[(uint)(10 + i)] = (uint)doc.Position;
            doc.Write(slide);
        }

        // 3. PersistDirectoryAtom (0x1772)
        uint persistDirOff = (uint)doc.Position;
        using var pdBuf = new MemoryStream();
        // Entry for persistId=1 (count 1)
        pdBuf.Write(U32((1u << 20) | 1u, persistOffsets[1]));
        // Entry for persistId=11..10+slideCount (count slideCount)
        var slideOffs = new uint[slideCount + 1];
        slideOffs[0] = ((uint)slideCount << 20) | 11u;
        for (int i = 1; i <= slideCount; i++) slideOffs[i] = persistOffsets[(uint)(10 + i)];
        pdBuf.Write(U32(slideOffs));
        doc.Write(Rec(0, 0, 0x1772, pdBuf.ToArray()));

        // 4. UserEditAtom (0x0FF5)
        uint userEditOff = (uint)doc.Position;
        doc.Write(Rec(0, 0, 0x0FF5, U32(256, 0x00030000, 0, persistDirOff, 1, 1, 0)));

        // Current User stream (0x0FF6)
        uint token = encrypted ? 0xF3D1C4DFu : 0xE391C05Fu;
        byte[] currentUser = Rec(0, 0, 0x0FF6, U32(20, token, userEditOff, 0, 0x00030000));

        WriteCompoundFile(path, [("Current User", currentUser), ("PowerPoint Document", doc.ToArray()), ("Pictures", picturesStream)]);
    }
}
