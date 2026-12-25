using System.Net;
using System.Text;
using Agent.Service.LockEnforcement;
using Agent.Service.Sync;
using Agent.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agent.Tests;

public sealed class Phase3Tests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public Phase3Tests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"parental-p3-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "agent_buffer.db");
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(handler(request));
    }

    [Fact]
    public void LockEnforcer_AppliesLockAndUnlockCommands()
    {
        using var store = new LocalBufferStore(_dbPath);
        var config = new AgentConfig { DeviceId = "KID-PC", DevMode = true };
        var timeLimit = new TimeLimitEnforcer(store, config);
        var enforcer = new LockEnforcer(store, config, timeLimit, NullLogger<LockEnforcer>.Instance);

        enforcer.ApplyCommand(new DeviceCommand(
            "cmd-1", "KID-PC", "LOCK", """{"reason":"Homework time"}""", DateTimeOffset.UtcNow, null));

        var locked = store.GetDeviceState("KID-PC");
        Assert.True(locked.IsLocked);
        Assert.Equal("Homework time", locked.LockReason);

        enforcer.ApplyCommand(new DeviceCommand(
            "cmd-2", "KID-PC", "UNLOCK", null, DateTimeOffset.UtcNow, null));

        var unlocked = store.GetDeviceState("KID-PC");
        Assert.False(unlocked.IsLocked);
        Assert.Null(unlocked.LockReason);
    }

    [Fact]
    public async Task SupabaseSyncClient_SyncsAndDequeuesOnlyOnSuccess()
    {
        using var store = new LocalBufferStore(_dbPath);
        var now = DateTimeOffset.UtcNow;
        store.EnqueueAppUsage(new AppUsageRecord(0, "KID-PC", "code", "VS Code", now.AddMinutes(-5), now, 300));
        store.EnqueueBrowsingHistory(new BrowsingHistoryRecord(0, "KID-PC", "Chrome", "https://khanacademy.org", "Khan Academy", now, "extension"));

        var config = new AgentConfig
        {
            DeviceId = "KID-PC",
            SupabaseUrl = "https://example.supabase.co",
            SupabaseAnonKey = "test-anon-key"
        };

        var requests = new List<string>();
        var http = new HttpClient(new StubHttpHandler(req =>
        {
            requests.Add($"{req.Method} {req.RequestUri!.AbsolutePath}");
            return new HttpResponseMessage(HttpStatusCode.Created);
        }));

        var client = new SupabaseSyncClient(http, config, NullLogger<SupabaseSyncClient>.Instance);
        int syncedApps = await client.SyncPendingAppUsageAsync(store, CancellationToken.None);
        int syncedUrls = await client.SyncPendingBrowsingHistoryAsync(store, CancellationToken.None);

        Assert.Equal(1, syncedApps);
        Assert.Equal(1, syncedUrls);
        Assert.Empty(store.GetPendingAppUsage());
        Assert.Empty(store.GetPendingBrowsingHistory());
        Assert.Contains("POST /rest/v1/app_usage_logs", requests);
        Assert.Contains("POST /rest/v1/browsing_history", requests);
    }

    [Fact]
    public async Task SupabaseSyncClient_PollsCommandsCorrectly()
    {
        var config = new AgentConfig
        {
            DeviceId = "KID-PC",
            SupabaseUrl = "https://example.supabase.co",
            SupabaseAnonKey = "test-anon-key"
        };

        const string json = """
            [
              {
                "id": "11111111-1111-1111-1111-111111111111",
                "device_id": "KID-PC",
                "command_type": "LOCK",
                "payload_json": { "reason": "Dinner time" },
                "created_at_utc": "2026-12-25T15:00:00Z"
              }
            ]
            """;

        var http = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        }));

        var client = new SupabaseSyncClient(http, config, NullLogger<SupabaseSyncClient>.Instance);
        var cmds = await client.PollPendingCommandsAsync(CancellationToken.None);

        Assert.Single(cmds);
        Assert.Equal("LOCK", cmds[0].CommandType);
        Assert.Contains("Dinner time", cmds[0].PayloadJson);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { /* ignore */ }
    }
}
