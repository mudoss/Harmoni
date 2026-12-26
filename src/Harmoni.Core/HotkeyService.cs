using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace Harmoni.Core;

public interface IHotkeyRegistrar
{
    event Action<int>? Pressed;
    bool Register(int id, HotkeyBinding binding);
    void UnregisterAll();
    void ReregisterAll();
    int RetryFailed();                                   // returns how many are now registered
    IReadOnlyDictionary<int, int> Failures { get; }      // id -> Win32 error (1409 = already used by another program)
}

/// <summary>
/// Global hotkeys via RegisterHotKey on a hidden top-level window (works while the main window is closed).
/// The same window sees resume-from-sleep and session-unlock so hotkeys can be re-registered afterwards.
/// Must be created on a thread that pumps messages (the UI thread).
/// </summary>
public sealed class HotkeyService : IHotkeyRegistrar, IDisposable
{
    private const uint WM_HOTKEY = 0x0312, WM_POWERBROADCAST = 0x0218, WM_WTSSESSION_CHANGE = 0x02B1;
    private const int PBT_APMRESUMESUSPEND = 0x7, PBT_APMRESUMEAUTOMATIC = 0x12, WTS_SESSION_UNLOCK = 0x8;
    private const uint MOD_NOREPEAT = 0x4000;

    private delegate IntPtr WndProcFn(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize, style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string? lpszMenuName; public string lpszClassName; public IntPtr hIconSm;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassExW(ref WNDCLASSEX c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);
    [DllImport("wtsapi32.dll")] private static extern bool WTSRegisterSessionNotification(IntPtr h, int flags);
    [DllImport("wtsapi32.dll")] private static extern bool WTSUnRegisterSessionNotification(IntPtr h);

    private readonly WndProcFn _proc;           // kept alive for the lifetime of the window
    private IntPtr _hwnd;
    private readonly Dictionary<int, HotkeyBinding> _wanted = new();
    private readonly HashSet<int> _active = new();
    private readonly Dictionary<int, int> _failures = new();

    public event Action<int>? Pressed;
    public event Action? Resumed;
    public event Action? SessionUnlocked;
    public IReadOnlyDictionary<int, int> Failures => _failures;

    public HotkeyService()
    {
        _proc = WndProc;
        var cls = "HarmoniMessageWindow_" + Environment.ProcessId;
        var wc = new WNDCLASSEX { cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(), lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc), hInstance = GetModuleHandleW(null), lpszClassName = cls };
        if (RegisterClassExW(ref wc) == 0) throw new InvalidOperationException("RegisterClassEx failed: " + Marshal.GetLastWin32Error());
        // A plain hidden top-level window (not message-only) so it receives broadcast messages such as WM_POWERBROADCAST.
        _hwnd = CreateWindowExW(0x80 /*WS_EX_TOOLWINDOW*/, cls, "Harmoni", 0x80000000 /*WS_POPUP*/, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero) throw new InvalidOperationException("CreateWindowEx failed: " + Marshal.GetLastWin32Error());
        WTSRegisterSessionNotification(_hwnd, 0);
    }

    private IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (msg == WM_HOTKEY) { Pressed?.Invoke((int)wParam); return IntPtr.Zero; }
            if (msg == WM_POWERBROADCAST && ((int)wParam == PBT_APMRESUMEAUTOMATIC || (int)wParam == PBT_APMRESUMESUSPEND)) Resumed?.Invoke();
            else if (msg == WM_WTSSESSION_CHANGE && (int)wParam == WTS_SESSION_UNLOCK) SessionUnlocked?.Invoke();
        }
        catch (Exception e) { Log.Error("Hotkey window handler", e); }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    public bool Register(int id, HotkeyBinding b)
    {
        _wanted[id] = b;
        return TryRegister(id, b);
    }

    private bool TryRegister(int id, HotkeyBinding b)
    {
        if (_active.Contains(id)) { UnregisterHotKey(_hwnd, id); _active.Remove(id); }
        if (RegisterHotKey(_hwnd, id, b.Modifiers | MOD_NOREPEAT, b.Vk)) { _active.Add(id); _failures.Remove(id); return true; }
        int err = Marshal.GetLastWin32Error(); _failures[id] = err;
        Log.Warn($"Hotkey {b} (id {id}) could not be registered, Win32 error {err}" + (err == 1409 ? " (already used by another program)" : ""));
        return false;
    }

    public void UnregisterAll()
    {
        foreach (var id in _active.ToList()) UnregisterHotKey(_hwnd, id);
        _active.Clear(); _wanted.Clear(); _failures.Clear();
    }

    /// <summary>Drops and re-creates every registration (used after sleep/resume or unlock, when Windows may have lost them).</summary>
    public void ReregisterAll()
    {
        foreach (var kv in _wanted.ToList()) TryRegister(kv.Key, kv.Value);
    }

    public int RetryFailed()
    {
        int ok = 0;
        foreach (var id in _failures.Keys.ToList()) if (_wanted.TryGetValue(id, out var b) && TryRegister(id, b)) ok++;
        return ok;
    }

    public void Dispose()
    {
        if (_hwnd == IntPtr.Zero) return;
        foreach (var id in _active) UnregisterHotKey(_hwnd, id);
        _active.Clear();
        try { WTSUnRegisterSessionNotification(_hwnd); } catch { }
        DestroyWindow(_hwnd); _hwnd = IntPtr.Zero;
    }
}
