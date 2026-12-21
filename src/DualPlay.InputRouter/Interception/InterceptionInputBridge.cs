using System.Runtime.InteropServices;
using DualPlay.Core.Abstractions;
using DualPlay.InputRouter.Interop;
using Microsoft.Extensions.Logging;

namespace DualPlay.InputRouter.Interception;

/// <summary>
/// Isola um mouse/teclado secundário por HardwareId via driver Interception (opcional),
/// impedindo vazamento de input para o monitor principal, injetando na janela da TV e detectando Ctrl+Alt+Backspace.
/// </summary>
public sealed class InterceptionInputBridge : IInterceptionBridge
{
    private readonly ILogger<InterceptionInputBridge> _logger;
    private readonly object _sync = new();
    private CancellationTokenSource? _loopCts;
    private Thread? _workerThread;
    private bool _disposed;

    public InterceptionInputBridge(ILogger<InterceptionInputBridge> logger)
    {
        _logger = logger;
    }

    public bool IsAvailable
    {
        get
        {
            try
            {
                var ctx = InterceptionNative.interception_create_context();
                if (ctx == IntPtr.Zero)
                {
                    return false;
                }

                InterceptionNative.interception_destroy_context(ctx);
                return true;
            }
            catch (DllNotFoundException)
            {
                return false;
            }
            catch
            {
                return false;
            }
        }
    }

    public Task StartFilteringAsync(
        IReadOnlyCollection<string> deviceHardwareIds,
        Action onEmergencyShortcut,
        ITargetInputInjector? targetInjector = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(deviceHardwareIds);
        ArgumentNullException.ThrowIfNull(onEmergencyShortcut);
        ct.ThrowIfCancellationRequested();

        lock (_sync)
        {
            if (_workerThread != null)
            {
                return Task.CompletedTask;
            }

            if (!IsAvailable)
            {
                _logger.LogWarning("Driver Interception não está instalado; isolamento de mouse/teclado secundário ignorado.");
                return Task.CompletedTask;
            }

            var targetSet = new HashSet<string>(
                deviceHardwareIds.Where(id => !string.IsNullOrWhiteSpace(id)),
                StringComparer.OrdinalIgnoreCase);

            _loopCts = new CancellationTokenSource();
            var token = _loopCts.Token;

            _workerThread = new Thread(() => RunLoop(targetSet, onEmergencyShortcut, targetInjector, token))
            {
                IsBackground = true,
                Priority = ThreadPriority.Highest,
                Name = "DualPlay-Interception"
            };
            _workerThread.Start();
        }

        return Task.CompletedTask;
    }

    public Task StopFilteringAsync(CancellationToken ct = default)
    {
        Thread? threadToJoin;
        lock (_sync)
        {
            _loopCts?.Cancel();
            threadToJoin = _workerThread;
            _workerThread = null;
        }

        threadToJoin?.Join(TimeSpan.FromSeconds(2));
        _loopCts?.Dispose();
        _loopCts = null;

        return Task.CompletedTask;
    }

    private void RunLoop(
        HashSet<string> isolatedHardwareIds,
        Action onEmergencyShortcut,
        ITargetInputInjector? targetInjector,
        CancellationToken ct)
    {
        IntPtr context = IntPtr.Zero;
        IntPtr strokeBuffer = Marshal.AllocHGlobal(Math.Max(
            Marshal.SizeOf<InterceptionNative.KeyStroke>(),
            Marshal.SizeOf<InterceptionNative.MouseStroke>()));

        try
        {
            context = InterceptionNative.interception_create_context();
            if (context == IntPtr.Zero)
            {
                _logger.LogWarning("interception_create_context retornou ponteiro nulo.");
                return;
            }

            InterceptionNative.PredicateDelegate isKey = InterceptionNative.interception_is_keyboard;
            InterceptionNative.PredicateDelegate isMouse = InterceptionNative.interception_is_mouse;
            InterceptionNative.interception_set_filter(context, isKey, InterceptionNative.INTERCEPTION_FILTER_KEY_ALL);
            InterceptionNative.interception_set_filter(context, isMouse, InterceptionNative.INTERCEPTION_FILTER_MOUSE_ALL);

            var hardwareCache = new Dictionary<int, bool>();
            bool ctrlDown = false;
            bool altDown = false;

            while (!ct.IsCancellationRequested)
            {
                var device = InterceptionNative.interception_wait_with_timeout(context, 100);
                if (device <= 0)
                {
                    continue;
                }

                if (InterceptionNative.interception_receive(context, device, strokeBuffer, 1) <= 0)
                {
                    continue;
                }

                var isKeyboard = InterceptionNative.interception_is_keyboard(device) != 0;
                if (isKeyboard)
                {
                    var key = Marshal.PtrToStructure<InterceptionNative.KeyStroke>(strokeBuffer);
                    var isKeyUp = (key.State & InterceptionNative.KEY_UP_FLAG) != 0;

                    if (key.Code == InterceptionNative.SCANCODE_CTRL)
                    {
                        ctrlDown = !isKeyUp;
                    }
                    else if (key.Code == InterceptionNative.SCANCODE_ALT)
                    {
                        altDown = !isKeyUp;
                    }
                    else if (!isKeyUp && ctrlDown && altDown && key.Code == InterceptionNative.SCANCODE_BACKSPACE)
                    {
                        _logger.LogWarning("Atalho de emergência Ctrl+Alt+Backspace detectado pelo Interception.");
                        Task.Run(onEmergencyShortcut);
                        break;
                    }
                }

                if (!hardwareCache.TryGetValue(device, out var isIsolatedDevice))
                {
                    var hwId = ReadHardwareId(context, device);
                    isIsolatedDevice = isolatedHardwareIds.Any(target =>
                        hwId.Contains(target, StringComparison.OrdinalIgnoreCase)
                        || target.Contains(hwId, StringComparison.OrdinalIgnoreCase));
                    hardwareCache[device] = isIsolatedDevice;
                }

                if (!isIsolatedDevice)
                {
                    InterceptionNative.interception_send(context, device, strokeBuffer, 1);
                }
                else if (targetInjector != null)
                {
                    if (isKeyboard)
                    {
                        var key = Marshal.PtrToStructure<InterceptionNative.KeyStroke>(strokeBuffer);
                        targetInjector.InjectKey(key.Code, key.State);
                    }
                    else if (InterceptionNative.interception_is_mouse(device) != 0)
                    {
                        var mouse = Marshal.PtrToStructure<InterceptionNative.MouseStroke>(strokeBuffer);
                        targetInjector.InjectMouse(mouse.State, mouse.Flags, mouse.Rolling, mouse.X, mouse.Y);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erro no loop Interception; encerrando filtro para evitar travamento de entrada.");
        }
        finally
        {
            if (context != IntPtr.Zero)
            {
                InterceptionNative.interception_destroy_context(context);
            }

            Marshal.FreeHGlobal(strokeBuffer);
        }
    }

    private static string ReadHardwareId(IntPtr context, int device)
    {
        const int bufferBytes = 512;
        var ptr = Marshal.AllocHGlobal(bufferBytes);
        try
        {
            var len = InterceptionNative.interception_get_hardware_id(context, device, ptr, bufferBytes);
            return len > 0 ? Marshal.PtrToStringUni(ptr) ?? string.Empty : string.Empty;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopFilteringAsync().GetAwaiter().GetResult();
    }
}
