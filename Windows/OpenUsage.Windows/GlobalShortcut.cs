using System.Windows.Input;

namespace OpenUsage.Windows;

public static class GlobalShortcut
{
    public const uint ModAlt = 0x0001;
    public const uint ModControl = 0x0002;
    public const uint ModShift = 0x0004;
    public const uint ModWin = 0x0008;
    public const uint ModNoRepeat = 0x4000;
    public const uint ValidModifierMask = ModAlt | ModControl | ModShift | ModWin;
    public const uint DefaultModifiers = ModAlt | ModControl;
    public const uint DefaultKey = (uint)Keys.U;

    public static bool IsValid(uint modifiers, uint key)
        => modifiers != 0
            && (modifiers & ~ValidModifierMask) == 0
            && IsValidKey(key)
            && !IsReservedCombination(modifiers, key);

    public static bool IsReservedCombination(uint modifiers, uint key)
    {
        // A global Shift+letter or Shift+digit would swallow ordinary typing in every app.
        if (modifiers == ModShift && (Keys)key is not (>= Keys.F1 and <= Keys.F24))
            return true;
        if ((modifiers & (ModControl | ModAlt)) == (ModControl | ModAlt) && key == (uint)Keys.Delete)
            return true;
        if (modifiers == ModAlt && key == (uint)Keys.F4)
            return true;
        if (modifiers == ModWin && key == (uint)Keys.L)
            return true;
        return false;
    }

    public static bool IsValidKey(uint key)
    {
        if (key == 0 || key > 0xFE) return false;
        var vk = (Keys)key;
        if (vk is >= Keys.A and <= Keys.Z) return true;
        if (vk is >= Keys.D0 and <= Keys.D9) return true;
        if (vk is >= Keys.F1 and <= Keys.F24) return true;
        if (vk is >= Keys.NumPad0 and <= Keys.NumPad9) return true;
        if (vk is Keys.Multiply or Keys.Add or Keys.Subtract or Keys.Decimal or Keys.Divide) return true;
        if (vk is Keys.Space or Keys.PageUp or Keys.PageDown or Keys.End or Keys.Home
            or Keys.Left or Keys.Up or Keys.Right or Keys.Down or Keys.Insert or Keys.Delete)
            return true;
        if (vk is Keys.OemSemicolon or Keys.Oemplus or Keys.Oemcomma or Keys.OemMinus or Keys.OemPeriod
            or Keys.OemQuestion or Keys.Oemtilde or Keys.OemOpenBrackets or Keys.OemPipe
            or Keys.OemCloseBrackets or Keys.OemQuotes or Keys.Oem8 or Keys.OemBackslash)
            return true;
        return false;
    }

    public static bool IsModifierKey(Key key) => key is
        Key.LeftCtrl or Key.RightCtrl or
        Key.LeftAlt or Key.RightAlt or
        Key.LeftShift or Key.RightShift or
        Key.LWin or Key.RWin or
        Key.System;

    public static uint FromWpfModifiers(ModifierKeys modifiers)
    {
        uint result = 0;
        if (modifiers.HasFlag(ModifierKeys.Alt)) result |= ModAlt;
        if (modifiers.HasFlag(ModifierKeys.Control)) result |= ModControl;
        if (modifiers.HasFlag(ModifierKeys.Shift)) result |= ModShift;
        if (modifiers.HasFlag(ModifierKeys.Windows)) result |= ModWin;
        return result;
    }

    public static bool TryFromWpfKey(Key key, ModifierKeys modifiers, out uint win32Modifiers, out uint win32Key)
    {
        win32Modifiers = FromWpfModifiers(modifiers);
        win32Key = (uint)KeyInterop.VirtualKeyFromKey(key);
        if (!IsValid(win32Modifiers, win32Key))
        {
            win32Modifiers = 0;
            win32Key = 0;
            return false;
        }
        return true;
    }

    public static string[] FormatKeycaps(uint modifiers, uint key)
    {
        var caps = new List<string>(5);
        if ((modifiers & ModControl) != 0) caps.Add("Ctrl");
        if ((modifiers & ModAlt) != 0) caps.Add("Alt");
        if ((modifiers & ModShift) != 0) caps.Add("Shift");
        if ((modifiers & ModWin) != 0) caps.Add("Win");
        caps.Add(FormatKeyName(key));
        return [.. caps];
    }

    public static string FormatDisplay(uint modifiers, uint key)
        => string.Join("+", FormatKeycaps(modifiers, key));

    public static string FormatAccessible(uint modifiers, uint key)
        => string.Join(" ", FormatKeycaps(modifiers, key));

    public static string FormatKeyName(uint key)
    {
        var vk = (Keys)key;
        if (vk is >= Keys.A and <= Keys.Z) return vk.ToString();
        if (vk is >= Keys.D0 and <= Keys.D9) return ((char)('0' + (vk - Keys.D0))).ToString();
        if (vk is >= Keys.F1 and <= Keys.F24) return vk.ToString();
        if (vk is >= Keys.NumPad0 and <= Keys.NumPad9) return $"Num {vk - Keys.NumPad0}";
        return vk switch
        {
            Keys.Space => "Space",
            Keys.PageUp => "PgUp",
            Keys.PageDown => "PgDn",
            Keys.End => "End",
            Keys.Home => "Home",
            Keys.Left => "Left",
            Keys.Up => "Up",
            Keys.Right => "Right",
            Keys.Down => "Down",
            Keys.Insert => "Ins",
            Keys.Delete => "Del",
            Keys.Multiply => "Num *",
            Keys.Add => "Num +",
            Keys.Subtract => "Num -",
            Keys.Decimal => "Num .",
            Keys.Divide => "Num /",
            Keys.OemSemicolon => ";",
            Keys.Oemplus => "=",
            Keys.Oemcomma => ",",
            Keys.OemMinus => "-",
            Keys.OemPeriod => ".",
            Keys.OemQuestion => "/",
            Keys.Oemtilde => "`",
            Keys.OemOpenBrackets => "[",
            Keys.OemPipe => "\\",
            Keys.OemCloseBrackets => "]",
            Keys.OemQuotes => "'",
            Keys.OemBackslash => "\\",
            _ => vk.ToString()
        };
    }
}
