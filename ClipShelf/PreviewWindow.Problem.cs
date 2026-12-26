using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace ClipShelf;

// Why there is no preview, in the user's words: what is wrong, that nothing is lost, and the one step that helps.
public sealed partial class PreviewWindow
{
    private Border? errorSign;
    private Button? errorOpen, errorReveal;
    private readonly TextBlock errorTitle = new() { TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 340 };
    internal string ErrorTitle => errorTitle.Text;

    /// <summary>The step that helps with each problem; "" when none of the keys does.</summary>
    internal static (string Glyph, string Solid, string Title, string Detail, string Lead) Explain(string code, string message, bool folder) => code switch
    {
        "Unsupported" when folder => ("\uE8B7", "\uE8D5", "文件夹没有预览", "打开后就能看到里面的文件。", "Open"),
        "Unsupported" => ("\uE7C3", "\uE729", "这种文件不能预览", "文件没有问题，可以用默认应用打开。", "Open"),
        "MissingFile" => ("\uE7C3", "\uE729", "找不到这个文件", "它可能被移动、改名或删除了。这条记录还在。", "Retry"),
        "AccessDenied" => ("\uE72E", "\uE72E", "没有权限读取这个文件", "文件没有改动。换一个有权限的账户，或检查文件的权限。", "Retry"),
        "FileBusy" => ("\uE7C3", "\uE729", "文件暂时读不了", "内容没有丢。如果别的程序正在用它，先关闭再试。", "Retry"),
        "Changed" => ("\uE7C3", "\uE729", "文件刚刚有变动", "它被修改、移动或删除了。再试一次，会显示新的内容。", "Retry"),
        "LocalOnly" => ("\uE753", "\uE753", "文件还没下载到电脑", "它还在云端。用默认应用打开就会下载。", "Open"),
        "Encrypted" => ("\uE72E", "\uE72E", "文件有密码", "文件没有改动。用默认应用打开，再输入密码。", "Open"),
        "ImageTooLarge" or "SafetyLimit" => ("\uE7C3", "\uE729", "文件太大，不能预览", "文件没有改动，可以用默认应用打开。", "Open"),
        "NoApp" => ("\uE7C3", "\uE729", "没有能打开它的应用", "文件没有改动。在资源管理器里可以选择别的应用。", "Reveal"),
        "BinaryText" or "EncodingError" => ("\uE7C3", "\uE729", "读不出里面的文本", "文件没有改动，可以用默认应用打开。", "Open"),
        "InvalidPackage" or "InvalidDocument" or "InvalidImage" or "MissingRelationship" => ("\uE7C3", "\uE729", "文件可能已损坏", "这里读不出内容，文件没有改动。可以用默认应用试试。", "Open"),
        "PdfRenderFailed" => ("\uE7C3", "\uE729", "这一页没有显示出来", "文件没有改动。再试一次，或用默认应用打开。", "Retry"),
        _ => ("\uE7C3", "\uE729", "预览没有成功", message, "Retry")
    };

    private void ExplainError(string code, string message)
    {
        string? path = ActionPath; bool there = path is not null && code != "MissingFile", folder = code == "Unsupported" && path is not null && Directory.Exists(path);
        var (glyph, solid, title, detail, lead) = Explain(code, message, folder); if (lead == "Open" && !there) lead = "Retry";
        errorSign!.Child = EmptySign.Of(glyph, solid, 40); errorTitle.Text = title; errorText.Text = detail; errorText.ToolTip = message == detail ? null : message;
        if (path is not null) errorTitle.ToolTip = path; else errorTitle.ToolTip = null;
        retry.Visibility = lead == "Retry" || code is not ("Unsupported" or "LocalOnly" or "Encrypted" or "ImageTooLarge" or "SafetyLimit" or "NoApp") && lead != "Open" ? Visibility.Visible : Visibility.Collapsed;
        errorOpen!.Visibility = there && code != "NoApp" && code != "AccessDenied" ? Visibility.Visible : Visibility.Collapsed; errorReveal!.Visibility = there ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (key, name) in new[] { (retry, "Retry"), (errorOpen, "Open"), (errorReveal, "Reveal") })
        {
            bool first = name == lead; key.Height = 28; key.SetResourceReference(FontSizeProperty, "PanelCaptionSize");
            if (first) key.SetResourceReference(BackgroundProperty, "PanelControlBrush"); else key.Background = Brushes.Transparent;
        }
        // The one that helps stands first.
        if (retry.Parent is Panel row) { var ahead = lead == "Open" ? errorOpen : lead == "Reveal" ? errorReveal : retry; if (row.Children.IndexOf(ahead) != 0) { row.Children.Remove(ahead); row.Children.Insert(0, ahead); } }
        AutomationProperties.SetName(errorLayer, title + "。" + detail);
    }
}
