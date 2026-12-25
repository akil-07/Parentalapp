using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Agent.Shared;

namespace Agent.Service.Sync;

/// <summary>
/// Lightweight Supabase REST client for syncing buffered telemetry and polling remote commands.
/// Gracefully no-ops when SupabaseUrl/SupabaseAnonKey are unconfigured.
/// </summary>
public sealed class SupabaseSyncClient
{
    private readonly HttpClient _http;
    private readonly AgentConfig _config;
    private readonly ILogger<SupabaseSyncClient> _logger;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(_config.SupabaseUrl) &&
        !string.IsNullOrWhiteSpace(_config.SupabaseAnonKey);

    public SupabaseSyncClient(HttpClient http, AgentConfig config, ILogger<SupabaseSyncClient> logger)
    {
        _http = http;
        _config = config;
        _logger = logger;
    }

    private void AddAuthHeaders(HttpRequestMessage req)
    {
        req.Headers.Add("apikey", _config.SupabaseAnonKey);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _config.SupabaseAnonKey);
    }

    public async Task<int> SyncPendingAppUsageAsync(LocalBufferStore store, CancellationToken ct)
    {
        if (!IsConfigured) return 0;

        var batch = store.GetPendingAppUsage(100);
        if (batch.Count == 0) return 0;

        var payload = batch.Select(x => new
        {
            device_id = x.DeviceId,
            process_name = x.ProcessName,
            window_title = x.WindowTitle,
            started_at_utc = x.StartedAtUtc,
            ended_at_utc = x.EndedAtUtc,
            duration_seconds = x.DurationSeconds
        });

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{_config.SupabaseUrl!.TrimEnd('/')}/rest/v1/app_usage_logs");
        AddAuthHeaders(req);
        req.Content = JsonContent.Create(payload);

        using var resp = await _http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
        {
            _logger.LogWarning("Failed to sync app usage batch: {Status}", resp.StatusCode);
            return 0;
        }

        store.MarkAppUsageSynced(batch.Select(x => x.Id));
        return batch.Count;
    }

    public async Task<int> SyncPendingBrowsingHistoryAsync(LocalBufferStore store, CancellationToken ct)
    {
        if (!IsConfigured) return 0;

        var batch = store.GetPendingBrowsingHistory(100);
        if (batch.Count == 0) return 0;

        var payload = batch.Select(x => new
        {
            device_id = x.DeviceId,
            browser = x.Browser,
            url = x.Url,
            title = x.Title,
            visited_at_utc = x.VisitedAtUtc,
            source = x.Source
        });

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{_config.SupabaseUrl!.TrimEnd('/')}/rest/v1/browsing_history");
        AddAuthHeaders(req);
        req.Content = JsonContent.Create(payload);

        using var resp = await _http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
        {
            _logger.LogWarning("Failed to sync browsing history batch: {Status}", resp.StatusCode);
            return 0;
        }

        store.MarkBrowsingHistorySynced(batch.Select(x => x.Id));
        return batch.Count;
    }

    public async Task<IReadOnlyList<DeviceCommand>> PollPendingCommandsAsync(CancellationToken ct)
    {
        if (!IsConfigured) return [];

        string url = $"{_config.SupabaseUrl!.TrimEnd('/')}/rest/v1/device_commands" +
                     $"?device_id=eq.{Uri.EscapeDataString(_config.DeviceId)}&executed_at_utc=is.null&order=created_at_utc.asc";

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        AddAuthHeaders(req);

        using var resp = await _http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
            return [];

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var list = new List<DeviceCommand>();

        foreach (var el in doc.RootElement.EnumerateArray())
        {
            list.Add(new DeviceCommand(
                Id: el.GetProperty("id").GetString() ?? "",
                DeviceId: el.GetProperty("device_id").GetString() ?? _config.DeviceId,
                CommandType: el.GetProperty("command_type").GetString() ?? "",
                PayloadJson: el.TryGetProperty("payload_json", out var p) && p.ValueKind != JsonValueKind.Null ? p.GetRawText() : null,
                CreatedAtUtc: el.GetProperty("created_at_utc").GetDateTimeOffset(),
                ExecutedAtUtc: null));
        }

        return list;
    }

    public async Task MarkCommandExecutedAsync(string commandId, CancellationToken ct)
    {
        if (!IsConfigured || string.IsNullOrWhiteSpace(commandId)) return;

        string url = $"{_config.SupabaseUrl!.TrimEnd('/')}/rest/v1/device_commands?id=eq.{Uri.EscapeDataString(commandId)}";
        using var req = new HttpRequestMessage(HttpMethod.Patch, url);
        AddAuthHeaders(req);
        req.Content = JsonContent.Create(new { executed_at_utc = DateTimeOffset.UtcNow });

        using var _ = await _http.SendAsync(req, ct);
    }
}
