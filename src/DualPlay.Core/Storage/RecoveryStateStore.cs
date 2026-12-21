using System.Text.Json;
using DualPlay.Core.Models;

namespace DualPlay.Core.Storage;

/// <summary>
/// Persiste o estado transacional em %ProgramData%\DualPlay\recovery_state.json para garantir rollback após crash/queda.
/// </summary>
public sealed class RecoveryStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly SemaphoreSlim _gate = new(1, 1);

    public string FilePath { get; }

    public RecoveryStateStore(string? customFilePath = null)
    {
        FilePath = string.IsNullOrWhiteSpace(customFilePath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "DualPlay",
                "recovery_state.json")
            : customFilePath;
    }

    public async Task<RecoveryState> LoadAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(FilePath))
            {
                return new RecoveryState { HasPendingRecovery = false };
            }

            var json = await File.ReadAllTextAsync(FilePath, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json))
            {
                return new RecoveryState { HasPendingRecovery = false };
            }

            return JsonSerializer.Deserialize<RecoveryState>(json, JsonOptions)
                ?? new RecoveryState { HasPendingRecovery = false };
        }
        catch (JsonException)
        {
            return new RecoveryState { HasPendingRecovery = false };
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(RecoveryState state, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(state);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            state.RecordedAtUtc = DateTimeOffset.UtcNow;
            var directory = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempFile = $"{FilePath}.{Guid.NewGuid():N}.tmp";
            var json = JsonSerializer.Serialize(state, JsonOptions);
            await File.WriteAllTextAsync(tempFile, json, ct).ConfigureAwait(false);
            File.Move(tempFile, FilePath, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ClearAsync(CancellationToken ct = default)
    {
        await SaveAsync(new RecoveryState { HasPendingRecovery = false }, ct).ConfigureAwait(false);
    }
}
