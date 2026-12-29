using System;
using System.Linq;
using System.Windows;

namespace ClipShelf;

/// <summary>Every message the panel can say at its bottom, to be called up one by one from the development board. Nothing is copied, deleted or changed.</summary>
public partial class MainWindow
{
    internal enum SampleKind { Plain, Undo, Chosen, ChosenOnTop, Problem }
    /// <param name="Label">The key of a problem, on its right.</param>
    internal sealed record ToastSample(string Group, string Name, string Text, SampleKind Kind = SampleKind.Plain, string Label = "");

    internal static readonly ToastSample[] ToastSamples =
    [
        new("记录操作", "复制一条", "已复制"), new("记录操作", "复制多条", "已复制 3 条记录"),
        new("记录操作", "删除（带撤回）", "已删除 3 条记录", SampleKind.Undo), new("记录操作", "撤回删除", "已恢复 3 条记录"),
        new("记录操作", "撤回不了", "该批记录已存在或历史已满，未恢复记录"), new("记录操作", "收藏", "已收藏"), new("记录操作", "取消收藏", "已取消收藏，记录仍保留"),
        new("记录操作", "多选", "已选 3 条", SampleKind.Chosen), new("记录操作", "多选（往上拖）", "已选 3 条", SampleKind.ChosenOnTop),
        new("搜索", "搜索中", "正在搜索…"), new("搜索", "搜索没完成", "搜索暂时没有完成，请重试。"),
        new("自动收录", "新截图", "新截图已收录并复制"), new("自动收录", "新图片", "新图片已收录：示例.png"), new("自动收录", "新文件", "新文件已收录：示例.pdf"),
        new("自动收录", "HEIC 已复制", "已按文件收录并复制：Windows 无法解码这张 HEIC 图片"), new("自动收录", "HEIC 仅收录", "已按文件收录：Windows 无法解码这张 HEIC 图片"),
        new("自动收录", "图片读不了", "一张新图片暂时无法读取，请确认它已保存完成。"),
        new("清理", "已清空", "已清空全部历史记录"), new("清理", "已清旧记录", "已清理 3 条旧记录"), new("清理", "只剩收藏", "只剩收藏的记录，没有可清空的"), new("清理", "本来就空", "还没有记录，不用清空"),
        new("贴边", "吸附", "已吸附到右边缘 · 鼠标移开后自动收起"), new("贴边", "吸附并固定", "已吸附到右边缘 · 已固定展开"), new("贴边", "固定", "已固定在边缘，不会自动收起"),
        new("贴边", "取消固定", "已取消固定，鼠标移开后自动收起"), new("贴边", "取消吸附", "已取消贴边吸附"),
        new("更新", "下载好了", "2.1.0 已下载好，点来源旁的对勾重启更新"), new("更新", "更新失败", "更新没完成，点来源旁的红圈查看"), new("更新", "更新完", "已更新到 2.1.0"),
        new("要处理的（一直停着）", "快捷键被占", "快捷键 Ctrl+Shift+V 已被占用", SampleKind.Problem, "更改"),
        new("要处理的（一直停着）", "没保存", "保存失败，请检查磁盘空间", SampleKind.Problem, "重试"),
        new("要处理的（一直停着）", "退出前没保存", "历史未保存，请检查磁盘空间", SampleKind.Problem, "重试退出"), new("要处理的（一直停着）", "重试成功", "已保存"),
        new("出错", "剪贴板没启动", "剪贴板监听未能启动，请重新打开 ClipShelf。"), new("出错", "剪贴板被占（读）", "剪贴板正在被其他应用使用，本次内容未能读取。"), new("出错", "剪贴板被占（写）", "剪贴板正在被其他应用使用，请稍后再试。"),
        new("出错", "内容没存下", "这条剪贴板内容未能保存。"), new("出错", "图片没存下", "这条剪贴板图片未能保存。"), new("出错", "原文件没了", "内容已不可用，可能是原文件被移动或删除。"),
        new("出错", "开机启动改不了", "无法更改开机启动设置，请检查 Windows 权限。"), new("出错", "启动方式不对", "请从 ClipShelf.exe 启动后再设置开机启动。"),
        new("互传", "没开同步", "请先开启同步。"), new("互传", "配对没完成", "配对未完成（IOException）"), new("互传", "设备没移除", "设备未能移除（IOException）"), new("互传", "地址没换成", "连接地址未能更换（IOException）"), new("互传", "设备名不对", "设备名称需要 1–128 个字符。")
    ];

    private bool sampleStays, sampleShown;
    private Problem? sampleProblem;
    internal bool SampleStays { get => sampleStays; set { sampleStays = value; if (!sampleShown || Toast.Visibility != Visibility.Visible) return; if (value) { toastTimer.Stop(); toastRing?.Rest(); } else EndSample(); } }

    private void EndSample()
    {
        sampleShown = false; toastShowsSelection = false; if (problem is not null && problem == sampleProblem) problem = null;
        sampleProblem = null; EndToast();
    }

    internal void ShowToastSample(ToastSample sample)
    {
        if (toastLine is null) return;
        if (problem is not null && problem == sampleProblem) { problem = null; toastHolds = false; }
        sampleProblem = null;
        switch (sample.Kind)
        {
            case SampleKind.Problem:
                ShowProblem(sample.Text, sample.Label, EndSample, () => false); sampleProblem = problem; sampleShown = true; return;
            case SampleKind.Undo: toastArrival = null; toastShowsSelection = false; PresentPanelToast(PanelWords.Say(sample.Text), "PanelCloseBrush", true, 5); break;
            case SampleKind.Chosen: case SampleKind.ChosenOnTop: toastArrival = null; toastShowsSelection = false; PresentPanelToast(sample.Text, "AccentBrush", false, 2, sample.Kind == SampleKind.ChosenOnTop); break;
            default: ShowPanelToast(sample.Text); break;
        }
        sampleShown = true; if (sampleStays) { toastTimer.Stop(); toastRing?.Rest(); }
    }
}
