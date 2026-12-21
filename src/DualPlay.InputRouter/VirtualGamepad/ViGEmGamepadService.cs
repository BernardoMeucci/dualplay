using DualPlay.Core.Abstractions;
using DualPlay.Core.Models;
using Microsoft.Extensions.Logging;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Exceptions;
using Nefarius.ViGEm.Client.Targets;

namespace DualPlay.InputRouter.VirtualGamepad;

/// <summary>
/// Cria e gerencia controles virtuais Xbox 360 / DualShock 4 usando ViGEmBus,
/// com repasse atômico (AutoSubmitReport = false) a 1000Hz e rumble não-bloqueante.
/// </summary>
public sealed class ViGEmGamepadService : IVirtualGamepadService
{
    private readonly ILogger<ViGEmGamepadService> _logger;
    private readonly IPhysicalGamepadReader _physicalReader;
    private readonly object _sync = new();
    private readonly List<VirtualGamepadEntry> _controllers = new();
    private ViGEmClient? _client;
    private bool _disposed;

    public ViGEmGamepadService(ILogger<ViGEmGamepadService> logger)
        : this(logger, new XInputPhysicalGamepadReader())
    {
    }

    public ViGEmGamepadService(ILogger<ViGEmGamepadService> logger, IPhysicalGamepadReader physicalReader)
    {
        _logger = logger;
        _physicalReader = physicalReader;
    }

    public bool IsAvailable
    {
        get
        {
            try
            {
                EnsureClient();
                return _client != null;
            }
            catch
            {
                return false;
            }
        }
    }

    public int ActiveCount
    {
        get
        {
            lock (_sync)
            {
                return _controllers.Count;
            }
        }
    }

    public Task<string> CreateVirtualXbox360Async(string sourceDeviceId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        lock (_sync)
        {
            EnsureClient();
            if (_client == null)
            {
                throw new InvalidOperationException("ViGEmBus não está instalado ou acessível neste sistema.");
            }

            var physicalSlot = ClaimNextPhysicalSlot();
            var controller = _client.CreateXbox360Controller();
            controller.AutoSubmitReport = false;
            controller.Connect();

            GamepadForwardingLoop? loop = null;
            if (physicalSlot.HasValue)
            {
                loop = new GamepadForwardingLoop(
                    _physicalReader,
                    physicalSlot.Value,
                    snapshot => GamepadStateMapper.ApplyToXbox360(snapshot, controller),
                    TimeSpan.FromMilliseconds(1));

                controller.FeedbackReceived += (_, args) =>
                    loop.ApplyRumble(new GamepadRumbleState(args.LargeMotor, args.SmallMotor));
            }
            else
            {
                controller.FeedbackReceived += (_, args) =>
                    _logger.LogTrace("Feedback Xbox360 ({Source}): Large={Large}, Small={Small}",
                        sourceDeviceId, args.LargeMotor, args.SmallMotor);
            }

            var virtualId = $"ViGEm-X360-{Guid.NewGuid():N}";
            _controllers.Add(new VirtualGamepadEntry(sourceDeviceId, controller, loop, physicalSlot, IsDualShock4: false));
            _logger.LogInformation(
                "Controle virtual Xbox 360 conectado para {SourceId} ({VirtualId}, XInputSlot={Slot}).",
                sourceDeviceId, virtualId, physicalSlot?.ToString() ?? "none");

            return Task.FromResult(virtualId);
        }
    }

    public Task<string> CreateVirtualDualShock4Async(string sourceDeviceId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        lock (_sync)
        {
            EnsureClient();
            if (_client == null)
            {
                throw new InvalidOperationException("ViGEmBus não está instalado ou acessível neste sistema.");
            }

            var physicalSlot = ClaimNextPhysicalSlot();
            var controller = _client.CreateDualShock4Controller();
            controller.AutoSubmitReport = false;
            controller.Connect();

            GamepadForwardingLoop? loop = null;
            if (physicalSlot.HasValue)
            {
                loop = new GamepadForwardingLoop(
                    _physicalReader,
                    physicalSlot.Value,
                    snapshot => GamepadStateMapper.ApplyToDualShock4(snapshot, controller),
                    TimeSpan.FromMilliseconds(1));

#pragma warning disable CS0618
                controller.FeedbackReceived += (_, args) =>
                    loop.ApplyRumble(new GamepadRumbleState(args.LargeMotor, args.SmallMotor));
#pragma warning restore CS0618
            }

            var virtualId = $"ViGEm-DS4-{Guid.NewGuid():N}";
            _controllers.Add(new VirtualGamepadEntry(sourceDeviceId, controller, loop, physicalSlot, IsDualShock4: true));
            _logger.LogInformation(
                "Controle virtual DualShock 4 conectado para {SourceId} ({VirtualId}, XInputSlot={Slot}).",
                sourceDeviceId, virtualId, physicalSlot?.ToString() ?? "none");

            return Task.FromResult(virtualId);
        }
    }

    public Task DestroyAllAsync(CancellationToken ct = default)
    {
        lock (_sync)
        {
            foreach (var entry in _controllers)
            {
                try
                {
                    entry.ForwardingLoop?.Dispose();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Erro ao encerrar forwarding loop de {SourceId}.", entry.SourceId);
                }

                try
                {
                    if (entry.IsDualShock4 && entry.Controller is IDualShock4Controller ds4)
                    {
                        GamepadStateMapper.ApplyToDualShock4(default, ds4);
                    }
                    else if (!entry.IsDualShock4 && entry.Controller is IXbox360Controller x360)
                    {
                        GamepadStateMapper.ApplyToXbox360(default, x360);
                    }

                    entry.Controller.Disconnect();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Erro ao desconectar controle virtual de {SourceId}.", entry.SourceId);
                }
            }

            _controllers.Clear();
        }

        return Task.CompletedTask;
    }

    private int? ClaimNextPhysicalSlot()
    {
        var claimed = _controllers
            .Where(c => c.PhysicalSlot.HasValue)
            .Select(c => c.PhysicalSlot!.Value)
            .ToHashSet();

        foreach (var index in _physicalReader.GetConnectedUserIndices())
        {
            if (!claimed.Contains(index))
            {
                return index;
            }
        }

        return null;
    }

    private void EnsureClient()
    {
        if (_disposed || _client != null)
        {
            return;
        }

        try
        {
            _client = new ViGEmClient();
        }
        catch (VigemBusNotFoundException ex)
        {
            _logger.LogDebug(ex, "Driver ViGEmBus não encontrado.");
            _client = null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Falha ao inicializar ViGEmClient.");
            _client = null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DestroyAllAsync().GetAwaiter().GetResult();
        _client?.Dispose();
        _client = null;
    }

    private sealed record VirtualGamepadEntry(
        string SourceId,
        IVirtualGamepad Controller,
        GamepadForwardingLoop? ForwardingLoop,
        int? PhysicalSlot,
        bool IsDualShock4);
}
