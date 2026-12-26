using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace ClipShelf;

public sealed class AppSettings
{
    public bool SyncEnabled { get; set; }
    public bool SyncWriteReceivedToClipboard { get; set; }
    public string SyncDeviceName { get; set; } = Environment.MachineName;
    public int SyncPort { get; set; } = 53127;
    // Text exchange with an iPhone through a Shortcut. The access token lives in phone-link.json.
    public bool PhoneLinkEnabled { get; set; }
    public bool PhoneLinkWriteClipboard { get; set; } = true;
    public int PhoneLinkPort { get; set; } = 53128;
    // Selective sync (sync-image-and-selective-v1 §4.2). Filters apply only to what this device sends.
    public bool SyncText { get; set; } = true;
    public bool SyncImages { get; set; } = true;
    public bool SyncSkipSensitive { get; set; } = true;
    public bool SyncSkipNumericCodes { get; set; }
    public System.Collections.Generic.List<string> SyncExcludedApps { get; set; } = new(ClipShelf.SyncTransport.SyncContentFilter.DefaultExcludedApps);
    public bool HistoryEnabled { get; set; } = true;
    public bool WatchScreenshots { get; set; } = true;
    public string ScreenshotFolder { get; set; } = DefaultScreenshotFolder();
    // Null until the folders are first edited: ScreenshotFolder alone is then watched, as in earlier
    // versions (any image, copied to the clipboard). Once set, this list is the whole truth, and
    // ScreenshotFolder only mirrors its first folder for older versions reading the same file.
    public List<WatchedFolder>? WatchedFolders { get; set; }

    /// <summary>The folders to watch, whether or not the list has been edited yet.</summary>
    internal IReadOnlyList<WatchedFolder> EffectiveWatchedFolders()
    {
        if (WatchedFolders is not null) return WatchedFolders;
        string folder = string.IsNullOrWhiteSpace(ScreenshotFolder) ? DefaultScreenshotFolder() : ScreenshotFolder;
        return new[] { new WatchedFolder { Path = folder, Content = WatchedFolder.Images, CopyToClipboard = true } };
    }

    /// <summary>The editable list, created from the earlier single folder on first use.</summary>
    internal List<WatchedFolder> EditableWatchedFolders() => WatchedFolders ??= new List<WatchedFolder>(EffectiveWatchedFolders());

    /// <summary>Call after editing the list, so older versions still find the first folder.</summary>
    internal void MirrorFirstWatchedFolder()
    {
        if (WatchedFolders is { Count: > 0 } folders) ScreenshotFolder = folders[0].Path;
    }
    public string GlobalHotKey { get; set; } = "Ctrl+Shift+V";
    public string ClearSelectionHotKey { get; set; } = "Ctrl+Shift+A";
    public string PinHotKey { get; set; } = "Ctrl+Shift+P";
    public string SearchHotKey { get; set; } = "Ctrl+F";
    /// <summary>Only the keys of the list and the preview that differ from the usual ones (see KeyMap).</summary>
    public System.Collections.Generic.Dictionary<string, string>? ActionKeys { get; set; }
    public string Theme { get; set; } = "System";
    // Deprecated: Liquid Glass is the only style now. Retained so older settings.json files round-trip.
    public string VisualStyle { get; set; } = "Glass";
    // Deprecated: retained only so older settings.json files round-trip without data loss.
    public string SelectionPreset { get; set; } = "coolGrayBlue";
    public string SelectionColor { get; set; } = "#2870DB";
    // Look of the narrow panel layout: "Quiet" or "Cards" (see PanelStyle). Unused by the classic window.
    public string PanelStyle { get; set; } = ClipShelf.PanelStyle.Quiet;
    public int AppIcon { get; set; } = 2;
    public string ClickBehavior { get; set; } = "KeepSelection";
    public bool DeselectOnRepeatedClick { get; set; }
    public string MultiSelectOrder { get; set; } = ClipShelf.MultiSelectOrder.Selection;
    public bool SwitchToClickedRecord { get; set; }
    public string MultiSelectedClick { get; set; } = "Collapse";
    public string MultiUnselectedClick { get; set; } = "Collapse";
    public int ClickRecoveryMilliseconds { get; set; } = 600;
    public int MaxItems { get; set; } = 100;
    public string HistoryTypeFilter { get; set; } = "All";
    public List<string> HistoryFolderFilters { get; set; } = new();
    public bool LaunchAtLogin { get; set; }
    /// <summary>The version that ran last, so that the first start of a newer one can say so.</summary>
    public string? LastVersion { get; set; }
    public bool CloseToTray { get; set; } = true;
    /// <summary>With CloseToTray, whether closing leaves the window on the taskbar instead.</summary>
    public bool CloseToTaskbar { get; set; }
    public bool PrewarmAdjacentPreview { get; set; }
    public bool AlwaysOnTop { get; set; }
    public const double DefaultWindowWidth = 760;
    public const double DefaultWindowHeight = 640;
    public double WindowWidth { get; set; } = DefaultWindowWidth;
    public double WindowHeight { get; set; } = DefaultWindowHeight - 30;
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    // Auto-hide edge dock ("挂边吸附"). Off by default. DockedEdge is "Top", "Left", "Right" or null;
    // while docked, WindowLeft/WindowTop hold the expanded (flush) position, never the collapsed one.
    public bool EdgeDockEnabled { get; set; }
    public string? DockedEdge { get; set; }
    // While docked: keep the shelf expanded at the edge (no auto-hide). Cleared when it undocks.
    public bool EdgeDockPinned { get; set; }

    private static string DefaultScreenshotFolder()
    {
        if (OperatingSystem.IsWindows())
        {
            // Resolves OneDrive or other user redirection without creating a folder.
            var id = new Guid("b7bede81-df94-4682-a7d8-57a52620b86f");
            var address = IntPtr.Zero;
            try
            {
                if (SHGetKnownFolderPath(ref id, 0x4000, IntPtr.Zero, out address) == 0 && address != IntPtr.Zero)
                {
                    var value = Marshal.PtrToStringUni(address);
                    if (!string.IsNullOrWhiteSpace(value)) return value;
                }
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            finally { if (address != IntPtr.Zero) Marshal.FreeCoTaskMem(address); }
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath(ref Guid folderId, uint flags, IntPtr token, out IntPtr path);
}
