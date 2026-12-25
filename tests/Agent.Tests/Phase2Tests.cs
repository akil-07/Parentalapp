using System.Net.Http.Json;
using Agent.Service.Tracking;
using Agent.Shared;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agent.Tests;

public sealed class Phase2Tests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public Phase2Tests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"parental-p2-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "agent_buffer.db");
    }

    private sealed class FakeWindowProvider : IActiveWindowProvider
    {
        public ActiveWindowInfo? Current { get; set; }
        public ActiveWindowInfo? GetActiveWindow() => Current;
    }

    [Fact]
    public void ForegroundAppTracker_LogsSessionsAndDurationsOnSwitch()
    {
        using var store = new LocalBufferStore(_dbPath);
        var fakeWindow = new FakeWindowProvider();
        var now = new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);

        var tracker = new ForegroundAppTracker(fakeWindow, store, "KID-PC", () => now);

        // Open Chrome for 45 seconds
        fakeWindow.Current = new ActiveWindowInfo("chrome", "Khan Academy - Google Chrome");
        tracker.Sample();

        now = now.AddSeconds(45);
        // Switch to Minecraft for 120 seconds
        fakeWindow.Current = new ActiveWindowInfo("javaw", "Minecraft 1.21");
        tracker.Sample();

        now = now.AddSeconds(120);
        tracker.Flush();

        var records = store.GetPendingAppUsage(10);
        Assert.Equal(2, records.Count);
        Assert.Equal("chrome", records[0].ProcessName);
        Assert.Equal(45, records[0].DurationSeconds);
        Assert.Equal("javaw", records[1].ProcessName);
        Assert.Equal(120, records[1].DurationSeconds);
    }

    [Fact]
    public void BrowserHistoryCollector_ReadsChromiumHistoryAndDeduplicatesWithCursor()
    {
        using var store = new LocalBufferStore(_dbPath);
        string chromeDb = Path.Combine(_tempDir, "History");

        // Create a mock Chromium History SQLite DB
        using (var conn = new SqliteConnection($"Data Source={chromeDb};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE urls (
                    id INTEGER PRIMARY KEY,
                    url TEXT NOT NULL,
                    title TEXT,
                    last_visit_time INTEGER NOT NULL
                );
                INSERT INTO urls (url, title, last_visit_time) VALUES
                    ('https://www.wikipedia.org/', 'Wikipedia', 13411000000000000),
                    ('https://www.youtube.com/watch?v=123', 'Math Video', 13411000060000000);
                """;
            cmd.ExecuteNonQuery();
        }

        var collector = new BrowserHistoryCollector(store, "KID-PC");

        int firstPass = collector.CollectFromChromiumDb("Chrome", chromeDb);
        Assert.Equal(2, firstPass);

        // Second pass with no new URLs should collect 0
        int secondPass = collector.CollectFromChromiumDb("Chrome", chromeDb);
        Assert.Equal(0, secondPass);

        // Even if the child clears Chrome's urls table, our LocalBufferStore keeps all records!
        using (var conn = new SqliteConnection($"Data Source={chromeDb};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM urls;";
            cmd.ExecuteNonQuery();
        }

        var preserved = store.GetPendingBrowsingHistory(10);
        Assert.Equal(2, preserved.Count);
        Assert.Equal("https://www.wikipedia.org/", preserved[0].Url);
        Assert.Equal("https://www.youtube.com/watch?v=123", preserved[1].Url);
    }

    [Fact]
    public async Task LocalExtensionListener_IngestsRealTimeUrlFromExtension()
    {
        using var store = new LocalBufferStore(_dbPath);
        int testPort = 17499;
        using var listener = new LocalExtensionListener(
            store,
            "KID-PC",
            NullLogger<LocalExtensionListener>.Instance,
            port: testPort);

        listener.Start();

        using var http = new HttpClient();
        var resp = await http.PostAsJsonAsync($"http://127.0.0.1:{testPort}/history", new
        {
            url = "https://scratch.mit.edu/projects/1",
            title = "Scratch Project",
            browser = "Edge",
            visitedAtUtc = "2026-12-25T15:00:00Z"
        });

        Assert.True(resp.IsSuccessStatusCode);

        var items = store.GetPendingBrowsingHistory(10);
        Assert.Single(items);
        Assert.Equal("Edge", items[0].Browser);
        Assert.Equal("extension", items[0].Source);
        Assert.Equal("https://scratch.mit.edu/projects/1", items[0].Url);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup timing.
        }
    }
}
