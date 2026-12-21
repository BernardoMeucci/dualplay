using DualPlay.Core.Abstractions;
using DualPlay.Service.Ipc;
using DualPlay.Service.Safety;
using DualPlay.Service.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DualPlay.Service.Hosting;

/// <summary>
/// Worker principal do serviço Windows DualPlay: executa recovery no boot, monitora dispositivos e mantém Watchdog/IPC ativos.
/// </summary>
public sealed class DualPlayWorker : BackgroundService
{
    private readonly SafetyWatchdogService _watchdog;
    private readonly IInputDeviceMonitor _deviceMonitor;
    private readonly NamedPipeIpcServer _ipcServer;
    private readonly SessionOrchestrator _orchestrator;
    private readonly ILogger<DualPlayWorker> _logger;

    public DualPlayWorker(
        SafetyWatchdogService watchdog,
        IInputDeviceMonitor deviceMonitor,
        NamedPipeIpcServer ipcServer,
        SessionOrchestrator orchestrator,
        ILogger<DualPlayWorker> logger)
    {
        _watchdog = watchdog;
        _deviceMonitor = deviceMonitor;
        _ipcServer = ipcServer;
        _orchestrator = orchestrator;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("DualPlay.Service iniciando...");

        await _watchdog.RecoverPendingStateAsync(stoppingToken).ConfigureAwait(false);
        _deviceMonitor.Start();
        _ipcServer.Start();

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken).ConfigureAwait(false);
                await _watchdog.EvaluateHeartbeatAsync(DateTimeOffset.UtcNow, ct: stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Encerramento limpo do serviço
        }
        finally
        {
            _logger.LogInformation("DualPlay.Service encerrando sessão ativa e liberando dispositivos...");
            await _orchestrator.StopSessionAsync(CancellationToken.None).ConfigureAwait(false);
            _deviceMonitor.Stop();
            await _ipcServer.StopAsync().ConfigureAwait(false);
        }
    }
}
