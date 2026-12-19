using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using Windows.System;
using Windows.UI.Core;

namespace FileMaster.Keys;

/// <summary>Key events → yazi key notation (<c>j</c>, <c>G</c>, <c>&lt;C-d&gt;</c>, <c>&lt;S-Up&gt;</c>, <c>&lt;Space&gt;</c>).
/// Printable keys without Ctrl/Alt are NOT tokenized here: they arrive as characters through CharacterReceived, which is the only
/// layout-correct source on the Turkish keyboard the app is used with (and AltGr characters such as @ { } [ ] ~).</summary>
public static class KeyToken
{
    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyW(uint code, uint mapType);

    public static bool IsDown(VirtualKey k) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(CoreVirtualKeyStates.Down);

    /// <summary>Token for a key-down, or null when the key is printable and will come as a character instead.</summary>
    public static string? FromKeyDown(VirtualKey key)
    {
        bool ctrl = IsDown(VirtualKey.Control), alt = IsDown(VirtualKey.Menu), shift = IsDown(VirtualKey.Shift);
        // AltGr is reported as Ctrl+Alt: those keys type characters (@ { [ on Turkish Q), so leave them to CharacterReceived
        if (ctrl && alt) return null;

        string? special = key switch
        {
            VirtualKey.Escape => "Esc",
            VirtualKey.Up => "Up",
            VirtualKey.Down => "Down",
            VirtualKey.Left => "Left",
            VirtualKey.Right => "Right",
            VirtualKey.PageUp => "PageUp",
            VirtualKey.PageDown => "PageDown",
            VirtualKey.Home => "Home",
            VirtualKey.End => "End",
            VirtualKey.Enter => "Enter",
            VirtualKey.Tab => "Tab",
            VirtualKey.Back => "Backspace",
            VirtualKey.Delete => "Delete",
            VirtualKey.Insert => "Insert",
            VirtualKey.Space => "Space",
            >= VirtualKey.F1 and <= VirtualKey.F12 => "F" + (key - VirtualKey.F1 + 1),
            _ => null,
        };
        if (special is not null) return "<" + Prefix(ctrl, alt, shift) + special + ">";
        if (!ctrl && !alt) return null;

        char c = BaseChar(key);
        if (c == '\0') return null;
        return "<" + Prefix(ctrl, alt, shift) + c + ">";
    }

    /// <summary>The unshifted character of a key on the current layout (letters lower-case, digits from the top row or numpad).</summary>
    private static char BaseChar(VirtualKey key)
    {
        if (key is >= VirtualKey.A and <= VirtualKey.Z) return (char)('a' + (key - VirtualKey.A));
        if (key is >= VirtualKey.Number0 and <= VirtualKey.Number9) return (char)('0' + (key - VirtualKey.Number0));
        if (key is >= VirtualKey.NumberPad0 and <= VirtualKey.NumberPad9) return (char)('0' + (key - VirtualKey.NumberPad0));
        switch ((int)key)
        {
            case 107: return '+';
            case 109: return '-';
            case 106: return '*';
            case 111: return '/';
        }
        if (key is VirtualKey.Control or VirtualKey.Shift or VirtualKey.Menu or VirtualKey.LeftWindows or VirtualKey.RightWindows
            or VirtualKey.LeftControl or VirtualKey.RightControl or VirtualKey.LeftShift or VirtualKey.RightShift
            or VirtualKey.LeftMenu or VirtualKey.RightMenu) return '\0';
        // OEM keys: ask the active layout (MAPVK_VK_TO_CHAR); dead keys have the top bit set
        uint ch = MapVirtualKeyW((uint)key, 2) & 0x7FFFFFFF;
        return ch is 0 or < 32 ? '\0' : char.ToLowerInvariant((char)ch);
    }

    private static string Prefix(bool ctrl, bool alt, bool shift) =>
        (ctrl ? "C-" : "") + (alt ? "A-" : "") + (shift ? "S-" : "");

    /// <summary>Readable form for the help, which-key and function bar: <c>&lt;C-d&gt;</c> → Ctrl+D, <c>&lt;Space&gt;</c> → Space.</summary>
    public static string Display(string token)
    {
        if (token.Length < 3 || token[0] != '<' || token[^1] != '>') return token == " " ? "Space" : token;
        var inner = token[1..^1];
        var parts = new List<string>();
        while (inner.Length > 2 && inner[1] == '-' && inner[0] is 'C' or 'A' or 'S' or 'D')
        {
            parts.Add(inner[0] switch { 'C' => "Ctrl", 'A' => "Alt", 'S' => "Shift", _ => "Ctrl" });
            inner = inner[2..];
        }
        parts.Add(inner switch
        {
            "Left" => "←",
            "Right" => "→",
            "Up" => "↑",
            "Down" => "↓",
            "Backspace" => "⌫",
            "PageUp" => "PgUp",
            "PageDown" => "PgDn",
            _ => inner.Length == 1 ? inner.ToUpperInvariant() : inner,
        });
        return string.Join("+", parts);
    }
}
