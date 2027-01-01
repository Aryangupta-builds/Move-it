// The Explorer right-click menu of the Store edition: "Share with MOVE IT" > Locally / Globally / Send to a device / Organize this folder.
// Windows loads this small DLL in its own helper process (see store/Package.appxmanifest.template). It only starts MoveIt.exe with
// the chosen paths, the same way the direct installer's menu does. Nothing is read, sent or stored here.
// Phase 10: "Send to a device" is the Store edition's "Send to > Move It" (a packaged app cannot add a real Send to shortcut: new files under
// AppData are redirected into the package), and "Organize this folder" opens Move It's Folder Organizer on ONE chosen folder (never on a file).
#include <windows.h>
#include <shobjidl_core.h>
#include <shlwapi.h>
#include <string>
#include <wrl/module.h>
#include <wrl/implements.h>

using namespace Microsoft::WRL;

extern "C" IMAGE_DOS_HEADER __ImageBase;

static std::wstring AppExe()
{
    wchar_t path[32768];
    DWORD n = GetModuleFileNameW(reinterpret_cast<HMODULE>(&__ImageBase), path, ARRAYSIZE(path));
    if (n == 0 || n >= ARRAYSIZE(path)) return L"";   // path unknown or cut off: never fall back to a relative "MoveIt.exe"
    std::wstring dll(path, n);
    return dll.substr(0, dll.find_last_of(L'\\') + 1) + L"MoveIt.exe";
}

static void Start(const std::wstring& exe, std::wstring line)
{
    if (exe.empty()) return;
    STARTUPINFOW si{ sizeof(si) };
    PROCESS_INFORMATION pi{};
    if (CreateProcessW(exe.c_str(), &line[0], nullptr, nullptr, FALSE, 0, nullptr, nullptr, &si, &pi))
    {
        AllowSetForegroundWindow(pi.dwProcessId);
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
    }
}

enum class Kind { ShareLocal, ShareGlobal, SendToDevice, Organize, Sync };

// the command line head per kind. SendToDevice has no switch: plain paths are what "Send to > Move It" has always started MoveIt.exe with.
static std::wstring Head(const std::wstring& exe, Kind kind)
{
    const std::wstring q = L"\"" + exe + L"\"";
    switch (kind)
    {
    case Kind::ShareLocal:  return q + L" --share --local";
    case Kind::ShareGlobal: return q + L" --share --global";
    case Kind::Organize:    return q + L" --organize";
    case Kind::Sync:        return q + L" --sync";
    default:                return q;
    }
}

// true when the selection is exactly one folder: the only case "Organize this folder" is offered for
static bool OneFolder(IShellItemArray* items)
{
    if (!items) return false;
    DWORD count = 0;
    if (FAILED(items->GetCount(&count)) || count != 1) return false;
    SFGAOF attrs = 0;
    // SIATTRIBFLAGS_AND: a flag comes back only when EVERY item has it (here: the one item).
    return SUCCEEDED(items->GetAttributes(SIATTRIBFLAGS_AND, SFGAO_FOLDER | SFGAO_STREAM, &attrs)) && (attrs & SFGAO_FOLDER) && !(attrs & SFGAO_STREAM);   // a .zip is a folder to Explorer, but it is a file: not offered
}

// true when TWO OR MORE folders are selected and nothing else: the only case "Sync Selected Folders" is offered for
static bool SeveralFolders(IShellItemArray* items)
{
    if (!items) return false;
    DWORD count = 0;
    if (FAILED(items->GetCount(&count)) || count < 2) return false;
    SFGAOF all = 0, any = 0;
    // AND: set only when EVERY item is a folder. OR: set when ANY item is a stream (a .zip is a folder to Explorer, but it is a file).
    return SUCCEEDED(items->GetAttributes(SIATTRIBFLAGS_AND, SFGAO_FOLDER, &all)) && (all & SFGAO_FOLDER)
        && SUCCEEDED(items->GetAttributes(SIATTRIBFLAGS_OR, SFGAO_STREAM, &any)) && !(any & SFGAO_STREAM);
}

// "Sync Selected Folders": the WHOLE selection goes in ONE start (never split: half a selection would be a different sync group).
// --synccount tells Move It how many items Explorer selected, so an item without a file system path is reported instead of silently dropped.
// If the paths do not fit on one command line, Move It is started with --synctoolong and asks the person to add the folders in its own page.
static HRESULT OpenSync(IShellItemArray* items)
{
    if (!SeveralFolders(items)) return S_OK;
    const std::wstring exe = AppExe();
    const std::wstring head = Head(exe, Kind::Sync);
    DWORD count = 0;
    items->GetCount(&count);
    std::wstring line = head + L" --synccount " + std::to_wstring(count);
    bool tooLong = false;
    for (DWORD i = 0; i < count; i++)
    {
        ComPtr<IShellItem> item;
        PWSTR raw = nullptr;
        if (FAILED(items->GetItemAt(i, &item)) || FAILED(item->GetDisplayName(SIGDN_FILESYSPATH, &raw))) continue;
        std::wstring p = raw;
        CoTaskMemFree(raw);
        if (!p.empty() && p.back() == L'\\') p += L'\\';   // "D:\" must not swallow the closing quote
        if (line.size() + p.size() + 3 > 30000) { tooLong = true; break; }
        line += L" \"" + p + L"\"";
    }
    if (tooLong) line = head + L" --synctoolong";
    Start(exe, line);
    return S_OK;
}

// all chosen paths go in as few starts as Windows' command line length allows
static HRESULT Open(IShellItemArray* items, Kind kind)
{
    if (!items) return S_OK;
    if (kind == Kind::Sync) return OpenSync(items);
    if (kind == Kind::Organize && !OneFolder(items)) return S_OK;
    const std::wstring exe = AppExe();
    const std::wstring head = Head(exe, kind);
    std::wstring line = head;
    DWORD count = 0;
    items->GetCount(&count);
    for (DWORD i = 0; i < count; i++)
    {
        ComPtr<IShellItem> item;
        PWSTR raw = nullptr;
        if (FAILED(items->GetItemAt(i, &item)) || FAILED(item->GetDisplayName(SIGDN_FILESYSPATH, &raw))) continue;
        std::wstring p = raw;
        CoTaskMemFree(raw);
        if (!p.empty() && p.back() == L'\\') p += L'\\';   // "D:\" must not swallow the closing quote
        if (line.size() > head.size() && line.size() + p.size() > 30000) { Start(exe, line); line = head; }
        line += L" \"" + p + L"\"";
    }
    if (line.size() > head.size()) Start(exe, line);
    return S_OK;
}

class Command : public RuntimeClass<RuntimeClassFlags<ClassicCom>, IExplorerCommand>
{
public:
    Command(const wchar_t* title, Kind kind) : title_(title), kind_(kind) {}
    IFACEMETHODIMP GetTitle(IShellItemArray*, PWSTR* name) override { return SHStrDupW(title_, name); }
    IFACEMETHODIMP GetIcon(IShellItemArray*, PWSTR* icon) override { return SHStrDupW((AppExe() + L",0").c_str(), icon); }
    IFACEMETHODIMP GetToolTip(IShellItemArray*, PWSTR* tip) override { *tip = nullptr; return E_NOTIMPL; }
    IFACEMETHODIMP GetCanonicalName(GUID* id) override { *id = GUID_NULL; return S_OK; }
    IFACEMETHODIMP GetState(IShellItemArray* items, BOOL, EXPCMDSTATE* state) override
    {
        *state = ((kind_ == Kind::Organize && !OneFolder(items)) || (kind_ == Kind::Sync && !SeveralFolders(items))) ? ECS_HIDDEN : ECS_ENABLED;   // a file, or several items: no "Organize this folder"
        return S_OK;
    }
    IFACEMETHODIMP Invoke(IShellItemArray* items, IBindCtx*) override { return Open(items, kind_); }
    IFACEMETHODIMP GetFlags(EXPCMDFLAGS* flags) override { *flags = ECF_DEFAULT; return S_OK; }
    IFACEMETHODIMP EnumSubCommands(IEnumExplorerCommand** list) override { *list = nullptr; return E_NOTIMPL; }
private:
    const wchar_t* title_;
    Kind kind_;
};

class Children : public RuntimeClass<RuntimeClassFlags<ClassicCom>, IEnumExplorerCommand>
{
public:
    IFACEMETHODIMP Next(ULONG wanted, IExplorerCommand** out, ULONG* got) override
    {
        ULONG n = 0;
        for (; n < wanted && at_ < Count; n++, at_++)
        {
            ComPtr<IExplorerCommand> c;
            switch (at_)
            {
            case 0:  c = Make<Command>(L"Locally (same Wi-Fi)", Kind::ShareLocal); break;
            case 1:  c = Make<Command>(L"Globally (anywhere)", Kind::ShareGlobal); break;
            case 2:  c = Make<Command>(L"Send to a device (laptop or phone)", Kind::SendToDevice); break;
            default: c = Make<Command>(L"Organize this folder", Kind::Organize); break;
            }
            out[n] = c.Detach();
        }
        if (got) *got = n;
        return n == wanted ? S_OK : S_FALSE;
    }
    IFACEMETHODIMP Skip(ULONG n) override { at_ += n; return at_ <= Count ? S_OK : S_FALSE; }
    IFACEMETHODIMP Reset() override { at_ = 0; return S_OK; }
    IFACEMETHODIMP Clone(IEnumExplorerCommand** copy) override { *copy = nullptr; return E_NOTIMPL; }
private:
    static const ULONG Count = 4;
    ULONG at_ = 0;
};

class __declspec(uuid("7C1B6E2A-5D3F-4B8E-9A41-2F6D8C0E5B17")) Root : public RuntimeClass<RuntimeClassFlags<ClassicCom>, IExplorerCommand>
{
public:
    IFACEMETHODIMP GetTitle(IShellItemArray*, PWSTR* name) override { return SHStrDupW(L"Share with MOVE IT", name); }
    IFACEMETHODIMP GetIcon(IShellItemArray*, PWSTR* icon) override { return SHStrDupW((AppExe() + L",0").c_str(), icon); }
    IFACEMETHODIMP GetToolTip(IShellItemArray*, PWSTR* tip) override { *tip = nullptr; return E_NOTIMPL; }
    IFACEMETHODIMP GetCanonicalName(GUID* id) override { *id = __uuidof(Root); return S_OK; }
    IFACEMETHODIMP GetState(IShellItemArray*, BOOL, EXPCMDSTATE* state) override { *state = ECS_ENABLED; return S_OK; }
    IFACEMETHODIMP Invoke(IShellItemArray*, IBindCtx*) override { return S_OK; }
    IFACEMETHODIMP GetFlags(EXPCMDFLAGS* flags) override { *flags = ECF_HASSUBCOMMANDS; return S_OK; }
    IFACEMETHODIMP EnumSubCommands(IEnumExplorerCommand** list) override
    {
        auto c = Make<Children>();
        *list = c.Detach();
        return *list ? S_OK : E_OUTOFMEMORY;
    }
};

// "Sync Selected Folders with MOVE IT": its OWN top-level command (not inside "Share with MOVE IT"), declared for folders only in the manifest.
// Shown only when two or more folders (and nothing else) are selected. The whole selection goes in one start (OpenSync).
class __declspec(uuid("9D4E2B7C-1A6F-4C3D-8E52-3B7A9F0C6D28")) SyncRoot : public RuntimeClass<RuntimeClassFlags<ClassicCom>, IExplorerCommand>
{
public:
    IFACEMETHODIMP GetTitle(IShellItemArray*, PWSTR* name) override { return SHStrDupW(L"Sync Selected Folders with MOVE IT", name); }
    IFACEMETHODIMP GetIcon(IShellItemArray*, PWSTR* icon) override { return SHStrDupW((AppExe() + L",0").c_str(), icon); }
    IFACEMETHODIMP GetToolTip(IShellItemArray*, PWSTR* tip) override { *tip = nullptr; return E_NOTIMPL; }
    IFACEMETHODIMP GetCanonicalName(GUID* id) override { *id = __uuidof(SyncRoot); return S_OK; }
    IFACEMETHODIMP GetState(IShellItemArray* items, BOOL, EXPCMDSTATE* state) override { *state = SeveralFolders(items) ? ECS_ENABLED : ECS_HIDDEN; return S_OK; }
    IFACEMETHODIMP Invoke(IShellItemArray* items, IBindCtx*) override { return OpenSync(items); }
    IFACEMETHODIMP GetFlags(EXPCMDFLAGS* flags) override { *flags = ECF_DEFAULT; return S_OK; }
    IFACEMETHODIMP EnumSubCommands(IEnumExplorerCommand** list) override { *list = nullptr; return E_NOTIMPL; }
};

CoCreatableClass(Root);
CoCreatableClass(SyncRoot);

STDAPI DllGetClassObject(REFCLSID clsid, REFIID iid, void** out) { return Module<InProc>::GetModule().GetClassObject(clsid, iid, out); }
STDAPI DllCanUnloadNow() { return Module<InProc>::GetModule().GetObjectCount() == 0 ? S_OK : S_FALSE; }
BOOL WINAPI DllMain(HINSTANCE, DWORD, void*) { return TRUE; }
