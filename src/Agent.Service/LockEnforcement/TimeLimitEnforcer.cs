using Agent.Shared;

namespace Agent.Service.LockEnforcement;

/// <summary>
/// Tracks daily screen-time usage and bonus minutes in SQLite cursors, enforcing daily limits.
/// </summary>
public sealed class TimeLimitEnforcer
{
    private readonly LocalBufferStore _store;
    private readonly AgentConfig _config;

    public TimeLimitEnforcer(LocalBufferStore store, AgentConfig config)
    {
        _store = store;
        _config = config;
    }

    private static string UsedKey(DateTimeOffset date) => $"daily_used:{date:yyyy-MM-dd}";
    private static string BonusKey(DateTimeOffset date) => $"daily_bonus_mins:{date:yyyy-MM-dd}";

    public int GetUsedSecondsToday(DateTimeOffset? now = null)
    {
        var key = UsedKey(now ?? DateTimeOffset.Now);
        return int.TryParse(_store.GetCursor(key), out int val) ? val : 0;
    }

    public int GetBonusMinutesToday(DateTimeOffset? now = null)
    {
        var key = BonusKey(now ?? DateTimeOffset.Now);
        return int.TryParse(_store.GetCursor(key), out int val) ? val : 0;
    }

    public void AddActiveSeconds(int seconds, DateTimeOffset? now = null)
    {
        if (seconds <= 0) return;
        var dt = now ?? DateTimeOffset.Now;
        int total = GetUsedSecondsToday(dt) + seconds;
        _store.SetCursor(UsedKey(dt), total.ToString());
    }

    public void GrantBonusMinutes(int minutes, DateTimeOffset? now = null)
    {
        if (minutes <= 0) return;
        var dt = now ?? DateTimeOffset.Now;
        int total = GetBonusMinutesToday(dt) + minutes;
        _store.SetCursor(BonusKey(dt), total.ToString());
    }

    public int EffectiveLimitMinutes(DateTimeOffset? now = null) =>
        _config.DailyLimitMinutes + GetBonusMinutesToday(now);

    public bool IsDailyLimitExceeded(DateTimeOffset? now = null)
    {
        var dt = now ?? DateTimeOffset.Now;
        int limitSeconds = EffectiveLimitMinutes(dt) * 60;
        return GetUsedSecondsToday(dt) >= limitSeconds;
    }
}
