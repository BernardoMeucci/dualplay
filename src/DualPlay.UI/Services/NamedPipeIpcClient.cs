using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using DualPlay.Core.Contracts;
using DualPlay.Core.Ipc;

namespace DualPlay.UI.Services;

/// <summary>
/// Cliente Named Pipes assíncrono com reconexão, envio de Heartbeat e recepção de eventos push do serviço.
/// </summary>
public sealed class NamedPipeIpcClient : IAsyncDisposable
{
    private readonly string _pipeName;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<IpcEnvelope>> _pendingRequests = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    private NamedPipeClientStream? _stream;
    private CancellationTokenSource? _sessionCts;
    private Task? _readLoopTask;
    private Task? _heartbeatLoopTask;

    public bool IsConnected => _stream is { IsConnected: true };

    public event EventHandler<bool>? ConnectionStateChanged;
    public event EventHandler<IpcEnvelope>? EventReceived;

    public NamedPipeIpcClient(string pipeName = IpcConstants.DefaultPipeName)
    {
        _pipeName = pipeName;
    }

    public async Task<bool> ConnectAsync(TimeSpan? timeout = null, CancellationToken ct = default)
    {
        if (IsConnected)
        {
            return true;
        }

        await DisconnectAsync().ConfigureAwait(false);

        var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            var effectiveTimeout = (int)(timeout ?? TimeSpan.FromSeconds(2)).TotalMilliseconds;
            await client.ConnectAsync(effectiveTimeout, ct).ConfigureAwait(false);

            _stream = client;
            _sessionCts = new CancellationTokenSource();
            _readLoopTask = Task.Run(() => ReadLoopAsync(client, _sessionCts.Token));
            _heartbeatLoopTask = Task.Run(() => HeartbeatLoopAsync(_sessionCts.Token));
            ConnectionStateChanged?.Invoke(this, true);
            return true;
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            ConnectionStateChanged?.Invoke(this, false);
            return false;
        }
    }

    public async Task DisconnectAsync()
    {
        if (_sessionCts != null)
        {
            _sessionCts.Cancel();
        }

        foreach (var pending in _pendingRequests.Values)
        {
            pending.TrySetCanceled();
        }
        _pendingRequests.Clear();

        if (_stream != null)
        {
            await _stream.DisposeAsync().ConfigureAwait(false);
            _stream = null;
        }

        if (_readLoopTask != null)
        {
            try { await _readLoopTask.ConfigureAwait(false); } catch { }
            _readLoopTask = null;
        }

        if (_heartbeatLoopTask != null)
        {
            try { await _heartbeatLoopTask.ConfigureAwait(false); } catch { }
            _heartbeatLoopTask = null;
        }

        _sessionCts?.Dispose();
        _sessionCts = null;
    }

    public async Task<TResponse?> SendCommandAsync<TResponse>(
        string commandName,
        object? payload = null,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        if (!IsConnected && !await ConnectAsync(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false))
        {
            throw new IOException($"Não foi possível conectar ao pipe \\\\.\\pipe\\{_pipeName}.");
        }

        var envelope = payload == null
            ? IpcEnvelope.CreateRequest(commandName)
            : IpcEnvelope.CreateRequest(commandName, payload);

        var tcs = new TaskCompletionSource<IpcEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingRequests[envelope.MessageId] = tcs;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout ?? TimeSpan.FromSeconds(10));
        using var registration = timeoutCts.Token.Register(() => tcs.TrySetCanceled(timeoutCts.Token));

        try
        {
            await _writeLock.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            try
            {
                if (_stream == null || !_stream.IsConnected)
                {
                    throw new IOException("Pipe desconectado antes do envio.");
                }

                await PipeMessageFraming.WriteEnvelopeAsync(_stream, envelope, timeoutCts.Token).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }

            var response = await tcs.Task.ConfigureAwait(false);
            if (!response.Success)
            {
                throw new InvalidOperationException(response.Error ?? $"Falha no comando {commandName}.");
            }

            return response.DeserializePayload<TResponse>();
        }
        finally
        {
            _pendingRequests.TryRemove(envelope.MessageId, out _);
        }
    }

    private async Task ReadLoopAsync(NamedPipeClientStream stream, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && stream.IsConnected)
            {
                var envelope = await PipeMessageFraming.ReadEnvelopeAsync(stream, ct).ConfigureAwait(false);
                if (envelope == null)
                {
                    break;
                }

                if (envelope.Kind == IpcMessageKind.Response)
                {
                    if (_pendingRequests.TryRemove(envelope.MessageId, out var tcs))
                    {
                        tcs.TrySetResult(envelope);
                    }
                }
                else if (envelope.Kind == IpcMessageKind.Event)
                {
                    EventReceived?.Invoke(this, envelope);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Encerramento esperado
        }
        catch
        {
            // Pipe encerrado
        }
        finally
        {
            ConnectionStateChanged?.Invoke(this, false);
        }
    }

    private async Task HeartbeatLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(IpcConstants.HeartbeatIntervalMs));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (!IsConnected)
                {
                    continue;
                }

                try
                {
                    await SendCommandAsync<OperationResultDto>(
                        IpcCommandNames.Heartbeat,
                        new HeartbeatRequest(null, DateTimeOffset.UtcNow),
                        TimeSpan.FromSeconds(2),
                        ct).ConfigureAwait(false);
                }
                catch
                {
                    // Ignora falha transitória de heartbeat
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Encerramento normal
        }
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync().ConfigureAwait(false);
        _writeLock.Dispose();
    }
}
