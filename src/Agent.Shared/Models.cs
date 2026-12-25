namespace Agent.Shared;

public sealed class AgentConfig
{
    public string DeviceId { get; set; } = Environment.MachineName;
    public string DeviceName { get; set; } = Environment.MachineName;
    public string? SupabaseUrl { get; set; }
    public string? SupabaseAnonKey { get; set; }
    public string? FirebaseDatabaseUrl { get; set; }
    public string? FirebaseApiKey { get; set; }
    public string? FirebaseEmail { get; set; }
    public string? FirebasePassword { get; set; }
    public string? FirebaseAuthToken { get; set; }
    public string? DeviceSecret { get; set; }
    public int DailyLimitMinutes { get; set; } = 240;
    public bool DevMode { get; set; } = true;
    public int PollIntervalSeconds { get; set; } = 3;
    public int SyncIntervalSeconds { get; set; } = 15;
    public string DataDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "ParentalControlAgent");
}

public sealed record DeviceState(
    string DeviceId,
    bool IsLocked,
    string? LockReason,
    string? OfflinePinHash,
    DateTimeOffset UpdatedAtUtc);

public sealed record AppUsageRecord(
    long Id,
    string DeviceId,
    string ProcessName,
    string WindowTitle,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset EndedAtUtc,
    int DurationSeconds);

public sealed record BrowsingHistoryRecord(
    long Id,
    string DeviceId,
    string Browser,
    string Url,
    string Title,
    DateTimeOffset VisitedAtUtc,
    string Source);

public sealed record DeviceCommand(
    string Id,
    string DeviceId,
    string CommandType,
    string? PayloadJson,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ExecutedAtUtc);
