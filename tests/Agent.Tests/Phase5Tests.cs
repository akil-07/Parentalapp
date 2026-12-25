using System.Net;
using Agent.Service.Sync;
using Agent.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agent.Tests;

public sealed class Phase5Tests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public Phase5Tests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"parental-p5-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "agent_buffer.db");
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(handler(request));
    }

    [Fact]
    public async Task FirebaseSyncClient_PublishesAndClearsTimeRequest()
    {
        using var store = new LocalBufferStore(_dbPath);
        store.SetCursor("pending_time_request", "2026-12-25T16:30:00Z");

        var config = new AgentConfig
        {
            DeviceId = "KID-LAPTOP",
            FirebaseDatabaseUrl = "https://my-kids-208c7-default-rtdb.asia-southeast1.firebasedatabase.app",
            FirebaseAuthToken = "test-token"
        };

        var calls = new List<string>();
        var http = new HttpClient(new StubHttpHandler(req =>
        {
            calls.Add($"{req.Method} {req.RequestUri!.AbsolutePath}");
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));

        var client = new FirebaseSyncClient(http, config, NullLogger<FirebaseSyncClient>.Instance);
        string? pending = store.GetCursor("pending_time_request");
        Assert.NotNull(pending);

        await client.PublishTimeRequestAsync(pending!, 15, CancellationToken.None);
        await client.ClearTimeRequestAsync(CancellationToken.None);

        Assert.Contains("PUT /devices/KID-LAPTOP/timeRequest.json", calls);
        Assert.Contains("DELETE /devices/KID-LAPTOP/timeRequest.json", calls);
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
