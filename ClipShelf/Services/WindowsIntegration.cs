using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ClipShelf;

/// <summary>Owns Windows clipboard monitoring, the global shortcut, copying, and screenshot imports.</summary>
public sealed class WindowsIntegration : IDisposable
{
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;
    private readonly Window _window;
    private readonly HistoryStore _store;
    private readonly nint _handle;
    private readonly HwndSource _source;
    private readonly bool _manageStartup;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _imagePreparation = new(1, 1);
    private readonly SemaphoreSlim _copyPreparation = new(1, 1);
    private readonly Dictionary<string, CancellationTokenSource> _pendingScreenshots = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _hydratingWatchedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _knownScreenshotPaths = new(StringComparer.OrdinalIgnoreCase);
    private sealed class FolderWatch
    {
        public string Root { get; }
        public WatchedFolder Rule { get; }
        public FileSystemWatcher Watcher { get; }
        public DateTime StartedUtc { get; }
        public HashSet<string>? PollSeenPaths { get; set; }
        public DateTime LastPolledRootWriteUtc { get; set; }
        public int PollTicksSinceFullScan { get; set; }
        public int ActiveBurstTicksRemaining { get; set; }
        /// <summary>Looked through all the time: told so, of a kind that never reports its files, or found out not to.</summary>
        public bool Constant { get; set; }
        /// <summary>Kept in step by a program that fetches files from elsewhere; it may report some and not others.</summary>
        public bool Synced { get; }
        /// <summary>When Windows last reported a new file here.</summary>
        public DateTime HeardUtc { get; set; }
        public DateTime NextPollUtc { get; set; }
        /// <summary>Looked through now and then, until Windows has shown that it reports here.</summary>
        public bool Doubtful => !Constant && (Synced || HeardUtc == default);

        public FolderWatch(string root, WatchedFolder rule, FileSystemWatcher watcher, DateTime startedUtc)
        {
            Root = root;
            Rule = rule;
            Watcher = watcher;
            StartedUtc = startedUtc;
            string[] parts = root.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            Constant = rule.PollForChanges || parts.Any(part => part.Equals("CrossDevice", StringComparison.OrdinalIgnoreCase)) || IsRemote(root);
            Synced = parts.Any(part => SyncNames.Any(name => part.Contains(name, StringComparison.OrdinalIgnoreCase)));
        }
    }
    private static readonly string[] SyncNames = ["OneDrive", "iCloud", "Dropbox", "Google Drive", "GoogleDrive", "Nutstore", "坚果云", "BaiduSync", "百度网盘", "WPSDrive", "WPS云盘"];
    private static bool IsRemote(string root)
    {
        if (root.StartsWith(@"\\", StringComparison.Ordinal)) return true;
        try { return Path.GetPathRoot(root) is { Length: > 0 } drive && new DriveInfo(drive).DriveType == DriveType.Network; }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException) { return false; }
    }
    private sealed record WantedFolder(string Root, WatchedFolder Rule);
    // Switched off: a watched parent folder must not take their files either.
    private readonly List<(string Root, bool IncludeSubfolders)> _disabledFolders = new();
    private readonly List<FolderWatch> _folderWatches = new();
    private readonly List<WantedFolder> _wantedFolders = new();
    private readonly Dictionary<string, string> _folderProblems = new(StringComparer.OrdinalIgnoreCase);
    // Folders come back (a disk is reconnected) or go away without an event: check every 10 s.
    private readonly DispatcherTimer _folderStatusTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    // Optional metadata-only polling for cloud/virtual folders (e.g. Windows CrossDevice) whose provider
    // creates placeholders without raising FileSystemWatcher.Created events. Active only while enabled on >=1 folder.
    private readonly DispatcherTimer _folderPollTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private Task? _activeFolderPoll;
    private bool _pollQueued;
    private bool _pollForceFullScan;
    // What is being watched, to tell an equivalent ApplySettings from a real change.
    private string? _watchSignature;
    private int _watcherGeneration;
    private uint _lastClipboardSequence;
    private uint _queuedClipboardSequence;
    private string? _queuedCaptureApp;
    private bool _readingClipboard;
    private bool _writingClipboard;
    private bool _disposed;
    private bool _registeredHotKey;
    private int _hotKeyId = 0xC1A;
    private uint _hotKeyModifiers, _hotKeyVirtualKey;
    private bool? _appliedLaunchAtLogin;
    private long _captureGeneration;

    // Test-only injection: private window stations cannot own global hotkeys.
    // The isolated self-test delegates these calls to a real Win32 registration broker.
    internal static Func<nint, int, uint, uint, bool>? RegisterHotKeyForTest;
    internal static Func<nint, int, bool>? UnregisterHotKeyForTest;
    private static bool RegisterNativeHotKey(nint handle, int id, uint modifiers, uint key) =>
        RegisterHotKeyForTest?.Invoke(handle, id, modifiers, key) ?? NativeMethods.RegisterHotKey(handle, id, modifiers, key);
    private static bool UnregisterNativeHotKey(nint handle, int id) =>
        UnregisterHotKeyForTest?.Invoke(handle, id) ?? NativeMethods.UnregisterHotKey(handle, id);

    public event Action? ShowRequested;
    // The second argument is the foreground app's exe name at capture time (null when unknown).
    internal Func<ClipItem, string?, Task>? ClipboardTextStoredAsync { get; set; }
    internal Func<ClipItem, byte[], string?, Task>? ClipboardImageStoredAsync { get; set; }
    internal Func<IReadOnlyList<string>, string?, Task>? ClipboardFilesStoredAsync { get; set; }
    public event Action<string>? Status;
    internal event Action<string>? Diagnostic;
    public string StatusText { get; private set; } = "准备就绪";
    public string ScreenshotStatus { get; private set; } = "文件夹监听已暂停";
    /// <summary>Raised on the UI thread when a watched folder starts or stops being watchable.</summary>
    public event Action? WatchedFoldersChanged;
    internal IReadOnlyList<FileSystemWatcher> FolderWatchersForTest => _folderWatches.Select(watch => watch.Watcher).ToArray();
    internal bool IsFolderPollTimerEnabledForTest => _folderPollTimer.IsEnabled;
    internal Task CheckDoubtfulFoldersForTestAsync() => CheckDoubtfulFoldersAsync();
    internal Task PollWatchedFoldersOnceForTestAsync() => PollWatchedFoldersAsync(rerunIfBusy: true, forceFullScan: true);
    /// <summary>Why this folder is not being watched right now, or null when it is (or watching is off).</summary>
    public string? FolderProblem(string path) =>
        WatchedFolder.NormalizePath(path) is { } root && _folderProblems.TryGetValue(root, out var problem) ? problem : null;
    public string? LastHotKeyError { get; private set; }

    public WindowsIntegration(Window window, HistoryStore store, bool manageStartup = true)
    {
        _window = window;
        _store = store;
        _manageStartup = manageStartup;
        _handle = new WindowInteropHelper(window).EnsureHandle();
        _source = HwndSource.FromHwnd(_handle) ?? throw new InvalidOperationException("无法创建剪贴板监听窗口。");
        _source.AddHook(WindowMessage);
        _lastClipboardSequence = NativeMethods.GetClipboardSequenceNumber();
        _queuedClipboardSequence = _lastClipboardSequence;
        if (!NativeMethods.AddClipboardFormatListener(_handle))
            SetStatus("剪贴板监听未能启动，请重新打开 ClipShelf。");
        _folderStatusTimer.Tick += (_, _) => { ReconcileFolderWatches(); _ = CheckDoubtfulFoldersAsync(); };
        _folderPollTimer.Tick += (_, _) => _ = PollWatchedFoldersAsync();
        ApplySettings();
    }

    private nint WindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (_disposed) return 0;
        if (message == NativeMethods.WmHotKey && wParam.ToInt32() == _hotKeyId)
        {
            ShowRequested?.Invoke();
            handled = true;
        }
        else if (message == NativeMethods.WmClipboardUpdate)
        {
            var sequence = NativeMethods.GetClipboardSequenceNumber();
            if (_writingClipboard || sequence == _lastClipboardSequence) return 0;
            if (NativeMethods.GetClipboardOwner() == _handle)
            {
                _lastClipboardSequence = sequence;
                _queuedClipboardSequence = sequence;
                return 0;
            }
            _queuedClipboardSequence = sequence;
            // Snapshot foreground app immediately on WM_CLIPBOARDUPDATE before auto-hiding password managers dismiss.
            _queuedCaptureApp = ForegroundApp.ExecutableName();
            if (!_store.Settings.HistoryEnabled)
            {
                _lastClipboardSequence = sequence;
                return 0;
            }
            if (!_readingClipboard) _ = ReadClipboardChangesAsync();
        }
        return 0;
    }

    private async Task ReadClipboardChangesAsync()
    {
        _readingClipboard = true;
        try
        {
            while (!_disposed && _queuedClipboardSequence != _lastClipboardSequence)
            {
                var wantedSequence = _queuedClipboardSequence;
                var queuedApp = _queuedCaptureApp;
                var finished = false;
                for (var attempt = 0; attempt < 6 && !_disposed; attempt++)
                {
                    await Task.Delay(30 + attempt * 35, _lifetime.Token);
                    if (!_store.Settings.HistoryEnabled || _writingClipboard || wantedSequence == _lastClipboardSequence || NativeMethods.GetClipboardOwner() == _handle)
                    {
                        _lastClipboardSequence = NativeMethods.GetClipboardSequenceNumber();
                        _queuedClipboardSequence = _lastClipboardSequence;
                        finished = true;
                        break;
                    }
                    if (NativeMethods.GetClipboardSequenceNumber() != wantedSequence)
                    {
                        _queuedClipboardSequence = NativeMethods.GetClipboardSequenceNumber();
                        _queuedCaptureApp = ForegroundApp.ExecutableName();
                        finished = true;
                        break;
                    }
                    try
                    {
                        // Capture clipboard-owned data on this STA thread before doing any background work.
                        var capture = ReadClipboardItem();
                        var captureApp = capture is null ? null : queuedApp ?? ForegroundApp.ExecutableName();
                        if (_writingClipboard || wantedSequence == _lastClipboardSequence || NativeMethods.GetClipboardOwner() == _handle)
                        {
                            _lastClipboardSequence = NativeMethods.GetClipboardSequenceNumber();
                            _queuedClipboardSequence = _lastClipboardSequence;
                            finished = true;
                            break;
                        }
                        if (NativeMethods.GetClipboardSequenceNumber() != wantedSequence)
                        {
                            _queuedClipboardSequence = NativeMethods.GetClipboardSequenceNumber();
                            _queuedCaptureApp = ForegroundApp.ExecutableName();
                            finished = true;
                            break;
                        }
                        _lastClipboardSequence = wantedSequence;
                        if (capture is not null)
                        {
                            if (capture.Item.Kind == ClipKind.Image) _ = StoreCapturedImageAsync(capture, captureApp);
                            else if (capture.Item.Kind == ClipKind.File)
                            {
                                string[] paths = capture.Item.FilePaths.ToArray();
                                _store.AddFileBatch(capture.Item);
                                if (ClipboardFilesStoredAsync is { } storedFiles) await storedFiles(paths, captureApp);
                            }
                            else
                            {
                                _store.Add(capture.Item);
                                if (capture.Item.Kind == ClipKind.Text && _store.Items.Any(item => ReferenceEquals(item, capture.Item)) && ClipboardTextStoredAsync is { } stored)
                                    await stored(capture.Item, captureApp);
                            }
                        }
                        finished = true;
                        break;
                    }
                    catch (Exception exception) when (IsClipboardException(exception))
                    {
                        // Another process may briefly own the clipboard. Never log its contents.
                        RecordDiagnostic("ReadClipboardItem", exception);
                    }
                }
                if (!finished)
                {
                    _lastClipboardSequence = wantedSequence;
                    SetStatus("剪贴板正在被其他应用使用，本次内容未能读取。");
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) when (IsClipboardException(exception))
        {
            RecordDiagnostic("ReadClipboardChanges", exception);
            SetStatus("这条剪贴板内容未能保存。");
        }
        finally { _readingClipboard = false; }
    }

    private sealed record ClipboardCapture(ClipItem Item, byte[]? Png = null, BitmapSource? Bitmap = null);

    private ClipboardCapture? ReadClipboardItem()
    {
        _window.Dispatcher.VerifyAccess();
        if (NativeClipboard.IsExcluded(_handle)) return null;
        if (Clipboard.ContainsFileDropList())
        {
            var paths = Clipboard.GetFileDropList().Cast<string>()
                .Where(path => File.Exists(path) || Directory.Exists(path)).ToList();
            if (paths.Count > 0)
            {
                string firstName = Path.GetFileName(paths[0].TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                return new ClipboardCapture(new ClipItem
                {
                    Id = Guid.NewGuid(), Kind = ClipKind.File, FilePaths = paths,
                    Title = paths.Count == 1 ? (string.IsNullOrEmpty(firstName) ? paths[0] : firstName) : $"{paths.Count} 个文件",
                    CreatedAt = DateTimeOffset.Now
                });
            }
        }
        if (Clipboard.ContainsText(TextDataFormat.UnicodeText))
        {
            var content = Clipboard.GetText(TextDataFormat.UnicodeText);
            if (!string.IsNullOrWhiteSpace(content))
                return new ClipboardCapture(new ClipItem
                {
                    Id = Guid.NewGuid(), Kind = ClipKind.Text, Text = content,
                    Title = content.Trim(), CreatedAt = DateTimeOffset.Now
                });
        }
        var png = NativeClipboard.ReadBytes(_handle, NativeClipboard.PngFormat);
        if (png is not null)
        {
            return new ClipboardCapture(NewImageItem("剪贴板图片"), Png: png);
        }
        try
        {
            var dibImage = NativeClipboard.ReadDibImage(_handle);
            if (dibImage is not null) return new ClipboardCapture(NewImageItem("剪贴板图片"), Bitmap: dibImage);
        }
        catch (Exception exception) when (exception is NotSupportedException or ArgumentException or IOException or FormatException)
        {
            // Unusual legacy DIB variants can still be handled by WPF's clipboard conversion.
            RecordDiagnostic("ReadDibImageFallback", exception);
        }
        if (Clipboard.ContainsImage())
        {
            var image = Clipboard.GetImage();
            if (image is not null)
            {
                image.Freeze();
                return new ClipboardCapture(NewImageItem("剪贴板图片"), Bitmap: image);
            }
        }
        return null;
    }

    private static ClipItem NewImageItem(string title, string? sourcePath = null) => new()
    {
        Id = Guid.NewGuid(), Kind = ClipKind.Image, Title = title,
        SourcePath = sourcePath, CreatedAt = DateTimeOffset.Now
    };

    private async Task StoreCapturedImageAsync(ClipboardCapture capture, string? captureApp = null)
    {
        var token = _lifetime.Token;
        var generation = _captureGeneration;
        var entered = false;
        try
        {
            // Bound image encoding concurrency while allowing new text/file clipboard events through.
            await _imagePreparation.WaitAsync(token);
            entered = true;
            if (generation != _captureGeneration || !_store.Settings.HistoryEnabled) return;
            var png = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                if (capture.Png is { } original)
                {
                    var decoded = NativeClipboard.DecodeImage(original);
                    // Preserve genuine PNG bytes verbatim; re-encode non-PNG data placed in the "PNG" slot.
                    return NativeClipboard.IsDecodablePng(original) ? original : NativeClipboard.EncodePng(decoded);
                }
                return NativeClipboard.EncodePng(capture.Bitmap!);
            }, token);
            if (generation != _captureGeneration || !_store.Settings.HistoryEnabled) return;
            await PersistImageAsync(capture.Item, png, token);
            if (_disposed || !_store.Settings.HistoryEnabled || generation != _captureGeneration)
            {
                DeleteUncommittedImage(capture.Item);
                return;
            }
            _store.Add(capture.Item);
            // Only new clipboard images that entered history may be synced (§4.1); the bytes sent are the stored PNG.
            if (_store.Items.Any(item => ReferenceEquals(item, capture.Item)) && ClipboardImageStoredAsync is { } storedImage)
                await storedImage(capture.Item, png, captureApp);
        }
        catch (OperationCanceledException) { DeleteUncommittedImage(capture.Item); }
        catch (Exception exception) when (IsClipboardException(exception))
        {
            RecordDiagnostic("StoreCapturedImage", exception);
            DeleteUncommittedImage(capture.Item);
            if (!_disposed) SetStatus("这条剪贴板图片未能保存。");
        }
        finally { if (entered) _imagePreparation.Release(); }
    }

    private async Task PersistImageAsync(ClipItem item, byte[] png, CancellationToken token)
    {
        item.ImagePath = _store.ImagePathFor(item.Id);
        var ownedPath = item.ImagePath;
        await Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(ownedPath)!);
            await File.WriteAllBytesAsync(ownedPath, png, token).ConfigureAwait(false);
        }, token);
    }

    /// <summary>Call before clearing history so already-captured background images cannot reappear.</summary>
    public void CancelPendingCaptures() => _captureGeneration++;

    private void DeleteUncommittedImage(ClipItem? item)
    {
        if (item?.ImagePath is not { } imagePath) return;
        // Only ever remove the exact app-owned image allocated for this uncommitted item.
        if (!string.Equals(imagePath, _store.ImagePathFor(item.Id), StringComparison.OrdinalIgnoreCase)) return;
        try { File.Delete(imagePath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public async Task<bool> CopyAsync(IReadOnlyList<ClipItem> items)
    {
        if (!_window.Dispatcher.CheckAccess())
            return await _window.Dispatcher.InvokeAsync(() => CopyAsync(items)).Task.Unwrap();
        if (_disposed || items.Count == 0) return false;
        // Snapshot mutable history models on the UI thread, then prepare large payloads off-thread.
        var snapshot = items.Select(item => new ClipItem
        {
            Id = item.Id, CreatedAt = item.CreatedAt, Kind = item.Kind, Title = item.Title, Text = item.Text,
            FilePaths = new List<string>(item.FilePaths), IsDirectory = item.IsDirectory, ImagePath = item.ImagePath, SourcePath = item.SourcePath
        }).ToArray();
        return await CopyPreparedAsync(token => Task.Run(() => BuildClipboardPayload(snapshot), token), snapshot.Length);
    }

    // Same owner HWND, serialized writer and sequence suppression as an ordinary
    // own-copy; this path never adds to history or invokes the capture hook.
    internal async Task<bool> CopyReceivedTextAsync(string text, CancellationToken cancellationToken)
    {
        if (!_window.Dispatcher.CheckAccess())
            return await _window.Dispatcher.InvokeAsync(() => CopyReceivedTextAsync(text, cancellationToken)).Task.Unwrap();
        return await CopyPreparedAsync(token => Task.Run(() => NativeClipboard.Text(text), token), 1, cancellationToken);
    }

    // Received images go out as PNG plus DIBV5/DIB; the write is not captured as a new record.
    internal async Task<bool> CopyReceivedImageAsync(byte[] png, CancellationToken cancellationToken)
    {
        if (!_window.Dispatcher.CheckAccess())
            return await _window.Dispatcher.InvokeAsync(() => CopyReceivedImageAsync(png, cancellationToken)).Task.Unwrap();
        return await CopyPreparedAsync(token => Task.Run(() => NativeClipboard.Image(png, NativeClipboard.DecodeImage(png)), token), 1, cancellationToken);
    }

    private async Task<bool> CopyPreparedAsync(Func<CancellationToken, Task<Dictionary<uint, byte[]>>> prepare, int count, CancellationToken requestToken = default)
    {
        if (_disposed) return false;
        using var linkedCancellation = requestToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, requestToken) : null;
        var token = linkedCancellation?.Token ?? _lifetime.Token;
        var entered = false;
        try
        {
            // Keep rapid copy requests ordered even when one image takes longer to decode than another.
            await _copyPreparation.WaitAsync(token);
            entered = true;
            var payload = await prepare(token);
            token.ThrowIfCancellationRequested();
            return await WriteClipboardPayloadAsync(payload, count, token);
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception exception) when (IsClipboardException(exception))
        {
            if (!_disposed) SetStatus("内容已不可用，可能是原文件被移动或删除。");
            return false;
        }
        finally { if (entered) _copyPreparation.Release(); }
    }

    private async Task<bool> WriteClipboardPayloadAsync(Dictionary<uint, byte[]> payload, int count, CancellationToken token)
    {
        _window.Dispatcher.VerifyAccess();
        for (var attempt = 0; attempt < 6 && !_disposed; attempt++)
        {
            try
            {
                _writingClipboard = true;
                NativeClipboard.Write(_handle, payload);
                _lastClipboardSequence = NativeMethods.GetClipboardSequenceNumber();
                _queuedClipboardSequence = _lastClipboardSequence;
                SetStatus(count == 1 ? "已复制" : $"已复制 {count} 项");
                return true;
            }
            catch (Exception exception) when (IsClipboardException(exception)) { }
            finally { _writingClipboard = false; }
            try { await Task.Delay(40 + attempt * 40, token); }
            catch (OperationCanceledException) { return false; }
        }
        SetStatus("剪贴板正在被其他应用使用，请稍后再试。");
        return false;
    }

    internal static Dictionary<uint, byte[]> BuildClipboardPayload(IReadOnlyList<ClipItem> items)
    {
        if (items.Count == 1)
        {
            var item = items[0];
            if (item.Kind == ClipKind.Image)
            {
                if (string.IsNullOrEmpty(item.ImagePath)) throw new FileNotFoundException();
                var png = File.ReadAllBytes(item.ImagePath);
                var payload = NativeClipboard.Image(png, NativeClipboard.DecodeImage(png));
                // Explorer pastes only real files, so also offer the image as one. Image-aware apps
                // (chat, Paint, Word) still find the PNG/DIB formats, which are placed first.
                if (ImageFileForPaste(item) is { } imageFile)
                    foreach (var (format, bytes) in NativeClipboard.Files([imageFile])) payload[format] = bytes;
                return payload;
            }
            if (item.Kind == ClipKind.File)
            {
                var paths = ExistingFilePaths(item).ToArray();
                if (paths.Length == 0) throw new FileNotFoundException();
                return NativeClipboard.Files(paths);
            }
            return NativeClipboard.Text(item.Text ?? item.Title);
        }
        if (items.All(item => item.Kind != ClipKind.Text))
        {
            var paths = items.SelectMany(ExistingFilePaths).ToArray();
            if (items.Any(item => !ExistingFilePaths(item).Any())) throw new FileNotFoundException();
            return NativeClipboard.Files(paths);
        }
        return NativeClipboard.Text(string.Join(Environment.NewLine, items.Select(item => item.Kind switch
        {
            ClipKind.Text => item.Text ?? item.Title,
            ClipKind.File => string.Join(Environment.NewLine, item.FilePaths),
            _ => item.SourcePath ?? item.ImagePath ?? item.Title
        })));
    }

    private static IEnumerable<string> ExistingFilePaths(ClipItem item)
    {
        if (item.Kind == ClipKind.File)
            return item.FilePaths.Where(path => File.Exists(path) || Directory.Exists(path));
        if (item.Kind == ClipKind.Image && ImageFileForPaste(item) is { } path) return [path];
        return [];
    }

    private static readonly string PasteStagingRoot = Path.Combine(Path.GetTempPath(), "ClipShelf", "Paste");

    // The original screenshot or image file when it still exists; otherwise a readable-named
    // temp copy of the app-owned PNG, so a folder paste doesn't produce "<guid>.png".
    private static string? ImageFileForPaste(ClipItem item)
    {
        if (!string.IsNullOrEmpty(item.SourcePath) && File.Exists(item.SourcePath)) return item.SourcePath;
        if (string.IsNullOrEmpty(item.ImagePath) || !File.Exists(item.ImagePath)) return null;
        try
        {
            var directory = Path.Combine(PasteStagingRoot, item.Id.ToString("N"));
            PruneStagedImages(directory);
            Directory.CreateDirectory(directory);
            Directory.SetLastWriteTime(directory, DateTime.Now); // Keeps it alive for later pastes.
            var path = Path.Combine(directory, $"ClipShelf {item.CreatedAt.LocalDateTime:yyyy-MM-dd HHmmss}{Path.GetExtension(item.ImagePath)}");
            if (!File.Exists(path)) File.Copy(item.ImagePath, path);
            return path;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return item.ImagePath;
    }

    internal static void ClearPasteStaging()
    {
        if (!Directory.Exists(PasteStagingRoot)) return;
        try { Directory.Delete(PasteStagingRoot, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // Explorer reads the file only when the user pastes, so staged copies stay for a day after their last copy.
    private static void PruneStagedImages(string keep)
    {
        if (!Directory.Exists(PasteStagingRoot)) return;
        var cutoff = DateTime.Now.AddDays(-1);
        foreach (var directory in Directory.EnumerateDirectories(PasteStagingRoot))
        {
            if (string.Equals(directory, keep, StringComparison.OrdinalIgnoreCase) || Directory.GetLastWriteTime(directory) > cutoff) continue;
            try { Directory.Delete(directory, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public bool RegisterHotKey(string shortcut)
    {
        if (_disposed) return false;
        if (!TryParseHotKey(shortcut, out var modifiers, out var key))
        {
            LastHotKeyError = "快捷键需要 Ctrl、Alt 或 Win 加一个普通按键。";
            SetStatus(LastHotKeyError);
            return false;
        }
        if (_registeredHotKey && modifiers == _hotKeyModifiers && key == _hotKeyVirtualKey)
        {
            LastHotKeyError = null;
            return true;
        }
        // Register a candidate under a second ID, retaining the working shortcut if this one conflicts.
        var candidateId = _registeredHotKey ? (_hotKeyId == 0xC1A ? 0xC1B : 0xC1A) : _hotKeyId;
        if (!RegisterNativeHotKey(_handle, candidateId, modifiers | 0x4000, key))
        {
            LastHotKeyError = $"快捷键 {shortcut} 已被其他应用占用，请换一个组合。";
            SetStatus(LastHotKeyError);
            return false;
        }
        if (_registeredHotKey) UnregisterNativeHotKey(_handle, _hotKeyId);
        _hotKeyId = candidateId;
        _hotKeyModifiers = modifiers;
        _hotKeyVirtualKey = key;
        _registeredHotKey = true;
        LastHotKeyError = null;
        return true;
    }

    public void SuspendHotKey()
    {
        if (_registeredHotKey) UnregisterNativeHotKey(_handle, _hotKeyId);
        _registeredHotKey = false;
    }

    private static bool TryParseHotKey(string? shortcut, out uint modifiers, out uint virtualKey)
    {
        modifiers = 0; virtualKey = 0;
        if (string.IsNullOrWhiteSpace(shortcut)) return false;
        var parts = shortcut.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            switch (part.ToUpperInvariant())
            {
                case "CTRL": case "CONTROL": modifiers |= 2; continue;
                case "ALT": modifiers |= 1; continue;
                case "SHIFT": modifiers |= 4; continue;
                case "WIN": case "WINDOWS": modifiers |= 8; continue;
            }
            if (virtualKey != 0) return false;
            try
            {
                var name = part.Equals("Esc", StringComparison.OrdinalIgnoreCase) ? "Escape" : part;
                var key = (Key)new KeyConverter().ConvertFromInvariantString(name)!;
                virtualKey = (uint)KeyInterop.VirtualKeyFromKey(key);
            }
            catch (Exception exception) when (exception is NotSupportedException or FormatException or ArgumentException) { return false; }
        }
        return virtualKey != 0 && (modifiers & (1 | 2 | 8)) != 0;
    }

    public void ApplySettings()
    {
        if (_disposed) return;
        RegisterHotKey(_store.Settings.GlobalHotKey);
        ApplyFolderWatchers();
        if (_manageStartup) SetLaunchAtLogin(_store.Settings.LaunchAtLogin);
    }

    public void SetLaunchAtLogin(bool enabled)
    {
        if (_appliedLaunchAtLogin == enabled) return;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true)
                ?? (enabled ? Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run") : null);
            if (enabled)
            {
                var executable = Environment.ProcessPath;
                if (string.IsNullOrEmpty(executable) || !string.Equals(Path.GetFileNameWithoutExtension(executable), "ClipShelf", StringComparison.OrdinalIgnoreCase))
                {
                    SetStatus("请从 ClipShelf.exe 启动后再设置开机启动。");
                    return;
                }
                key?.SetValue("ClipShelf", $"\"{executable}\" --background", RegistryValueKind.String);
            }
            // Another installed copy, such as the official one beside a test build, owns its own entry.
            else if (key?.GetValue("ClipShelf") is string entry && entry.StartsWith($"\"{Environment.ProcessPath}\"", StringComparison.OrdinalIgnoreCase))
                key.DeleteValue("ClipShelf", false);
            _appliedLaunchAtLogin = enabled;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            SetStatus("无法更改开机启动设置，请检查 Windows 权限。");
        }
    }

    public static string DefaultScreenshotFolder
    {
        get
        {
            var folderId = new Guid("B7BEDE81-DF94-4682-A7D8-57A52620B86F");
            if (NativeMethods.SHGetKnownFolderPath(ref folderId, 0x4000, 0, out var pointer) == 0)
            {
                try { return Marshal.PtrToStringUni(pointer) ?? FallbackScreenshotFolder; }
                finally { Marshal.FreeCoTaskMem(pointer); }
            }
            return FallbackScreenshotFolder;
        }
    }

    private static string FallbackScreenshotFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");

    // Several watched folders, as on the Mac: each folder says what it takes in (screenshots,
    // images or any file), whether new records also go on the clipboard, and whether files in
    // its subfolders count. Only files that arrive after watching starts are taken.
    private void ApplyFolderWatchers()
    {
        _wantedFolders.Clear(); _disabledFolders.Clear();
        if (_store.Settings.WatchScreenshots)
        {
            foreach (var folder in _store.Settings.EffectiveWatchedFolders())
            {
                if (WatchedFolder.NormalizePath(folder.Path) is not { } root
                    || _wantedFolders.Any(wanted => string.Equals(wanted.Root, root, StringComparison.OrdinalIgnoreCase))) continue;
                if (!folder.Enabled) { _disabledFolders.Add((root, folder.IncludeSubfolders)); continue; }
                var rule = folder.Clone(); rule.Content = WatchedFolder.NormalizeContent(rule.Content);
                _wantedFolders.Add(new WantedFolder(root, rule));
                if (_wantedFolders.Count == WatchedFolder.Maximum) break;
            }
        }
        string signature = string.Join("\n", _wantedFolders.Select(wanted =>
            $"{wanted.Root}|{wanted.Rule.Content}|{wanted.Rule.CopyToClipboard}|{wanted.Rule.IncludeSubfolders}|{wanted.Rule.PollForChanges}"));
        // An equivalent ApplySettings keeps the running watchers and any import in progress.
        if (signature == _watchSignature) { ReconcileFolderWatches(); return; }
        if (_wantedFolders.Count == 0)
        {
            StopFolderWatchers();
            _watchSignature = signature;
            ReconcileFolderWatches();
            return;
        }
        // Diff watchers per folder so editing one folder does not cancel in-flight imports in other folders.
        static bool SameRule(WatchedFolder a, WatchedFolder b) =>
            string.Equals(a.Content, b.Content, StringComparison.OrdinalIgnoreCase)
            && a.CopyToClipboard == b.CopyToClipboard && a.IncludeSubfolders == b.IncludeSubfolders
            && a.PollForChanges == b.PollForChanges;
        var removedRoots = new List<string>();
        foreach (var existing in _folderWatches.ToArray())
        {
            var match = _wantedFolders.FirstOrDefault(w => string.Equals(w.Root, existing.Root, StringComparison.OrdinalIgnoreCase));
            if (match is not null && SameRule(existing.Rule, match.Rule)) continue;
            existing.Watcher.Dispose();
            _folderWatches.Remove(existing);
            removedRoots.Add(existing.Root);
        }
        if (removedRoots.Count > 0)
        {
            foreach (var pair in _pendingScreenshots.ToArray())
                if (removedRoots.Any(root => IsUnderRoot(pair.Key, root)))
                {
                    pair.Value.Cancel();
                    _pendingScreenshots.Remove(pair.Key);
                }
            _knownScreenshotPaths.RemoveWhere(path => removedRoots.Any(root => IsUnderRoot(path, root)));
        }
        _watchSignature = signature;
        ReconcileFolderWatches();
        if (_wantedFolders.Count > 0) _folderStatusTimer.Start();
    }

    private static bool IsUnderRoot(string path, string root)
    {
        if (WatchedFolder.NormalizePath(path) is not { } normalized) return false;
        if (string.Equals(normalized, root, StringComparison.OrdinalIgnoreCase)) return true;
        return normalized.Length > root.Length
            && normalized.StartsWith(root, StringComparison.OrdinalIgnoreCase)
            && (normalized[root.Length] == Path.DirectorySeparatorChar || normalized[root.Length] == Path.AltDirectorySeparatorChar);
    }

    private bool IsMostSpecificOwner(FolderWatch watch, string path)
    {
        FolderWatch? best = null;
        foreach (var candidate in _folderWatches)
        {
            if (!IsUnderRoot(path, candidate.Root)) continue;
            if (!candidate.Rule.IncludeSubfolders)
            {
                string? parent = WatchedFolder.NormalizePath(Path.GetDirectoryName(path));
                if (!string.Equals(parent, candidate.Root, StringComparison.OrdinalIgnoreCase)) continue;
            }
            if (best is null || candidate.Root.Length > best.Root.Length) best = candidate;
        }
        if (!ReferenceEquals(best, watch)) return false;
        string? folder = WatchedFolder.NormalizePath(Path.GetDirectoryName(path));
        return !_disabledFolders.Any(off => off.Root.Length > watch.Root.Length && IsUnderRoot(path, off.Root)
            && (off.IncludeSubfolders || string.Equals(folder, off.Root, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Starts wanted folders that can be watched now and drops watches whose folder went away.</summary>
    private void ReconcileFolderWatches()
    {
        if (_disposed) return;
        var problems = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var wanted in _wantedFolders)
        {
            var watch = _folderWatches.Find(candidate => string.Equals(candidate.Root, wanted.Root, StringComparison.OrdinalIgnoreCase));
            string? problem = FolderProblemNow(wanted.Root);
            if (problem is not null)
            {
                if (watch is not null) { watch.Watcher.Dispose(); _folderWatches.Remove(watch); }
                problems[wanted.Root] = problem;
                continue;
            }
            if (watch is null && !StartFolderWatch(wanted)) problems[wanted.Root] = "无法监听这个文件夹，稍后会自动重试";
        }
        bool changed = problems.Count != _folderProblems.Count
            || problems.Any(pair => !_folderProblems.TryGetValue(pair.Key, out var old) || old != pair.Value);
        _folderProblems.Clear();
        foreach (var pair in problems) _folderProblems[pair.Key] = pair.Value;
        ScreenshotStatus = _wantedFolders.Count == 0 ? "文件夹监听已暂停"
            : problems.Count == 0 ? $"正在监听 {_folderWatches.Count} 个文件夹"
            : $"{problems.Count} 个文件夹暂时无法监听";
        UpdateFolderPollTimer();
        if (changed) WatchedFoldersChanged?.Invoke();
    }

    private void UpdateFolderPollTimer()
    {
        bool needsPoll = !_disposed && _folderWatches.Any(watch => watch.Constant);
        if (needsPoll)
        {
            if (!_folderPollTimer.IsEnabled) _folderPollTimer.Start();
            if (_folderWatches.Any(watch => watch.Constant && watch.PollSeenPaths is null))
                _ = PollWatchedFoldersAsync(rerunIfBusy: true, forceFullScan: true);
        }
        else if (_folderPollTimer.IsEnabled)
        {
            _folderPollTimer.Stop();
        }
        // What is there already has to be known before the first new file.
        if (_folderWatches.Any(watch => watch.Doubtful && watch.PollSeenPaths is null)) _ = CheckDoubtfulFoldersAsync();
    }

    /// <summary>
    /// Whether Windows reports new files of a folder is found out here, not asked of the user: one that has reported none yet is looked
    /// through every ten seconds, names only, and if a new file is there that was never reported it is looked through all the time.
    /// </summary>
    private Task CheckDoubtfulFoldersAsync()
    {
        if (_disposed || !_folderWatches.Any(watch => watch.Doubtful)) return Task.CompletedTask;
        _pollDoubtful = true;
        return PollWatchedFoldersAsync(rerunIfBusy: true);
    }
    private bool _pollDoubtful;

    private async Task LearnAsync(FolderWatch watch, DateTime foundUtc)
    {
        await Task.Delay(1500); // The report may only be late.
        if (_disposed || watch.Constant || !_folderWatches.Contains(watch) || watch.HeardUtc > foundUtc.AddSeconds(-3)) return;
        watch.Constant = true; UpdateFolderPollTimer();
    }

    private Task PollWatchedFoldersAsync(bool rerunIfBusy = false, bool forceFullScan = false)
    {
        if (_disposed) return Task.CompletedTask;
        if (forceFullScan) _pollForceFullScan = true;
        if (_activeFolderPoll is { IsCompleted: false } running)
        {
            if (rerunIfBusy) _pollQueued = true;
            return running;
        }
        var task = RunFolderPollPassAsync();
        _activeFolderPoll = task;
        return task;
    }

    private async Task RunFolderPollPassAsync()
    {
        try
        {
            do
            {
                _pollQueued = false;
                bool forceFullScan = _pollForceFullScan;
                _pollForceFullScan = false;
                bool doubtful = _pollDoubtful; _pollDoubtful = false; var now = DateTime.UtcNow;
                int generation = _watcherGeneration;
                var targets = _folderWatches
                    .Where(watch => watch.Constant && (forceFullScan || now >= watch.NextPollUtc) || doubtful && watch.Doubtful)
                    .Select(watch => (
                        Watch: watch,
                        NeedsBaseline: watch.PollSeenPaths is null,
                        LastWriteUtc: watch.LastPolledRootWriteUtc,
                        DoFullScan: forceFullScan || watch.PollSeenPaths is null || watch.Rule.IncludeSubfolders
                            || watch.ActiveBurstTicksRemaining > 0 || watch.PollTicksSinceFullScan >= 5))
                    .ToArray();
                if (targets.Length == 0) return;
                var token = _lifetime.Token;
                var results = await Task.Run(() =>
                {
                    var scans = new (FolderWatch Watch, HashSet<string>? Files, DateTime RootWriteUtc, bool FullScanned, TimeSpan Took)[targets.Length];
                    for (int i = 0; i < targets.Length; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        var target = targets[i]; long began = System.Diagnostics.Stopwatch.GetTimestamp();
                        DateTime rootWriteUtc = GetDirectoryWriteUtcSafe(target.Watch.Root);
                        bool shouldEnumerate = target.DoFullScan || rootWriteUtc != target.LastWriteUtc || rootWriteUtc == DateTime.MinValue;
                        HashSet<string>? files = shouldEnumerate
                            ? ScanWatchedFolderFiles(target.Watch.Root, target.Watch.Rule.IncludeSubfolders, token)
                            : null;
                        scans[i] = (target.Watch, files, rootWriteUtc, shouldEnumerate, System.Diagnostics.Stopwatch.GetElapsedTime(began));
                    }
                    return scans;
                }, token);
                if (_disposed || generation != _watcherGeneration) return;
                foreach (var (watch, files, rootWriteUtc, fullScanned, took) in results)
                {
                    if (!_folderWatches.Contains(watch)) continue;
                    watch.NextPollUtc = DateTime.UtcNow + took * 20; // A large or slow one never takes more than a twentieth of the time.
                    bool rootWriteChanged = rootWriteUtc != DateTime.MinValue && rootWriteUtc != watch.LastPolledRootWriteUtc;
                    if (!fullScanned)
                    {
                        watch.PollTicksSinceFullScan++;
                        continue;
                    }
                    if (files is null) continue;
                    watch.LastPolledRootWriteUtc = rootWriteUtc;
                    watch.PollTicksSinceFullScan = 0;
                    if (watch.PollSeenPaths is null)
                    {
                        watch.PollSeenPaths = files;
                        continue;
                    }
                    var previous = watch.PollSeenPaths;
                    watch.PollSeenPaths = files;
                    bool anyNew = false;
                    foreach (var removed in previous)
                        if (!files.Contains(removed)) _knownScreenshotPaths.Remove(removed);
                    foreach (var path in files)
                    {
                        if (previous.Contains(path) || _pendingScreenshots.ContainsKey(path) || _knownScreenshotPaths.Contains(path)) continue;
                        anyNew = true;
                        // In a folder that reports, a file under a new name may be an old one renamed: its dates tell.
                        ScheduleWatchedFile(watch, path, arrived: watch.Constant);
                        if (!watch.Constant && _pendingScreenshots.ContainsKey(path)) _ = LearnAsync(watch, DateTime.UtcNow);
                    }
                    // Stay in fast full-scan mode briefly after an arrival so same-second burst screenshots never wait.
                    if (anyNew || rootWriteChanged) watch.ActiveBurstTicksRemaining = 15;
                    else if (watch.ActiveBurstTicksRemaining > 0) watch.ActiveBurstTicksRemaining--;
                }
            } while (_pollQueued && !_disposed);
        }
        catch (OperationCanceledException) { }
        finally { _pollQueued = false; _pollForceFullScan = false; _activeFolderPoll = null; }
    }

    private static DateTime GetDirectoryWriteUtcSafe(string root)
    {
        try { return Directory.Exists(root) ? Directory.GetLastWriteTimeUtc(root) : DateTime.MinValue; }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return DateTime.MinValue; }
    }

    private static bool IsCloudPlaceholder(FileAttributes attributes) =>
        (attributes & (FileAttributes.Offline | RecallOnDataAccess)) != 0;

    private static HashSet<string>? ScanWatchedFolderFiles(string root, bool includeSubfolders, CancellationToken token)
    {
        const int maxDepth = 16;
        if (!Directory.Exists(root)) return null;
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { root };
        var stack = new Stack<(string Directory, int Depth)>();
        stack.Push((root, 0));
        bool rootScanned = false;
        while (stack.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var (directory, depth) = stack.Pop();
            try
            {
                // Directory enumeration reads metadata only and does not hydrate CFAPI/cloud placeholders.
                foreach (var file in Directory.EnumerateFiles(directory))
                    found.Add(file);
                if (depth == 0) rootScanned = true;
                if (!includeSubfolders || depth >= maxDepth) continue;
                foreach (var child in Directory.EnumerateDirectories(directory))
                {
                    string name = Path.GetFileName(child);
                    if (name.StartsWith('.') || !visited.Add(child)) continue;
                    stack.Push((child, depth + 1));
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                if (depth == 0) return null;
            }
        }
        return rootScanned ? found : null;
    }

    private static string? FolderProblemNow(string root)
    {
        if (!Directory.Exists(root)) return "找不到这个文件夹：可能已删除、移走，或所在的磁盘没有连接";
        try { using var entries = Directory.EnumerateFileSystemEntries(root).GetEnumerator(); entries.MoveNext(); }
        catch (UnauthorizedAccessException) { return "无法读取这个文件夹：请检查它的访问权限"; }
        catch (IOException) { return "找不到这个文件夹：可能已删除、移走，或所在的磁盘没有连接"; }
        return null;
    }

    private bool StartFolderWatch(WantedFolder wanted)
    {
        FileSystemWatcher? watcher = null;
        try
        {
            var generation = _watcherGeneration;
            watcher = new FileSystemWatcher(wanted.Root)
            {
                IncludeSubdirectories = wanted.Rule.IncludeSubfolders,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite,
                InternalBufferSize = 65536
            };
            var watch = new FolderWatch(wanted.Root, wanted.Rule, watcher, DateTime.UtcNow);
            // A file created in the folder arrived now, even when it was moved in with an older date.
            watcher.Created += (_, args) => QueueScreenshotAction(generation, () => { watch.HeardUtc = DateTime.UtcNow; ScheduleWatchedFile(watch, args.FullPath, arrived: true); });
            watcher.Changed += (_, args) => QueueScreenshotAction(generation, () =>
            {
                if (_pendingScreenshots.ContainsKey(args.FullPath) && !_hydratingWatchedPaths.Contains(args.FullPath))
                    ScheduleWatchedFile(watch, args.FullPath, arrived: true);
            });
            watcher.Deleted += (_, args) => QueueScreenshotAction(generation, () => _knownScreenshotPaths.Remove(args.FullPath));
            // Downloads finish by renaming "x.crdownload" to "x.pdf"; renaming a file that was
            // already there, or one already taken, is not a new arrival.
            watcher.Renamed += (_, args) => QueueScreenshotAction(generation, () =>
            {
                watch.HeardUtc = DateTime.UtcNow;
                if (_knownScreenshotPaths.Remove(args.OldFullPath))
                {
                    if (WatchedFolder.IsImportable(args.FullPath, watch.Rule.Content)) _knownScreenshotPaths.Add(args.FullPath);
                }
                else if (WatchedFolder.IsUnfinished(args.OldFullPath))
                {
                    _knownScreenshotPaths.Remove(args.FullPath);
                    ScheduleWatchedFile(watch, args.FullPath, arrived: true);
                }
                else ScheduleWatchedFile(watch, args.FullPath, arrived: false);
            });
            watcher.Error += (_, _) => QueueScreenshotAction(generation, () =>
            {
                // Overflow or a lost folder: start over; files already pending still finish.
                watcher.Dispose(); _folderWatches.Remove(watch);
                ReconcileFolderWatches();
            });
            watcher.EnableRaisingEvents = true;
            _folderWatches.Add(watch);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            watcher?.Dispose();
            RecordDiagnostic("StartFolderWatch", exception);
            return false;
        }
    }

    private void QueueScreenshotAction(int generation, Action action)
    {
        if (_disposed || _window.Dispatcher.HasShutdownStarted) return;
        _window.Dispatcher.BeginInvoke(() =>
        {
            if (!_disposed && generation == _watcherGeneration) action();
        });
    }

    private void ScheduleWatchedFile(FolderWatch watch, string path, bool arrived)
    {
        if (!_folderWatches.Contains(watch) || !IsMostSpecificOwner(watch, path)) return;
        if (_knownScreenshotPaths.Contains(path) || !WatchedFolder.IsImportable(path, watch.Rule.Content)) return;
        // Nothing inside hidden folders such as ".git".
        string relative = Path.GetRelativePath(watch.Root, path);
        if (relative.Split(Path.DirectorySeparatorChar).SkipLast(1).Any(part => part.StartsWith('.'))) return;
        if (!arrived)
        {
            try
            {
                long newestTicks = Math.Max(File.GetCreationTimeUtc(path).Ticks, File.GetLastWriteTimeUtc(path).Ticks);
                if (newestTicks < watch.StartedUtc.AddSeconds(-3).Ticks) return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return; }
        }
        // Only recent arrivals matter, so the names already taken needn't be kept for the whole run.
        if (_knownScreenshotPaths.Count > 4000) _knownScreenshotPaths.Clear();
        if (_pendingScreenshots.Remove(path, out var oldToken)) { oldToken.Cancel(); oldToken.Dispose(); }
        var token = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _pendingScreenshots[path] = token;
        _ = WatchedFolder.IsImage(path) ? ImportScreenshotAsync(path, watch.Rule, token) : ImportWatchedFileAsync(path, watch.Rule, token);
    }

    /// <summary>Waits until the file has stopped growing and is readable; returns its fingerprint or null.</summary>
    private static async Task<string?> WaitForReadableFileFingerprintAsync(string path, CancellationToken token)
    {
        long previousLength = -1;
        DateTime previousWrite = DateTime.MinValue;
        for (var attempt = 0; attempt < 16; attempt++)
        {
            await Task.Delay(attempt == 0 ? 300 : 250, token);
            var state = await Task.Run(() =>
            {
                var info = new FileInfo(path);
                return info.Exists ? (Length: info.Length, Write: info.LastWriteTimeUtc) : (Length: 0L, Write: DateTime.MinValue);
            }, token);
            if (state.Length == 0) continue;
            if (state.Length != previousLength || state.Write != previousWrite)
            {
                previousLength = state.Length; previousWrite = state.Write;
                continue;
            }
            var fingerprint = await Task.Run(() => WatchedFolder.Fingerprint(path), token);
            if (fingerprint is not null) return fingerprint;
        }
        return null;
    }

    private async Task ImportWatchedFileAsync(string path, WatchedFolder rule, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        var generation = _captureGeneration;
        try
        {
            var fingerprint = await WaitForReadableFileFingerprintAsync(path, token);
            if (fingerprint is null || generation != _captureGeneration || _disposed) return;
            _store.AddWatchedFile(path, fingerprint);
            _knownScreenshotPaths.Add(path);
            if (!rule.CopyToClipboard) { SetStatus("新文件已收录：" + Path.GetFileName(path)); return; }
            if (await CopyPreparedAsync(_ => Task.FromResult(NativeClipboard.Files([path])), 1, token))
                SetStatus("新文件已收录并复制");
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) when (IsClipboardException(exception)) { RecordDiagnostic("ImportWatchedFile", exception); }
        finally
        {
            if (_pendingScreenshots.TryGetValue(path, out var current) && current == cancellation)
                _pendingScreenshots.Remove(path);
            cancellation.Dispose();
        }
    }

    private async Task KeepAsFileAsync(string path, WatchedFolder rule, long generation, CancellationToken token)
    {
        var fingerprint = await Task.Run(() => WatchedFolder.Fingerprint(path), token);
        if (fingerprint is null || generation != _captureGeneration || _disposed) return;
        _store.AddWatchedFile(path, fingerprint);
        _knownScreenshotPaths.Add(path);
        bool copied = rule.CopyToClipboard && await CopyPreparedAsync(_ => Task.FromResult(NativeClipboard.Files([path])), 1, token);
        SetStatus((copied ? "已按文件收录并复制：" : "已按文件收录：") + "Windows 无法解码这张 HEIC 图片");
    }

    private async Task ImportScreenshotAsync(string path, WatchedFolder rule, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        var generation = _captureGeneration;
        ClipItem? uncommitted = null;
        try
        {
            long previousLength = -1;
            DateTime previousWrite = DateTime.MinValue;
            bool immediateCloudRead = false;
            int undecodable = 0;
            for (var attempt = 0; attempt < 16; attempt++)
            {
                if (attempt == 0)
                {
                    try
                    {
                        var initial = await Task.Run(() =>
                        {
                            token.ThrowIfCancellationRequested();
                            var info = new FileInfo(path);
                            return info.Exists
                                ? (Exists: true, Length: info.Length, Write: info.LastWriteTimeUtc, Placeholder: IsCloudPlaceholder(info.Attributes))
                                : (Exists: false, Length: 0L, Write: DateTime.MinValue, Placeholder: false);
                        }, token);
                        // Cloud/CrossDevice placeholders are published atomically with their final remote size,
                        // so hydrate immediately instead of waiting 550 ms for local chunk growth.
                        if (initial.Exists && initial.Length > 0 && initial.Placeholder)
                        {
                            immediateCloudRead = true;
                            previousLength = initial.Length;
                            previousWrite = initial.Write;
                        }
                    }
                    catch (Exception exception) when (IsClipboardException(exception)) { }
                }
                if (!immediateCloudRead)
                    await Task.Delay(attempt == 0 ? 300 : 250, token);
                try
                {
                    if (!immediateCloudRead)
                    {
                        var fileState = await Task.Run(() =>
                        {
                            token.ThrowIfCancellationRequested();
                            var info = new FileInfo(path);
                            return info.Exists
                                ? (Length: info.Length, Write: info.LastWriteTimeUtc, Placeholder: IsCloudPlaceholder(info.Attributes))
                                : (Length: 0L, Write: DateTime.MinValue, Placeholder: false);
                        }, token);
                        if (fileState.Length == 0) continue;
                        if (!fileState.Placeholder && (fileState.Length != previousLength || fileState.Write != previousWrite))
                        {
                            previousLength = fileState.Length; previousWrite = fileState.Write;
                            continue;
                        }
                    }
                    immediateCloudRead = false;
                    // Once reading/hydrating starts, ignore FileSystemWatcher.Changed caused by CFAPI updating
                    // placeholder metadata on hydration completion, which otherwise cancels and restarts the import.
                    _hydratingWatchedPaths.Add(path);
                    // A successful decoder load also confirms the file is complete enough to import.
                    // Run both open and read off the UI thread so cloud/CrossDevice placeholder hydration never stalls WPF.
                    var bytes = await Task.Run(() =>
                    {
                        token.ThrowIfCancellationRequested();
                        return File.ReadAllBytes(path);
                    }, token);
                    token.ThrowIfCancellationRequested();
                    (byte[] Png, Dictionary<uint, byte[]>? Payload) prepared;
                    await _imagePreparation.WaitAsync(token);
                    try
                    {
                        prepared = await Task.Run(() =>
                        {
                            token.ThrowIfCancellationRequested();
                            BitmapSource image;
                            try { image = NativeClipboard.DecodeImage(bytes); }
                            catch (Exception exception) when (WatchedFolder.IsHeic(path) && IsClipboardException(exception))
                            {
                                undecodable++;
                                throw;
                            }
                            // The stored PNG has no orientation tag, so turn camera JPEGs upright here. HEIC arrives upright.
                            if (Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg")
                                image = TextImagePreviewService.ApplyExifOrientation(image, TextImagePreviewService.ReadExifOrientation(image.Metadata as BitmapMetadata));
                            var png = Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase) ? bytes : NativeClipboard.EncodePng(image);
                            token.ThrowIfCancellationRequested();
                            return (png, rule.CopyToClipboard ? NativeClipboard.Image(png, image) : null);
                        }, token);
                    }
                    finally { _imagePreparation.Release(); }
                    token.ThrowIfCancellationRequested();
                    if (generation != _captureGeneration) return;
                    var item = NewImageItem(Path.GetFileName(path), path);
                    uncommitted = item;
                    await PersistImageAsync(item, prepared.Png, token);
                    token.ThrowIfCancellationRequested();
                    if (_disposed || generation != _captureGeneration) return;
                    try { _store.Add(item); }
                    catch { DeleteUncommittedImage(item); throw; }
                    uncommitted = null;
                    _knownScreenshotPaths.Add(path);
                    if (!rule.CopyToClipboard || prepared.Payload is null) { SetStatus("新图片已收录：" + Path.GetFileName(path)); return; }
                    // Reuse this decoded image's formats instead of rereading and decoding the new cache file.
                    if (await CopyPreparedAsync(_ =>
                    {
                        if (generation != _captureGeneration) throw new OperationCanceledException();
                        return Task.FromResult(prepared.Payload);
                    }, 1, token)) SetStatus("新截图已收录并复制");
                    return;
                }
                catch (Exception exception) when (IsClipboardException(exception))
                {
                    _hydratingWatchedPaths.Remove(path);
                    DeleteUncommittedImage(uncommitted);
                    uncommitted = null;
                    // The file is complete but Windows cannot decode it: keep it as a file, which still copies and opens.
                    if (undecodable >= 3) { await KeepAsFileAsync(path, rule, generation, token); return; }
                }
            }
            SetStatus("一张新图片暂时无法读取，请确认它已保存完成。");
        }
        catch (OperationCanceledException) { }
        finally
        {
            _hydratingWatchedPaths.Remove(path);
            DeleteUncommittedImage(uncommitted);
            if (_pendingScreenshots.TryGetValue(path, out var current) && current == cancellation)
                _pendingScreenshots.Remove(path);
            cancellation.Dispose();
        }
    }

    private void StopFolderWatchers()
    {
        _watcherGeneration++;
        _folderStatusTimer.Stop();
        _folderPollTimer.Stop();
        foreach (var watch in _folderWatches) watch.Watcher.Dispose();
        _folderWatches.Clear();
        _folderProblems.Clear();
        _watchSignature = null;
        foreach (var cancellation in _pendingScreenshots.Values) cancellation.Cancel();
        _pendingScreenshots.Clear();
        _hydratingWatchedPaths.Clear();
        _knownScreenshotPaths.Clear();
    }

    private static bool IsClipboardException(Exception exception) => exception is
        ExternalException or IOException or UnauthorizedAccessException or InvalidOperationException or
        NotSupportedException or ArgumentException or Win32Exception or FormatException;

    private void SetStatus(string text)
    {
        StatusText = text;
        Status?.Invoke(text);
    }

    private void RecordDiagnostic(string operation, Exception exception)
    {
        // Tests may opt in to failure diagnostics. Never include exception messages or clipboard payloads.
        Diagnostic?.Invoke(operation + ": " + exception.GetType().FullName + " (0x" + exception.HResult.ToString("X8") + ")\n" + exception.StackTrace);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        StopFolderWatchers();
        if (_registeredHotKey) UnregisterNativeHotKey(_handle, _hotKeyId);
        NativeMethods.RemoveClipboardFormatListener(_handle);
        _source.RemoveHook(WindowMessage);
        _lifetime.Dispose();
    }
}
