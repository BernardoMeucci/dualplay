using System.Runtime.InteropServices;
using System.Text;
using DualPlay.Core.Abstractions;
using DualPlay.Core.Models;
using DualPlay.InputRouter.Interop;
using Microsoft.Extensions.Logging;

namespace DualPlay.InputRouter.Discovery;

/// <summary>
/// Monitora dispositivos de entrada em tempo real combinando SetupAPI, RawInput e WM_DEVICECHANGE.
/// </summary>
public sealed class Win32DeviceDiscoveryService : IInputDeviceMonitor
{
    private readonly ILogger<Win32DeviceDiscoveryService> _logger;
    private readonly object _sync = new();
    private Dictionary<string, InputDeviceInfo> _knownDevices = new(StringComparer.OrdinalIgnoreCase);
    private Thread? _messageThread;
    private IntPtr _hwnd;
    private IntPtr _notificationHandle;
    private SetupApiNative.WndProcDelegate? _wndProcKeepAlive;
    private bool _running;
    private bool _disposed;

    public event EventHandler<InputDeviceInfo>? DeviceConnected;
    public event EventHandler<InputDeviceInfo>? DeviceDisconnected;

    public Win32DeviceDiscoveryService(ILogger<Win32DeviceDiscoveryService> logger)
    {
        _logger = logger;
    }

    public Task<IReadOnlyList<InputDeviceInfo>> GetConnectedDevicesAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var list = EnumerateCurrentDevices();
        lock (_sync)
        {
            _knownDevices = list.ToDictionary(d => d.DeviceInstanceId, StringComparer.OrdinalIgnoreCase);
        }

        return Task.FromResult<IReadOnlyList<InputDeviceInfo>>(list);
    }

    public void Start()
    {
        lock (_sync)
        {
            if (_running || _disposed)
            {
                return;
            }

            _running = true;
            _knownDevices = EnumerateCurrentDevices()
                .ToDictionary(d => d.DeviceInstanceId, StringComparer.OrdinalIgnoreCase);

            _messageThread = new Thread(RunMessageLoop)
            {
                IsBackground = true,
                Name = "DualPlay-DeviceDiscovery"
            };
            _messageThread.Start();
        }
    }

    public void Stop()
    {
        IntPtr hwndToClose;
        lock (_sync)
        {
            if (!_running)
            {
                return;
            }

            _running = false;
            hwndToClose = _hwnd;
        }

        if (hwndToClose != IntPtr.Zero)
        {
            SetupApiNative.PostMessage(hwndToClose, SetupApiNative.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }

        _messageThread?.Join(TimeSpan.FromSeconds(2));
        _messageThread = null;
    }

    private void RunMessageLoop()
    {
        try
        {
            var className = $"DualPlayHidWatcher_{Guid.NewGuid():N}";
            _wndProcKeepAlive = WndProc;

            var wndClass = new SetupApiNative.WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<SetupApiNative.WNDCLASSEX>(),
                lpfnWndProc = _wndProcKeepAlive,
                lpszClassName = className
            };

            SetupApiNative.RegisterClassEx(ref wndClass);
            _hwnd = SetupApiNative.CreateWindowEx(
                0,
                className,
                "DualPlayDeviceMonitor",
                0,
                0, 0, 0, 0,
                SetupApiNative.HWND_MESSAGE,
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero);

            if (_hwnd == IntPtr.Zero)
            {
                _logger.LogWarning("Não foi possível criar janela HWND_MESSAGE para WM_DEVICECHANGE.");
                return;
            }

            var filter = new SetupApiNative.DEV_BROADCAST_DEVICEINTERFACE
            {
                dbcc_size = Marshal.SizeOf<SetupApiNative.DEV_BROADCAST_DEVICEINTERFACE>(),
                dbcc_devicetype = SetupApiNative.DBT_DEVTYP_DEVICEINTERFACE,
                dbcc_classguid = SetupApiNative.GUID_DEVINTERFACE_HID
            };

            var filterPtr = Marshal.AllocHGlobal(filter.dbcc_size);
            try
            {
                Marshal.StructureToPtr(filter, filterPtr, false);
                _notificationHandle = SetupApiNative.RegisterDeviceNotification(
                    _hwnd,
                    filterPtr,
                    SetupApiNative.DEVICE_NOTIFY_WINDOW_HANDLE);
            }
            finally
            {
                Marshal.FreeHGlobal(filterPtr);
            }

            while (_running && SetupApiNative.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                SetupApiNative.TranslateMessage(ref msg);
                SetupApiNative.DispatchMessage(ref msg);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Loop WM_DEVICECHANGE encerrado com exceção.");
        }
        finally
        {
            if (_notificationHandle != IntPtr.Zero)
            {
                SetupApiNative.UnregisterDeviceNotification(_notificationHandle);
                _notificationHandle = IntPtr.Zero;
            }

            if (_hwnd != IntPtr.Zero)
            {
                SetupApiNative.DestroyWindow(_hwnd);
                _hwnd = IntPtr.Zero;
            }
        }
    }

    private IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == SetupApiNative.WM_DEVICECHANGE)
        {
            var eventType = wParam.ToInt32();
            if (eventType is SetupApiNative.DBT_DEVICEARRIVAL
                or SetupApiNative.DBT_DEVICEREMOVECOMPLETE
                or SetupApiNative.DBT_DEVNODES_CHANGED)
            {
                ReconcileDevices();
            }
        }
        else if (msg == SetupApiNative.WM_CLOSE)
        {
            SetupApiNative.DestroyWindow(hwnd);
            return IntPtr.Zero;
        }

        return SetupApiNative.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private void ReconcileDevices()
    {
        var current = EnumerateCurrentDevices();
        var currentMap = current.ToDictionary(d => d.DeviceInstanceId, StringComparer.OrdinalIgnoreCase);

        List<InputDeviceInfo> added;
        List<InputDeviceInfo> removed;

        lock (_sync)
        {
            added = current.Where(d => !_knownDevices.ContainsKey(d.DeviceInstanceId)).ToList();
            removed = _knownDevices.Values.Where(d => !currentMap.ContainsKey(d.DeviceInstanceId)).ToList();
            _knownDevices = currentMap;
        }

        foreach (var device in added)
        {
            DeviceConnected?.Invoke(this, device);
        }

        foreach (var device in removed)
        {
            DeviceDisconnected?.Invoke(this, device with { IsConnected = false });
        }
    }

    private IReadOnlyList<InputDeviceInfo> EnumerateCurrentDevices()
    {
        var results = new Dictionary<string, InputDeviceInfo>(StringComparer.OrdinalIgnoreCase);

        var rawHints = ReadRawInputHints();

        var hidGuid = SetupApiNative.GUID_DEVINTERFACE_HID;
        var devInfoSet = SetupApiNative.SetupDiGetClassDevs(
            ref hidGuid,
            null,
            IntPtr.Zero,
            SetupApiNative.DIGCF_PRESENT | SetupApiNative.DIGCF_ALLCLASSES);

        if (devInfoSet == new IntPtr(-1))
        {
            return results.Values.ToList();
        }

        try
        {
            var devInfoData = new SetupApiNative.SP_DEVINFO_DATA
            {
                cbSize = (uint)Marshal.SizeOf<SetupApiNative.SP_DEVINFO_DATA>()
            };

            var instanceIdBuffer = new char[512];
            uint index = 0;

            while (SetupApiNative.SetupDiEnumDeviceInfo(devInfoSet, index++, ref devInfoData))
            {
                if (!SetupApiNative.SetupDiGetDeviceInstanceId(
                    devInfoSet,
                    ref devInfoData,
                    instanceIdBuffer,
                    instanceIdBuffer.Length,
                    out _))
                {
                    continue;
                }

                var nullIndex = Array.IndexOf(instanceIdBuffer, '\0');
                var instanceId = (nullIndex >= 0
                    ? new string(instanceIdBuffer, 0, nullIndex)
                    : new string(instanceIdBuffer)).Trim();
                if (!instanceId.StartsWith("HID\\", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var hardwareId = ReadRegistryString(devInfoSet, ref devInfoData, SetupApiNative.SPDRP_HARDWAREID)
                                 ?? instanceId;
                var friendlyName = ReadRegistryString(devInfoSet, ref devInfoData, SetupApiNative.SPDRP_FRIENDLYNAME)
                                   ?? ReadRegistryString(devInfoSet, ref devInfoData, SetupApiNative.SPDRP_DEVICEDESC);

                rawHints.TryGetValue(NormalizeInstanceKey(instanceId), out var hint);

                var classified = DeviceClassifier.Classify(
                    instanceId,
                    hardwareId,
                    friendlyName,
                    hint != null ? (ushort)hint.RawType : null,
                    hint?.UsagePage,
                    hint?.Usage);

                if (classified.Category != InputDeviceCategory.Unknown && !classified.IsVirtual)
                {
                    results[classified.DeviceInstanceId] = classified;
                }
            }
        }
        finally
        {
            SetupApiNative.SetupDiDestroyDeviceInfoList(devInfoSet);
        }

        return results.Values
            .OrderBy(d => d.Category)
            .ThenBy(d => d.FriendlyName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string NormalizeInstanceKey(string instanceId) =>
        instanceId.Replace('\\', '#').ToUpperInvariant();

    private static string? ReadRegistryString(
        IntPtr devInfoSet,
        ref SetupApiNative.SP_DEVINFO_DATA devInfoData,
        uint property)
    {
        var buffer = new byte[1024];
        if (!SetupApiNative.SetupDiGetDeviceRegistryProperty(
            devInfoSet,
            ref devInfoData,
            property,
            out _,
            buffer,
            (uint)buffer.Length,
            out var requiredSize))
        {
            return null;
        }

        if (requiredSize <= 2)
        {
            return null;
        }

        var text = Encoding.Unicode.GetString(buffer, 0, (int)Math.Min(requiredSize, (uint)buffer.Length));
        return text.Split('\0', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
    }

    private sealed record RawInputHint(uint RawType, ushort UsagePage, ushort Usage);

    private static Dictionary<string, RawInputHint> ReadRawInputHints()
    {
        var map = new Dictionary<string, RawInputHint>(StringComparer.OrdinalIgnoreCase);

        uint deviceCount = 0;
        var listSize = (uint)Marshal.SizeOf<SetupApiNative.RAWINPUTDEVICELIST>();
        SetupApiNative.GetRawInputDeviceList(null, ref deviceCount, listSize);
        if (deviceCount == 0)
        {
            return map;
        }

        var devices = new SetupApiNative.RAWINPUTDEVICELIST[deviceCount];
        if (SetupApiNative.GetRawInputDeviceList(devices, ref deviceCount, listSize) == uint.MaxValue)
        {
            return map;
        }

        foreach (var raw in devices)
        {
            uint nameChars = 0;
            SetupApiNative.GetRawInputDeviceInfo(raw.hDevice, SetupApiNative.RIDI_DEVICENAME, IntPtr.Zero, ref nameChars);
            if (nameChars == 0)
            {
                continue;
            }

            var namePtr = Marshal.AllocHGlobal((int)nameChars * 2);
            string? rawName = null;
            try
            {
                if (SetupApiNative.GetRawInputDeviceInfo(raw.hDevice, SetupApiNative.RIDI_DEVICENAME, namePtr, ref nameChars) != uint.MaxValue)
                {
                    rawName = Marshal.PtrToStringUni(namePtr);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(namePtr);
            }

            if (string.IsNullOrWhiteSpace(rawName))
            {
                continue;
            }

            var info = new SetupApiNative.RID_DEVICE_INFO
            {
                cbSize = (uint)Marshal.SizeOf<SetupApiNative.RID_DEVICE_INFO>()
            };
            var infoSize = info.cbSize;
            var infoPtr = Marshal.AllocHGlobal((int)infoSize);
            try
            {
                Marshal.StructureToPtr(info, infoPtr, false);
                if (SetupApiNative.GetRawInputDeviceInfo(raw.hDevice, SetupApiNative.RIDI_DEVICEINFO, infoPtr, ref infoSize) != uint.MaxValue)
                {
                    info = Marshal.PtrToStructure<SetupApiNative.RID_DEVICE_INFO>(infoPtr);
                    var key = rawName.Replace(@"\\?\", string.Empty, StringComparison.OrdinalIgnoreCase)
                        .Split('#')
                        .Take(3);
                    var normalizedPrefix = string.Join('#', key).ToUpperInvariant();
                    map[normalizedPrefix] = new RawInputHint(raw.dwType, info.hid.usUsagePage, info.hid.usUsage);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(infoPtr);
            }
        }

        return map;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
    }
}
