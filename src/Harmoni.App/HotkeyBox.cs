using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Harmoni.Core;

namespace Harmoni.App;

/// <summary>Click it, press a key combination, done. Backspace/Delete clears.</summary>
public sealed class HotkeyBox : TextBox
{
    private HotkeyBinding? _value;
    public event Action<HotkeyBinding?>? HotkeyChanged;

    public HotkeyBox()
    {
        IsReadOnly = true; IsReadOnlyCaretVisible = false; Cursor = Cursors.Hand; MinWidth = 180; MinHeight = 28; VerticalContentAlignment = VerticalAlignment.Center; VerticalAlignment = VerticalAlignment.Center;
        IsUndoEnabled = false; ContextMenu = null; Focusable = true;
        SetResourceReference(StyleProperty, typeof(TextBox));     // derived controls do not pick up the implicit TextBox style on their own
        Show();
        GotKeyboardFocus += (_, _) => { if (_value == null) Text = Loc.T("hotkey.press"); };
        LostKeyboardFocus += (_, _) => Show();
        Loc.Instance.PropertyChanged += (_, _) => Show();
    }

    public HotkeyBinding? Value
    {
        get => _value;
        set { _value = value; Show(); }
    }

    private void Show() => Text = _value?.ToString() ?? Loc.T("hotkey.none");

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.None or Key.ImeProcessed) return;
        var mods = Keyboard.Modifiers;
        if (key is Key.Back or Key.Delete && mods == ModifierKeys.None) { Set(null); return; }
        if (key == Key.Escape && mods == ModifierKeys.None) { Keyboard.ClearFocus(); Show(); return; }
        uint m = 0;
        if (mods.HasFlag(ModifierKeys.Control)) m |= HotkeyBinding.Ctrl;
        if (mods.HasFlag(ModifierKeys.Alt)) m |= HotkeyBinding.Alt;
        if (mods.HasFlag(ModifierKeys.Shift)) m |= HotkeyBinding.Shift;
        if (mods.HasFlag(ModifierKeys.Windows)) m |= HotkeyBinding.Win;
        var b = new HotkeyBinding(m, (uint)KeyInterop.VirtualKeyFromKey(key));
        if (!b.IsValid) { Text = Loc.T("hotkey.invalid"); return; }
        if (IsReserved(b)) { Text = Loc.T("hotkey.reserved"); return; }
        Set(b);
    }

    /// <summary>
    /// A global hotkey takes the key combination away from every program. Ctrl+C, Shift+A and the like would break normal
    /// typing everywhere, and Alt+F4 would stop closing windows, so those are refused. F-keys and media keys are fine alone.
    /// </summary>
    private static bool IsReserved(HotkeyBinding b)
    {
        bool fkey = b.Vk >= 0x70 && b.Vk <= 0x87, media = b.Vk >= 0xB0 && b.Vk <= 0xB3;
        if (b.Vk == 0x73 && b.Modifiers == HotkeyBinding.Alt) return true;                 // Alt+F4
        return !fkey && !media && (b.Modifiers & (HotkeyBinding.Alt | HotkeyBinding.Win)) == 0;
    }

    private void Set(HotkeyBinding? b)
    {
        _value = b; Show();
        HotkeyChanged?.Invoke(b);
        Keyboard.ClearFocus();
    }
}
