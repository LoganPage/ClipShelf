using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json.Serialization;

namespace ClipShelf;

public enum ClipKind { Text, File, Image }

public sealed class ClipItem : INotifyPropertyChanged
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public ClipKind Kind { get; set; }
    public string Title { get; set; } = "";
    public string? Text { get; set; }
    public List<string> FilePaths { get; set; } = [];
    public bool IsDirectory { get; set; }
    public string? ImagePath { get; set; }
    public string? SourcePath { get; set; }
    // Size plus a hash of the start and end of a file from a watched folder, so the same file downloaded again isn't kept twice.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? FileFingerprint { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? SyncSourceDeviceName { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Guid? SyncEventId { get; set; }
    [JsonIgnore] public string SyncSourceLabel => string.IsNullOrEmpty(SyncSourceDeviceName) ? "" : "来自 " + SyncSourceDeviceName;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    private bool isPinned;
    public bool IsPinned
    {
        get => isPinned;
        set { if (isPinned == value) return; isPinned = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPinned))); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Subtitle))); }
    }
    private bool isFavorite;
    /// <summary>A favorite is never removed on its own: not by the limit, by age, or by clearing the history.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsFavorite
    {
        get => isFavorite;
        set { if (isFavorite == value) return; isFavorite = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsFavorite))); }
    }
    /// <summary>When it stopped being a favorite. Its time in the list counts from here, so it isn't removed the moment it is let go.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public DateTimeOffset? KeptAt { get; set; }
    [JsonIgnore] public DateTimeOffset RetainedFrom => KeptAt is { } kept && kept > CreatedAt ? kept : CreatedAt;
    private string? sourceFolderLabel;
    [JsonIgnore]
    public string? SourceFolderLabel
    {
        get => sourceFolderLabel;
        internal set
        {
            if (string.Equals(sourceFolderLabel, value, StringComparison.Ordinal)) return;
            sourceFolderLabel = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SourceFolderLabel)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MetaLabel)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Subtitle)));
        }
    }
    private int selectionOrder;
    [JsonIgnore]
    public int SelectionOrder
    {
        get => selectionOrder;
        internal set
        {
            if (selectionOrder == value) return;
            selectionOrder = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectionOrder)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasSelectionOrder)));
        }
    }
    [JsonIgnore] public bool HasSelectionOrder => selectionOrder > 0;
    public event PropertyChangedEventHandler? PropertyChanged;

    [JsonIgnore] public string KindLabel => Kind switch
    {
        ClipKind.File => FilePaths.Count > 1 ? $"{FilePaths.Count} 个文件" : RecordTypeIcon.Label(this),
        ClipKind.Image => string.IsNullOrWhiteSpace(SourcePath) ? "图片" : "截图",
        _ => "文本"
    };

    [JsonIgnore] public string DisplayTitle
    {
        get
        {
            var value = !string.IsNullOrWhiteSpace(Title) ? Title : Kind switch
            {
                ClipKind.Text => Text ?? "文本",
                ClipKind.File => FilePaths.Count == 1
                    ? (Path.GetFileName(FilePaths[0].TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) is { Length: > 0 } name ? name : FilePaths[0])
                    : $"{FilePaths.Count} 个文件",
                _ => "剪贴板图片"
            };
            // The full original text remains available for copying and preview.
            return value.Length > 500 ? value[..500] + "…" : value;
        }
    }

    [JsonIgnore] public string MetaLabel
    {
        get
        {
            string text = $"{KindLabel} · {TimeLabel}";
            if (!string.IsNullOrEmpty(SourceFolderLabel)) text += $" · {SourceFolderLabel}";
            if (!string.IsNullOrEmpty(SyncSourceDeviceName)) text += $" · {SyncSourceLabel}";
            return text;
        }
    }
    [JsonIgnore] public string Subtitle =>
        $"{(IsPinned ? "已置顶  ·  " : "")}{KindLabel}  ·  {TimeLabel}"
        + (string.IsNullOrEmpty(SourceFolderLabel) ? "" : "  ·  " + SourceFolderLabel)
        + (string.IsNullOrEmpty(SyncSourceDeviceName) ? "" : "  ·  " + SyncSourceLabel);
    [JsonIgnore] public string TimeLabel => DateText.Relative(CreatedAt);
    /// <summary>The label is relative to today: call when the day changes.</summary>
    internal void RefreshTimeLabel()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TimeLabel)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MetaLabel)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Subtitle)));
    }
    [JsonIgnore] public string PreviewText => Kind switch
    {
        ClipKind.Text => Text ?? Title,
        ClipKind.File => string.Join(Environment.NewLine, FilePaths),
        _ => SourcePath ?? Title
    };

    public bool Search(string query) => SearchMatcher.Matches(this, query);
}
