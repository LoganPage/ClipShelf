using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using QRCoder;

namespace ClipShelf;

public sealed partial class SettingsPanel
{
    // The second group on the sync page: text exchange with an iPhone through a Shortcut.
    private void BuildPhoneLinkCard(StackPanel section)
    {
        var card = Card(section);
        Fold? steps = null; var guide = PhoneGuide(out var code, out var codeNote);
        var enabled = Toggle("与 iPhone 互传", () => S.PhoneLinkEnabled, value =>
        { S.PhoneLinkEnabled = value; owner.Store.SaveSettings(); _ = ApplyEnabled(value); });
        enabled.Name = "PhoneLinkEnabledToggle"; card.Children.Add(enabled);
        Explain(card, "在手机上复制文本、图片或截图后，按一下按钮就到电脑；电脑上复制的文本和图片，按一下也能到手机。不用装 app，也不需要 Mac。",
            "手机上复制文本、图片或截图后，按一下按钮就到电脑，电脑上复制的也能这样到手机。不用装 app。内容在局域网里传输时不加密，请只在可信的网络中打开。");
        card = OptionsOf(card, () => S.PhoneLinkEnabled);
        var write = Toggle(Say("收到手机内容后写入剪贴板", "收到后写入剪贴板"), () => S.PhoneLinkWriteClipboard, value =>
        { S.PhoneLinkWriteClipboard = value; owner.Store.SaveSettings(); });
        write.Name = "PhoneLinkWriteClipboardToggle"; card.Children.Add(write);
        Explain(card, "上方的敏感内容、验证码和应用过滤也用于手机互传。内容在局域网内不加密，请只在可信网络中开启。", "手机传来的内容会替换剪贴板里原有的。");
        var port = new TextBox { Name = "PhoneLinkPortInput", Text = S.PhoneLinkPort.ToString(), Width = 86, MaxLength = 5 };
        AsPlainInput(port);
        port.LostKeyboardFocus += (_, _) =>
        {
            if (!int.TryParse(port.Text, out int number) || number is < 1 or > 65535) { port.Text = S.PhoneLinkPort.ToString(); return; }
            if (S.PhoneLinkPort == number) return;
            S.PhoneLinkPort = number; RefreshFolds(); owner.Store.SaveSettings(); _ = owner.ApplyPhoneLinkAsync();
        };
        var portRow = Row(Say("手机互传端口", "端口"), port); if (!Simple) card.Children.Add(portRow);
        var status = HideWhen(Note("手机互传已关闭"), "手机互传已关闭"); status.Name = "PhoneLinkStatusText"; card.Children.Add(status);

        // In the panel the guide opens like everything else that opens.
        void HideGuide() { steps?.Open(false); code.Source = null; if (steps is null) guide.Visibility = Visibility.Collapsed; }
        void ShowGuide() { if (steps is null) { DrawCode(); guide.Visibility = Visibility.Visible; } else if (!steps.Opened()) steps.Head.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); }
        void DrawCode()
        {
            // The code holds the access token, so it is only drawn on request and cleared when the page is left.
            string? address = owner.PhoneLink?.SetupAddress;
            code.Source = address is null ? null : QrImage(address);
            code.Visibility = address is null ? Visibility.Collapsed : Visibility.Visible;
            codeNote.Text = address is not null ? "手机和电脑要连同一个 Wi-Fi。"
                : owner.PhoneLink?.Running == true ? "没有找到局域网地址，请先连接 Wi-Fi 或网线。" : "先打开上面的“与 iPhone 互传”，这里会出现二维码。";
        }
        var reset = Button("更换连接地址", async () =>
        {
            HideGuide();
            try { if (owner.PhoneLink is not null) await owner.PhoneLink.ResetTokenAsync(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { owner.ShowStatus("连接地址未能更换（" + error.GetType().Name + "）"); }
        });
        reset.Name = "PhoneLinkResetButton"; reset.Margin = new Thickness(8, 0, 0, 0); reset.ToolTip = "之前设置过的手机将无法再连接";
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        if (Simple)
        {
            steps = AddFold(card, "设置教程", opening: DrawCode, closed: () => code.Source = null); steps.Head.Name = "PhoneLinkSetupButton";
            guide.Margin = new Thickness(0); guide.Visibility = Visibility.Visible; steps.Inner.Children.Add(guide);
            buttons.Margin = new Thickness(0); buttons.Children.Add(reset); AsRow(reset); card.Children.Add(buttons); card.Children.Add(portRow);
        }
        else
        {
            var show = Button("设置教程", () => { if (guide.Visibility != Visibility.Visible) ShowGuide(); else HideGuide(); }); show.Name = "PhoneLinkSetupButton";
            buttons.Children.Add(show); buttons.Children.Add(reset); card.Children.Add(buttons); card.Children.Add(guide);
        }
        AsOptions(card);

        // Someone turning this on for the first time needs the steps next, so they open by themselves.
        async System.Threading.Tasks.Task ApplyEnabled(bool on)
        {
            await owner.ApplyPhoneLinkAsync();
            if (on && IsVisible && owner.PhoneLink is { Running: true, PhoneSeen: false }) ShowGuide();
        }
        void Refresh()
        {
            bool running = owner.PhoneLink?.Running == true;
            status.Text = owner.PhoneLink?.Status ?? "手机互传已关闭";
            reset.IsEnabled = running;
            if ((steps?.Opened() ?? guide.Visibility == Visibility.Visible) && running != (code.Source is not null)) DrawCode();
            if (!port.IsKeyboardFocusWithin) port.Text = S.PhoneLinkPort.ToString();
        }
        bool observing = false;
        void Observe() { if (!IsVisible) return; if (!observing) { owner.PhoneLinkChanged += Refresh; observing = true; } Refresh(); }
        void Unobserve() { HideGuide(); if (observing) { owner.PhoneLinkChanged -= Refresh; observing = false; } }
        Loaded += (_, _) => Observe(); Unloaded += (_, _) => Unobserve();
        IsVisibleChanged += (_, _) => { if (IsVisible) Observe(); else Unobserve(); };
        refreshControls.Add(Refresh); Refresh();
    }

    /// <summary>The whole setup on one page, in the order it is done. Step 2 to 4 are repeated on the phone's page.</summary>
    private StackPanel PhoneGuide(out Image code, out TextBlock codeNote)
    {
        var guide = new StackPanel { Name = "PhoneLinkGuide", Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };
        StackPanel Step(string number, string title, params string[] lines)
        {
            if (Simple && !char.IsDigit(number[0]))
            {
                // Only the four steps are needed; the rest is a title that opens.
                var fold = AddFold(guide, title); foreach (string line in lines) { var note = Note(line); note.Name = "PhoneLinkGuideText"; fold.Inner.Children.Add(note); }
                return fold.Inner;
            }
            var row = new DockPanel { Margin = new Thickness(0, Simple ? 12 : 10, 0, 0) };
            var mark = new TextBlock { Text = number, Width = 22, FontWeight = FontWeights.SemiBold };
            mark.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush"); DockPanel.SetDock(mark, Dock.Left);
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            foreach (string line in lines) { var note = Note(line); note.Name = "PhoneLinkGuideText"; text.Children.Add(note); }
            row.Children.Add(mark); row.Children.Add(text); guide.Children.Add(row); return text;
        }
        Step("★", Say("有 Mac？手机可以不用设置", "有 Mac？可以不设置手机"), "在 Mac 上也装 ClipShelf，并和这台电脑配对。iPhone 与 Mac 登录同一个 Apple 账户，都打开 Wi-Fi、蓝牙和“接力”。",
            "之后在 iPhone 上复制的文本会经 Mac 自动传到这里。Mac 需要醒着并在手机附近；想在 Mac 不在时也能传，再按下面的步骤设置。");
        var scan = Step("1", "用 iPhone 相机扫码");
        code = new Image { Name = "PhoneLinkCode", Width = 176, Height = 176, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        AutomationProperties.SetName(code, "手机互传设置二维码");
        codeNote = Note(""); codeNote.Name = "PhoneLinkCodeHint";
        scan.Children.Add(code); scan.Children.Add(codeNote);
        Step("2", "按网页提示装好快捷指令", "先复制连接地址，再安装，把地址粘贴进去。");
        Step("3", "在手机上运行一次", "提示访问剪贴板、照片或本地网络时，选“始终允许”。上方状态显示“已收到手机文本”就成功了。");
        Step("4", "绑定一个顺手的按钮", "操作按钮：设置 → 操作按钮 → 快捷指令 → ClipShelf。", "没有操作按钮：设置 → 辅助功能 → 触控 → 轻点背面 → 轻点两下 → ClipShelf。");
        Step("＋", "传图片", "刚截的图（3 分钟内）和复制的图片，按一下按钮就传。", "相册里的照片可以多选，点“分享”，往下滑到列表里选 ClipShelf。", "电脑上截图或复制图片文件后，在手机上按一下：单张进剪贴板，多张存进相册。");
        Step("＋", "截图后自动传（iOS 27 起，可选）", "快捷指令 → 自动化 → ＋，搜索“截图”（Screenshot），选“保存截图时”。",
            "再搜索并加入“运行快捷指令”（Run Shortcut），选 ClipShelf，“输入”留空。展开第一块，关掉“通知”。",
            "以后截图保存后就会自动传，左下角的缩略图消失才算保存。");
        Step("＋", "想不按也能传（可选）", "快捷指令 → 自动化 → 新建 → App，选常用 app，勾选“已打开”和“已关闭”，选“立即运行”，动作选 ClipShelf。", "打开或离开这些 app 时会自动传。iOS 不允许复制后立刻自动发送。");
        Step("？", "传不过去时", "确认手机和电脑在同一个 Wi-Fi，电脑没有睡眠。", "手机开着 Shadowrocket 等代理时，先关掉再试；关掉就好的话，把局域网地址设为直连。", "Windows 弹出防火墙提示时，允许“专用网络”。");
        return guide;
    }

    internal static BitmapImage QrImage(string text)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var image = new BitmapImage();
        image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(new PngByteQRCode(data).GetGraphic(12)); image.EndInit(); image.Freeze();
        return image;
    }
}
