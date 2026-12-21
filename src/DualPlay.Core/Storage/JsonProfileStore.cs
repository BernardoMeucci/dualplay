using System.Text.Json;
using DualPlay.Core.Models;

namespace DualPlay.Core.Storage;

/// <summary>
/// Armazena perfis de configuração em %AppData%\DualPlay\profiles.json com escrita atômica.
/// </summary>
public sealed class JsonProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly SemaphoreSlim _gate = new(1, 1);

    public string FilePath { get; }

    public JsonProfileStore(string? customFilePath = null)
    {
        FilePath = string.IsNullOrWhiteSpace(customFilePath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "DualPlay",
                "profiles.json")
            : customFilePath;
    }

    public static string SanitizeDeviceId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return string.Empty;
        }

        var nullIndex = id.IndexOf('\0');
        var clean = nullIndex >= 0 ? id[..nullIndex] : id;
        return clean.Trim();
    }

    private static bool SanitizeProfileInPlace(DualPlayProfile profile)
    {
        var sanitized = profile.AssignedDeviceInstanceIds
            .Select(SanitizeDeviceId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var changed = sanitized.Count != profile.AssignedDeviceInstanceIds.Count ||
                      !sanitized.SequenceEqual(profile.AssignedDeviceInstanceIds, StringComparer.Ordinal);

        if (changed)
        {
            profile.AssignedDeviceInstanceIds = sanitized;
        }

        return changed;
    }

    public async Task<IReadOnlyList<DualPlayProfile>> LoadAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(FilePath))
            {
                var defaults = new List<DualPlayProfile> { new() };
                await WriteUnlockedAsync(defaults, ct).ConfigureAwait(false);
                return defaults;
            }

            var json = await File.ReadAllTextAsync(FilePath, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json))
            {
                return new List<DualPlayProfile> { new() };
            }

            var profiles = JsonSerializer.Deserialize<List<DualPlayProfile>>(json, JsonOptions);
            if (profiles is not { Count: > 0 })
            {
                return new List<DualPlayProfile> { new() };
            }

            var healed = false;
            foreach (var profile in profiles)
            {
                if (SanitizeProfileInPlace(profile))
                {
                    healed = true;
                }
            }

            if (healed)
            {
                await WriteUnlockedAsync(profiles, ct).ConfigureAwait(false);
            }

            return profiles;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveProfileAsync(DualPlayProfile profile, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        SanitizeProfileInPlace(profile);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var existing = File.Exists(FilePath)
                ? JsonSerializer.Deserialize<List<DualPlayProfile>>(
                    await File.ReadAllTextAsync(FilePath, ct).ConfigureAwait(false),
                    JsonOptions) ?? new List<DualPlayProfile>()
                : new List<DualPlayProfile>();

            profile.UpdatedAtUtc = DateTimeOffset.UtcNow;
            var index = existing.FindIndex(p =>
                string.Equals(p.ProfileId, profile.ProfileId, StringComparison.OrdinalIgnoreCase));

            if (index >= 0)
            {
                existing[index] = profile;
            }
            else
            {
                existing.Add(profile);
            }

            await WriteUnlockedAsync(existing, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task WriteUnlockedAsync(List<DualPlayProfile> profiles, CancellationToken ct)
    {
        var directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempFile = $"{FilePath}.{Guid.NewGuid():N}.tmp";
        var json = JsonSerializer.Serialize(profiles, JsonOptions);
        await File.WriteAllTextAsync(tempFile, json, ct).ConfigureAwait(false);
        File.Move(tempFile, FilePath, overwrite: true);
    }
}
