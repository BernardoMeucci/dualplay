using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;

namespace DualPlay.InputRouter.Focus;

public sealed record FocusHookAttachResult(bool Attached, string Message);

/// <summary>
/// Acopla e desacopla com segurança DualPlay.FocusHook.dll (x64) ou DualPlay.FocusHook.x86.dll (WOW64 32-bit)
/// em processos de jogos na TV, habilitando SeDebugPrivilege para evitar acesso negado.
/// </summary>
public sealed class GameFocusHookManager : IDisposable
{
    private const uint PROCESS_CREATE_THREAD = 0x0002;
    private const uint PROCESS_QUERY_INFORMATION = 0x0400;
    private const uint PROCESS_VM_OPERATION = 0x0008;
    private const uint PROCESS_VM_WRITE = 0x0020;
    private const uint PROCESS_VM_READ = 0x0010;
    private const uint MEM_COMMIT = 0x1000;
    private const uint MEM_RESERVE = 0x2000;
    private const uint MEM_RELEASE = 0x8000;
    private const uint PAGE_READWRITE = 0x04;
    private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint SE_PRIVILEGE_ENABLED = 0x00000002;

    private readonly ILogger<GameFocusHookManager> _logger;
    private readonly object _sync = new();
    private readonly Dictionary<int, SafeWaitHandle> _attachedStopEvents = new();
    private bool _disposed;

    public GameFocusHookManager(ILogger<GameFocusHookManager> logger)
    {
        _logger = logger;
        TryEnableDebugPrivilege();
    }

    public IReadOnlyCollection<int> AttachedProcessIds
    {
        get
        {
            lock (_sync)
            {
                return _attachedStopEvents.Keys.ToList();
            }
        }
    }

    public bool IsAttached(int pid)
    {
        lock (_sync)
        {
            return _attachedStopEvents.ContainsKey(pid);
        }
    }

    public FocusHookAttachResult AttachToProcess(int pid, string focusHookDllPath)
    {
        if (_disposed)
        {
            return new FocusHookAttachResult(false, "Gerenciador encerrado.");
        }

        if (!File.Exists(focusHookDllPath))
        {
            return new FocusHookAttachResult(false, $"DualPlay.FocusHook.dll não encontrada em {focusHookDllPath}.");
        }

        lock (_sync)
        {
            if (_attachedStopEvents.ContainsKey(pid))
            {
                return new FocusHookAttachResult(true, $"FocusHook já ativo no PID {pid}.");
            }
        }

        TryEnableDebugPrivilege();
        ClipCursor(IntPtr.Zero);

        var hProcess = OpenProcess(
            PROCESS_CREATE_THREAD | PROCESS_QUERY_INFORMATION | PROCESS_VM_OPERATION | PROCESS_VM_WRITE | PROCESS_VM_READ,
            false,
            (uint)pid);

        if (hProcess == IntPtr.Zero)
        {
            var err = Marshal.GetLastWin32Error();
            return new FocusHookAttachResult(false, $"Sem acesso ao PID {pid} (erro Win32 {err}).");
        }

        try
        {
            var is32BitWow64 = Environment.Is64BitOperatingSystem &&
                               IsWow64Process(hProcess, out var isWow64) &&
                               isWow64;

            var stopEvent = CreateCrossSessionStopEvent(pid);

            if (is32BitWow64)
            {
                var baseDir = Path.GetDirectoryName(Path.GetFullPath(focusHookDllPath)) ?? AppContext.BaseDirectory;
                var x86DllPath = Path.Combine(baseDir, "DualPlay.FocusHook.x86.dll");
                var x86InjectorPath = Path.Combine(baseDir, "DualPlay.Injector.x86.exe");

                if (!File.Exists(x86DllPath) || !File.Exists(x86InjectorPath))
                {
                    stopEvent.Dispose();
                    return new FocusHookAttachResult(
                        false,
                        $"PID {pid} é 32-bit, mas DualPlay.FocusHook.x86.dll / DualPlay.Injector.x86.exe não foram encontrados.");
                }

                var injResult = RunX86Injector(x86InjectorPath, pid, x86DllPath);
                if (!injResult.Attached)
                {
                    stopEvent.Dispose();
                    return injResult;
                }

                lock (_sync)
                {
                    _attachedStopEvents[pid] = stopEvent;
                }

                ClipCursor(IntPtr.Zero);
                _logger.LogInformation("DualPlay.FocusHook.x86.dll acoplada ao PID {Pid} (WOW64 32-bit).", pid);
                return injResult;
            }

            var fullDllPath = Path.GetFullPath(focusHookDllPath);
            var pathBytes = Encoding.Unicode.GetBytes(fullDllPath + "\0");

            var remoteMem = VirtualAllocEx(
                hProcess,
                IntPtr.Zero,
                (UIntPtr)pathBytes.Length,
                MEM_COMMIT | MEM_RESERVE,
                PAGE_READWRITE);

            if (remoteMem == IntPtr.Zero)
            {
                stopEvent.Dispose();
                return new FocusHookAttachResult(false, $"VirtualAllocEx falhou no PID {pid}.");
            }

            try
            {
                if (!WriteProcessMemory(hProcess, remoteMem, pathBytes, (UIntPtr)pathBytes.Length, out _))
                {
                    stopEvent.Dispose();
                    return new FocusHookAttachResult(false, $"WriteProcessMemory falhou no PID {pid}.");
                }

                var kernel32 = GetModuleHandle("kernel32.dll");
                var loadLibraryW = GetProcAddress(kernel32, "LoadLibraryW");
                if (loadLibraryW == IntPtr.Zero)
                {
                    stopEvent.Dispose();
                    return new FocusHookAttachResult(false, "LoadLibraryW não localizado.");
                }

                var hThread = CreateRemoteThread(hProcess, IntPtr.Zero, UIntPtr.Zero, loadLibraryW, remoteMem, 0, out _);
                if (hThread == IntPtr.Zero)
                {
                    var err = Marshal.GetLastWin32Error();
                    stopEvent.Dispose();
                    return new FocusHookAttachResult(false, $"CreateRemoteThread falhou no PID {pid} (erro {err}).");
                }

                try
                {
                    WaitForSingleObject(hThread, 3000);
                }
                finally
                {
                    CloseHandle(hThread);
                }

                lock (_sync)
                {
                    _attachedStopEvents[pid] = stopEvent;
                }

                ClipCursor(IntPtr.Zero);
                _logger.LogInformation("DualPlay.FocusHook.dll acoplada ao PID {Pid} (x64).", pid);
                return new FocusHookAttachResult(true, $"Focus Keeper x64 acoplado ao PID {pid}.");
            }
            finally
            {
                VirtualFreeEx(hProcess, remoteMem, UIntPtr.Zero, MEM_RELEASE);
            }
        }
        finally
        {
            CloseHandle(hProcess);
        }
    }

    private static FocusHookAttachResult RunX86Injector(string injectorPath, int pid, string x86DllPath)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = injectorPath,
                Arguments = $"{pid} \"{x86DllPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            });

            if (proc == null)
            {
                return new FocusHookAttachResult(false, $"Falha ao iniciar DualPlay.Injector.x86.exe para PID {pid}.");
            }

            if (!proc.WaitForExit(5000))
            {
                try { proc.Kill(); } catch { }
                return new FocusHookAttachResult(false, $"Timeout no injetor 32-bit para PID {pid}.");
            }

            return proc.ExitCode == 0
                ? new FocusHookAttachResult(true, $"Focus Keeper x86 acoplado ao PID {pid}.")
                : new FocusHookAttachResult(false, $"Injetor 32-bit retornou erro Win32 {proc.ExitCode} para PID {pid}.");
        }
        catch (Exception ex)
        {
            return new FocusHookAttachResult(false, $"Erro ao executar injetor 32-bit para PID {pid}: {ex.Message}");
        }
    }

    private static SafeWaitHandle CreateCrossSessionStopEvent(int pid)
    {
        IntPtr sdPtr = IntPtr.Zero;
        try
        {
            // Permite que processos em Sessão 1 abram o evento criado pelo serviço em Sessão 0
            if (ConvertStringSecurityDescriptorToSecurityDescriptor("D:(A;;GA;;;AU)(A;;GA;;;SY)", 1, out sdPtr, out _))
            {
                var sa = new SECURITY_ATTRIBUTES
                {
                    nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(),
                    lpSecurityDescriptor = sdPtr,
                    bInheritHandle = false
                };

                var globalHandle = CreateEvent(ref sa, true, false, $@"Global\DualPlayFocusHook_Stop_{pid}");
                if (!globalHandle.IsInvalid)
                {
                    ResetEvent(globalHandle);
                    return globalHandle;
                }
                globalHandle.Dispose();
            }
        }
        catch
        {
            // Fallback para namespace Local\
        }
        finally
        {
            if (sdPtr != IntPtr.Zero)
            {
                LocalFree(sdPtr);
            }
        }

        var localHandle = CreateEvent(IntPtr.Zero, true, false, $@"Local\DualPlayFocusHook_Stop_{pid}");
        if (!localHandle.IsInvalid)
        {
            ResetEvent(localHandle);
        }
        return localHandle;
    }

    private static void TryEnableDebugPrivilege()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out var token))
            {
                return;
            }

            try
            {
                if (!LookupPrivilegeValue(null, "SeDebugPrivilege", out var luid))
                {
                    return;
                }

                var tp = new TOKEN_PRIVILEGES
                {
                    PrivilegeCount = 1,
                    Luid = luid,
                    Attributes = SE_PRIVILEGE_ENABLED
                };
                AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
            }
            finally
            {
                CloseHandle(token);
            }
        }
        catch
        {
            // Ignora quando usuário padrão não possui SeDebugPrivilege
        }
    }

    public void DetachFromProcess(int pid)
    {
        SafeWaitHandle? stopEvent;
        lock (_sync)
        {
            if (!_attachedStopEvents.Remove(pid, out stopEvent))
            {
                return;
            }
        }

        try
        {
            if (!stopEvent.IsInvalid && !stopEvent.IsClosed)
            {
                SetEvent(stopEvent);
            }
            Thread.Sleep(150);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Erro ao sinalizar detach do PID {Pid}.", pid);
        }
        finally
        {
            stopEvent.Dispose();
            ClipCursor(IntPtr.Zero);
        }
    }

    public void DetachAll()
    {
        List<KeyValuePair<int, SafeWaitHandle>> entries;
        lock (_sync)
        {
            entries = _attachedStopEvents.ToList();
            _attachedStopEvents.Clear();
        }

        if (entries.Count == 0)
        {
            ClipCursor(IntPtr.Zero);
            return;
        }

        foreach (var (_, stopEvent) in entries)
        {
            try
            {
                if (!stopEvent.IsInvalid && !stopEvent.IsClosed)
                {
                    SetEvent(stopEvent);
                }
            }
            catch
            {
                // Ignora processo já encerrado
            }
        }

        Thread.Sleep(150);

        foreach (var (_, stopEvent) in entries)
        {
            stopEvent.Dispose();
        }

        ClipCursor(IntPtr.Zero);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DetachAll();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID Luid;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        public bool bInheritHandle;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool LookupPrivilegeValue(string? lpSystemName, string lpName, out LUID lpLuid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr TokenHandle, bool DisableAllPrivileges, ref TOKEN_PRIVILEGES NewState, uint BufferLength, IntPtr PreviousState, IntPtr ReturnLength);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string StringSecurityDescriptor, uint StringSDRevision, out IntPtr SecurityDescriptor, out uint SecurityDescriptorSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeWaitHandle CreateEvent(ref SECURITY_ATTRIBUTES lpEventAttributes, bool bManualReset, bool bInitialState, string lpName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeWaitHandle CreateEvent(IntPtr lpEventAttributes, bool bManualReset, bool bInitialState, string lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetEvent(SafeWaitHandle hEvent);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ResetEvent(SafeWaitHandle hEvent);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool IsWow64Process(IntPtr hProcess, out bool wow64Process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr lpAddress, UIntPtr dwSize, uint flAllocationType, uint flProtect);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr lpAddress, UIntPtr dwSize, uint dwFreeType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, UIntPtr nSize, out UIntPtr lpNumberOfBytesWritten);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string lpModuleName);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateRemoteThread(IntPtr hProcess, IntPtr lpThreadAttributes, UIntPtr dwStackSize, IntPtr lpStartAddress, IntPtr lpParameter, uint dwCreationFlags, out uint lpThreadId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("user32.dll")]
    private static extern bool ClipCursor(IntPtr lpRect);
}
