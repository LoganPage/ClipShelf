using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace ClipShelf;

/// <summary>
/// What the panel's messages say: what happened, and only where something is left to do, what to do. No small talk, no second sentence,
/// no name of an error inside the program. The services and the earlier window keep their longer words.
/// </summary>
internal static class PanelWords
{
    private static readonly Dictionary<string, string> whole = new()
    {
        ["该批记录已存在或历史已满，未恢复记录"] = "无法恢复：记录已存在或历史已满",
        ["已取消收藏，记录仍保留"] = "已取消收藏",
        ["搜索暂时没有完成，请重试。"] = "搜索失败，请重试",
        ["已按文件收录并复制：Windows 无法解码这张 HEIC 图片"] = "HEIC 无法解码，已复制为文件",
        ["已按文件收录：Windows 无法解码这张 HEIC 图片"] = "HEIC 无法解码，已收录为文件",
        ["一张新图片暂时无法读取，请确认它已保存完成。"] = "图片读取失败",
        ["已清空全部历史记录"] = "已清空历史记录",
        ["只剩收藏的记录，没有可清空的"] = "仅剩收藏记录，无需清空",
        ["还没有记录，不用清空"] = "没有可清空的记录",
        ["已固定在边缘，不会自动收起"] = "已固定",
        ["已取消固定，鼠标移开后自动收起"] = "已取消固定",
        ["已取消贴边吸附"] = "已取消吸附",
        ["更新没完成，点来源旁的红圈查看"] = "更新失败，点击红圈查看",
        ["剪贴板监听未能启动，请重新打开 ClipShelf。"] = "剪贴板监听启动失败，请重启 ClipShelf",
        ["剪贴板正在被其他应用使用，本次内容未能读取。"] = "剪贴板被占用，本次内容未收录",
        ["剪贴板正在被其他应用使用，请稍后再试。"] = "剪贴板被占用，请重试",
        ["这条剪贴板内容未能保存。"] = "内容保存失败",
        ["这条剪贴板图片未能保存。"] = "图片保存失败",
        ["内容已不可用，可能是原文件被移动或删除。"] = "原文件已移动或删除",
        ["无法更改开机启动设置，请检查 Windows 权限。"] = "开机启动设置失败，请检查权限",
        ["请从 ClipShelf.exe 启动后再设置开机启动。"] = "请从 ClipShelf.exe 启动后再设置",
        ["请先开启同步。"] = "请先开启同步",
        ["设备名称需要 1–128 个字符。"] = "设备名称需为 1–128 个字符",
        ["滚动诊断已开启 · Ctrl+Shift+F12 保存最近 20 秒"] = "滚动诊断已开启"
    };
    private static readonly (Regex Long, string Short)[] parts =
    [
        (new(@"^(已(?:删除|恢复|复制)) (\d+) 条记录$"), "$1 $2 条"), (new(@"^已清理 (\d+) 条旧记录$"), "已清理 $1 条"),
        (new(@"^已吸附到(.)边缘 · 鼠标移开后自动收起$"), "已吸附到$1侧"), (new(@"^已吸附到(.)边缘 · 已固定展开$"), "已吸附到$1侧并固定"),
        (new(@"^(\S+) 已下载好，点来源旁的对勾重启更新$"), "$1 已下载，点击对勾更新"),
        (new(@"^配对未完成（.*）$"), "配对失败"), (new(@"^设备未能移除（.*）$"), "设备移除失败"), (new(@"^连接地址未能更换（.*）$"), "连接地址更换失败")
    ];

    internal static string Say(string text)
    {
        if (whole.TryGetValue(text, out string? said)) return said;
        foreach (var (way, brief) in parts) if (way.IsMatch(text)) return way.Replace(text, brief);
        return text;
    }
}
