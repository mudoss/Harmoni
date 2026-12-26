using System;
using System.Globalization;
using Microsoft.Win32;

namespace Harmoni.Core;

public static class StartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public static bool IsEnabled()
    {
        try { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue("Harmoni") is string; } catch { return false; }
    }
    public static bool Set(bool enabled, string exePath)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled) k.SetValue("Harmoni", $"\"{exePath}\" --background"); else k.DeleteValue("Harmoni", false);
            return true;
        }
        catch (Exception e) { Log.Error("Startup registration", e); return false; }
    }
}

public static class SystemInfo
{
    public static bool IsWindows11 => Environment.OSVersion.Version.Build >= 22000;

    /// <summary>true = apps should use dark mode.</summary>
    public static bool SystemUsesDarkApps()
    {
        try { using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"); return k?.GetValue("AppsUseLightTheme") is int v && v == 0; }
        catch { return false; }
    }

    /// <summary>Windows accent colour as (R,G,B); falls back to the Windows blue.</summary>
    public static (byte r, byte g, byte b) AccentColor()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            if (k?.GetValue("AccentColor") is int abgr) return ((byte)(abgr & 0xFF), (byte)((abgr >> 8) & 0xFF), (byte)((abgr >> 16) & 0xFF));
            if (k?.GetValue("ColorizationColor") is int argb) return ((byte)((argb >> 16) & 0xFF), (byte)((argb >> 8) & 0xFF), (byte)(argb & 0xFF));
        }
        catch { }
        return (0, 120, 212);
    }

    public static string DetectLanguage() =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("tr", StringComparison.OrdinalIgnoreCase) ? "tr" : "en";
}
