using System.Net;
using System.Text;
using Agent.Service.LockEnforcement;
using Agent.Service.Sync;
using Agent.Service.Tracking;
using Agent.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agent.Tests;

public sealed class Phase4Tests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public Phase4Tests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"parental-p4-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "agent_buffer.db");
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(handler(request));
    }

    [Fact]
    public void TimeLimitEnforcer_TracksUsageAndBonusMinutes()
    {
        using var store = new LocalBufferStore(_dbPath);
        var config = new AgentConfig { DeviceId = "KID-PC", DailyLimitMinutes = 60 };
        var timeLimit = new TimeLimitEnforcer(store, config);
        var enforcer = new LockEnforcer(store, config, timeLimit, NullLogger<LockEnforcer>.Instance);
        var today = new DateTimeOffset(2026, 12, 25, 14, 0, 0, TimeSpan.Zero);

        timeLimit.AddActiveSeconds(3600, today);
        Assert.True(timeLimit.IsDailyLimitExceeded(today));

        // Grant +15 bonus minutes via ADD_TIME command
        enforcer.ApplyCommand(new DeviceCommand(
            "cmd-add", "KID-PC", "ADD_TIME", """{"minutes":15}""", today, null));

        Assert.Equal(75, timeLimit.EffectiveLimitMinutes());
        Assert.False(store.GetDeviceState("KID-PC").IsLocked);
    }

    [Fact]
    public async Task FirebaseSyncClient_SyncsTelemetryAndPollsCommands()
    {
        using var store = new LocalBufferStore(_dbPath);
        var now = DateTimeOffset.UtcNow;
        store.EnqueueAppUsage(new AppUsageRecord(0, "KID-PC", "Code", "VS Code", now.AddMinutes(-5), now, 300));
        store.EnqueueBrowsingHistory(new BrowsingHistoryRecord(0, "KID-PC", "Chrome", "https://khanacademy.org", "Khan", now, "extension"));

        var config = new AgentConfig
        {
            DeviceId = "KID-PC",
            FirebaseDatabaseUrl = "https://guardian-demo-default-rtdb.firebaseio.com",
            FirebaseAuthToken = "demo-secret"
        };

        var paths = new List<string>();
        const string commandsJson = """
            {
              "-cmd1": {
                "commandType": "SNAPSHOT",
                "createdAtUtc": "2026-12-25T16:00:00Z",
                "executedAtUtc": null
              }
            }
            """;

        var http = new HttpClient(new StubHttpHandler(req =>
        {
            paths.Add($"{req.Method} {req.RequestUri!.AbsolutePath}");
            if (req.Method == HttpMethod.Get && req.RequestUri.AbsolutePath.EndsWith("/commands.json"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(commandsJson, Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        }));

        var fb = new FirebaseSyncClient(http, config, NullLogger<FirebaseSyncClient>.Instance);
        Assert.Equal(1, await fb.SyncPendingAppUsageAsync(store, CancellationToken.None));
        Assert.Equal(1, await fb.SyncPendingBrowsingHistoryAsync(store, CancellationToken.None));
        await fb.UploadSnapshotAsync("base64jpegdata", "Code", CancellationToken.None);
        var cmds = await fb.PollPendingCommandsAsync(CancellationToken.None);

        Assert.Single(cmds);
        Assert.Equal("SNAPSHOT", cmds[0].CommandType);
        Assert.Empty(store.GetPendingAppUsage());
        Assert.Empty(store.GetPendingBrowsingHistory());
        Assert.Contains("PUT /devices/KID-PC/latestSnapshot.json", paths);
    }

    [Fact]
    public void ScreenCaptureService_CapturesOrHandlesHeadlessGracefully()
    {
        // On interactive Windows desktop returns base64 JPEG; in headless session returns null without throwing.
        string? b64 = ScreenCaptureService.CapturePrimaryScreenBase64Jpeg(800, 50L);
        if (b64 is not null)
        {
            byte[] bytes = Convert.FromBase64String(b64);
            Assert.True(bytes.Length > 100);
        }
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
