using System.Runtime.InteropServices;
using DualPlay.Core.Abstractions;
using DualPlay.Core.Models;
using DualPlay.Service.Interop;
using Microsoft.Extensions.Logging;

namespace DualPlay.Service.Audio;

/// <summary>
/// Enumera endpoints de saída via WASAPI e vincula/restaura áudio por PID para a sessão da TV.
/// </summary>
public sealed class WasapiAudioRouter : IAudioRouter
{
    private readonly ILogger<WasapiAudioRouter> _logger;

    public WasapiAudioRouter(ILogger<WasapiAudioRouter> logger)
    {
        _logger = logger;
    }

    public Task<IReadOnlyList<AudioEndpointInfo>> GetOutputEndpointsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var list = new List<AudioEndpointInfo>();

        try
        {
            var enumerator = (WasapiComInterfaces.IMMDeviceEnumerator)new WasapiComInterfaces.MMDeviceEnumeratorComObject();

            string? defaultId = null;
            if (enumerator.GetDefaultAudioEndpoint(
                    WasapiComInterfaces.EDataFlow.eRender,
                    WasapiComInterfaces.ERole.eMultimedia,
                    out var defaultDevice) == 0 && defaultDevice != null)
            {
                defaultDevice.GetId(out defaultId);
                Marshal.ReleaseComObject(defaultDevice);
            }

            if (enumerator.EnumAudioEndpoints(
                    WasapiComInterfaces.EDataFlow.eRender,
                    WasapiComInterfaces.DEVICE_STATE_ACTIVE,
                    out var collection) == 0 && collection != null)
            {
                collection.GetCount(out var count);
                for (uint i = 0; i < count; i++)
                {
                    if (collection.Item(i, out var device) != 0 || device == null)
                    {
                        continue;
                    }

                    try
                    {
                        device.GetId(out var id);
                        var friendlyName = ReadFriendlyName(device) ?? id;
                        var isHdmi = friendlyName.Contains("HDMI", StringComparison.OrdinalIgnoreCase)
                                     || friendlyName.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
                                     || friendlyName.Contains("AMD High Definition", StringComparison.OrdinalIgnoreCase)
                                     || friendlyName.Contains("Display Audio", StringComparison.OrdinalIgnoreCase)
                                     || friendlyName.Contains("TV", StringComparison.OrdinalIgnoreCase);

                        list.Add(new AudioEndpointInfo(
                            id,
                            friendlyName,
                            string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase),
                            isHdmi));
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(device);
                    }
                }

                Marshal.ReleaseComObject(collection);
            }

            Marshal.ReleaseComObject(enumerator);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Falha ao enumerar endpoints WASAPI.");
        }

        return Task.FromResult<IReadOnlyList<AudioEndpointInfo>>(list);
    }

    public Task BindProcessesToEndpointAsync(IReadOnlyCollection<int> pids, string endpointId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (pids.Count == 0 || string.IsNullOrWhiteSpace(endpointId))
        {
            return Task.CompletedTask;
        }

        ApplyPersistedEndpoint(pids, endpointId);
        return Task.CompletedTask;
    }

    public Task RestoreProcessBindingsAsync(IReadOnlyCollection<int> pids, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (pids.Count == 0)
        {
            return Task.CompletedTask;
        }

        ApplyPersistedEndpoint(pids, string.Empty);
        return Task.CompletedTask;
    }

    public const string DevInterfaceAudioRender = "{e6327cad-dcec-4949-ae8a-991e976a79d2}";

    public static string ToAudioPolicyDevicePath(string mmDeviceId)
    {
        if (string.IsNullOrWhiteSpace(mmDeviceId))
        {
            return string.Empty;
        }

        if (mmDeviceId.StartsWith(@"\\?\SWD#MMDEVAPI#", StringComparison.OrdinalIgnoreCase))
        {
            return mmDeviceId;
        }

        return $@"\\?\SWD#MMDEVAPI#{mmDeviceId}#{DevInterfaceAudioRender}";
    }

    private void ApplyPersistedEndpoint(IReadOnlyCollection<int> pids, string endpointId)
    {
        IntPtr factoryPtr = IntPtr.Zero;
        IntPtr classIdHstring = IntPtr.Zero;
        IntPtr endpointHstring = IntPtr.Zero;

        try
        {
            const string className = "Windows.Media.Internal.AudioPolicyConfig";
            var hr = WasapiComInterfaces.WindowsCreateString(className, className.Length, out classIdHstring);
            if (hr != 0)
            {
                _logger.LogDebug("WindowsCreateString falhou com HRESULT 0x{Hr:X8}.", hr);
                return;
            }

            var iid = typeof(WasapiComInterfaces.IAudioPolicyConfigFactory).GUID;
            hr = WasapiComInterfaces.RoGetActivationFactory(classIdHstring, ref iid, out factoryPtr);
            if (hr != 0 || factoryPtr == IntPtr.Zero)
            {
                _logger.LogWarning("IAudioPolicyConfigFactory indisponível nesta build (HRESULT 0x{Hr:X8}).", hr);
                return;
            }

            var factory = (WasapiComInterfaces.IAudioPolicyConfigFactory)Marshal.GetObjectForIUnknown(factoryPtr);
            var policyPath = ToAudioPolicyDevicePath(endpointId);
            if (!string.IsNullOrEmpty(policyPath))
            {
                WasapiComInterfaces.WindowsCreateString(policyPath, policyPath.Length, out endpointHstring);
            }

            foreach (var pid in pids.Where(p => p > 0))
            {
                factory.SetPersistedDefaultAudioEndpoint(
                    (uint)pid,
                    WasapiComInterfaces.EDataFlow.eRender,
                    WasapiComInterfaces.ERole.eMultimedia,
                    endpointHstring);

                factory.SetPersistedDefaultAudioEndpoint(
                    (uint)pid,
                    WasapiComInterfaces.EDataFlow.eRender,
                    WasapiComInterfaces.ERole.eConsole,
                    endpointHstring);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Erro ao aplicar roteamento WASAPI por PID.");
        }
        finally
        {
            if (endpointHstring != IntPtr.Zero)
            {
                WasapiComInterfaces.WindowsDeleteString(endpointHstring);
            }

            if (classIdHstring != IntPtr.Zero)
            {
                WasapiComInterfaces.WindowsDeleteString(classIdHstring);
            }

            if (factoryPtr != IntPtr.Zero)
            {
                Marshal.Release(factoryPtr);
            }
        }
    }

    private static string? ReadFriendlyName(WasapiComInterfaces.IMMDevice device)
    {
        if (device.OpenPropertyStore(WasapiComInterfaces.STGM_READ, out var store) != 0 || store == null)
        {
            return null;
        }

        try
        {
            var key = WasapiComInterfaces.PKEY_Device_FriendlyName;
            if (store.GetValue(ref key, out var prop) != 0)
            {
                return null;
            }

            try
            {
                return prop.vt == 31 && prop.union1 != IntPtr.Zero
                    ? Marshal.PtrToStringUni(prop.union1)
                    : null;
            }
            finally
            {
                WasapiComInterfaces.PropVariantClear(ref prop);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(store);
        }
    }
}
