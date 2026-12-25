using System.Diagnostics;
using System.Text.Json;
using Agent.Shared;

namespace Agent.Service.LockEnforcement;

/// <summary>
/// Applies remote LOCK / UNLOCK / ADD_TIME commands to LocalBufferStore and manages the LockUI process.
/// </summary>
public sealed class LockEnforcer
{
    private readonly LocalBufferStore _store;
    private readonly AgentConfig _config;
    private readonly TimeLimitEnforcer _timeLimit;
    private readonly ILogger<LockEnforcer> _logger;

    public LockEnforcer(
        LocalBufferStore store,
        AgentConfig config,
        TimeLimitEnforcer timeLimit,
        ILogger<LockEnforcer> logger)
    {
        _store = store;
        _config = config;
        _timeLimit = timeLimit;
        _logger = logger;
    }

    public void ApplyCommand(DeviceCommand command)
    {
        switch (command.CommandType.ToUpperInvariant())
        {
            case "LOCK":
                string reason = "Locked remotely by parent.";
                if (!string.IsNullOrWhiteSpace(command.PayloadJson))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(command.PayloadJson);
                        if (doc.RootElement.TryGetProperty("reason", out var r) && !string.IsNullOrWhiteSpace(r.GetString()))
                            reason = r.GetString()!;
                    }
                    catch { /* use default reason */ }
                }
                _store.SetLockState(_config.DeviceId, true, reason);
                _logger.LogInformation("Device locked via remote command: {Reason}", reason);
                break;

            case "UNLOCK":
                _store.SetLockState(_config.DeviceId, false, null);
                _logger.LogInformation("Device unlocked via remote command.");
                break;

            case "ADD_TIME":
                int mins = 15;
                if (!string.IsNullOrWhiteSpace(command.PayloadJson))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(command.PayloadJson);
                        if (doc.RootElement.TryGetProperty("minutes", out var m) && m.TryGetInt32(out int parsed) && parsed > 0)
                            mins = parsed;
                    }
                    catch { /* default 15 */ }
                }
                _timeLimit.GrantBonusMinutes(mins);
                _store.SetLockState(_config.DeviceId, false, null);
                _logger.LogInformation("Granted {Minutes} bonus minutes and unlocked device.", mins);
                break;
        }
    }

    public void EnsureEnforcement()
    {
        var state = _store.GetDeviceState(_config.DeviceId);
        bool uiRunning = Process.GetProcessesByName("Agent.LockUI").Length > 0;

        if (state.IsLocked && !uiRunning)
        {
            string lockUiPath = Path.Combine(AppContext.BaseDirectory, "Agent.LockUI.exe");
            if (!File.Exists(lockUiPath))
                return;

            try
            {
                string arg = _config.DevMode ? "--dev" : "--prod";
                if (OperatingSystem.IsWindows())
                    SessionLauncher.LaunchInActiveUserSession(lockUiPath, arg, _logger);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not launch LockUI.");
            }
        }
        else if (!state.IsLocked && uiRunning)
        {
            foreach (var proc in Process.GetProcessesByName("Agent.LockUI"))
            {
                try { proc.Kill(); } catch { /* ignore */ }
            }
        }
    }
}
