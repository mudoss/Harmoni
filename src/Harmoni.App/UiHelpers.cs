using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using Harmoni.Core;

namespace Harmoni.App;

/// <summary>XAML: Text="{l:T key}" binds to the localized string and updates when the language changes.</summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TExtension : MarkupExtension
{
    public string Key { get; set; } = "";
    public TExtension() { }
    public TExtension(string key) { Key = key; }
    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var b = new Binding("[" + Key + "]") { Source = Loc.Instance, Mode = BindingMode.OneWay };
        return b.ProvideValue(serviceProvider);
    }
}

public interface IPage { void Reload(); }

public static class ThemeManager
{
    private static Color Mix(Color a, Color b, double t) =>
        Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
    private static double Lum(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;
    private static void Set(string key, Color c) { var b = new SolidColorBrush(c); b.Freeze(); Application.Current.Resources[key] = b; }

    public static bool IsDark { get; private set; }
    public static bool IsRounded { get; private set; }     // Windows 11 style

    public static void Apply(AppSettings s)
    {
        bool dark = s.Theme == "dark" || (s.Theme == "system" && SystemInfo.SystemUsesDarkApps());
        IsDark = dark;
        var (r, g, b) = SystemInfo.AccentColor();
        var accent = Color.FromRgb(r, g, b);
        if (dark && Lum(accent) < 0.28) accent = Mix(accent, Colors.White, 0.38);       // keep the accent readable on dark surfaces
        if (!dark && Lum(accent) > 0.72) accent = Mix(accent, Colors.Black, 0.30);

        Color bg, surface, surface2, hover, border, text, dim, danger;
        if (dark)
        {
            bg = Color.FromRgb(0x1F, 0x1F, 0x1F); surface = Color.FromRgb(0x2B, 0x2B, 0x2B); surface2 = Color.FromRgb(0x34, 0x34, 0x34);
            hover = Color.FromRgb(0x3E, 0x3E, 0x3E); border = Color.FromRgb(0x48, 0x48, 0x48); text = Color.FromRgb(0xF2, 0xF2, 0xF2);
            dim = Color.FromRgb(0xA6, 0xA6, 0xA6); danger = Color.FromRgb(0xE5, 0x53, 0x4B);
        }
        else
        {
            bg = Color.FromRgb(0xF3, 0xF3, 0xF3); surface = Colors.White; surface2 = Color.FromRgb(0xF3, 0xF3, 0xF3);
            hover = Color.FromRgb(0xE6, 0xE6, 0xE6); border = Color.FromRgb(0xD8, 0xD8, 0xD8); text = Color.FromRgb(0x1B, 0x1B, 0x1B);
            dim = Color.FromRgb(0x66, 0x66, 0x66); danger = Color.FromRgb(0xC4, 0x2B, 0x1C);
        }
        Set("Bg", bg); Set("Surface", surface); Set("Surface2", surface2); Set("Hover", hover); Set("Border", border);
        Set("Text", text); Set("TextDim", dim); Set("Danger", danger);
        Set("Accent", accent); Set("AccentText", Lum(accent) > 0.55 ? Colors.Black : Colors.White);
        Set("AccentSoft", Mix(surface, accent, dark ? 0.30 : 0.18));

        bool win11 = s.Style == "win11" || (s.Style == "auto" && SystemInfo.IsWindows11);
        IsRounded = win11;
        Application.Current.Resources["Radius"] = new CornerRadius(win11 ? 8 : 0);
        Application.Current.Resources["RadiusSm"] = new CornerRadius(win11 ? 4 : 0);
        // sliders: thin rail + pill on the Windows 10 look, thicker rail + round knob on Windows 11
        var res = Application.Current.Resources;
        res["SliderThumbH"] = Application.Current.FindResource(win11 ? "ThumbWin11" : "ThumbPillH");
        res["SliderThumbV"] = Application.Current.FindResource(win11 ? "ThumbWin11" : "ThumbPillV");
        res["SliderTrack"] = win11 ? 4.0 : 2.0;
        res["SliderTrackRadius"] = new CornerRadius(win11 ? 2 : 0);
        Application.Current.Resources["UiFont"] = new FontFamily(win11 ? "Segoe UI Variable Text, Segoe UI" : "Segoe UI");

        foreach (Window w in Application.Current.Windows) DwmHelper.Style(w, dark, bg);
    }
}

public static class DwmHelper
{
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

    /// <summary>Dark/light title bar (and matching caption colour on Windows 11).</summary>
    public static void Style(Window w, bool dark, Color caption)
    {
        var h = new WindowInteropHelper(w).Handle; if (h == IntPtr.Zero) return;
        int on = dark ? 1 : 0;
        DwmSetWindowAttribute(h, 20, ref on, 4);   // DWMWA_USE_IMMERSIVE_DARK_MODE
        DwmSetWindowAttribute(h, 19, ref on, 4);   // same attribute id on Windows 10 before 20H1
        Corners(h, ThemeManager.IsRounded);
        if (Environment.OSVersion.Version.Build >= 22000)
        {
            int cref = caption.R | (caption.G << 8) | (caption.B << 16);
            DwmSetWindowAttribute(h, 35, ref cref, 4);   // DWMWA_CAPTION_COLOR
        }
    }

    /// <summary>Rounded or square window/menu corners (only Windows 11 honours this).</summary>
    public static void Corners(IntPtr h, bool rounded)
    {
        if (Environment.OSVersion.Version.Build < 22000) return;
        int pref = rounded ? 2 /*ROUND*/ : 1 /*DONOTROUND*/;
        DwmSetWindowAttribute(h, 33, ref pref, 4);   // DWMWA_WINDOW_CORNER_PREFERENCE
    }

    /// <summary>Makes a window click-through, non-activating and hidden from Alt+Tab (used for notifications).</summary>
    public static void MakeToolOverlay(Window w)
    {
        var h = new WindowInteropHelper(w).Handle; if (h == IntPtr.Zero) return;
        long ex = GetWindowLongPtr(h, -20).ToInt64();
        ex |= 0x08000000 /*NOACTIVATE*/ | 0x80 /*TOOLWINDOW*/ | 0x20 /*TRANSPARENT*/;
        SetWindowLongPtr(h, -20, new IntPtr(ex));
    }
}
