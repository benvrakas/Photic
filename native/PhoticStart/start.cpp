// Hands the game another copy of one file when it asks for it, so that nothing in the game folder has to be changed.
// Used for "globalgamemanagers", which says on which graphics system the game starts. Loaded by Photic.EarlyStart before the game reads it.
#include <windows.h>
#include <string.h>
#include <wchar.h>

static wchar_t g_name[128], g_copy[1024];
static volatile LONG g_used;
static decltype(&CreateFileW) g_open = CreateFileW;

static HANDLE WINAPI Open(LPCWSTR path, DWORD access, DWORD share, LPSECURITY_ATTRIBUTES s, DWORD how, DWORD flags, HANDLE like)
{
    if (path && g_copy[0] && how == OPEN_EXISTING && !(access & (GENERIC_WRITE | FILE_WRITE_DATA)))
    {
        size_t n = wcslen(path), m = wcslen(g_name);
        if (n > m && (path[n - m - 1] == L'\\' || path[n - m - 1] == L'/') && _wcsicmp(path + n - m, g_name) == 0)
        {
            HANDLE h = g_open(g_copy, access, share, s, how, flags, like);
            if (h != INVALID_HANDLE_VALUE) { InterlockedIncrement(&g_used); return h; }
        }
    }
    return g_open(path, access, share, s, how, flags, like);
}

// Every program file keeps a table of the Windows functions it uses. This swaps one entry in one table.
static bool Swap(HMODULE m, const char* name, void* with)
{
    auto* base = (BYTE*)m; auto* nt = (IMAGE_NT_HEADERS*)(base + ((IMAGE_DOS_HEADER*)base)->e_lfanew);
    auto dir = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT]; if (!dir.VirtualAddress) return false;
    for (auto* d = (IMAGE_IMPORT_DESCRIPTOR*)(base + dir.VirtualAddress); d->Name; d++)
    {
        if (!d->OriginalFirstThunk) continue;
        auto* names = (IMAGE_THUNK_DATA*)(base + d->OriginalFirstThunk); auto* at = (IMAGE_THUNK_DATA*)(base + d->FirstThunk);
        for (; names->u1.AddressOfData; names++, at++)
        {
            if (IMAGE_SNAP_BY_ORDINAL(names->u1.Ordinal)) continue;
            if (strcmp(((IMAGE_IMPORT_BY_NAME*)(base + names->u1.AddressOfData))->Name, name)) continue;
            DWORD old; if (!VirtualProtect(&at->u1.Function, sizeof(void*), PAGE_READWRITE, &old)) return false;
            g_open = (decltype(g_open))at->u1.Function; InterlockedExchangePointer((void**)&at->u1.Function, with);
            VirtualProtect(&at->u1.Function, sizeof(void*), old, &old); return true;
        }
    }
    return false;
}

/// 1 = from now on, reading a file with this name gives the copy.
extern "C" __declspec(dllexport) int SNS_Redirect(const wchar_t* name, const wchar_t* copy)
{
    HMODULE unity = GetModuleHandleW(L"UnityPlayer.dll"); if (!unity) return -1;
    wcsncpy_s(g_name, name, _TRUNCATE); wcsncpy_s(g_copy, copy, _TRUNCATE);
    return Swap(unity, "CreateFileW", (void*)&Open) ? 1 : -2;
}
/// How often the copy was handed out.
extern "C" __declspec(dllexport) int SNS_Used() { return g_used; }
BOOL WINAPI DllMain(HINSTANCE, DWORD, LPVOID) { return TRUE; }
