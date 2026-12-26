// HarmoniApoSetup.exe  install | uninstall | status   (requires administrator)
// Registers the Harmoni APO as the Stream Effect (SFX) of every active playback endpoint.
// Every value it changes is backed up under HKLM\SOFTWARE\Harmoni\Backup and restored on uninstall.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <aclapi.h>
#include <sddl.h>
#include <tlhelp32.h>
#include <unknwn.h>
#include <cstdarg>
#include <cwctype>
#include <algorithm>
#include <string>
#include <vector>
#include <cstdio>
#include "HarmoniIds.h"

static const wchar_t* kMMRender = L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\MMDevices\\Audio\\Render";
static const wchar_t* kBackup   = L"SOFTWARE\\Harmoni\\Backup";
static const wchar_t* kSfxClsid = L"{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},5";   // PKEY_FX_StreamEffectClsid
static const wchar_t* kGfxClsid = L"{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},2";   // PKEY_FX_PostMixEffectClsid (legacy global effect)
static const wchar_t* kLfxClsid = L"{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},1";   // PKEY_FX_PreMixEffectClsid (legacy local effect)
static const wchar_t* kMfxModes = L"{d3993a3f-99c2-4402-b5ec-a92a0367664b},6";
static const wchar_t* kEfxModes = L"{d3993a3f-99c2-4402-b5ec-a92a0367664b},7";
static const wchar_t* kMfxClsid = L"{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},6";   // PKEY_FX_ModeEffectClsid
static const wchar_t* kEfxClsid = L"{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},7";   // PKEY_FX_EndpointEffectClsid
static const wchar_t* kSfxModes = L"{d3993a3f-99c2-4402-b5ec-a92a0367664b},5";   // PKEY_SFX_ProcessingModes_Supported_For_Streaming
static const wchar_t* kDisableFx= L"{1da5d803-d492-4edd-8c23-e0c0ffee7f0e},5";   // PKEY_AudioEndpoint_Disable_SysFx
static const wchar_t* kDefaultMode = L"{C18E2F7E-933D-4965-B7D1-1EEF228D2AF3}";  // AUDIO_SIGNALPROCESSINGMODE_DEFAULT
static const REGSAM W64 = KEY_WOW64_64KEY;
typedef std::wstring S;

static int g_errors = 0;
static std::wstring ProgramDataDirFwd();
static void Log(const wchar_t* fmt, ...) {
    wchar_t buf[1024]; va_list a; va_start(a, fmt); _vsnwprintf(buf, 1023, fmt, a); va_end(a); buf[1023] = 0;
    wprintf(L"%s\n", buf); fflush(stdout);
    std::wstring p = ProgramDataDirFwd() + L"\\setup.log";
    HANDLE h = CreateFileW(p.c_str(), FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h != INVALID_HANDLE_VALUE) { std::wstring line = std::wstring(buf) + L"\r\n"; int n = WideCharToMultiByte(CP_UTF8, 0, line.c_str(), -1, nullptr, 0, nullptr, nullptr);
        std::string u(n, 0); WideCharToMultiByte(CP_UTF8, 0, line.c_str(), -1, &u[0], n, nullptr, nullptr); DWORD w; WriteFile(h, u.c_str(), (DWORD)(n - 1), &w, nullptr); CloseHandle(h); }
}
static void Fail(const wchar_t* what, LONG code) { g_errors++; Log(L"  ERROR: %s (code %ld)", what, code); }

static bool IsAdmin() {
    HANDLE t; if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &t)) return false;
    TOKEN_ELEVATION e{}; DWORD n = 0; bool r = GetTokenInformation(t, TokenElevation, &e, sizeof e, &n) && e.TokenIsElevated; CloseHandle(t); return r;
}
static void EnablePriv(const wchar_t* name) {
    HANDLE t; if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, &t)) return;
    TOKEN_PRIVILEGES tp{}; tp.PrivilegeCount = 1; tp.Privileges[0].Attributes = SE_PRIVILEGE_ENABLED;
    if (LookupPrivilegeValueW(nullptr, name, &tp.Privileges[0].Luid)) AdjustTokenPrivileges(t, FALSE, &tp, 0, nullptr, nullptr);
    CloseHandle(t);
}
// Endpoint keys are owned by TrustedInstaller/SYSTEM; give Administrators full control on one key.
static bool GrantAdmins(const S& keyPath) {
    S obj = L"MACHINE\\" + keyPath; PSID admins = nullptr;
    if (!ConvertStringSidToSidW(L"S-1-5-32-544", &admins)) return false;
    EnablePriv(L"SeTakeOwnershipPrivilege"); EnablePriv(L"SeRestorePrivilege");
    bool ok = false;
    if (SetNamedSecurityInfoW((LPWSTR)obj.c_str(), SE_REGISTRY_KEY, OWNER_SECURITY_INFORMATION, admins, nullptr, nullptr, nullptr) == ERROR_SUCCESS) {
        PACL old = nullptr; PSECURITY_DESCRIPTOR sd = nullptr;
        if (GetNamedSecurityInfoW((LPWSTR)obj.c_str(), SE_REGISTRY_KEY, DACL_SECURITY_INFORMATION, nullptr, nullptr, &old, nullptr, &sd) == ERROR_SUCCESS) {
            EXPLICIT_ACCESSW ea{}; ea.grfAccessPermissions = KEY_ALL_ACCESS; ea.grfAccessMode = GRANT_ACCESS; ea.grfInheritance = CONTAINER_INHERIT_ACE;
            ea.Trustee.TrusteeForm = TRUSTEE_IS_SID; ea.Trustee.TrusteeType = TRUSTEE_IS_GROUP; ea.Trustee.ptstrName = (LPWSTR)admins;
            PACL nacl = nullptr;
            if (SetEntriesInAclW(1, &ea, old, &nacl) == ERROR_SUCCESS) {
                ok = SetNamedSecurityInfoW((LPWSTR)obj.c_str(), SE_REGISTRY_KEY, DACL_SECURITY_INFORMATION, nullptr, nullptr, nacl, nullptr) == ERROR_SUCCESS;
                LocalFree(nacl);
            }
            LocalFree(sd);
        }
    }
    LocalFree(admins); return ok;
}

struct Val { bool present = false; DWORD type = 0; std::vector<BYTE> data; };
static Val ReadVal(const S& key, const wchar_t* name) {
    Val v; HKEY k; if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, key.c_str(), 0, KEY_READ | W64, &k)) return v;
    DWORD sz = 0; if (RegQueryValueExW(k, name, 0, &v.type, nullptr, &sz) == ERROR_SUCCESS) {
        v.data.resize(sz); if (RegQueryValueExW(k, name, 0, &v.type, v.data.data(), &sz) == ERROR_SUCCESS) v.present = true;
    }
    RegCloseKey(k); return v;
}
static bool WriteVal(const S& key, const wchar_t* name, DWORD type, const void* d, DWORD n) {
    HKEY k; if (RegCreateKeyExW(HKEY_LOCAL_MACHINE, key.c_str(), 0, nullptr, 0, KEY_WRITE | W64, nullptr, &k, nullptr)) return false;
    LONG r = RegSetValueExW(k, name, 0, type, (const BYTE*)d, n); RegCloseKey(k); return r == ERROR_SUCCESS;
}
static bool WriteSz(const S& key, const wchar_t* name, const S& v) { return WriteVal(key, name, REG_SZ, v.c_str(), (DWORD)((v.size() + 1) * 2)); }
static bool WriteDw(const S& key, const wchar_t* name, DWORD v) { return WriteVal(key, name, REG_DWORD, &v, 4); }
static void DelVal(const S& key, const wchar_t* name) { HKEY k; if (!RegOpenKeyExW(HKEY_LOCAL_MACHINE, key.c_str(), 0, KEY_WRITE | W64, &k)) { RegDeleteValueW(k, name); RegCloseKey(k); } }

// Backup of one value: Present(DWORD), Type(DWORD), Data(REG_BINARY) under backupKey\<tag>
static void BackupVal(const S& bkey, const S& tag, const Val& v) {
    S k = bkey + L"\\" + tag;
    if (ReadVal(k, L"Saved").present) return;              // never overwrite the first (original) backup
    WriteDw(k, L"Present", v.present); WriteDw(k, L"Type", v.type);
    WriteVal(k, L"Data", REG_BINARY, v.data.data(), (DWORD)v.data.size()); WriteDw(k, L"Saved", 1);
}
static void RestoreVal(const S& bkey, const S& tag, const S& target, const wchar_t* name) {
    S k = bkey + L"\\" + tag; Val saved = ReadVal(k, L"Saved"); if (!saved.present) return;
    Val p = ReadVal(k, L"Present"), t = ReadVal(k, L"Type"), d = ReadVal(k, L"Data");
    DWORD present = p.data.size() >= 4 ? *(DWORD*)p.data.data() : 0, type = t.data.size() >= 4 ? *(DWORD*)t.data.data() : REG_SZ;
    if (present) WriteVal(target, name, type, d.data.data(), (DWORD)d.data.size()); else DelVal(target, name);
}

static S ValText(const Val& v) {
    if (!v.present) return L"(none)";
    if (v.type == REG_SZ && v.data.size() >= 2) return S((const wchar_t*)v.data.data());
    if (v.type == REG_MULTI_SZ) { S out; const wchar_t* p = (const wchar_t*)v.data.data(); const wchar_t* end = p + v.data.size() / 2;
        while (p < end && *p) { if (!out.empty()) out += L","; out += p; p += wcslen(p) + 1; } return out.empty() ? L"(empty)" : out; }
    if (v.type == REG_DWORD && v.data.size() >= 4) return std::to_wstring(*(DWORD*)v.data.data());
    return L"(other)";
}
// The existing list of processing modes plus the default mode, as a REG_MULTI_SZ buffer.
// A driver that only lists special modes would otherwise never ask Harmoni's processor to handle normal playback.
static std::vector<wchar_t> ModesWithDefault(const Val& old) {
    std::vector<S> modes;
    if (old.present && old.type == REG_MULTI_SZ) { const wchar_t* p = (const wchar_t*)old.data.data(); const wchar_t* end = p + old.data.size() / 2; while (p < end && *p) { modes.push_back(p); p += wcslen(p) + 1; } }
    bool hasDefault = false; for (auto& m : modes) if (_wcsicmp(m.c_str(), kDefaultMode) == 0) hasDefault = true;
    if (!hasDefault) modes.push_back(kDefaultMode);
    std::vector<wchar_t> buf; for (auto& m : modes) { buf.insert(buf.end(), m.begin(), m.end()); buf.push_back(L'\0'); } buf.push_back(L'\0');
    return buf;
}

static std::vector<S> ActiveRenderEndpoints() {
    std::vector<S> ids; HKEY k; if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, kMMRender, 0, KEY_READ | W64, &k)) return ids;
    wchar_t name[128]; for (DWORD i = 0, n = 128; RegEnumKeyExW(k, i, name, &n, 0, 0, 0, 0) == ERROR_SUCCESS; i++, n = 128) {
        Val st = ReadVal(S(kMMRender) + L"\\" + name, L"DeviceState");
        if (st.present && st.type == REG_DWORD && *(DWORD*)st.data.data() == 1 /*DEVICE_STATE_ACTIVE*/) ids.push_back(name);
    }
    RegCloseKey(k); return ids;
}
static void RunHidden(const wchar_t* cmdline, DWORD waitMs) {
    std::wstring c = cmdline; STARTUPINFOW si{sizeof si}; si.dwFlags = STARTF_USESHOWWINDOW; si.wShowWindow = SW_HIDE; PROCESS_INFORMATION pi{};
    if (CreateProcessW(nullptr, &c[0], nullptr, nullptr, FALSE, CREATE_NO_WINDOW, nullptr, nullptr, &si, &pi)) { WaitForSingleObject(pi.hProcess, waitMs); CloseHandle(pi.hProcess); CloseHandle(pi.hThread); }
    else Fail(L"cannot start helper process", GetLastError());
}
static void StopAudio()  { Log(L"Stopping Windows Audio service..."); RunHidden(L"cmd.exe /c net stop audiosrv /y", 30000); }
static void StartAudio() { Log(L"Starting Windows Audio service..."); RunHidden(L"cmd.exe /c net start audiosrv", 30000); }
static S InstalledDllPath() { wchar_t pf[MAX_PATH]; DWORD n = GetEnvironmentVariableW(L"ProgramW6432", pf, MAX_PATH); if (!n || n >= MAX_PATH) n = GetEnvironmentVariableW(L"ProgramFiles", pf, MAX_PATH); return S(pf) + L"\\Harmoni\\HarmoniApo.dll"; }
static bool SamePath(const S& a, const S& b) { return _wcsicmp(a.c_str(), b.c_str()) == 0; }
static void RestartAudio() {
    Log(L"Restarting Windows Audio service...");
    wchar_t cmd[] = L"cmd.exe /c net stop audiosrv /y & net start audiosrv";
    STARTUPINFOW si{sizeof si}; si.dwFlags = STARTF_USESHOWWINDOW; si.wShowWindow = SW_HIDE; PROCESS_INFORMATION pi{};
    if (CreateProcessW(nullptr, cmd, nullptr, nullptr, FALSE, CREATE_NO_WINDOW, nullptr, nullptr, &si, &pi)) { WaitForSingleObject(pi.hProcess, 45000); CloseHandle(pi.hProcess); CloseHandle(pi.hThread); }
    else Fail(L"could not restart audiosrv", GetLastError());
}
static S ProgramDataDirFwd() { wchar_t b[MAX_PATH]; DWORD n = GetEnvironmentVariableW(L"ProgramData", b, MAX_PATH); S d = (n && n < MAX_PATH ? S(b) : S(L"C:\\ProgramData")) + L"\\" HARMONI_PARAMS_DIR; CreateDirectoryW(d.c_str(), nullptr); return d; }
static S ProgramDataDir() { wchar_t b[MAX_PATH]; DWORD n = GetEnvironmentVariableW(L"ProgramData", b, MAX_PATH); return (n && n < MAX_PATH ? S(b) : S(L"C:\\ProgramData")) + L"\\" HARMONI_PARAMS_DIR; }
static bool PrepareParamsDir() {
    S d = ProgramDataDir(); CreateDirectoryW(d.c_str(), nullptr);
    // Admins/SYSTEM full; Users read+write (app writes params.bin); LocalService read (audiodg runs as LocalService).
    PSECURITY_DESCRIPTOR sd = nullptr;
    if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(L"D:PAI(A;OICI;FA;;;BA)(A;OICI;FA;;;SY)(A;OICI;0x1301bf;;;BU)(A;OICI;FR;;;LS)(A;OICI;FR;;;WD)(A;OICI;FR;;;RC)(A;OICI;FR;;;AC)", SDDL_REVISION_1, &sd, nullptr)) return false;
    BOOL present, def; PACL dacl; GetSecurityDescriptorDacl(sd, &present, &dacl, &def);
    DWORD r = SetNamedSecurityInfoW((LPWSTR)d.c_str(), SE_FILE_OBJECT, DACL_SECURITY_INFORMATION | PROTECTED_DACL_SECURITY_INFORMATION, nullptr, nullptr, dacl, nullptr);
    LocalFree(sd); return r == ERROR_SUCCESS;
}
static S DllPath(int argc, wchar_t** argv) {
    for (int i = 2; i + 1 < argc; i++) if (!_wcsicmp(argv[i], L"--dll")) return argv[i + 1];
    wchar_t me[MAX_PATH]; GetModuleFileNameW(nullptr, me, MAX_PATH); S s = me; return s.substr(0, s.find_last_of(L'\\') + 1) + L"HarmoniApo.dll";
}
static bool CallDll(const S& dll, const char* fn) {
    HMODULE m = LoadLibraryW(dll.c_str()); if (!m) { Fail(L"cannot load HarmoniApo.dll", GetLastError()); return false; }
    typedef HRESULT(WINAPI* F)(); F f = (F)GetProcAddress(m, fn); HRESULT hr = f ? f() : E_FAIL; FreeLibrary(m);
    if (FAILED(hr)) { Fail(L"DLL (un)registration failed", hr); return false; } return true;
}

static bool g_useGfx = false;   // --slot gfx: register as the legacy global (post-mix) effect instead of the stream effect
static bool IsOurs(const Val& v) { return v.present && v.type == REG_SZ && S((const wchar_t*)v.data.data()) == HARMONI_APO_CLSID_STR; }

static int Install(const S& srcDll) {
    if (GetFileAttributesW(srcDll.c_str()) == INVALID_FILE_ATTRIBUTES) { Fail(L"HarmoniApo.dll not found", ERROR_FILE_NOT_FOUND); return 2; }
    S dll = InstalledDllPath();
    if (!SamePath(srcDll, dll)) {
        Log(L"[0/5] Copy processor to %s", dll.c_str());
        S dir = dll.substr(0, dll.find_last_of(L'\\')); CreateDirectoryW(dir.c_str(), nullptr);
        if (GetFileAttributesW(dll.c_str()) != INVALID_FILE_ATTRIBUTES) StopAudio();   // old copy may be loaded by the audio engine
        if (!CopyFileW(srcDll.c_str(), dll.c_str(), FALSE)) { Fail(L"cannot copy HarmoniApo.dll to Program Files", GetLastError()); return 2; }
    }
    Log(L"[1/5] Parameter folder");  if (!PrepareParamsDir()) Fail(L"cannot prepare %ProgramData%\\Harmoni", GetLastError());
    Log(L"[2/5] Audio engine protection (DisableProtectedAudioDG)");
    S audio = L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Audio";
    BackupVal(S(kBackup) + L"\\System", L"DisableProtectedAudioDG", ReadVal(audio, L"DisableProtectedAudioDG"));
    if (!WriteDw(audio, L"DisableProtectedAudioDG", 1)) Fail(L"cannot set DisableProtectedAudioDG", GetLastError());
    Log(L"[3/5] Register APO"); CallDll(dll, "DllRegisterServer");
    Log(L"[4/5] Attach to playback devices");
    int n = 0;
    for (const S& id : ActiveRenderEndpoints()) {
        S ep = S(kMMRender) + L"\\" + id, fx = ep + L"\\FxProperties", bk = S(kBackup) + L"\\Endpoints\\" + id;
        GrantAdmins(ep); { HKEY k; if (!RegCreateKeyExW(HKEY_LOCAL_MACHINE, fx.c_str(), 0, 0, 0, KEY_WRITE | W64, 0, &k, 0)) RegCloseKey(k); }
        if (!GrantAdmins(fx)) { Fail((L"no permission for endpoint " + id).c_str(), GetLastError()); continue; }
        BackupVal(bk, L"sfx", ReadVal(fx, kSfxClsid)); BackupVal(bk, L"modes", ReadVal(fx, kSfxModes)); BackupVal(bk, L"disable", ReadVal(fx, kDisableFx)); BackupVal(bk, L"gfx", ReadVal(fx, kGfxClsid));
        Val old = ReadVal(fx, kSfxClsid), oldMfx = ReadVal(fx, kMfxClsid), oldEfx = ReadVal(fx, kEfxClsid), oldModes = ReadVal(fx, kSfxModes);
        Log(L"  %s: stream-effect=%s mode-effect=%s endpoint-effect=%s modes=%s", id.c_str(), ValText(old).c_str(), ValText(oldMfx).c_str(), ValText(oldEfx).c_str(), ValText(oldModes).c_str());
        if (old.present && old.type == REG_SZ && S((wchar_t*)old.data.data()) != HARMONI_APO_CLSID_STR) Log(L"    note: replacing the existing stream effect (backed up)");
        Log(L"    legacy global effect (GFX)=%s, method=%s", ValText(ReadVal(fx, kGfxClsid)).c_str(), g_useGfx ? L"GFX" : L"stream effect (SFX)");
        bool ok = true;
        if (!g_useGfx) {
            ok = WriteSz(fx, kSfxClsid, HARMONI_APO_CLSID_STR);
            { std::vector<wchar_t> modes = ModesWithDefault(oldModes); ok = WriteVal(fx, kSfxModes, REG_MULTI_SZ, modes.data(), (DWORD)(modes.size() * 2)) && ok; }
            if (IsOurs(ReadVal(fx, kGfxClsid))) RestoreVal(bk, L"gfx", fx, kGfxClsid);          // never process twice
        } else {
            ok = WriteSz(fx, kGfxClsid, HARMONI_APO_CLSID_STR);
            if (IsOurs(old)) { RestoreVal(bk, L"sfx", fx, kSfxClsid); RestoreVal(bk, L"modes", fx, kSfxModes); }   // give the stream-effect slot back
        }
        ok = WriteDw(fx, kDisableFx, 0) && ok;
        if (ok) n++; else Fail((L"cannot write endpoint " + id).c_str(), GetLastError());
    }
    Log(L"  attached to %d playback device(s)", n);
    Log(L"[5/5] Apply"); RestartAudio();
    Log(g_errors ? L"Finished WITH ERRORS." : L"Done."); return g_errors ? 1 : 0;
}
static int Uninstall(const S& dll) {
    Log(L"[1/3] Restore playback devices");
    HKEY k; S eps = S(kBackup) + L"\\Endpoints";
    if (!RegOpenKeyExW(HKEY_LOCAL_MACHINE, eps.c_str(), 0, KEY_READ | W64, &k)) {
        wchar_t name[128]; for (DWORD i = 0, n = 128; RegEnumKeyExW(k, i, name, &n, 0, 0, 0, 0) == ERROR_SUCCESS; i++, n = 128) {
            S fx = S(kMMRender) + L"\\" + name + L"\\FxProperties", bk = eps + L"\\" + name;
            GrantAdmins(fx);
            RestoreVal(bk, L"sfx", fx, kSfxClsid); RestoreVal(bk, L"modes", fx, kSfxModes); RestoreVal(bk, L"disable", fx, kDisableFx); RestoreVal(bk, L"gfx", fx, kGfxClsid);
        }
        RegCloseKey(k);
    }
    Log(L"[2/3] Audio engine protection"); RestoreVal(S(kBackup) + L"\\System", L"DisableProtectedAudioDG", L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Audio", L"DisableProtectedAudioDG");
    Log(L"[3/3] Unregister APO"); if (GetFileAttributesW(dll.c_str()) != INVALID_FILE_ATTRIBUTES) CallDll(dll, "DllUnregisterServer");
    else { RegDeleteTreeW(HKEY_LOCAL_MACHINE, (L"SOFTWARE\\Classes\\CLSID\\" + S(HARMONI_APO_CLSID_STR)).c_str()); RegDeleteTreeW(HKEY_LOCAL_MACHINE, (L"SOFTWARE\\Classes\\AudioEngine\\AudioProcessingObjects\\" + S(HARMONI_APO_CLSID_STR)).c_str()); }
    RegDeleteTreeW(HKEY_LOCAL_MACHINE, kBackup);
    StopAudio();
    { S inst = InstalledDllPath(); if (GetFileAttributesW(inst.c_str()) != INVALID_FILE_ATTRIBUTES && !DeleteFileW(inst.c_str())) Log(L"  note: could not delete %s (will be removed on next reboot)", inst.c_str()), MoveFileExW(inst.c_str(), nullptr, MOVEFILE_DELAY_UNTIL_REBOOT);
      S dir = inst.substr(0, inst.find_last_of(L'\\')); RemoveDirectoryW(dir.c_str()); }
    StartAudio();
    Log(g_errors ? L"Finished WITH ERRORS." : L"Done. Harmoni's audio processor is removed."); return g_errors ? 1 : 0;
}

// ---------- deep check: is Harmoni's processor really loaded inside the Windows audio engine? ----------
static std::wstring g_probe;
static void PLog(const wchar_t* fmt, ...) {
    wchar_t buf[1100]; va_list a; va_start(a, fmt); _vsnwprintf(buf, 1099, fmt, a); va_end(a); buf[1099] = 0;
    g_probe += buf; g_probe += L"\r\n"; Log(L"%s", buf);
}
static void WriteProbeFile() {
    S p = ProgramDataDirFwd() + L"\\probe.txt";
    HANDLE h = CreateFileW(p.c_str(), GENERIC_WRITE, FILE_SHARE_READ, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) return;
    int n = WideCharToMultiByte(CP_UTF8, 0, g_probe.c_str(), (int)g_probe.size(), nullptr, 0, nullptr, nullptr);
    std::string u(n, 0); WideCharToMultiByte(CP_UTF8, 0, g_probe.c_str(), (int)g_probe.size(), &u[0], n, nullptr, nullptr);
    DWORD w; WriteFile(h, u.data(), (DWORD)u.size(), &w, nullptr); CloseHandle(h);
}
static S Lower(const wchar_t* t) { S r = t; std::transform(r.begin(), r.end(), r.begin(), [](wchar_t c) { return (wchar_t)towlower(c); }); return r; }

static int Probe() {
    EnablePriv(L"SeDebugPrivilege");
    PLog(L"== Harmoni deep check ==");
    // 1. can the registered COM server be loaded and instantiated at all?
    Val reg = ReadVal(L"SOFTWARE\\Classes\\CLSID\\" + S(HARMONI_APO_CLSID_STR) + L"\\InprocServer32", nullptr);
    S path = (reg.present && reg.type == REG_SZ) ? S((const wchar_t*)reg.data.data()) : S();
    PLog(L"registered DLL: %s", path.empty() ? L"(none)" : path.c_str());
    if (path.empty()) PLog(L"COM=fail:processor is not registered");
    else if (GetFileAttributesW(path.c_str()) == INVALID_FILE_ATTRIBUTES) PLog(L"COM=fail:registered file is missing");
    else {
        HMODULE m = LoadLibraryExW(path.c_str(), nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
        if (!m) PLog(L"COM=fail:LoadLibrary error %lu", GetLastError());
        else {
            typedef HRESULT(WINAPI* GCO)(REFCLSID, REFIID, void**);
            GCO gco = (GCO)GetProcAddress(m, "DllGetClassObject");
            CLSID clsid{}; CLSIDFromString(HARMONI_APO_CLSID_STR, &clsid);
            IClassFactory* cf = nullptr; HRESULT hr = gco ? gco(clsid, __uuidof(IClassFactory), (void**)&cf) : E_FAIL;
            if (FAILED(hr) || !cf) PLog(L"COM=fail:DllGetClassObject 0x%08lX", (unsigned long)hr);
            else {
                IUnknown* u = nullptr; hr = cf->CreateInstance(nullptr, __uuidof(IUnknown), (void**)&u);
                if (FAILED(hr) || !u) PLog(L"COM=fail:CreateInstance 0x%08lX", (unsigned long)hr);
                else { PLog(L"COM=ok"); u->Release(); }
                cf->Release();
            }
        }
    }
    // 2. what do the playback endpoints register?
    Val prot = ReadVal(L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Audio", L"DisableProtectedAudioDG");
    PLog(L"DisableProtectedAudioDG=%s", ValText(prot).c_str());
    for (const S& id : ActiveRenderEndpoints()) {
        S fx = S(kMMRender) + L"\\" + id + L"\\FxProperties";
        PLog(L"endpoint %s", id.c_str());
        PLog(L"   LFX=%s GFX=%s SFX=%s MFX=%s EFX=%s", ValText(ReadVal(fx, kLfxClsid)).c_str(), ValText(ReadVal(fx, kGfxClsid)).c_str(), ValText(ReadVal(fx, kSfxClsid)).c_str(), ValText(ReadVal(fx, kMfxClsid)).c_str(), ValText(ReadVal(fx, kEfxClsid)).c_str());
        PLog(L"   modes SFX=%s MFX=%s EFX=%s  disableSysFx=%s", ValText(ReadVal(fx, kSfxModes)).c_str(), ValText(ReadVal(fx, kMfxModes)).c_str(), ValText(ReadVal(fx, kEfxModes)).c_str(), ValText(ReadVal(fx, kDisableFx)).c_str());
    }
    // 3. what is actually loaded in the audio engine process right now?
    std::vector<DWORD> pids;
    { HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0); PROCESSENTRY32W pe{}; pe.dwSize = sizeof pe;
      if (snap != INVALID_HANDLE_VALUE) { if (Process32FirstW(snap, &pe)) do { if (!_wcsicmp(pe.szExeFile, L"audiodg.exe")) pids.push_back(pe.th32ProcessID); } while (Process32NextW(snap, &pe)); CloseHandle(snap); } }
    const wchar_t* result = L"noaudiodg";
    if (pids.empty()) PLog(L"audiodg.exe is not running (no audio is playing)");
    for (DWORD pid : pids) {
        HANDLE ms = CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, pid);
        if (ms == INVALID_HANDLE_VALUE) { PLog(L"audiodg pid %lu: cannot list modules (Windows error %lu)", pid, GetLastError()); result = L"protected"; continue; }
        MODULEENTRY32W me{}; me.dwSize = sizeof me; int total = 0; bool found = false;
        if (Module32FirstW(ms, &me)) do {
            total++; S low = Lower(me.szExePath);
            if (!_wcsicmp(me.szModule, L"HarmoniApo.dll")) found = true;
            bool system = low.find(L"\\windows\\system32\\") != S::npos || low.find(L"\\windows\\syswow64\\") != S::npos || low.find(L"\\windows\\winsxs\\") != S::npos;
            if (!system || Lower(me.szModule).find(L"apo") != S::npos) PLog(L"   module: %s", me.szExePath);
        } while (Module32NextW(ms, &me));
        CloseHandle(ms);
        PLog(L"audiodg pid %lu: %d modules, HarmoniApo.dll %s", pid, total, found ? L"IS LOADED" : L"is NOT loaded");
        if (found) result = L"loaded"; else if (wcscmp(result, L"loaded") != 0) result = L"notloaded";
    }
    PLog(L"RESULT=%s", result);
    WriteProbeFile();
    return 0;
}

static int Status() {
    int attached = 0, total = 0; for (const S& id : ActiveRenderEndpoints()) { total++; S fxk = S(kMMRender) + L"\\" + id + L"\\FxProperties"; if (IsOurs(ReadVal(fxk, kSfxClsid)) || IsOurs(ReadVal(fxk, kGfxClsid))) attached++; }
    Val p = ReadVal(L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Audio", L"DisableProtectedAudioDG");
    Val reg = ReadVal(L"SOFTWARE\\Classes\\CLSID\\" + S(HARMONI_APO_CLSID_STR) + L"\\InprocServer32", nullptr);
    Log(L"apo_registered=%d", reg.present ? 1 : 0); Log(L"protected_audiodg_disabled=%d", (p.present && *(DWORD*)p.data.data() == 1) ? 1 : 0);
    Log(L"playback_devices=%d attached=%d", total, attached); return (reg.present && attached == total && total > 0) ? 0 : 3;
}
int wmain(int argc, wchar_t** argv) {
    if (argc < 2) { Log(L"usage: HarmoniApoSetup install|uninstall|status [--dll path]"); return 64; }
    if (!_wcsicmp(argv[1], L"status")) return Status();
    if (!IsAdmin()) { Log(L"Administrator rights are required."); return 5; }
    for (int i = 2; i + 1 < argc; i++) if (!_wcsicmp(argv[i], L"--slot") && !_wcsicmp(argv[i + 1], L"gfx")) g_useGfx = true;
    if (!_wcsicmp(argv[1], L"probe")) return Probe();
    if (!_wcsicmp(argv[1], L"install")) return Install(DllPath(argc, argv));
    if (!_wcsicmp(argv[1], L"uninstall")) return Uninstall(InstalledDllPath());
    Log(L"unknown command"); return 64;
}
