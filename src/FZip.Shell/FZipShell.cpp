#define UNICODE
#define _UNICODE
#define WIN32_LEAN_AND_MEAN

#include <windows.h>
#include <shobjidl.h>
#include <shlwapi.h>
#include <shellapi.h>
#include <cstring>
#include <cwctype>
#include <string>
#include <utility>
#include <vector>

// {8F4B9A2E-6D31-4C5A-9B72-3E8A1F42D101}
static const GUID CLSID_FZipExplorerCommand =
{ 0x8f4b9a2e, 0x6d31, 0x4c5a, { 0x9b, 0x72, 0x3e, 0x8a, 0x1f, 0x42, 0xd1, 0x01 } };

// Sub-command GUIDs
static const GUID CLSID_FZipSub_Smart    = { 0x8f4b9a2e, 0x6d31, 0x4c5a, { 0x9b, 0x72, 0x3e, 0x8a, 0x1f, 0x42, 0xd1, 0x11 } };
static const GUID CLSID_FZipSub_Here     = { 0x8f4b9a2e, 0x6d31, 0x4c5a, { 0x9b, 0x72, 0x3e, 0x8a, 0x1f, 0x42, 0xd1, 0x12 } };
static const GUID CLSID_FZipSub_Folder   = { 0x8f4b9a2e, 0x6d31, 0x4c5a, { 0x9b, 0x72, 0x3e, 0x8a, 0x1f, 0x42, 0xd1, 0x13 } };
static const GUID CLSID_FZipSub_Compress = { 0x8f4b9a2e, 0x6d31, 0x4c5a, { 0x9b, 0x72, 0x3e, 0x8a, 0x1f, 0x42, 0xd1, 0x14 } };

static volatile LONG g_dllRefCount = 0;

static std::wstring ReadRegString(const wchar_t* valueName, const wchar_t* fallback)
{
    HKEY hKey = nullptr;
    if (RegOpenKeyExW(HKEY_CURRENT_USER, L"Software\\FZip", 0, KEY_READ, &hKey) != ERROR_SUCCESS)
        return fallback;

    wchar_t buf[MAX_PATH * 2] = {};
    DWORD size = sizeof(buf);
    DWORD type = 0;
    std::wstring result = fallback;
    if (RegQueryValueExW(hKey, valueName, nullptr, &type, reinterpret_cast<LPBYTE>(buf), &size) == ERROR_SUCCESS &&
        (type == REG_SZ || type == REG_EXPAND_SZ))
    {
        result = buf;
    }
    RegCloseKey(hKey);
    return result;
}

static bool IsKoreanLanguage()
{
    auto lang = ReadRegString(L"Language", L"ko");
    return lang != L"en" && lang != L"EN";
}

static std::wstring GetFZipExePath()
{
    return ReadRegString(L"ExePath", L"FZip.exe");
}

static HRESULT CopyCoTaskString(const std::wstring& s, LPWSTR* out)
{
    if (!out) return E_POINTER;
    size_t bytes = (s.size() + 1) * sizeof(wchar_t);
    auto* mem = static_cast<LPWSTR>(CoTaskMemAlloc(bytes));
    if (!mem) return E_OUTOFMEMORY;
    memcpy(mem, s.c_str(), bytes);
    *out = mem;
    return S_OK;
}

static bool IsArchiveExtension(const std::wstring& path)
{
    auto dot = path.rfind(L'.');
    if (dot == std::wstring::npos) return false;
    std::wstring ext = path.substr(dot);
    for (auto& ch : ext) ch = static_cast<wchar_t>(towlower(ch));

    static const wchar_t* kExts[] = {
        L".zip", L".7z", L".rar", L".tar", L".gz", L".tgz",
        L".bz2", L".tbz2", L".xz", L".txz", L".zst", L".tzst",
        L".iso", L".cab", L".cbz", L".cbr", L".001"
    };
    for (auto* k : kExts)
    {
        if (ext == k) return true;
    }
    return false;
}

static std::vector<std::wstring> ExtractSelectionPaths(IShellItemArray* psiItemArray)
{
    std::vector<std::wstring> paths;
    if (!psiItemArray) return paths;

    DWORD count = 0;
    if (FAILED(psiItemArray->GetCount(&count))) return paths;

    for (DWORD i = 0; i < count; ++i)
    {
        IShellItem* item = nullptr;
        if (SUCCEEDED(psiItemArray->GetItemAt(i, &item)) && item)
        {
            LPWSTR rawPath = nullptr;
            if (SUCCEEDED(item->GetDisplayName(SIGDN_FILESYSPATH, &rawPath)) && rawPath)
            {
                paths.emplace_back(rawPath);
                CoTaskMemFree(rawPath);
            }
            item->Release();
        }
    }
    return paths;
}

static HRESULT LaunchFZip(const wchar_t* verbFlag, IShellItemArray* psiItemArray)
{
    auto paths = ExtractSelectionPaths(psiItemArray);
    if (paths.empty()) return S_OK;

    std::wstring exe = GetFZipExePath();
    std::wstring params = verbFlag;
    for (const auto& p : paths)
    {
        params += L" \"";
        params += p;
        params += L"\"";
    }

    ShellExecuteW(nullptr, L"open", exe.c_str(), params.c_str(), nullptr, SW_SHOWNORMAL);
    return S_OK;
}

// ── Leaf Sub-Command ──────────────────────────────────────────────────────────
class FZipSubCommand final : public IExplorerCommand
{
    LONG _refCount = 1;
    GUID _guid;
    std::wstring _titleKo;
    std::wstring _titleEn;
    std::wstring _verbFlag;
    bool _archiveOnly;

public:
    FZipSubCommand(const GUID& g, const wchar_t* ko, const wchar_t* en, const wchar_t* verbFlag, bool archiveOnly)
        : _guid(g), _titleKo(ko), _titleEn(en), _verbFlag(verbFlag), _archiveOnly(archiveOnly)
    {
        InterlockedIncrement(&g_dllRefCount);
    }

    ~FZipSubCommand() { InterlockedDecrement(&g_dllRefCount); }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_IExplorerCommand))
        {
            *ppv = static_cast<IExplorerCommand*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }

    ULONG STDMETHODCALLTYPE AddRef() override { return static_cast<ULONG>(InterlockedIncrement(&_refCount)); }
    ULONG STDMETHODCALLTYPE Release() override
    {
        ULONG c = static_cast<ULONG>(InterlockedDecrement(&_refCount));
        if (c == 0) delete this;
        return c;
    }

    HRESULT STDMETHODCALLTYPE GetTitle(IShellItemArray*, LPWSTR* ppszName) override
    {
        return CopyCoTaskString(IsKoreanLanguage() ? _titleKo : _titleEn, ppszName);
    }

    HRESULT STDMETHODCALLTYPE GetIcon(IShellItemArray*, LPWSTR* ppszIcon) override
    {
        std::wstring icon = GetFZipExePath() + L",0";
        return CopyCoTaskString(icon, ppszIcon);
    }

    HRESULT STDMETHODCALLTYPE GetToolTip(IShellItemArray*, LPWSTR* ppszInfotip) override
    {
        if (ppszInfotip) *ppszInfotip = nullptr;
        return E_NOTIMPL;
    }

    HRESULT STDMETHODCALLTYPE GetCanonicalName(GUID* pguidCommandName) override
    {
        if (!pguidCommandName) return E_POINTER;
        *pguidCommandName = _guid;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE GetState(IShellItemArray* psiItemArray, BOOL, EXPCMDSTATE* pCmdState) override
    {
        if (!pCmdState) return E_POINTER;
        if (!_archiveOnly)
        {
            *pCmdState = ECS_ENABLED;
            return S_OK;
        }

        auto paths = ExtractSelectionPaths(psiItemArray);
        bool anyArchive = false;
        for (const auto& p : paths)
        {
            if (IsArchiveExtension(p)) { anyArchive = true; break; }
        }
        *pCmdState = anyArchive ? ECS_ENABLED : ECS_HIDDEN;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE Invoke(IShellItemArray* psiItemArray, IBindCtx*) override
    {
        return LaunchFZip(_verbFlag.c_str(), psiItemArray);
    }

    HRESULT STDMETHODCALLTYPE GetFlags(EXPCMDFLAGS* pFlags) override
    {
        if (!pFlags) return E_POINTER;
        *pFlags = ECF_DEFAULT;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE EnumSubCommands(IEnumExplorerCommand** ppEnum) override
    {
        if (ppEnum) *ppEnum = nullptr;
        return E_NOTIMPL;
    }
};

// ── Sub-Command Enumerator ────────────────────────────────────────────────────
class FZipEnumCommands final : public IEnumExplorerCommand
{
    LONG _refCount = 1;
    std::vector<IExplorerCommand*> _items;
    size_t _index = 0;

public:
    explicit FZipEnumCommands(std::vector<IExplorerCommand*> items) : _items(std::move(items))
    {
        InterlockedIncrement(&g_dllRefCount);
    }

    ~FZipEnumCommands()
    {
        for (auto* p : _items) if (p) p->Release();
        InterlockedDecrement(&g_dllRefCount);
    }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_IEnumExplorerCommand))
        {
            *ppv = static_cast<IEnumExplorerCommand*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }

    ULONG STDMETHODCALLTYPE AddRef() override { return static_cast<ULONG>(InterlockedIncrement(&_refCount)); }
    ULONG STDMETHODCALLTYPE Release() override
    {
        ULONG c = static_cast<ULONG>(InterlockedDecrement(&_refCount));
        if (c == 0) delete this;
        return c;
    }

    HRESULT STDMETHODCALLTYPE Next(ULONG celt, IExplorerCommand** pUICommand, ULONG* pceltFetched) override
    {
        if (!pUICommand) return E_POINTER;
        ULONG fetched = 0;
        while (fetched < celt && _index < _items.size())
        {
            pUICommand[fetched] = _items[_index];
            pUICommand[fetched]->AddRef();
            ++fetched;
            ++_index;
        }
        if (pceltFetched) *pceltFetched = fetched;
        return (fetched == celt) ? S_OK : S_FALSE;
    }

    HRESULT STDMETHODCALLTYPE Skip(ULONG celt) override
    {
        _index += celt;
        return (_index <= _items.size()) ? S_OK : S_FALSE;
    }

    HRESULT STDMETHODCALLTYPE Reset() override
    {
        _index = 0;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE Clone(IEnumExplorerCommand** ppenum) override
    {
        if (ppenum) *ppenum = nullptr;
        return E_NOTIMPL;
    }
};

// ── Top-Level Cascading "FZip" Command ────────────────────────────────────────
class FZipRootCommand final : public IExplorerCommand
{
    LONG _refCount = 1;

public:
    FZipRootCommand() { InterlockedIncrement(&g_dllRefCount); }
    ~FZipRootCommand() { InterlockedDecrement(&g_dllRefCount); }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_IExplorerCommand))
        {
            *ppv = static_cast<IExplorerCommand*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }

    ULONG STDMETHODCALLTYPE AddRef() override { return static_cast<ULONG>(InterlockedIncrement(&_refCount)); }
    ULONG STDMETHODCALLTYPE Release() override
    {
        ULONG c = static_cast<ULONG>(InterlockedDecrement(&_refCount));
        if (c == 0) delete this;
        return c;
    }

    HRESULT STDMETHODCALLTYPE GetTitle(IShellItemArray*, LPWSTR* ppszName) override
    {
        return CopyCoTaskString(L"FZip", ppszName);
    }

    HRESULT STDMETHODCALLTYPE GetIcon(IShellItemArray*, LPWSTR* ppszIcon) override
    {
        std::wstring icon = GetFZipExePath() + L",0";
        return CopyCoTaskString(icon, ppszIcon);
    }

    HRESULT STDMETHODCALLTYPE GetToolTip(IShellItemArray*, LPWSTR* ppszInfotip) override
    {
        if (ppszInfotip) *ppszInfotip = nullptr;
        return E_NOTIMPL;
    }

    HRESULT STDMETHODCALLTYPE GetCanonicalName(GUID* pguidCommandName) override
    {
        if (!pguidCommandName) return E_POINTER;
        *pguidCommandName = CLSID_FZipExplorerCommand;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE GetState(IShellItemArray*, BOOL, EXPCMDSTATE* pCmdState) override
    {
        if (!pCmdState) return E_POINTER;
        *pCmdState = ECS_ENABLED;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE Invoke(IShellItemArray*, IBindCtx*) override { return S_OK; }

    HRESULT STDMETHODCALLTYPE GetFlags(EXPCMDFLAGS* pFlags) override
    {
        if (!pFlags) return E_POINTER;
        *pFlags = ECF_HASSUBCOMMANDS;
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE EnumSubCommands(IEnumExplorerCommand** ppEnum) override
    {
        if (!ppEnum) return E_POINTER;
        std::vector<IExplorerCommand*> items;
        items.push_back(new FZipSubCommand(CLSID_FZipSub_Smart,    L"\uC54C\uC544\uC11C \uD480\uAE30",          L"Extract Smart",          L"--smart-extract",  true));
        items.push_back(new FZipSubCommand(CLSID_FZipSub_Here,     L"\uC5EC\uAE30\uC5D0 \uD480\uAE30",          L"Extract Here",           L"--extract-here",   true));
        items.push_back(new FZipSubCommand(CLSID_FZipSub_Folder,   L"\uD558\uC704 \uD3F4\uB354\uC5D0 \uD480\uAE30", L"Extract to Subfolder",   L"--extract-folder", true));
        items.push_back(new FZipSubCommand(CLSID_FZipSub_Compress, L"FZip\uC73C\uB85C \uC555\uCD95...",         L"Compress with FZip...",  L"--compress",       false));
        *ppEnum = new FZipEnumCommands(std::move(items));
        return S_OK;
    }
};

// ── COM Class Factory ─────────────────────────────────────────────────────────
class FZipClassFactory final : public IClassFactory
{
    LONG _refCount = 1;

public:
    FZipClassFactory() { InterlockedIncrement(&g_dllRefCount); }
    ~FZipClassFactory() { InterlockedDecrement(&g_dllRefCount); }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_IClassFactory))
        {
            *ppv = static_cast<IClassFactory*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }

    ULONG STDMETHODCALLTYPE AddRef() override { return static_cast<ULONG>(InterlockedIncrement(&_refCount)); }
    ULONG STDMETHODCALLTYPE Release() override
    {
        ULONG c = static_cast<ULONG>(InterlockedDecrement(&_refCount));
        if (c == 0) delete this;
        return c;
    }

    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* pUnkOuter, REFIID riid, void** ppv) override
    {
        if (pUnkOuter) return CLASS_E_NOAGGREGATION;
        auto* cmd = new FZipRootCommand();
        HRESULT hr = cmd->QueryInterface(riid, ppv);
        cmd->Release();
        return hr;
    }

    HRESULT STDMETHODCALLTYPE LockServer(BOOL fLock) override
    {
        if (fLock) InterlockedIncrement(&g_dllRefCount);
        else InterlockedDecrement(&g_dllRefCount);
        return S_OK;
    }
};

extern "C" {

BOOL WINAPI DllMain(HINSTANCE, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
        DisableThreadLibraryCalls(nullptr);
    return TRUE;
}

HRESULT STDAPICALLTYPE DllCanUnloadNow()
{
    return g_dllRefCount == 0 ? S_OK : S_FALSE;
}

HRESULT STDAPICALLTYPE DllGetClassObject(REFCLSID rclsid, REFIID riid, LPVOID* ppv)
{
    if (!ppv) return E_POINTER;
    *ppv = nullptr;
    if (!IsEqualCLSID(rclsid, CLSID_FZipExplorerCommand))
        return CLASS_E_CLASSNOTAVAILABLE;

    auto* factory = new FZipClassFactory();
    HRESULT hr = factory->QueryInterface(riid, ppv);
    factory->Release();
    return hr;
}

}
