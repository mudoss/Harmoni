using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Harmoni.Core.Interop;

namespace Harmoni.Core;

/// <summary>Everything the engine needs from the audio system. Implemented by <see cref="AudioDeviceManager"/>; faked in tests.</summary>
public interface IAudioBackend
{
    IReadOnlyList<AudioDevice> GetDevices(bool capture);            // ACTIVE devices only (disabled / unplugged are hidden)
    string? GetDefaultId(bool capture, bool communications = false);
    bool SetDefaultPlayback(string id, string? communicationsId);
    bool SetDefaultRecording(string id);
    int? GetVolume(string id);                                      // 0..100
    bool SetVolume(string id, int percent);
    event Action? DevicesChanged;                                   // debounced; raised on a worker thread
}

public sealed class AudioDeviceManager : IAudioBackend, IDisposable
{
    private static readonly Guid IidEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    private static readonly PropertyKey PkeyFriendlyName = new() { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };
    private const uint ClsCtxAll = 0x17;

    private readonly object _gate = new();
    private IMMDeviceEnumerator? _enum;
    private readonly NotificationClient _client;
    private Timer? _debounce;
    private bool _disposed;

    public event Action? DevicesChanged;

    public AudioDeviceManager()
    {
        _client = new NotificationClient(this);
        Connect();
    }

    private IMMDeviceEnumerator Enumerator()
    {
        lock (_gate) { if (_enum == null) Connect(); return _enum!; }
    }

    private void Connect()
    {
        lock (_gate)
        {
            if (_enum != null) { try { _enum.UnregisterEndpointNotificationCallback(_client); } catch { } Marshal.ReleaseComObject(_enum); _enum = null; }
            _enum = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            int hr = _enum.RegisterEndpointNotificationCallback(_client);
            if (hr != 0) Log.Warn($"RegisterEndpointNotificationCallback failed: 0x{hr:X8}");
        }
    }

    /// <summary>Re-creates the enumerator and callback registration (used after sleep/resume).</summary>
    public void Reconnect() { try { Connect(); Log.Info("Audio enumerator reconnected"); } catch (Exception e) { Log.Error("Reconnect failed", e); } }

    internal void RaiseChangedSoon()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _debounce?.Dispose();
            _debounce = new Timer(_ => { try { DevicesChanged?.Invoke(); } catch (Exception e) { Log.Error("DevicesChanged handler", e); } }, null, 350, Timeout.Infinite);
        }
    }

    public IReadOnlyList<AudioDevice> GetDevices(bool capture)
    {
        var list = new List<AudioDevice>();
        IMMDeviceCollection? col = null;
        try
        {
            int hr = Enumerator().EnumAudioEndpoints(capture ? EDataFlow.eCapture : EDataFlow.eRender, DeviceState.Active, out col);
            if (hr != 0 || col == null) { Log.Warn($"EnumAudioEndpoints failed: 0x{hr:X8}"); return list; }
            col.GetCount(out uint n);
            for (uint i = 0; i < n; i++)
            {
                IMMDevice? d = null;
                try
                {
                    if (col.Item(i, out d) != 0 || d == null) continue;
                    d.GetId(out string id);
                    list.Add(new AudioDevice(id, FriendlyName(d, id, capture), capture));
                }
                finally { if (d != null) Marshal.ReleaseComObject(d); }
            }
        }
        catch (Exception e) { Log.Error("GetDevices", e); }
        finally { if (col != null) Marshal.ReleaseComObject(col); }
        return list.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static readonly Guid PkeyDevFmt = new("a45c254e-df1c-4efd-8020-67d146a850e0");
    private static readonly Guid PkeyIfaceFmt = new("026e516e-b814-414b-83cd-856d6fef4822");
    private readonly HashSet<string> _nameWarned = new();

    /// <summary>"Speakers" + "Realtek Audio" -> "Speakers (Realtek Audio)"; whichever part exists if only one does.</summary>
    public static string? ComposeName(string? description, string? adapter) =>
        !string.IsNullOrWhiteSpace(description) && !string.IsNullOrWhiteSpace(adapter) ? $"{description} ({adapter})"
        : !string.IsNullOrWhiteSpace(description) ? description : !string.IsNullOrWhiteSpace(adapter) ? adapter : null;

    private static string? ReadString(IPropertyStore ps, Guid fmt, uint pid)
    {
        var key = new PropertyKey { fmtid = fmt, pid = pid };
        IntPtr pv = Marshal.AllocCoTaskMem(32);           // PROPVARIANT is 24 bytes on x64; 32 leaves room
        try
        {
            for (int i = 0; i < 32; i++) Marshal.WriteByte(pv, i, 0);
            if (ps.GetValue(ref key, pv) != 0) return null;
            short vt = Marshal.ReadInt16(pv);
            IntPtr p = Marshal.ReadIntPtr(pv, 8);
            string? s = vt == 31 /*VT_LPWSTR*/ && p != IntPtr.Zero ? Marshal.PtrToStringUni(p) : null;
            NativeMethods.PropVariantClearPtr(pv);
            return string.IsNullOrWhiteSpace(s) ? null : s;
        }
        finally { Marshal.FreeCoTaskMem(pv); }
    }

    /// <summary>The name Windows shows (including names the user gave the device), with fallbacks so an id is never shown if any name exists.</summary>
    private string FriendlyName(IMMDevice d, string id, bool capture)
    {
        string? name = null;
        IPropertyStore? ps = null;
        try
        {
            if (d.OpenPropertyStore(0 /*STGM_READ*/, out ps) == 0 && ps != null)
            {
                name = ReadString(ps, PkeyDevFmt, 14)                                              // PKEY_Device_FriendlyName
                    ?? ComposeName(ReadString(ps, PkeyDevFmt, 2), ReadString(ps, PkeyIfaceFmt, 2)); // DeviceDesc (+ adapter)
            }
        }
        catch (Exception e) { Log.Error("Reading device name", e); }
        finally { if (ps != null) Marshal.ReleaseComObject(ps); }

        name ??= NameFromRegistry(id, capture);
        if (name == null && WarnOnce(id)) Log.Warn("No friendly name could be read for device " + id);
        return name ?? id;
    }

    private bool WarnOnce(string id) { lock (_nameWarned) return _nameWarned.Add(id); }   // names are read from several threads

    private static string? NameFromRegistry(string id, bool capture)
    {
        try
        {
            int dot = id.LastIndexOf('.'); if (dot < 0) return null;
            var guid = id.Substring(dot + 1);
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                $@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\{(capture ? "Capture" : "Render")}\{guid}\Properties");
            var desc = k?.GetValue("{a45c254e-df1c-4efd-8020-67d146a850e0},2") as string;
            var adapter = k?.GetValue("{b3f8fa53-0004-438e-9003-51a46e139bfc},6") as string;
            return ComposeName(desc, adapter);
        }
        catch { return null; }
    }

    public string? GetDefaultId(bool capture, bool communications = false)
    {
        IMMDevice? d = null;
        try
        {
            int hr = Enumerator().GetDefaultAudioEndpoint(capture ? EDataFlow.eCapture : EDataFlow.eRender, communications ? ERole.eCommunications : ERole.eConsole, out d);
            if (hr != 0 || d == null) return null;
            d.GetId(out string id); return id;
        }
        catch (Exception e) { Log.Error("GetDefaultId", e); return null; }
        finally { if (d != null) Marshal.ReleaseComObject(d); }
    }

    // ---- default device switching ----
    private object? _policy;
    private bool SetDefault(string id, ERole role)
    {
        try
        {
            _policy ??= new PolicyConfigClientCom();
            int hr;
            if (_policy is IPolicyConfigX x) hr = x.SetDefaultEndpoint(id, role);
            else if (_policy is IPolicyConfig p) hr = p.SetDefaultEndpoint(id, role);
            else { Log.Error("No usable policy-config interface on this Windows build"); return false; }
            if (hr != 0) { Log.Warn($"SetDefaultEndpoint({id}, {role}) failed: 0x{hr:X8}"); return false; }
            return true;
        }
        catch (Exception e)
        {
            // Some builds expose only one of the two IIDs; a failed QueryInterface surfaces as InvalidCast.
            Log.Error($"SetDefaultEndpoint({role})", e);
            try { if (_policy != null && Marshal.IsComObject(_policy)) Marshal.ReleaseComObject(_policy); } catch { }
            _policy = null; return false;
        }
    }

    public bool SetDefaultPlayback(string id, string? communicationsId)
    {
        bool ok = SetDefault(id, ERole.eConsole) & SetDefault(id, ERole.eMultimedia);
        ok &= SetDefault(string.IsNullOrEmpty(communicationsId) ? id : communicationsId!, ERole.eCommunications);
        return ok;
    }
    public bool SetDefaultRecording(string id) =>
        SetDefault(id, ERole.eConsole) & SetDefault(id, ERole.eMultimedia) & SetDefault(id, ERole.eCommunications);

    // ---- volume ----
    private T? WithVolume<T>(string id, Func<IAudioEndpointVolume, T> f)
    {
        IMMDevice? d = null; object? o = null;
        try
        {
            if (Enumerator().GetDevice(id, out d) != 0 || d == null) return default;
            var iid = IidEndpointVolume;
            if (d.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out o) != 0 || o == null) return default;
            return f((IAudioEndpointVolume)o);
        }
        catch (Exception e) { Log.Error("Endpoint volume", e); return default; }
        finally { if (o != null) Marshal.ReleaseComObject(o); if (d != null) Marshal.ReleaseComObject(d); }
    }

    public int? GetVolume(string id) =>
        WithVolume<int?>(id, v => v.GetMasterVolumeLevelScalar(out float s) == 0 ? (int)Math.Round(s * 100) : null);

    public bool SetVolume(string id, int percent) =>
        WithVolume(id, v => { var ctx = Guid.Empty; return v.SetMasterVolumeLevelScalar(Math.Clamp(percent, 0, 100) / 100f, ref ctx) == 0; });



    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true; _debounce?.Dispose();
            if (_enum != null) { try { _enum.UnregisterEndpointNotificationCallback(_client); } catch { } try { Marshal.ReleaseComObject(_enum); } catch { } _enum = null; }
        }
    }

    [ClassInterface(ClassInterfaceType.None)]
    private sealed class NotificationClient : IMMNotificationClient
    {
        private readonly AudioDeviceManager _m;
        public NotificationClient(AudioDeviceManager m) => _m = m;
        public int OnDeviceStateChanged(string id, uint s) { _m.RaiseChangedSoon(); return 0; }
        public int OnDeviceAdded(string id) { _m.RaiseChangedSoon(); return 0; }
        public int OnDeviceRemoved(string id) { _m.RaiseChangedSoon(); return 0; }
        public int OnDefaultDeviceChanged(EDataFlow f, ERole r, string? id) { _m.RaiseChangedSoon(); return 0; }
        public int OnPropertyValueChanged(string id, PropertyKey key) => 0;   // volume/format changes are polled by the UI
    }
}
