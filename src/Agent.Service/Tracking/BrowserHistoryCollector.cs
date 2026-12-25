using Agent.Shared;
using Microsoft.Data.Sqlite;

namespace Agent.Service.Tracking;

/// <summary>
/// Safely reads Chromium (Chrome/Edge/Brave) and Firefox history databases by copying
/// locked files to a temp location and tracking incremental sync cursors.
/// </summary>
public sealed class BrowserHistoryCollector
{
    private static readonly DateTimeOffset WebKitEpoch = new(1601, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly LocalBufferStore _store;
    private readonly string _deviceId;

    public BrowserHistoryCollector(LocalBufferStore store, string deviceId)
    {
        _store = store;
        _deviceId = deviceId;
    }

    public int CollectAllDefaultProfiles()
    {
        int totalAdded = 0;
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        var chromiumRoots = new (string Browser, string Root)[]
        {
            ("Chrome", Path.Combine(localAppData, "Google", "Chrome", "User Data")),
            ("Edge", Path.Combine(localAppData, "Microsoft", "Edge", "User Data")),
            ("Brave", Path.Combine(localAppData, "BraveSoftware", "Brave-Browser", "User Data")),
        };

        foreach (var (browser, root) in chromiumRoots)
        {
            if (!Directory.Exists(root))
                continue;

            foreach (string historyFile in Directory.EnumerateFiles(root, "History", SearchOption.AllDirectories))
            {
                totalAdded += CollectFromChromiumDb(browser, historyFile);
            }
        }

        string firefoxProfiles = Path.Combine(appData, "Mozilla", "Firefox", "Profiles");
        if (Directory.Exists(firefoxProfiles))
        {
            foreach (string placesFile in Directory.EnumerateFiles(firefoxProfiles, "places.sqlite", SearchOption.AllDirectories))
            {
                totalAdded += CollectFromFirefoxDb(placesFile);
            }
        }

        return totalAdded;
    }

    public int CollectFromChromiumDb(string browserName, string historyDbPath)
    {
        if (!File.Exists(historyDbPath))
            return 0;

        string cursorKey = $"chromium:{browserName}:{historyDbPath}";
        long lastVisitTime = long.TryParse(_store.GetCursor(cursorKey), out long parsed) ? parsed : 0;

        return ReadCopiedSqlite(historyDbPath, conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT url, title, last_visit_time
                FROM urls
                WHERE last_visit_time > $since
                ORDER BY last_visit_time ASC
                LIMIT 500;
                """;
            cmd.Parameters.AddWithValue("$since", lastVisitTime);

            int count = 0;
            long maxVisitTime = lastVisitTime;

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                string url = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
                string title = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                long visitMicros = reader.GetInt64(2);

                if (string.IsNullOrWhiteSpace(url))
                    continue;

                DateTimeOffset visitedAt = WebKitEpoch.AddTicks(visitMicros * 10);
                _store.EnqueueBrowsingHistory(new BrowsingHistoryRecord(
                    Id: 0,
                    DeviceId: _deviceId,
                    Browser: browserName,
                    Url: url,
                    Title: title,
                    VisitedAtUtc: visitedAt,
                    Source: "history_sync"));

                if (visitMicros > maxVisitTime)
                    maxVisitTime = visitMicros;

                count++;
            }

            if (maxVisitTime > lastVisitTime)
                _store.SetCursor(cursorKey, maxVisitTime.ToString());

            return count;
        });
    }

    public int CollectFromFirefoxDb(string placesDbPath)
    {
        if (!File.Exists(placesDbPath))
            return 0;

        string cursorKey = $"firefox:{placesDbPath}";
        long lastVisitMicros = long.TryParse(_store.GetCursor(cursorKey), out long parsed) ? parsed : 0;

        return ReadCopiedSqlite(placesDbPath, conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT p.url, coalesce(p.title, ''), v.visit_date
                FROM moz_places p
                INNER JOIN moz_historyvisits v ON p.id = v.place_id
                WHERE v.visit_date > $since
                ORDER BY v.visit_date ASC
                LIMIT 500;
                """;
            cmd.Parameters.AddWithValue("$since", lastVisitMicros);

            int count = 0;
            long maxVisitMicros = lastVisitMicros;

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                string url = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
                string title = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                long visitMicros = reader.GetInt64(2);

                if (string.IsNullOrWhiteSpace(url))
                    continue;

                DateTimeOffset visitedAt = DateTimeOffset.UnixEpoch.AddTicks(visitMicros * 10);
                _store.EnqueueBrowsingHistory(new BrowsingHistoryRecord(
                    Id: 0,
                    DeviceId: _deviceId,
                    Browser: "Firefox",
                    Url: url,
                    Title: title,
                    VisitedAtUtc: visitedAt,
                    Source: "history_sync"));

                if (visitMicros > maxVisitMicros)
                    maxVisitMicros = visitMicros;

                count++;
            }

            if (maxVisitMicros > lastVisitMicros)
                _store.SetCursor(cursorKey, maxVisitMicros.ToString());

            return count;
        });
    }

    private static int ReadCopiedSqlite(string sourcePath, Func<SqliteConnection, int> readerAction)
    {
        string tempCopy = Path.Combine(Path.GetTempPath(), $"pc_hist_{Guid.NewGuid():N}.db");
        try
        {
            File.Copy(sourcePath, tempCopy, overwrite: true);
            var cs = new SqliteConnectionStringBuilder
            {
                DataSource = tempCopy,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString();

            using var conn = new SqliteConnection(cs);
            conn.Open();
            return readerAction(conn);
        }
        catch
        {
            return 0;
        }
        finally
        {
            try { File.Delete(tempCopy); } catch { /* ignore cleanup failure */ }
        }
    }
}
