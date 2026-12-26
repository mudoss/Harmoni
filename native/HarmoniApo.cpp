// Harmoni APO: system-wide stream effect (SFX) running inside the Windows audio engine.
// Build with MSVC + Windows SDK (see build_native.bat). NOT compilable with mingw (no APO headers).
// Float32 only, in-place, 1..8 channels. Audio thread never allocates, locks, or does I/O.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <olectl.h>
#include <sddl.h>
#include <unknwn.h>
#include <mmreg.h>
#include <xmmintrin.h>
#include <audioenginebaseapo.h>
#include <atomic>
#include <new>
#include <string>
#include "HarmoniIds.h"
#include "ParamsFile.h"
#include "ApoState.h"

#ifndef SELFREG_E_CLASS
#define SELFREG_E_CLASS ((HRESULT)0x80040201L)
#endif

using namespace harmoni;

static HMODULE g_module = nullptr;
static std::atomic<long> g_objects{0}, g_locks{0};
static const GUID kSubtypeFloat = {0x00000003,0x0000,0x0010,{0x80,0x00,0x00,0xaa,0x00,0x38,0x9b,0x71}};
static const CLSID kClsid = {0x51201935,0xB82E,0x4F46,{0x90,0x85,0x60,0x26,0xCC,0xBD,0xB9,0xF2}};

static ApoState g_fallbackState;
static ApoState* g_state = &g_fallbackState;
static INIT_ONCE g_stateOnce = INIT_ONCE_STATIC_INIT;
static BOOL CALLBACK InitState(PINIT_ONCE, PVOID, PVOID*) {
    PSECURITY_DESCRIPTOR sd = nullptr; SECURITY_ATTRIBUTES sa{}; sa.nLength = sizeof sa;
    // SYSTEM/LocalService/Admins full, everyone read-only: the app (any user) can read the heartbeat but never change it.
    if (ConvertStringSecurityDescriptorToSecurityDescriptorW(L"D:(A;;GA;;;SY)(A;;GA;;;LS)(A;;GA;;;BA)(A;;GR;;;WD)", SDDL_REVISION_1, &sd, nullptr)) sa.lpSecurityDescriptor = sd;
    HANDLE h = CreateFileMappingW(INVALID_HANDLE_VALUE, &sa, PAGE_READWRITE, 0, sizeof(ApoState), HARMONI_STATE_NAME);
    if (sd) LocalFree(sd);
    if (h) { void* v = MapViewOfFile(h, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(ApoState)); if (v) g_state = (ApoState*)v; }
    InterlockedExchange(&g_state->magic, HARMONI_STATE_MAGIC); InterlockedExchange(&g_state->version, 1);
    InterlockedExchange(&g_state->pid, (LONG)GetCurrentProcessId());
    return TRUE;
}
static ApoState* St() { InitOnceExecuteOnce(&g_stateOnce, InitState, nullptr, nullptr); return g_state; }

static std::wstring ParamsPath() {
    wchar_t pd[MAX_PATH]; DWORD n = GetEnvironmentVariableW(L"ProgramData", pd, MAX_PATH);
    std::wstring base = (n && n < MAX_PATH) ? pd : L"C:\\ProgramData";
    return base + L"\\" HARMONI_PARAMS_DIR L"\\" HARMONI_PARAMS_FILE;
}

static bool AcceptableFormat(IAudioMediaType* t) {
    if (!t) return false;
    BOOL compressed = TRUE; if (FAILED(t->IsCompressedFormat(&compressed)) || compressed) return false;
    const WAVEFORMATEX* wf = t->GetAudioFormat(); if (!wf) return false;
    bool isFloat = wf->wFormatTag == WAVE_FORMAT_IEEE_FLOAT ||
        (wf->wFormatTag == WAVE_FORMAT_EXTENSIBLE && wf->cbSize >= 22 &&
         IsEqualGUID(reinterpret_cast<const WAVEFORMATEXTENSIBLE*>(wf)->SubFormat, kSubtypeFloat));
    return isFloat && wf->wBitsPerSample == 32 && wf->nChannels >= 1 && wf->nChannels <= 8;
}
static bool SameShape(IAudioMediaType* a, IAudioMediaType* b) {
    const WAVEFORMATEX *x = a->GetAudioFormat(), *y = b->GetAudioFormat();
    return x && y && x->nChannels == y->nChannels && x->nSamplesPerSec == y->nSamplesPerSec;
}

// The Windows audio engine creates APOs AGGREGATED (with an outer IUnknown), so both identities are needed.
struct INonDelegatingUnknown {
    virtual HRESULT STDMETHODCALLTYPE NdQueryInterface(REFIID riid, void** pp) = 0;
    virtual ULONG STDMETHODCALLTYPE NdAddRef() = 0;
    virtual ULONG STDMETHODCALLTYPE NdRelease() = 0;
};

class HarmoniApo final : public INonDelegatingUnknown, public IAudioProcessingObject, public IAudioProcessingObjectRT,
                         public IAudioProcessingObjectConfiguration, public IAudioSystemEffects {
public:
    explicit HarmoniApo(IUnknown* outer) {
        outer_ = outer ? outer : reinterpret_cast<IUnknown*>(static_cast<INonDelegatingUnknown*>(this));
        g_objects++; st_ = St(); InterlockedIncrement(&st_->instances); stop_ = CreateEventW(nullptr, TRUE, FALSE, nullptr); }
    // IUnknown: forwarded to the outer object when aggregated
    STDMETHODIMP QueryInterface(REFIID riid, void** pp) override { return outer_->QueryInterface(riid, pp); }
    STDMETHODIMP_(ULONG) AddRef() override { return outer_->AddRef(); }
    STDMETHODIMP_(ULONG) Release() override { return outer_->Release(); }

    // INonDelegatingUnknown: this object's own identity and lifetime
    STDMETHODIMP NdQueryInterface(REFIID riid, void** pp) override {
        if (!pp) return E_POINTER; *pp = nullptr;
        if (riid == __uuidof(IUnknown)) *pp = static_cast<INonDelegatingUnknown*>(this);
        else if (riid == __uuidof(IAudioProcessingObject)) *pp = static_cast<IAudioProcessingObject*>(this);
        else if (riid == __uuidof(IAudioProcessingObjectRT)) *pp = static_cast<IAudioProcessingObjectRT*>(this);
        else if (riid == __uuidof(IAudioProcessingObjectConfiguration)) *pp = static_cast<IAudioProcessingObjectConfiguration*>(this);
        else if (riid == __uuidof(IAudioSystemEffects)) *pp = static_cast<IAudioSystemEffects*>(this);
        else return E_NOINTERFACE;
        reinterpret_cast<IUnknown*>(*pp)->AddRef(); return S_OK;
    }
    STDMETHODIMP_(ULONG) NdAddRef() override { return ++ref_; }
    STDMETHODIMP_(ULONG) NdRelease() override { long r = --ref_; if (!r) delete this; return r; }

    // IAudioProcessingObject
    STDMETHODIMP Reset() override { return S_OK; }
    STDMETHODIMP GetLatency(HNSTIME* t) override {
        if (!t) return E_POINTER;
        *t = rate_ ? (HNSTIME)chain_.LatencySamples() * 10000000LL / (HNSTIME)rate_ : 0; return S_OK;
    }
    STDMETHODIMP GetRegistrationProperties(APO_REG_PROPERTIES** pp) override {
        if (!pp) return E_POINTER;
        auto* p = (APO_REG_PROPERTIES*)CoTaskMemAlloc(sizeof(APO_REG_PROPERTIES)); if (!p) return E_OUTOFMEMORY;
        ZeroMemory(p, sizeof *p);
        p->clsid = kClsid; p->Flags = (APO_FLAG)RegFlags();
        wcscpy_s(p->szFriendlyName, HARMONI_APO_NAME); wcscpy_s(p->szCopyrightInfo, L"Harmoni");
        p->u32MajorVersion = 1; p->u32MinorVersion = 0;
        p->u32MinInputConnections = p->u32MaxInputConnections = 1;
        p->u32MinOutputConnections = p->u32MaxOutputConnections = 1;
        p->u32MaxInstances = 0xFFFFFFFF; p->u32NumAPOInterfaces = 1;
        p->iidAPOInterfaceList[0] = __uuidof(IAudioProcessingObject);
        *pp = p; return S_OK;
    }
    STDMETHODIMP Initialize(UINT32, BYTE*) override { return S_OK; }
    STDMETHODIMP IsInputFormatSupported(IAudioMediaType* opposite, IAudioMediaType* req, IAudioMediaType** sup) override { return Negotiate(opposite, req, sup); }
    STDMETHODIMP IsOutputFormatSupported(IAudioMediaType* opposite, IAudioMediaType* req, IAudioMediaType** sup) override { return Negotiate(opposite, req, sup); }
    STDMETHODIMP GetInputChannelCount(UINT32* n) override { if (!n) return E_POINTER; *n = ch_; return S_OK; }

    // IAudioProcessingObjectConfiguration
    STDMETHODIMP LockForProcess(UINT32 nIn, APO_CONNECTION_DESCRIPTOR** in, UINT32 nOut, APO_CONNECTION_DESCRIPTOR** out) override {
        if (nIn < 1 || nOut < 1 || !in || !out || !in[0] || !in[0]->pFormat) { InterlockedIncrement(&st_->lockFailures); return E_INVALIDARG; }
        if (!AcceptableFormat(in[0]->pFormat)) { InterlockedIncrement(&st_->lockFailures); return E_INVALIDARG; }
        const WAVEFORMATEX* wf = in[0]->pFormat->GetAudioFormat();
        ch_ = wf->nChannels; rate_ = wf->nSamplesPerSec;
        chain_.Init((double)rate_, (int)ch_);
        ParamsBlob b{}; Seal(b); shared_.Write(b); seen_ = 0;      // defaults: everything off
        ReloadFile(true); { ParamsBlob p; if (shared_.TryRead(p, seen_)) { ApplyTo(p, chain_); NotePrams(p); } }
        InterlockedExchange(&st_->sampleRate, (LONG)rate_); InterlockedExchange(&st_->channels, (LONG)ch_);
        InterlockedIncrement(&st_->totalLocks); InterlockedIncrement(&st_->activeLocks);
        ResetEvent(stop_); thread_ = CreateThread(nullptr, 0, &HarmoniApo::PollThread, this, 0, nullptr);
        locked_ = true; return S_OK;
    }
    STDMETHODIMP UnlockForProcess() override {
        if (locked_) InterlockedDecrement(&st_->activeLocks);
        locked_ = false;
        if (thread_) { SetEvent(stop_); WaitForSingleObject(thread_, 3000); CloseHandle(thread_); thread_ = nullptr; }
        return S_OK;
    }

    // IAudioProcessingObjectRT (real-time thread)
    STDMETHODIMP_(void) APOProcess(UINT32 nIn, APO_CONNECTION_PROPERTY** in, UINT32 nOut, APO_CONNECTION_PROPERTY** out) override {
        if (!locked_ || nIn < 1 || nOut < 1) return;
        APO_CONNECTION_PROPERTY *i = in[0], *o = out[0];
        o->u32ValidFrameCount = i->u32ValidFrameCount; o->u32BufferFlags = i->u32BufferFlags;
        if (i->u32BufferFlags != BUFFER_VALID) return;               // silent: nothing to process
        float* src = (float*)i->pBuffer; float* dst = (float*)o->pBuffer; UINT32 n = i->u32ValidFrameCount;
        if (src != dst) memcpy(dst, src, (size_t)n * ch_ * sizeof(float));
        InterlockedIncrement(&st_->processBlocks);
        ParamsBlob p; if (shared_.TryRead(p, seen_)) { ApplyTo(p, chain_); NotePrams(p); }
        unsigned old = _mm_getcsr(); _mm_setcsr(old | 0x8040);       // flush denormals to zero
        chain_.Process(dst, (int)n);
        _mm_setcsr(old);
    }
    STDMETHODIMP_(UINT32) CalcInputFrames(UINT32 o) override { return o; }
    STDMETHODIMP_(UINT32) CalcOutputFrames(UINT32 i) override { return i; }

    void NotePrams(const ParamsBlob& p) { InterlockedIncrement(&st_->paramsApplied); InterlockedExchange(&st_->paramsSeq, (LONG)p.sequence); InterlockedExchange(&st_->paramsFlags, (LONG)p.flags); }
    static int RegFlags() { return APO_FLAG_INPLACE | APO_FLAG_SAMPLESPERFRAME_MUST_MATCH | APO_FLAG_FRAMESPERSECOND_MUST_MATCH | APO_FLAG_BITSPERSAMPLE_MUST_MATCH; }
private:
    ~HarmoniApo() { if (stop_) CloseHandle(stop_); InterlockedDecrement(&st_->instances); g_objects--; }
    static HRESULT Negotiate(IAudioMediaType* opposite, IAudioMediaType* req, IAudioMediaType** sup) {
        if (!req || !sup) return E_POINTER; *sup = nullptr;
        if (!AcceptableFormat(req)) {
            InterlockedIncrement(&St()->formatRejects);
            if (opposite && AcceptableFormat(opposite)) { *sup = opposite; opposite->AddRef(); return S_FALSE; }
            return APOERR_FORMAT_NOT_SUPPORTED;
        }
        if (opposite && !SameShape(opposite, req)) {
            if (AcceptableFormat(opposite)) { *sup = opposite; opposite->AddRef(); return S_FALSE; }
            return APOERR_FORMAT_NOT_SUPPORTED;
        }
        *sup = req; req->AddRef(); return S_OK;
    }
    void ReloadFile(bool force) {                                    // non-RT thread only
        std::wstring path = ParamsPath();
        WIN32_FILE_ATTRIBUTE_DATA a;
        if (!GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &a)) { InterlockedExchange(&st_->paramsError, (LONG)GetLastError()); return; }
        if (!force && a.ftLastWriteTime.dwLowDateTime == lastLow_ && a.ftLastWriteTime.dwHighDateTime == lastHigh_) return;
        HANDLE h = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (h == INVALID_HANDLE_VALUE) { InterlockedExchange(&st_->paramsError, (LONG)GetLastError()); return; }
        ParamsBlob b{}; DWORD got = 0; BOOL ok = ReadFile(h, &b, sizeof b, &got, nullptr); CloseHandle(h);
        if (!ok) { InterlockedExchange(&st_->paramsError, (LONG)GetLastError()); return; }
        if (got != sizeof b) { InterlockedExchange(&st_->paramsError, (LONG)0xFFFF0002); return; }
        if (!Validate(b)) { InterlockedExchange(&st_->paramsError, (LONG)0xFFFF0001); return; }   // partial/corrupt: keep previous settings
        InterlockedExchange(&st_->paramsError, 0);
        lastLow_ = a.ftLastWriteTime.dwLowDateTime; lastHigh_ = a.ftLastWriteTime.dwHighDateTime;
        shared_.Write(b);
    }
    static DWORD WINAPI PollThread(LPVOID p) {
        auto* self = (HarmoniApo*)p;
        while (WaitForSingleObject(self->stop_, 100) == WAIT_TIMEOUT) self->ReloadFile(false);
        return 0;
    }
    std::atomic<long> ref_{1};
    IUnknown* outer_ = nullptr;
    ApoState* st_ = nullptr;
    bool locked_ = false; UINT32 ch_ = 2, rate_ = 48000; Chain chain_; SharedParams shared_; uint32_t seen_ = 0;
    DWORD lastLow_ = 0, lastHigh_ = 0; HANDLE stop_ = nullptr, thread_ = nullptr;
};

class Factory final : public IClassFactory {
public:
    STDMETHODIMP QueryInterface(REFIID r, void** pp) override {
        if (!pp) return E_POINTER;
        if (r == __uuidof(IUnknown) || r == __uuidof(IClassFactory)) { *pp = static_cast<IClassFactory*>(this); AddRef(); return S_OK; }
        *pp = nullptr; return E_NOINTERFACE;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return 2; }
    STDMETHODIMP_(ULONG) Release() override { return 1; }
    STDMETHODIMP CreateInstance(IUnknown* outer, REFIID r, void** pp) override {
        if (!pp) return E_POINTER; *pp = nullptr; if (outer && r != __uuidof(IUnknown)) return CLASS_E_NOAGGREGATION;
        auto* o = new (std::nothrow) HarmoniApo(outer); if (!o) return E_OUTOFMEMORY;
        HRESULT hr = o->NdQueryInterface(r, pp); o->NdRelease(); return hr;
    }
    STDMETHODIMP LockServer(BOOL l) override { if (l) g_locks++; else g_locks--; return S_OK; }
};
static Factory g_factory;

BOOL APIENTRY DllMain(HMODULE h, DWORD reason, LPVOID) { if (reason == DLL_PROCESS_ATTACH) { g_module = h; DisableThreadLibraryCalls(h); } return TRUE; }
STDAPI DllGetClassObject(REFCLSID c, REFIID r, void** pp) {
    if (!pp) return E_POINTER; *pp = nullptr;
    if (c != kClsid) return CLASS_E_CLASSNOTAVAILABLE; return g_factory.QueryInterface(r, pp);
}
STDAPI DllCanUnloadNow() { return (g_objects == 0 && g_locks == 0) ? S_OK : S_FALSE; }

// ---- COM + AudioEngine registration (regsvr32 / setup tool) ----
static bool RegStr(HKEY root, const std::wstring& key, const wchar_t* name, const std::wstring& v) {
    HKEY k; if (RegCreateKeyExW(root, key.c_str(), 0, nullptr, 0, KEY_WRITE | KEY_WOW64_64KEY, nullptr, &k, nullptr)) return false;
    LONG r = RegSetValueExW(k, name, 0, REG_SZ, (const BYTE*)v.c_str(), (DWORD)((v.size() + 1) * 2)); RegCloseKey(k); return !r;
}
static bool RegDw(HKEY root, const std::wstring& key, const wchar_t* name, DWORD v) {
    HKEY k; if (RegCreateKeyExW(root, key.c_str(), 0, nullptr, 0, KEY_WRITE | KEY_WOW64_64KEY, nullptr, &k, nullptr)) return false;
    LONG r = RegSetValueExW(k, name, 0, REG_DWORD, (const BYTE*)&v, 4); RegCloseKey(k); return !r;
}
STDAPI DllRegisterServer() {
    wchar_t path[MAX_PATH]; GetModuleFileNameW(g_module, path, MAX_PATH);
    std::wstring clsid = HARMONI_APO_CLSID_STR, c = L"SOFTWARE\\Classes\\CLSID\\" + clsid;
    bool ok = RegStr(HKEY_LOCAL_MACHINE, c, nullptr, HARMONI_APO_NAME)
           && RegStr(HKEY_LOCAL_MACHINE, c + L"\\InprocServer32", nullptr, path)
           && RegStr(HKEY_LOCAL_MACHINE, c + L"\\InprocServer32", L"ThreadingModel", L"Both");
    std::wstring a = L"SOFTWARE\\Classes\\AudioEngine\\AudioProcessingObjects\\" + clsid;
    LPOLESTR iid = nullptr; StringFromIID(__uuidof(IAudioProcessingObject), &iid);
    ok = ok && RegStr(HKEY_LOCAL_MACHINE, a, L"FriendlyName", HARMONI_APO_NAME)
            && RegStr(HKEY_LOCAL_MACHINE, a, L"Copyright", L"Harmoni")
            && RegDw(HKEY_LOCAL_MACHINE, a, L"MajorVersion", 1) && RegDw(HKEY_LOCAL_MACHINE, a, L"MinorVersion", 0)
            && RegDw(HKEY_LOCAL_MACHINE, a, L"Flags", (DWORD)HarmoniApo::RegFlags())
            && RegDw(HKEY_LOCAL_MACHINE, a, L"MinInputConnections", 1) && RegDw(HKEY_LOCAL_MACHINE, a, L"MaxInputConnections", 1)
            && RegDw(HKEY_LOCAL_MACHINE, a, L"MinOutputConnections", 1) && RegDw(HKEY_LOCAL_MACHINE, a, L"MaxOutputConnections", 1)
            && RegDw(HKEY_LOCAL_MACHINE, a, L"MaxInstances", 0xFFFFFFFF) && RegDw(HKEY_LOCAL_MACHINE, a, L"NumAPOInterfaces", 1)
            && RegStr(HKEY_LOCAL_MACHINE, a, L"APOInterface0", iid ? iid : L"");
    if (iid) CoTaskMemFree(iid);
    return ok ? S_OK : SELFREG_E_CLASS;
}
STDAPI DllUnregisterServer() {
    std::wstring clsid = HARMONI_APO_CLSID_STR;
    RegDeleteTreeW(HKEY_LOCAL_MACHINE, (L"SOFTWARE\\Classes\\CLSID\\" + clsid).c_str());
    RegDeleteTreeW(HKEY_LOCAL_MACHINE, (L"SOFTWARE\\Classes\\AudioEngine\\AudioProcessingObjects\\" + clsid).c_str());
    return S_OK;
}
