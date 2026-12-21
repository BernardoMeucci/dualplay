#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <cstdint>
#include <cstring>

namespace {

struct InlineHookEntry {
    void* target;
    void* trampoline;
    BYTE originalBytes[16];
    int patchLen;
};

constexpr int kMaxInlineHooks = 16;

HMODULE g_selfModule = nullptr;
HWND g_gameHwnd = nullptr;
WNDPROC g_origWndProc = nullptr;
volatile LONG g_active = 0;

InlineHookEntry g_inlineHooks[kMaxInlineHooks]{};
int g_inlineHookCount = 0;

using FnClipCursor = BOOL(WINAPI*)(const RECT*);
using FnSetCursorPos = BOOL(WINAPI*)(int, int);
using FnShowCursor = int(WINAPI*)(BOOL);
using FnGetForegroundWindow = HWND(WINAPI*)();
using FnGetActiveWindow = HWND(WINAPI*)();
using FnGetFocus = HWND(WINAPI*)();
using FnGetAsyncKeyState = SHORT(WINAPI*)(int);
using FnGetKeyState = SHORT(WINAPI*)(int);
using FnGetRawInputData = UINT(WINAPI*)(HRAWINPUT, UINT, LPVOID, PUINT, UINT);

FnClipCursor g_trampClipCursor = nullptr;
FnSetCursorPos g_trampSetCursorPos = nullptr;
FnShowCursor g_trampShowCursor = nullptr;
FnGetForegroundWindow g_trampGetForegroundWindow = nullptr;
FnGetActiveWindow g_trampGetActiveWindow = nullptr;
FnGetFocus g_trampGetFocus = nullptr;
FnGetAsyncKeyState g_trampGetAsyncKeyState = nullptr;
FnGetKeyState g_trampGetKeyState = nullptr;
FnGetRawInputData g_trampGetRawInputData = nullptr;

template <typename T>
T LoadProc(HMODULE mod, const char* name) {
    void* raw = reinterpret_cast<void*>(GetProcAddress(mod, name));
    T result{};
    std::memcpy(&result, &raw, sizeof(result));
    return result;
}

bool IsActive() {
    return InterlockedCompareExchange(&g_active, 0, 0) != 0;
}

HWND RealForegroundWindow() {
    return g_trampGetForegroundWindow ? g_trampGetForegroundWindow() : nullptr;
}

BOOL WINAPI DetourNtUserClipCursor(const RECT* lpRect) {
    if (IsActive() && lpRect != nullptr) {
        return TRUE;
    }
    return g_trampClipCursor ? g_trampClipCursor(lpRect) : TRUE;
}

BOOL WINAPI DetourNtUserSetCursorPos(int x, int y) {
    if (IsActive()) {
        return TRUE;
    }
    return g_trampSetCursorPos ? g_trampSetCursorPos(x, y) : TRUE;
}

int WINAPI DetourNtUserShowCursor(BOOL bShow) {
    if (IsActive() && !bShow && RealForegroundWindow() != g_gameHwnd) {
        return 0;
    }
    return g_trampShowCursor ? g_trampShowCursor(bShow) : 0;
}

HWND WINAPI DetourNtUserGetForegroundWindow() {
    if (IsActive() && g_gameHwnd && IsWindow(g_gameHwnd)) {
        return g_gameHwnd;
    }
    return RealForegroundWindow();
}

HWND WINAPI DetourGetActiveWindow() {
    if (IsActive() && g_gameHwnd && IsWindow(g_gameHwnd)) {
        return g_gameHwnd;
    }
    return g_trampGetActiveWindow ? g_trampGetActiveWindow() : nullptr;
}

HWND WINAPI DetourGetFocus() {
    if (IsActive() && g_gameHwnd && IsWindow(g_gameHwnd)) {
        return g_gameHwnd;
    }
    return g_trampGetFocus ? g_trampGetFocus() : nullptr;
}

SHORT WINAPI DetourNtUserGetAsyncKeyState(int vKey) {
    if (IsActive() && RealForegroundWindow() != g_gameHwnd) {
        return 0;
    }
    return g_trampGetAsyncKeyState ? g_trampGetAsyncKeyState(vKey) : 0;
}

SHORT WINAPI DetourNtUserGetKeyState(int vKey) {
    if (IsActive() && RealForegroundWindow() != g_gameHwnd) {
        return 0;
    }
    return g_trampGetKeyState ? g_trampGetKeyState(vKey) : 0;
}

UINT WINAPI DetourNtUserGetRawInputData(
    HRAWINPUT hRawInput,
    UINT uiCommand,
    LPVOID pData,
    PUINT pcbSize,
    UINT cbSizeHeader) {
    UINT ret = g_trampGetRawInputData
        ? g_trampGetRawInputData(hRawInput, uiCommand, pData, pcbSize, cbSizeHeader)
        : static_cast<UINT>(-1);

    if (IsActive() &&
        RealForegroundWindow() != g_gameHwnd &&
        uiCommand == RID_INPUT &&
        pData != nullptr &&
        ret != static_cast<UINT>(-1) &&
        ret >= sizeof(RAWINPUTHEADER)) {
        auto* raw = reinterpret_cast<RAWINPUT*>(pData);
        if (raw->header.dwType == RIM_TYPEMOUSE || raw->header.dwType == RIM_TYPEKEYBOARD) {
            std::memset(pData, 0, ret);
            return 0;
        }
    }

    return ret;
}

LRESULT CALLBACK HookedWndProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam) {
    if (IsActive()) {
        switch (msg) {
            case WM_ACTIVATE:
                if (LOWORD(wParam) == WA_INACTIVE) {
                    return 0;
                }
                break;
            case WM_ACTIVATEAPP:
                if (wParam == FALSE) {
                    return 0;
                }
                break;
            case WM_NCACTIVATE:
                if (wParam == FALSE) {
                    return TRUE;
                }
                break;
            case WM_KILLFOCUS:
            case WM_CAPTURECHANGED:
                return 0;
        }
    }

    return g_origWndProc
        ? CallWindowProcW(g_origWndProc, hwnd, msg, wParam, lParam)
        : DefWindowProcW(hwnd, msg, wParam, lParam);
}

#ifdef _WIN64

bool VerifySyscallStub16(const BYTE* p) {
    return p != nullptr &&
           p[0] == 0x4C && p[1] == 0x8B && p[2] == 0xD1 && p[3] == 0xB8 &&
           p[8] == 0xF6 && p[9] == 0x04 && p[10] == 0x25;
}

bool VerifyGsTebStub16(const BYTE* p) {
    return p != nullptr &&
           p[0] == 0x65 && p[1] == 0x48 && p[2] == 0x8B && p[3] == 0x04 &&
           p[4] == 0x25 && p[5] == 0x30 && p[6] == 0x00 && p[7] == 0x00 &&
           p[8] == 0x00 && p[9] == 0x48 && p[10] == 0x8B;
}

void WriteAbsoluteJump14(BYTE* dst, void* targetAddr) {
    dst[0] = 0xFF;
    dst[1] = 0x25;
    dst[2] = 0x00;
    dst[3] = 0x00;
    dst[4] = 0x00;
    dst[5] = 0x00;
    auto addr = reinterpret_cast<uint64_t>(targetAddr);
    std::memcpy(dst + 6, &addr, sizeof(addr));
}

template <typename FnPtr>
bool InstallInlineHook(void* target, void* detour, FnPtr* outTrampoline, int /*copyLen*/, bool (*verifier)(const BYTE*)) {
    if (!target || !detour || !outTrampoline || g_inlineHookCount >= kMaxInlineHooks) {
        return false;
    }

    auto* targetBytes = reinterpret_cast<BYTE*>(target);
    if (!verifier(targetBytes)) {
        return false;
    }

    auto* tramp = reinterpret_cast<BYTE*>(
        VirtualAlloc(nullptr, 32, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE));
    if (!tramp) {
        return false;
    }

    std::memcpy(tramp, targetBytes, 16);
    WriteAbsoluteJump14(tramp + 16, targetBytes + 16);
    FlushInstructionCache(GetCurrentProcess(), tramp, 32);

    InlineHookEntry& entry = g_inlineHooks[g_inlineHookCount];
    entry.target = target;
    entry.trampoline = tramp;
    entry.patchLen = 16;
    std::memcpy(entry.originalBytes, targetBytes, 16);

    void* trampVoid = tramp;
    std::memcpy(outTrampoline, &trampVoid, sizeof(void*));

    DWORD oldProt = 0;
    if (!VirtualProtect(target, 16, PAGE_EXECUTE_READWRITE, &oldProt)) {
        *outTrampoline = nullptr;
        VirtualFree(tramp, 0, MEM_RELEASE);
        return false;
    }

    WriteAbsoluteJump14(targetBytes, detour);
    targetBytes[14] = 0x90;
    targetBytes[15] = 0x90;
    FlushInstructionCache(GetCurrentProcess(), target, 16);

    DWORD dummy = 0;
    VirtualProtect(target, 16, oldProt, &dummy);

    g_inlineHookCount++;
    return true;
}

#else

bool VerifyWow64SyscallStub5(const BYTE* p) {
    // B8 <imm32> BA <imm32> FF D2 (mov eax, id; mov edx, wow64; call edx)
    return p != nullptr && p[0] == 0xB8 && p[5] == 0xBA && p[10] == 0xFF && p[11] == 0xD2;
}

bool VerifyHotpatchStub5(const BYTE* p) {
    // 8B FF 55 8B EC (mov edi, edi; push ebp; mov ebp, esp)
    return p != nullptr && p[0] == 0x8B && p[1] == 0xFF && p[2] == 0x55 && p[3] == 0x8B && p[4] == 0xEC;
}

bool VerifyFsTebStub6(const BYTE* p) {
    // 64 A1 18 00 00 00 (mov eax, fs:[0x18])
    return p != nullptr && p[0] == 0x64 && p[1] == 0xA1 && p[2] == 0x18 && p[3] == 0x00 && p[4] == 0x00 && p[5] == 0x00;
}

void WriteRelJump5(BYTE* dst, void* targetAddr) {
    dst[0] = 0xE9;
    auto rel = static_cast<int32_t>(reinterpret_cast<uintptr_t>(targetAddr) - (reinterpret_cast<uintptr_t>(dst) + 5));
    std::memcpy(dst + 1, &rel, sizeof(rel));
}

template <typename FnPtr>
bool InstallInlineHook(void* target, void* detour, FnPtr* outTrampoline, int copyLen, bool (*verifier)(const BYTE*)) {
    if (!target || !detour || !outTrampoline || copyLen < 5 || copyLen > 16 || g_inlineHookCount >= kMaxInlineHooks) {
        return false;
    }

    auto* targetBytes = reinterpret_cast<BYTE*>(target);
    if (!verifier(targetBytes)) {
        return false;
    }

    auto* tramp = reinterpret_cast<BYTE*>(
        VirtualAlloc(nullptr, 32, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE));
    if (!tramp) {
        return false;
    }

    std::memcpy(tramp, targetBytes, static_cast<size_t>(copyLen));
    WriteRelJump5(tramp + copyLen, targetBytes + copyLen);
    FlushInstructionCache(GetCurrentProcess(), tramp, 32);

    InlineHookEntry& entry = g_inlineHooks[g_inlineHookCount];
    entry.target = target;
    entry.trampoline = tramp;
    entry.patchLen = copyLen;
    std::memcpy(entry.originalBytes, targetBytes, static_cast<size_t>(copyLen));

    void* trampVoid = tramp;
    std::memcpy(outTrampoline, &trampVoid, sizeof(void*));

    DWORD oldProt = 0;
    if (!VirtualProtect(target, static_cast<SIZE_T>(copyLen), PAGE_EXECUTE_READWRITE, &oldProt)) {
        *outTrampoline = nullptr;
        VirtualFree(tramp, 0, MEM_RELEASE);
        return false;
    }

    WriteRelJump5(targetBytes, detour);
    for (int i = 5; i < copyLen; ++i) {
        targetBytes[i] = 0x90;
    }
    FlushInstructionCache(GetCurrentProcess(), target, static_cast<SIZE_T>(copyLen));

    DWORD dummy = 0;
    VirtualProtect(target, static_cast<SIZE_T>(copyLen), oldProt, &dummy);

    g_inlineHookCount++;
    return true;
}

#endif

void RemoveAllInlineHooks() {
    InterlockedExchange(&g_active, 0);
    Sleep(20);

    for (int i = g_inlineHookCount - 1; i >= 0; --i) {
        auto& entry = g_inlineHooks[i];
        if (!entry.target || entry.patchLen <= 0) {
            continue;
        }

        DWORD oldProt = 0;
        if (VirtualProtect(entry.target, static_cast<SIZE_T>(entry.patchLen), PAGE_EXECUTE_READWRITE, &oldProt)) {
            std::memcpy(entry.target, entry.originalBytes, static_cast<size_t>(entry.patchLen));
            FlushInstructionCache(GetCurrentProcess(), entry.target, static_cast<SIZE_T>(entry.patchLen));
            DWORD dummy = 0;
            VirtualProtect(entry.target, static_cast<SIZE_T>(entry.patchLen), oldProt, &dummy);
        }
    }

    Sleep(20);

    for (int i = g_inlineHookCount - 1; i >= 0; --i) {
        if (g_inlineHooks[i].trampoline) {
            VirtualFree(g_inlineHooks[i].trampoline, 0, MEM_RELEASE);
            g_inlineHooks[i].trampoline = nullptr;
        }
    }
    g_inlineHookCount = 0;
}

struct WindowSearchCtx {
    DWORD pid;
    HWND bestHwnd;
    long long bestArea;
};

BOOL CALLBACK EnumGameWindowProc(HWND hwnd, LPARAM lParam) {
    auto* ctx = reinterpret_cast<WindowSearchCtx*>(lParam);
    if (!IsWindowVisible(hwnd)) {
        return TRUE;
    }

    HWND owner = GetWindow(hwnd, GW_OWNER);
    if (owner != nullptr && IsWindowVisible(owner)) {
        return TRUE;
    }

    DWORD winPid = 0;
    GetWindowThreadProcessId(hwnd, &winPid);
    if (winPid != ctx->pid) {
        return TRUE;
    }

    RECT rc{};
    if (!GetWindowRect(hwnd, &rc)) {
        return TRUE;
    }

    long long w = rc.right - rc.left;
    long long h = rc.bottom - rc.top;
    if (w < 200 || h < 150) {
        return TRUE;
    }

    long long area = w * h;
    if (area > ctx->bestArea) {
        ctx->bestArea = area;
        ctx->bestHwnd = hwnd;
    }
    return TRUE;
}

HWND FindMainGameWindow() {
    WindowSearchCtx ctx{GetCurrentProcessId(), nullptr, 0};
    EnumWindows(EnumGameWindowProc, reinterpret_cast<LPARAM>(&ctx));
    return ctx.bestHwnd;
}

void RestoreWindowSubclass() {
    if (g_gameHwnd && g_origWndProc && IsWindow(g_gameHwnd)) {
        auto currentProc = reinterpret_cast<WNDPROC>(GetWindowLongPtrW(g_gameHwnd, GWLP_WNDPROC));
        if (currentProc == &HookedWndProc) {
            SetWindowLongPtrW(g_gameHwnd, GWLP_WNDPROC, reinterpret_cast<LONG_PTR>(g_origWndProc));
        }
    }
    g_origWndProc = nullptr;
    g_gameHwnd = nullptr;
}

void AttachWindowSubclass(HWND newHwnd) {
    if (!newHwnd || !IsWindow(newHwnd) || newHwnd == g_gameHwnd) {
        return;
    }

    RestoreWindowSubclass();
    g_gameHwnd = newHwnd;
    g_origWndProc = reinterpret_cast<WNDPROC>(
        SetWindowLongPtrW(g_gameHwnd, GWLP_WNDPROC, reinterpret_cast<LONG_PTR>(&HookedWndProc)));
    PostMessageW(g_gameHwnd, WM_ACTIVATEAPP, TRUE, 0);
    PostMessageW(g_gameHwnd, WM_ACTIVATE, WA_ACTIVE, 0);
}

DWORD WINAPI WorkerThread(LPVOID) {
    HMODULE win32u = GetModuleHandleW(L"win32u.dll");
    if (!win32u) {
        win32u = LoadLibraryW(L"win32u.dll");
    }
    HMODULE user32 = GetModuleHandleW(L"user32.dll");
    if (!user32) {
        user32 = LoadLibraryW(L"user32.dll");
    }

#ifdef _WIN64
    auto syscallVerifier = VerifySyscallStub16;
    constexpr int syscallCopyLen = 16;
#else
    auto syscallVerifier = VerifyWow64SyscallStub5;
    constexpr int syscallCopyLen = 5;
#endif

    if (win32u) {
        InstallInlineHook(
            reinterpret_cast<void*>(GetProcAddress(win32u, "NtUserClipCursor")),
            reinterpret_cast<void*>(&DetourNtUserClipCursor),
            &g_trampClipCursor,
            syscallCopyLen,
            syscallVerifier);
        InstallInlineHook(
            reinterpret_cast<void*>(GetProcAddress(win32u, "NtUserSetCursorPos")),
            reinterpret_cast<void*>(&DetourNtUserSetCursorPos),
            &g_trampSetCursorPos,
            syscallCopyLen,
            syscallVerifier);
        InstallInlineHook(
            reinterpret_cast<void*>(GetProcAddress(win32u, "NtUserShowCursor")),
            reinterpret_cast<void*>(&DetourNtUserShowCursor),
            &g_trampShowCursor,
            syscallCopyLen,
            syscallVerifier);
        InstallInlineHook(
            reinterpret_cast<void*>(GetProcAddress(win32u, "NtUserGetForegroundWindow")),
            reinterpret_cast<void*>(&DetourNtUserGetForegroundWindow),
            &g_trampGetForegroundWindow,
            syscallCopyLen,
            syscallVerifier);
        InstallInlineHook(
            reinterpret_cast<void*>(GetProcAddress(win32u, "NtUserGetAsyncKeyState")),
            reinterpret_cast<void*>(&DetourNtUserGetAsyncKeyState),
            &g_trampGetAsyncKeyState,
            syscallCopyLen,
            syscallVerifier);
        InstallInlineHook(
            reinterpret_cast<void*>(GetProcAddress(win32u, "NtUserGetKeyState")),
            reinterpret_cast<void*>(&DetourNtUserGetKeyState),
            &g_trampGetKeyState,
            syscallCopyLen,
            syscallVerifier);
        InstallInlineHook(
            reinterpret_cast<void*>(GetProcAddress(win32u, "NtUserGetRawInputData")),
            reinterpret_cast<void*>(&DetourNtUserGetRawInputData),
            &g_trampGetRawInputData,
            syscallCopyLen,
            syscallVerifier);
    }

    if (!g_trampGetForegroundWindow && user32) {
        g_trampGetForegroundWindow = LoadProc<FnGetForegroundWindow>(user32, "GetForegroundWindow");
    }

    if (user32) {
#ifdef _WIN64
        InstallInlineHook(
            reinterpret_cast<void*>(GetProcAddress(user32, "GetActiveWindow")),
            reinterpret_cast<void*>(&DetourGetActiveWindow),
            &g_trampGetActiveWindow,
            16,
            VerifyGsTebStub16);
        InstallInlineHook(
            reinterpret_cast<void*>(GetProcAddress(user32, "GetFocus")),
            reinterpret_cast<void*>(&DetourGetFocus),
            &g_trampGetFocus,
            16,
            VerifyGsTebStub16);
#else
        InstallInlineHook(
            reinterpret_cast<void*>(GetProcAddress(user32, "GetActiveWindow")),
            reinterpret_cast<void*>(&DetourGetActiveWindow),
            &g_trampGetActiveWindow,
            5,
            VerifyHotpatchStub5);
        InstallInlineHook(
            reinterpret_cast<void*>(GetProcAddress(user32, "GetFocus")),
            reinterpret_cast<void*>(&DetourGetFocus),
            &g_trampGetFocus,
            6,
            VerifyFsTebStub6);
#endif
    }

    if (g_trampClipCursor) {
        g_trampClipCursor(nullptr);
    }

    InterlockedExchange(&g_active, 1);

    HWND initialHwnd = FindMainGameWindow();
    if (initialHwnd) {
        AttachWindowSubclass(initialHwnd);
    }

    const DWORD pid = GetCurrentProcessId();
    wchar_t localEventName[128]{};
    wchar_t globalEventName[128]{};
    wsprintfW(localEventName, L"Local\\DualPlayFocusHook_Stop_%lu", pid);
    wsprintfW(globalEventName, L"Global\\DualPlayFocusHook_Stop_%lu", pid);

    HANDLE localStopEvent = CreateEventW(nullptr, TRUE, FALSE, localEventName);
    HANDLE globalStopEvent = OpenEventW(SYNCHRONIZE, FALSE, globalEventName);

    HANDLE waitHandles[2]{};
    DWORD waitCount = 0;
    if (localStopEvent) waitHandles[waitCount++] = localStopEvent;
    if (globalStopEvent) waitHandles[waitCount++] = globalStopEvent;

    if (waitCount > 0) {
        while (WaitForMultipleObjects(waitCount, waitHandles, FALSE, 500) == WAIT_TIMEOUT) {
            if (!globalStopEvent) {
                globalStopEvent = OpenEventW(SYNCHRONIZE, FALSE, globalEventName);
                if (globalStopEvent && waitCount < 2) {
                    waitHandles[waitCount++] = globalStopEvent;
                }
            }

            HWND currentBest = FindMainGameWindow();
            if (currentBest && currentBest != g_gameHwnd) {
                AttachWindowSubclass(currentBest);
            }
        }
    }

    if (localStopEvent) CloseHandle(localStopEvent);
    if (globalStopEvent) CloseHandle(globalStopEvent);

    RestoreWindowSubclass();
    RemoveAllInlineHooks();
    FreeLibraryAndExitThread(g_selfModule, 0);
    return 0;
}

}  // namespace

BOOL APIENTRY DllMain(HMODULE hModule, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        g_selfModule = hModule;
        DisableThreadLibraryCalls(hModule);
        HANDLE thread = CreateThread(nullptr, 0, WorkerThread, nullptr, 0, nullptr);
        if (thread) {
            CloseHandle(thread);
        }
    }
    return TRUE;
}
