using DualPlay.Core.Models;
using DualPlay.Core.Storage;
using Xunit;

namespace DualPlay.Tests.Storage;

public sealed class ProfileAndRecoveryStoreTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"dualplay_store_{Guid.NewGuid():N}");

    public ProfileAndRecoveryStoreTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task JsonProfileStore_CreatesDefaultAndPersistsUpdatesAtomically()
    {
        var path = Path.Combine(_tempDir, "profiles.json");
        var store = new JsonProfileStore(path);

        var initial = await store.LoadAsync();
        Assert.Single(initial);
        Assert.True(File.Exists(path));

        var updated = initial[0];
        updated.TargetDisplayId = @"\\.\DISPLAY2";
        updated.AssignedDeviceInstanceIds.Add(@"HID\VID_054C&PID_0CE6\1");
        await store.SaveProfileAsync(updated);

        var reloaded = await store.LoadAsync();
        Assert.Single(reloaded);
        Assert.Equal(@"\\.\DISPLAY2", reloaded[0].TargetDisplayId);
        Assert.Contains(@"HID\VID_054C&PID_0CE6\1", reloaded[0].AssignedDeviceInstanceIds);
    }

    [Fact]
    public async Task RecoveryStateStore_HandlesCorruptJsonAndClear()
    {
        var path = Path.Combine(_tempDir, "recovery_state.json");
        await File.WriteAllTextAsync(path, "{ corrupted json");

        var store = new RecoveryStateStore(path);
        var loadedCorrupt = await store.LoadAsync();
        Assert.False(loadedCorrupt.HasPendingRecovery);

        await store.SaveAsync(new RecoveryState
        {
            HasPendingRecovery = true,
            SessionId = "s-123",
            CloakedDeviceInstanceIds = new List<string> { "dev-1" }
        });

        var pending = await store.LoadAsync();
        Assert.True(pending.HasPendingRecovery);
        Assert.Equal("s-123", pending.SessionId);

        await store.ClearAsync();
        var cleared = await store.LoadAsync();
        Assert.False(cleared.HasPendingRecovery);
    }

    [Fact]
    public async Task JsonProfileStore_HealsEmbeddedNullBytesInDeviceIds()
    {
        var path = Path.Combine(_tempDir, "profiles_corrupt_ids.json");
        var dirtyProfile = new DualPlayProfile
        {
            AssignedDeviceInstanceIds = new List<string>
            {
                "HID\\VID_2DC8&PID_310B&IG_00\\9&00000001&0&0000\0GARBAGE_DATA",
                "   "
            }
        };

        var store = new JsonProfileStore(path);
        await File.WriteAllTextAsync(path, System.Text.Json.JsonSerializer.Serialize(
            new[] { dirtyProfile },
            new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase }));

        var loaded = await store.LoadAsync();
        Assert.Single(loaded[0].AssignedDeviceInstanceIds);
        Assert.Equal(@"HID\VID_2DC8&PID_310B&IG_00\9&00000001&0&0000", loaded[0].AssignedDeviceInstanceIds[0]);
    }
}
