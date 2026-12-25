using Microsoft.Data.Sqlite;

namespace Agent.Shared;

/// <summary>
/// Crash-safe SQLite WAL buffer for persisting lock state and queuing offline telemetry.
/// </summary>
public sealed class LocalBufferStore : IDisposable
{
    private readonly string _connectionString;
    private readonly object _syncLock = new();

    public LocalBufferStore(string dbPath)
    {
        string? directory = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();

        InitializeSchema();
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    private void InitializeSchema()
    {
        lock (_syncLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                PRAGMA journal_mode=WAL;
                PRAGMA synchronous=NORMAL;

                CREATE TABLE IF NOT EXISTS device_state (
                    id INTEGER PRIMARY KEY CHECK (id = 1),
                    device_id TEXT NOT NULL,
                    is_locked INTEGER NOT NULL DEFAULT 0,
                    lock_reason TEXT,
                    offline_pin_hash TEXT,
                    updated_at_utc TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS pending_app_usage (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    device_id TEXT NOT NULL,
                    process_name TEXT NOT NULL,
                    window_title TEXT NOT NULL,
                    started_at_utc TEXT NOT NULL,
                    ended_at_utc TEXT NOT NULL,
                    duration_seconds INTEGER NOT NULL
                );

                CREATE TABLE IF NOT EXISTS pending_browsing_history (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    device_id TEXT NOT NULL,
                    browser TEXT NOT NULL,
                    url TEXT NOT NULL,
                    title TEXT NOT NULL,
                    visited_at_utc TEXT NOT NULL,
                    source TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS sync_cursors (
                    cursor_key TEXT PRIMARY KEY,
                    cursor_value TEXT NOT NULL,
                    updated_at_utc TEXT NOT NULL
                );
                """;
            cmd.ExecuteNonQuery();
        }
    }

    public DeviceState GetDeviceState(string defaultDeviceId)
    {
        lock (_syncLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT device_id, is_locked, lock_reason, offline_pin_hash, updated_at_utc
                FROM device_state
                WHERE id = 1;
                """;

            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                return new DeviceState(
                    DeviceId: reader.GetString(0),
                    IsLocked: reader.GetInt32(1) == 1,
                    LockReason: reader.IsDBNull(2) ? null : reader.GetString(2),
                    OfflinePinHash: reader.IsDBNull(3) ? null : reader.GetString(3),
                    UpdatedAtUtc: DateTimeOffset.Parse(reader.GetString(4)));
            }

            var initial = new DeviceState(
                DeviceId: defaultDeviceId,
                IsLocked: false,
                LockReason: null,
                OfflinePinHash: null,
                UpdatedAtUtc: DateTimeOffset.UtcNow);

            UpsertDeviceState(conn, initial);
            return initial;
        }
    }

    public void SetLockState(string deviceId, bool isLocked, string? reason)
    {
        lock (_syncLock)
        {
            var current = GetDeviceState(deviceId);
            var updated = current with
            {
                IsLocked = isLocked,
                LockReason = isLocked ? reason : null,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            };
            using var conn = OpenConnection();
            UpsertDeviceState(conn, updated);
        }
    }

    public void SetOfflinePinHash(string deviceId, string pinHash)
    {
        lock (_syncLock)
        {
            var current = GetDeviceState(deviceId);
            var updated = current with
            {
                OfflinePinHash = pinHash,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            };
            using var conn = OpenConnection();
            UpsertDeviceState(conn, updated);
        }
    }

    private static void UpsertDeviceState(SqliteConnection conn, DeviceState state)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO device_state (id, device_id, is_locked, lock_reason, offline_pin_hash, updated_at_utc)
            VALUES (1, $deviceId, $isLocked, $lockReason, $pinHash, $updatedAt)
            ON CONFLICT(id) DO UPDATE SET
                device_id = excluded.device_id,
                is_locked = excluded.is_locked,
                lock_reason = excluded.lock_reason,
                offline_pin_hash = excluded.offline_pin_hash,
                updated_at_utc = excluded.updated_at_utc;
            """;
        cmd.Parameters.AddWithValue("$deviceId", state.DeviceId);
        cmd.Parameters.AddWithValue("$isLocked", state.IsLocked ? 1 : 0);
        cmd.Parameters.AddWithValue("$lockReason", (object?)state.LockReason ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$pinHash", (object?)state.OfflinePinHash ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$updatedAt", state.UpdatedAtUtc.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    public long EnqueueAppUsage(AppUsageRecord record)
    {
        lock (_syncLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO pending_app_usage
                    (device_id, process_name, window_title, started_at_utc, ended_at_utc, duration_seconds)
                VALUES
                    ($deviceId, $processName, $windowTitle, $startedAt, $endedAt, $duration);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$deviceId", record.DeviceId);
            cmd.Parameters.AddWithValue("$processName", record.ProcessName);
            cmd.Parameters.AddWithValue("$windowTitle", record.WindowTitle);
            cmd.Parameters.AddWithValue("$startedAt", record.StartedAtUtc.ToString("O"));
            cmd.Parameters.AddWithValue("$endedAt", record.EndedAtUtc.ToString("O"));
            cmd.Parameters.AddWithValue("$duration", record.DurationSeconds);
            return (long)(cmd.ExecuteScalar() ?? 0L);
        }
    }

    public IReadOnlyList<AppUsageRecord> GetPendingAppUsage(int limit = 100)
    {
        lock (_syncLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, device_id, process_name, window_title, started_at_utc, ended_at_utc, duration_seconds
                FROM pending_app_usage
                ORDER BY id ASC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$limit", limit);

            var results = new List<AppUsageRecord>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                results.Add(new AppUsageRecord(
                    Id: reader.GetInt64(0),
                    DeviceId: reader.GetString(1),
                    ProcessName: reader.GetString(2),
                    WindowTitle: reader.GetString(3),
                    StartedAtUtc: DateTimeOffset.Parse(reader.GetString(4)),
                    EndedAtUtc: DateTimeOffset.Parse(reader.GetString(5)),
                    DurationSeconds: reader.GetInt32(6)));
            }
            return results;
        }
    }

    public void MarkAppUsageSynced(IEnumerable<long> ids) => DeleteIds("pending_app_usage", ids);

    public long EnqueueBrowsingHistory(BrowsingHistoryRecord record)
    {
        lock (_syncLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO pending_browsing_history
                    (device_id, browser, url, title, visited_at_utc, source)
                VALUES
                    ($deviceId, $browser, $url, $title, $visitedAt, $source);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$deviceId", record.DeviceId);
            cmd.Parameters.AddWithValue("$browser", record.Browser);
            cmd.Parameters.AddWithValue("$url", record.Url);
            cmd.Parameters.AddWithValue("$title", record.Title);
            cmd.Parameters.AddWithValue("$visitedAt", record.VisitedAtUtc.ToString("O"));
            cmd.Parameters.AddWithValue("$source", record.Source);
            return (long)(cmd.ExecuteScalar() ?? 0L);
        }
    }

    public IReadOnlyList<BrowsingHistoryRecord> GetPendingBrowsingHistory(int limit = 100)
    {
        lock (_syncLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, device_id, browser, url, title, visited_at_utc, source
                FROM pending_browsing_history
                ORDER BY id ASC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$limit", limit);

            var results = new List<BrowsingHistoryRecord>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                results.Add(new BrowsingHistoryRecord(
                    Id: reader.GetInt64(0),
                    DeviceId: reader.GetString(1),
                    Browser: reader.GetString(2),
                    Url: reader.GetString(3),
                    Title: reader.GetString(4),
                    VisitedAtUtc: DateTimeOffset.Parse(reader.GetString(5)),
                    Source: reader.GetString(6)));
            }
            return results;
        }
    }

    public void MarkBrowsingHistorySynced(IEnumerable<long> ids) => DeleteIds("pending_browsing_history", ids);

    public string? GetCursor(string key)
    {
        lock (_syncLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT cursor_value FROM sync_cursors WHERE cursor_key = $key;";
            cmd.Parameters.AddWithValue("$key", key);
            return cmd.ExecuteScalar() as string;
        }
    }

    public void SetCursor(string key, string value)
    {
        lock (_syncLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO sync_cursors (cursor_key, cursor_value, updated_at_utc)
                VALUES ($key, $val, $updatedAt)
                ON CONFLICT(cursor_key) DO UPDATE SET
                    cursor_value = excluded.cursor_value,
                    updated_at_utc = excluded.updated_at_utc;
                """;
            cmd.Parameters.AddWithValue("$key", key);
            cmd.Parameters.AddWithValue("$val", value);
            cmd.Parameters.AddWithValue("$updatedAt", DateTimeOffset.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    private void DeleteIds(string tableName, IEnumerable<long> ids)
    {
        long[] idArray = ids.ToArray();
        if (idArray.Length == 0)
            return;

        lock (_syncLock)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"DELETE FROM {tableName} WHERE id = $id;";
            var param = cmd.CreateParameter();
            param.ParameterName = "$id";
            cmd.Parameters.Add(param);

            foreach (long id in idArray)
            {
                param.Value = id;
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
    }
}
