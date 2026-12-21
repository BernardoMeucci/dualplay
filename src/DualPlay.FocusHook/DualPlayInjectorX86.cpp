#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shellapi.h>
#include <cstdlib>
#include <cstring>

namespace {

void EnableDebugPrivilege() {
    HANDLE token = nullptr;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, &token)) {
        return;
    }

    LUID luid{};
    if (LookupPrivilegeValueW(nullptr, L"SeDebugPrivilege", &luid)) {
        TOKEN_PRIVILEGES tp{};
        tp.PrivilegeCount = 1;
        tp.Privileges[0].Luid = luid;
        tp.Privileges[0].Attributes = SE_PRIVILEGE_ENABLED;
        AdjustTokenPrivileges(token, FALSE, &tp, sizeof(tp), nullptr, nullptr);
    }

    CloseHandle(token);
}

}  // namespace

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int) {
    int argc = 0;
    LPWSTR* argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    if (!argv || argc < 3) {
        if (argv) LocalFree(argv);
        return 1;
    }

    DWORD pid = static_cast<DWORD>(_wtoi(argv[1]));
    const wchar_t* dllPath = argv[2];
    if (pid == 0 || !dllPath || dllPath[0] == L'\0') {
        LocalFree(argv);
        return 2;
    }

    EnableDebugPrivilege();

    HANDLE hProcess = OpenProcess(
        PROCESS_CREATE_THREAD | PROCESS_QUERY_INFORMATION | PROCESS_VM_OPERATION | PROCESS_VM_WRITE | PROCESS_VM_READ,
        FALSE,
        pid);

    if (!hProcess) {
        DWORD err = GetLastError();
        LocalFree(argv);
        return static_cast<int>(err ? err : 5);
    }

    size_t byteLen = (wcslen(dllPath) + 1) * sizeof(wchar_t);
    LPVOID remoteMem = VirtualAllocEx(hProcess, nullptr, byteLen, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
    if (!remoteMem) {
        DWORD err = GetLastError();
        CloseHandle(hProcess);
        LocalFree(argv);
        return static_cast<int>(err ? err : 8);
    }

    int exitResult = 0;
    if (!WriteProcessMemory(hProcess, remoteMem, dllPath, byteLen, nullptr)) {
        exitResult = static_cast<int>(GetLastError());
    } else {
        HMODULE k32 = GetModuleHandleW(L"kernel32.dll");
        void* loadLib = reinterpret_cast<void*>(GetProcAddress(k32, "LoadLibraryW"));
        LPTHREAD_START_ROUTINE startAddr{};
        std::memcpy(&startAddr, &loadLib, sizeof(startAddr));

        HANDLE hThread = CreateRemoteThread(hProcess, nullptr, 0, startAddr, remoteMem, 0, nullptr);
        if (!hThread) {
            exitResult = static_cast<int>(GetLastError());
        } else {
            WaitForSingleObject(hThread, 4000);
            CloseHandle(hThread);
        }
    }

    VirtualFreeEx(hProcess, remoteMem, 0, MEM_RELEASE);
    CloseHandle(hProcess);
    LocalFree(argv);
    return exitResult;
}
