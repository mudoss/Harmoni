using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using Harmoni.Core.Interop;

namespace Harmoni.Core;

/// <summary>
/// Per-application playback/recording device routing ("App volume and device preferences").
/// Windows has no public API for this; it uses the same undocumented AudioPolicyConfig factory other audio tools use.
/// If this Windows build is not recognised, <see cref="Supported"/> is false and nothing is attempted.
/// </summary>
public sealed class AppRouting : IDisposable
{
    private static readonly string[] KnownIids =
    {
        "2a59116d-6c4f-45e0-a74f-707e3fef9258",   // Windows 10 (pre 21H2)
        "ab3d4648-e242-459f-b02f-541c70306324",   // Windows 10 21H2+ / Windows 11
        "32aa8e18-6496-4e24-9f94-b800e7eccc45",   // Windows 10 1803
    };
    private const int SlotSet = 25, SlotGet = 26, SlotClearAll = 27;
    private const string MmdevApiToken = @"\\?\SWD#MMDEVAPI#";
    private const string RenderSuffix = "#{e6327cad-dcec-4949-ae8a-991e976a79d2}";
    private const string CaptureSuffix = "#{2eef81be-33fa-4800-9670-1cd474972c3f}";

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int QueryInterfaceFn(IntPtr self, IntPtr iid, out IntPtr obj);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetIidsFn(IntPtr self, out uint count, out IntPtr iids);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SetPersistedFn(IntPtr self, uint pid, int flow, int role, IntPtr hstring);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int ClearAllFn(IntPtr self);

    private IntPtr _obj;
    public bool Supported { get; private set; }
    public string? UnsupportedReason { get; private set; }

    public AppRouting()
    {
        try { Init(); Supported = true; }
        catch (Exception e) { UnsupportedReason = e.Message; Log.Warn("Per-app routing unavailable: " + e.Message); }
    }

    private static T Fn<T>(IntPtr obj, int slot) where T : Delegate
    {
        var vtbl = Marshal.ReadIntPtr(obj);
        return Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(vtbl, slot * IntPtr.Size));
    }

    private void Init()
    {
        if (!OperatingSystem.IsWindows() || Environment.OSVersion.Version.Build < 17134) throw new NotSupportedException("requires Windows 10 version 1803 or newer");
        int hr = NativeMethods.WindowsCreateString("Windows.Media.Internal.AudioPolicyConfig", "Windows.Media.Internal.AudioPolicyConfig".Length, out var cls);
        if (hr != 0) throw new InvalidOperationException($"WindowsCreateString 0x{hr:X8}");
        IntPtr factory;
        try { hr = NativeMethods.AudioSesGetActivationFactory(cls, out factory); }
        finally { NativeMethods.WindowsDeleteString(cls); }
        if (hr != 0 || factory == IntPtr.Zero) throw new InvalidOperationException($"audio policy factory unavailable (0x{hr:X8})");

        hr = Fn<GetIidsFn>(factory, 3).Invoke(factory, out uint count, out IntPtr iids);   // IInspectable::GetIids
        if (hr != 0 || count == 0) throw new InvalidOperationException($"GetIids failed (0x{hr:X8})");
        IntPtr lastIid = iids + 16 * (int)(count - 1);
        var guid = Marshal.PtrToStructure<Guid>(lastIid);
        if (!KnownIids.Contains(guid.ToString("D").ToLowerInvariant()))
            throw new NotSupportedException($"this Windows build uses an unrecognised policy interface ({guid})");
        hr = Fn<QueryInterfaceFn>(factory, 0).Invoke(factory, lastIid, out _obj);
        if (hr != 0 || _obj == IntPtr.Zero) throw new InvalidOperationException($"QueryInterface failed (0x{hr:X8})");
    }

    private static string FullId(string id, bool capture) => MmdevApiToken + id + (capture ? CaptureSuffix : RenderSuffix);

    /// <summary>Route one process to a device for all roles. deviceId == null clears the override.</summary>
    public bool Set(uint processId, bool capture, string? deviceId)
    {
        if (!Supported) return false;
        IntPtr h = IntPtr.Zero;
        try
        {
            if (deviceId != null) { int c = NativeMethods.WindowsCreateString(FullId(deviceId, capture), FullId(deviceId, capture).Length, out h); if (c != 0) return false; }
            var fn = Fn<SetPersistedFn>(_obj, SlotSet);
            bool any = false;
            foreach (int role in new[] { 0, 1, 2 })
                if (fn(_obj, processId, capture ? 1 : 0, role, h) == 0) any = true;
            return any;
        }
        catch (Exception e) { Log.Error("App routing Set", e); return false; }
        finally { if (h != IntPtr.Zero) NativeMethods.WindowsDeleteString(h); }
    }

    public bool ClearAll()
    {
        if (!Supported) return false;
        try { return Fn<ClearAllFn>(_obj, SlotClearAll)(_obj) == 0; } catch (Exception e) { Log.Error("App routing ClearAll", e); return false; }
    }

    /// <summary>Process names (without .exe) that currently have a window: what a person would recognise as "an app".</summary>
    public static List<string> ListCandidateApps()
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            try { if (p.MainWindowHandle != IntPtr.Zero && !string.IsNullOrEmpty(p.MainWindowTitle)) names.Add(p.ProcessName); } catch { }
            finally { p.Dispose(); }
        }
        return names.ToList();
    }

    public int Apply(IEnumerable<AppRoute> routes)
    {
        if (!Supported) return 0;
        int n = 0;
        foreach (var r in routes)
            foreach (var p in Process.GetProcessesByName(r.Process))
            {
                try
                {
                    if (r.PlaybackDeviceId != null && Set((uint)p.Id, false, r.PlaybackDeviceId)) n++;
                    if (r.RecordingDeviceId != null && Set((uint)p.Id, true, r.RecordingDeviceId)) n++;
                }
                finally { p.Dispose(); }
            }
        return n;
    }

    public void Dispose() { if (_obj != IntPtr.Zero) { try { Marshal.Release(_obj); } catch { } _obj = IntPtr.Zero; } }
}
