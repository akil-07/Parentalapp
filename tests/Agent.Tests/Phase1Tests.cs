using Agent.Service;
using Agent.Shared;
using Microsoft.Extensions.Configuration;

namespace Agent.Tests;

public sealed class Phase1Tests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public Phase1Tests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"parental-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "test_buffer.db");
    }

    [Fact]
    public void SecurityHelper_HashesAndVerifiesPin_ConstantTime()
    {
        string hash = SecurityHelper.HashPin("4829");

        Assert.StartsWith("v1$", hash);
        Assert.True(SecurityHelper.VerifyPin("4829", hash));
        Assert.False(SecurityHelper.VerifyPin("0000", hash));
        Assert.False(SecurityHelper.VerifyPin("", hash));
        Assert.False(SecurityHelper.VerifyPin("4829", "invalid-format"));
    }

    [Fact]
    public void LocalBufferStore_PersistsLockStateAcrossReopens()
    {
        using (var store = new LocalBufferStore(_dbPath))
        {
            var initial = store.GetDeviceState("KID-LAPTOP");
            Assert.False(initial.IsLocked);

            store.SetOfflinePinHash("KID-LAPTOP", SecurityHelper.HashPin("9876"));
            store.SetLockState("KID-LAPTOP", true, "Bedtime lock");
        }

        using (var reopened = new LocalBufferStore(_dbPath))
        {
            var state = reopened.GetDeviceState("KID-LAPTOP");
            Assert.True(state.IsLocked);
            Assert.Equal("Bedtime lock", state.LockReason);
            Assert.True(SecurityHelper.VerifyPin("9876", state.OfflinePinHash));

            reopened.SetLockState("KID-LAPTOP", false, null);
            var unlocked = reopened.GetDeviceState("KID-LAPTOP");
            Assert.False(unlocked.IsLocked);
            Assert.Null(unlocked.LockReason);
        }
    }

    [Fact]
    public void LocalBufferStore_QueuesAndDequeuesTelemetry()
    {
        using var store = new LocalBufferStore(_dbPath);

        var now = DateTimeOffset.UtcNow;
        long appId = store.EnqueueAppUsage(new AppUsageRecord(
            0, "KID-LAPTOP", "chrome.exe", "YouTube - Chrome", now.AddMinutes(-5), now, 300));
        long urlId = store.EnqueueBrowsingHistory(new BrowsingHistoryRecord(
            0, "KID-LAPTOP", "Chrome", "https://example.com", "Example", now, "extension"));

        var pendingApps = store.GetPendingAppUsage();
        var pendingUrls = store.GetPendingBrowsingHistory();

        Assert.Single(pendingApps);
        Assert.Equal("chrome.exe", pendingApps[0].ProcessName);
        Assert.Single(pendingUrls);
        Assert.Equal("https://example.com", pendingUrls[0].Url);

        store.MarkAppUsageSynced([appId]);
        store.MarkBrowsingHistorySynced([urlId]);

        Assert.Empty(store.GetPendingAppUsage());
        Assert.Empty(store.GetPendingBrowsingHistory());
    }

    [Fact]
    public void ConfigLoader_DefaultsToSafeDevMode()
    {
        var config = new ConfigurationBuilder().Build();
        var loaded = ConfigLoader.Load(["--dev"], config);

        Assert.True(loaded.DevMode);
        Assert.Contains("dev-data", loaded.DataDirectory);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore SQLite file handle cleanup timing on Windows temp dir.
        }
    }
}
