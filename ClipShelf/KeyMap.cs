using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;

namespace ClipShelf;

/// <summary>
/// The keys of the list and of the preview, each of which the user may change. Whatever is pressed is turned into the usual key of
/// the same action before anything looks at it, so the rest of the program knows only the usual keys.
/// </summary>
internal static class KeyMap
{
    /// <param name="Carry">Held along with it, these keep their meaning: Shift extends a selection or searches backwards.</param>
    internal sealed record Command(string Name, string Label, string Usual, bool List, bool Preview, ModifierKeys Carry = ModifierKeys.None);

    internal static readonly Command[] Commands =
    [
        new("Up", "上一条", "Up", true, false, ModifierKeys.Shift | ModifierKeys.Control), new("Down", "下一条", "Down", true, false, ModifierKeys.Shift | ModifierKeys.Control),
        new("Preview", "预览", "Space", true, true), new("SelectAll", "全选", "Ctrl+A", true, false), new("Copy", "复制", "Ctrl+C", true, false),
        new("Delete", "删除", "Delete", true, false), new("Undo", "撤销", "Ctrl+Z", true, false), new("Menu", "菜单", "Shift+F10", true, false),
        new("PreviewUp", "上一条", "Up", false, true), new("PreviewDown", "下一条", "Down", false, true), new("PageBack", "上一页", "Left", false, true), new("PageOn", "下一页", "Right", false, true),
        new("Find", "查找", "Ctrl+F", false, true), new("FindNext", "下一处", "F3", false, true, ModifierKeys.Shift), new("Close", "关闭", "Escape", false, true)
    ];

    // What moves by pages, works the window or belongs to typing stays as it is everywhere.
    private static readonly HashSet<string> Fixed = new(new[] { "Tab", "Return", "Apps", "Alt+F4", "Alt+Space", "Ctrl+Escape", "Alt+Escape", "Ctrl+Space", "Ctrl+Add", "Ctrl+Subtract", "Ctrl+OemPlus", "Ctrl+OemMinus", "Ctrl+D0", "Ctrl+NumPad0" }
        .Concat(from key in new[] { "Home", "End", "PageUp", "Next" } from held in new[] { "", "Shift+", "Ctrl+", "Ctrl+Shift+" } select held + key)
        .Concat(from key in new[] { "Up", "Down" } from held in new[] { "Shift+", "Ctrl+", "Ctrl+Shift+" } select held + key), StringComparer.OrdinalIgnoreCase);

    internal static Command Named(string name) => Commands.First(command => command.Name == name);
    internal static string Of(AppSettings settings, Command command) => settings.ActionKeys is { } own && own.TryGetValue(command.Name, out string? key) && TryRead(key, out _, out _) ? key : command.Usual;
    internal static string Shown(AppSettings settings, string name) => Show(Of(settings, Named(name)));
    internal static bool Changed(AppSettings settings) => Commands.Any(command => !Same(Of(settings, command), command.Usual));
    private static bool Same(string one, string other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

    internal static string Write(Key key, ModifierKeys held) => (held.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "") + (held.HasFlag(ModifierKeys.Alt) ? "Alt+" : "") + (held.HasFlag(ModifierKeys.Shift) ? "Shift+" : "") + key;

    private static bool TryRead(string? text, out Key key, out ModifierKeys held)
    {
        held = ModifierKeys.None; key = Key.None; if (string.IsNullOrWhiteSpace(text)) return false;
        string[] parts = text.Split('+');
        foreach (string part in parts[..^1]) switch (part.ToUpperInvariant()) { case "CTRL": held |= ModifierKeys.Control; break; case "ALT": held |= ModifierKeys.Alt; break; case "SHIFT": held |= ModifierKeys.Shift; break; default: return false; }
        return Enum.TryParse(parts[^1], true, out key) && Enum.IsDefined(key) && key != Key.None;
    }

    /// <summary>As it is written on a keyboard.</summary>
    internal static string Show(string text)
    {
        if (!TryRead(text, out Key key, out ModifierKeys held)) return text;
        string sign = key switch
        {
            Key.Up => "↑", Key.Down => "↓", Key.Left => "←", Key.Right => "→", Key.Space => "空格", Key.Escape => "Esc", Key.Return => "Enter", Key.Back => "Backspace", Key.Prior => "PageUp", Key.Next => "PageDown",
            >= Key.D0 and <= Key.D9 => ((int)key - (int)Key.D0).ToString(), >= Key.NumPad0 and <= Key.NumPad9 => "小键盘 " + ((int)key - (int)Key.NumPad0),
            Key.OemComma => ",", Key.OemPeriod => ".", Key.OemMinus => "-", Key.OemPlus => "=", Key.Oem1 => ";", Key.Oem2 => "/", Key.Oem3 => "`", Key.Oem4 => "[", Key.Oem5 => "\\", Key.Oem6 => "]", Key.Oem7 => "'", _ => key.ToString()
        };
        string all = Write(key, held); return all[..^key.ToString().Length] + sign;
    }

    /// <summary>What was pressed, single keys too. Null while only Ctrl, Alt or Shift is down, or with the Windows key.</summary>
    internal static string? Pressed(KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.None or Key.DeadCharProcessed) return null;
        return Keyboard.Modifiers.HasFlag(ModifierKeys.Windows) ? null : Write(key, Keyboard.Modifiers);
    }

    /// <summary>Takes the key for the command. Otherwise says why not; nothing has changed then.</summary>
    internal static string? Set(AppSettings settings, Command command, string value)
    {
        if (!TryRead(value, out _, out _)) return "这个键用不了，换一个。";
        if (Fixed.Contains(value)) return "这个键另有固定用途，换一个。";
        if (Commands.FirstOrDefault(other => other != command && (other.List && command.List || other.Preview && command.Preview) && Same(Of(settings, other), value)) is { } taken) return $"已经用在“{taken.Label}”上，换一个。";
        string plain = HistoryShortcutPolicy.Normalize(Plain(value));
        foreach (var (own, label, list) in new[] { (settings.GlobalHotKey, "全局呼出", true), (settings.ClearSelectionHotKey, "取消选择", command.List), (settings.PinHotKey, "置顶选中记录", command.List), (settings.SearchHotKey, "搜索", command.List) })
            if (list && HistoryShortcutPolicy.Normalize(own) == plain) return $"已经用在“{label}”上，换一个。";
        var keys = new Dictionary<string, string>(settings.ActionKeys ?? new()); if (Same(value, command.Usual)) keys.Remove(command.Name); else keys[command.Name] = value;
        settings.ActionKeys = keys.Count == 0 ? null : keys; return null;
    }

    /// <summary>The way the four older shortcuts are written.</summary>
    private static string Plain(string value) => TryRead(value, out Key key, out ModifierKeys held) ? Write(key, held)[..^key.ToString().Length] + new KeyConverter().ConvertToInvariantString(key) : value;

    /// <summary>The label of the list action that already has this combination.</summary>
    internal static string? Taken(AppSettings settings, string shortcut) => Commands.FirstOrDefault(command => settings.ActionKeys?.ContainsKey(command.Name) == true && HistoryShortcutPolicy.Normalize(Plain(Of(settings, command))) == HistoryShortcutPolicy.Normalize(shortcut))?.Label;

    /// <summary>Turns what was pressed into the usual key of its action. False: this key had an action, which now has another key.</summary>
    /// <param name="typing">In a field to write in, letters stay letters and nothing is taken away.</param>
    internal static bool Translate(AppSettings? settings, bool preview, bool typing, ref Key key, ref ModifierKeys held)
    {
        if (settings?.ActionKeys is not { Count: > 0 }) return true;
        if (typing && (held & (ModifierKeys.Control | ModifierKeys.Alt)) == 0 && key is not (>= Key.F1 and <= Key.F24 or Key.Escape)) return true;
        Key pressed = key; ModifierKeys with = held; bool vacant = false;
        foreach (bool exact in new[] { true, false })
            foreach (var command in Commands.Where(command => preview ? command.Preview : command.List))
            {
                TryRead(Of(settings, command), out Key own, out ModifierKeys needs);
                bool Fits(Key wanted, ModifierKeys must) => pressed == wanted && (exact ? with == must : (with & must) == must && ((with & ~must) & ~command.Carry) == 0);
                TryRead(command.Usual, out Key usual, out ModifierKeys usually);
                if (Fits(own, needs)) { key = usual; held = usually | (with & ~needs); return true; }
                if (Fits(usual, usually)) vacant = true;
            }
        return !vacant || typing;
    }

    /// <summary>The hints that name a key follow it.</summary>
    internal static void Tell(AppSettings settings)
    {
        if (Application.Current is not { } app) return;
        app.Resources["PreviewKeyTip"] = "预览 · " + Shown(settings, "Preview"); app.Resources["UndoKeyTip"] = "撤销删除 · " + Shown(settings, "Undo");
    }
}
