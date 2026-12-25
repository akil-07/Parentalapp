using System.Net.Http.Json;
using System.Text.Json;
using Agent.Shared;

namespace Agent.Service.Sync;

/// <summary>
/// Lightweight Firebase Realtime Database REST client (Spark Free Tier, zero credit card required).
/// </summary>
public sealed class FirebaseSyncClient
{
    private readonly HttpClient _http;
    private readonly AgentConfig _config;
    private readonly ILogger<FirebaseSyncClient> _logger;
    private string? _cachedIdToken;
    private DateTimeOffset _tokenExpiresAt = DateTimeOffset.MinValue;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_config.FirebaseDatabaseUrl);

    public FirebaseSyncClient(HttpClient http, AgentConfig config, ILogger<FirebaseSyncClient> logger)
    {
        _http = http;
        _config = config;
        _logger = logger;
    }

    private async Task<string?> GetAuthTokenAsync(CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(_config.FirebaseAuthToken))
            return _config.FirebaseAuthToken;

        if (!string.IsNullOrEmpty(_cachedIdToken) && DateTimeOffset.UtcNow < _tokenExpiresAt)
            return _cachedIdToken;

        if (string.IsNullOrWhiteSpace(_config.FirebaseApiKey) ||
            string.IsNullOrWhiteSpace(_config.FirebaseEmail) ||
            string.IsNullOrWhiteSpace(_config.FirebasePassword))
        {
            return null;
        }

        string authUrl = $"https://identitytoolkit.googleapis.com/v1/accounts:signInWithPassword?key={Uri.EscapeDataString(_config.FirebaseApiKey)}";
        using var resp = await _http.PostAsJsonAsync(authUrl, new
        {
            email = _config.FirebaseEmail,
            password = _config.FirebasePassword,
            returnSecureToken = true
        }, ct);

        if (!resp.IsSuccessStatusCode)
        {
            _logger.LogWarning("Firebase email sign-in failed: {Status}", resp.StatusCode);
            return null;
        }

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        _cachedIdToken = doc.RootElement.TryGetProperty("idToken", out var t) ? t.GetString() : null;
        int expiresSec = doc.RootElement.TryGetProperty("expiresIn", out var e) && int.TryParse(e.GetString(), out int parsed) ? parsed : 3600;
        _tokenExpiresAt = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, expiresSec - 120));
        return _cachedIdToken;
    }

    private async Task<string> BuildUrlAsync(string path, CancellationToken ct)
    {
        string baseUrl = _config.FirebaseDatabaseUrl!.TrimEnd('/');
        string cleanPath = path.TrimStart('/');
        string? token = await GetAuthTokenAsync(ct);
        string authQuery = string.IsNullOrWhiteSpace(token)
            ? ""
            : $"?auth={Uri.EscapeDataString(token)}";
        return $"{baseUrl}/{cleanPath}.json{authQuery}";
    }

    public async Task PublishDeviceStatusAsync(DeviceState state, int usedSecondsToday, int dailyLimitMinutes, CancellationToken ct)
    {
        if (!IsConfigured) return;

        string url = await BuildUrlAsync($"devices/{Uri.EscapeDataString(_config.DeviceId)}/status", ct);
        using var resp = await _http.PutAsJsonAsync(url, new
        {
            id = _config.DeviceId,
            deviceName = _config.DeviceName,
            isLocked = state.IsLocked,
            lockReason = state.LockReason,
            usedSecondsToday,
            dailyLimitMinutes,
            lastSeenUtc = DateTimeOffset.UtcNow
        }, ct);

        if (!resp.IsSuccessStatusCode)
            _logger.LogWarning("Firebase status update failed: {Status}", resp.StatusCode);
    }

    public async Task<int> SyncPendingAppUsageAsync(LocalBufferStore store, CancellationToken ct)
    {
        if (!IsConfigured) return 0;

        var batch = store.GetPendingAppUsage(50);
        if (batch.Count == 0) return 0;

        var syncedIds = new List<long>(batch.Count);
        string endpoint = await BuildUrlAsync($"devices/{Uri.EscapeDataString(_config.DeviceId)}/appUsage", ct);

        foreach (var item in batch)
        {
            using var resp = await _http.PostAsJsonAsync(endpoint, new
            {
                deviceId = item.DeviceId,
                processName = item.ProcessName,
                windowTitle = item.WindowTitle,
                startedAtUtc = item.StartedAtUtc,
                endedAtUtc = item.EndedAtUtc,
                durationSeconds = item.DurationSeconds
            }, ct);

            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning("Firebase appUsage push failed: {Status}", resp.StatusCode);
                break;
            }
            syncedIds.Add(item.Id);
        }

        store.MarkAppUsageSynced(syncedIds);
        return syncedIds.Count;
    }

    public async Task<int> SyncPendingBrowsingHistoryAsync(LocalBufferStore store, CancellationToken ct)
    {
        if (!IsConfigured) return 0;

        var batch = store.GetPendingBrowsingHistory(50);
        if (batch.Count == 0) return 0;

        var syncedIds = new List<long>(batch.Count);
        string endpoint = await BuildUrlAsync($"devices/{Uri.EscapeDataString(_config.DeviceId)}/browsingHistory", ct);

        foreach (var item in batch)
        {
            using var resp = await _http.PostAsJsonAsync(endpoint, new
            {
                deviceId = item.DeviceId,
                browser = item.Browser,
                url = item.Url,
                title = item.Title,
                visitedAtUtc = item.VisitedAtUtc,
                source = item.Source
            }, ct);

            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning("Firebase browsingHistory push failed: {Status}", resp.StatusCode);
                break;
            }
            syncedIds.Add(item.Id);
        }

        store.MarkBrowsingHistorySynced(syncedIds);
        return syncedIds.Count;
    }

    public async Task UploadSnapshotAsync(string base64Jpeg, string activeProcess, CancellationToken ct)
    {
        if (!IsConfigured || string.IsNullOrEmpty(base64Jpeg)) return;

        string url = await BuildUrlAsync($"devices/{Uri.EscapeDataString(_config.DeviceId)}/latestSnapshot", ct);
        using var resp = await _http.PutAsJsonAsync(url, new
        {
            imageBase64 = base64Jpeg,
            activeProcess,
            capturedAtUtc = DateTimeOffset.UtcNow
        }, ct);

        if (!resp.IsSuccessStatusCode)
            _logger.LogWarning("Firebase snapshot upload failed: {Status}", resp.StatusCode);
    }

    public async Task<IReadOnlyList<DeviceCommand>> PollPendingCommandsAsync(CancellationToken ct)
    {
        if (!IsConfigured) return [];

        string url = await BuildUrlAsync($"devices/{Uri.EscapeDataString(_config.DeviceId)}/commands", ct);
        using var resp = await _http.GetAsync(url, ct);
        if (!resp.IsSuccessStatusCode) return [];

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            return [];

        var list = new List<DeviceCommand>();
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            var el = prop.Value;
            if (el.ValueKind != JsonValueKind.Object) continue;
            if (el.TryGetProperty("executedAtUtc", out var exec) && exec.ValueKind != JsonValueKind.Null)
                continue;

            string cmdType = el.TryGetProperty("commandType", out var ctProp) ? ctProp.GetString() ?? "" : "";
            string? payload = el.TryGetProperty("payloadJson", out var p) && p.ValueKind != JsonValueKind.Null
                ? p.GetRawText()
                : null;
            DateTimeOffset createdAt = el.TryGetProperty("createdAtUtc", out var ca) && DateTimeOffset.TryParse(ca.GetString(), out var dt)
                ? dt
                : DateTimeOffset.UtcNow;

            list.Add(new DeviceCommand(prop.Name, _config.DeviceId, cmdType, payload, createdAt, null));
        }

        return list.OrderBy(c => c.CreatedAtUtc).ToList();
    }

    public async Task MarkCommandExecutedAsync(string commandId, CancellationToken ct)
    {
        if (!IsConfigured || string.IsNullOrWhiteSpace(commandId)) return;

        string url = await BuildUrlAsync($"devices/{Uri.EscapeDataString(_config.DeviceId)}/commands/{Uri.EscapeDataString(commandId)}", ct);
        using var req = new HttpRequestMessage(HttpMethod.Patch, url)
        {
            Content = JsonContent.Create(new { executedAtUtc = DateTimeOffset.UtcNow })
        };
        using var _ = await _http.SendAsync(req, ct);
    }

    public async Task PublishTimeRequestAsync(string requestedAtUtc, int minutes, CancellationToken ct)
    {
        if (!IsConfigured) return;

        string url = await BuildUrlAsync($"devices/{Uri.EscapeDataString(_config.DeviceId)}/timeRequest", ct);
        using var _ = await _http.PutAsJsonAsync(url, new
        {
            requestedAtUtc,
            minutes,
            status = "pending"
        }, ct);
    }

    public async Task ClearTimeRequestAsync(CancellationToken ct)
    {
        if (!IsConfigured) return;

        string url = await BuildUrlAsync($"devices/{Uri.EscapeDataString(_config.DeviceId)}/timeRequest", ct);
        using var _ = await _http.DeleteAsync(url, ct);
    }
}
