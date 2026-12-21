using System.Diagnostics;
using DualPlay.Core.Abstractions;
using DualPlay.Core.Storage;
using DualPlay.InputRouter.Interop;
using Microsoft.Extensions.Logging;

namespace DualPlay.InputRouter.Cloaking;

/// <summary>
/// Controla a ocultação de dispositivos físicos via HidHide para evitar duplo input na sessão principal.
/// </summary>
public sealed class HidHideController : IHidCloaker
{
    private readonly ILogger<HidHideController> _logger;
    private readonly HashSet<string> _hiddenDevices = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _gate = new(1, 1);

    public HidHideController(ILogger<HidHideController> logger)
    {
        _logger = logger;
    }

    public bool IsAvailable => HidHideInterop.IsDriverPresent();

    public async Task EnsureApplicationWhitelistedAsync(string exePath, CancellationToken ct = default)
    {
        if (!IsAvailable || string.IsNullOrWhiteSpace(exePath))
        {
            return;
        }

        await RunCliAsync($"--app-reg \"{exePath}\"", ct).ConfigureAwait(false);
        await RunCliAsync("--inv-on", ct).ConfigureAwait(false);
    }

    public async Task HideDeviceAsync(string deviceInstanceId, CancellationToken ct = default)
    {
        var cleanId = JsonProfileStore.SanitizeDeviceId(deviceInstanceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(cleanId);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!IsAvailable)
            {
                _logger.LogWarning("HidHide indisponível; dispositivo {DeviceId} não foi ocultado fisicamente.", cleanId);
                return;
            }

            await RunCliAsync("--inv-on", ct).ConfigureAwait(false);
            await RunCliAsync($"--dev-hide \"{cleanId}\"", ct).ConfigureAwait(false);
            await RunCliAsync("--cloak-on", ct).ConfigureAwait(false);
            _hiddenDevices.Add(cleanId);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task UnhideDeviceAsync(string deviceInstanceId, CancellationToken ct = default)
    {
        var cleanId = JsonProfileStore.SanitizeDeviceId(deviceInstanceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(cleanId);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!IsAvailable)
            {
                _hiddenDevices.Remove(cleanId);
                return;
            }

            await RunCliAsync($"--dev-unhide \"{cleanId}\"", ct).ConfigureAwait(false);
            _hiddenDevices.Remove(cleanId);

            if (_hiddenDevices.Count == 0)
            {
                await RunCliAsync("--cloak-off", ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task UnhideAllAsync(IReadOnlyCollection<string> deviceInstanceIds, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var targets = new HashSet<string>(_hiddenDevices, StringComparer.OrdinalIgnoreCase);
            foreach (var id in deviceInstanceIds)
            {
                var cleanId = JsonProfileStore.SanitizeDeviceId(id);
                if (!string.IsNullOrWhiteSpace(cleanId))
                {
                    targets.Add(cleanId);
                }
            }

            if (IsAvailable)
            {
                foreach (var id in targets)
                {
                    await RunCliAsync($"--dev-unhide \"{id}\"", ct).ConfigureAwait(false);
                }

                await RunCliAsync("--cloak-off", ct).ConfigureAwait(false);
            }

            _hiddenDevices.Clear();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task RunCliAsync(string arguments, CancellationToken ct)
    {
        if (!File.Exists(HidHideInterop.DefaultCliPath))
        {
            _logger.LogDebug("HidHideCLI.exe não encontrado em {Path}. Comando ignorado: {Args}",
                HidHideInterop.DefaultCliPath, arguments);
            return;
        }

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = HidHideInterop.DefaultCliPath,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };

        process.Start();
        await process.WaitForExitAsync(ct).ConfigureAwait(false);

        if (process.ExitCode != 0)
        {
            var stderr = await process.StandardError.ReadToEndAsync(ct).ConfigureAwait(false);
            _logger.LogWarning("HidHideCLI retornou código {ExitCode} para '{Args}': {Error}",
                process.ExitCode, arguments, stderr);
        }
    }
}
