using Agent.Service.LockEnforcement;
using Agent.Service.Sync;
using Agent.Service.Tracking;
using Agent.Shared;

namespace Agent.Service;

public sealed class Worker : BackgroundService
{
    private readonly ILogger<Worker> _logger;
    private readonly AgentConfig _config;
    private readonly LocalBufferStore _store;
    private readonly ForegroundAppTracker _appTracker;
    private readonly BrowserHistoryCollector _historyCollector;
    private readonly LocalExtensionListener _extensionListener;
    private readonly FirebaseSyncClient _firebase;
    private readonly TimeLimitEnforcer _timeLimit;
    private readonly LockEnforcer _lockEnforcer;
    private readonly IActiveWindowProvider _windowProvider;

    public Worker(
        ILogger<Worker> logger,
        AgentConfig config,
        LocalBufferStore store,
        ForegroundAppTracker appTracker,
        BrowserHistoryCollector historyCollector,
        LocalExtensionListener extensionListener,
        FirebaseSyncClient firebase,
        TimeLimitEnforcer timeLimit,
        LockEnforcer lockEnforcer,
        IActiveWindowProvider windowProvider)
    {
        _logger = logger;
        _config = config;
        _store = store;
        _appTracker = appTracker;
        _historyCollector = historyCollector;
        _extensionListener = extensionListener;
        _firebase = firebase;
        _timeLimit = timeLimit;
        _lockEnforcer = lockEnforcer;
        _windowProvider = windowProvider;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var state = _store.GetDeviceState(_config.DeviceId);

        if (_config.DevMode && string.IsNullOrEmpty(state.OfflinePinHash))
        {
            _store.SetOfflinePinHash(_config.DeviceId, SecurityHelper.HashPin("1234"));
            state = _store.GetDeviceState(_config.DeviceId);
        }

        _extensionListener.OnSnapshotReceived = async (b64, proc) =>
        {
            await _firebase.UploadSnapshotAsync(b64, proc, stoppingToken);
        };
        _extensionListener.Start();

        _logger.LogInformation(
            "ParentalControlAgent started. DeviceId={DeviceId}, DevMode={DevMode}, FirebaseSync={FirebaseSync}",
            state.DeviceId,
            _config.DevMode,
            _firebase.IsConfigured);

        var lastHistorySync = DateTimeOffset.MinValue;
        var lastCloudSync = DateTimeOffset.MinValue;

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    _appTracker.Sample();

                    state = _store.GetDeviceState(_config.DeviceId);
                    if (!state.IsLocked)
                    {
                        _timeLimit.AddActiveSeconds(_config.PollIntervalSeconds);
                        if (_timeLimit.IsDailyLimitExceeded())
                        {
                            _store.SetLockState(_config.DeviceId, true, "Daily screen time limit reached.");
                        }
                    }

                    if ((DateTimeOffset.UtcNow - lastHistorySync).TotalSeconds >= 30)
                    {
                        int collected = _historyCollector.CollectAllDefaultProfiles();
                        lastHistorySync = DateTimeOffset.UtcNow;
                        if (collected > 0)
                            _logger.LogInformation("Collected {Count} new browser history entries.", collected);
                    }

                    if ((DateTimeOffset.UtcNow - lastCloudSync).TotalSeconds >= _config.SyncIntervalSeconds)
                    {
                        lastCloudSync = DateTimeOffset.UtcNow;
                        state = _store.GetDeviceState(_config.DeviceId);

                        await _firebase.PublishDeviceStatusAsync(
                            state,
                            _timeLimit.GetUsedSecondsToday(),
                            _timeLimit.EffectiveLimitMinutes(),
                            stoppingToken);
                        await _firebase.SyncPendingAppUsageAsync(_store, stoppingToken);
                        await _firebase.SyncPendingBrowsingHistoryAsync(_store, stoppingToken);

                        string? pendingTimeReq = _store.GetCursor("pending_time_request");
                        if (!string.IsNullOrEmpty(pendingTimeReq))
                        {
                            await _firebase.PublishTimeRequestAsync(pendingTimeReq, 15, stoppingToken);
                            _store.SetCursor("pending_time_request", string.Empty);
                        }

                        var commands = await _firebase.PollPendingCommandsAsync(stoppingToken);
                        foreach (var cmd in commands)
                        {
                            if (cmd.CommandType.Equals("SNAPSHOT", StringComparison.OrdinalIgnoreCase))
                            {
                                string lockUiPath = Path.Combine(AppContext.BaseDirectory, "Agent.LockUI.exe");
                                if (OperatingSystem.IsWindows() && File.Exists(lockUiPath) && !Environment.UserInteractive)
                                {
                                    SessionLauncher.LaunchInActiveUserSession(lockUiPath, "--capture", _logger);
                                }
                                else
                                {
                                    string? b64 = ScreenCaptureService.CapturePrimaryScreenBase64Jpeg();
                                    string activeProc = _windowProvider.GetActiveWindow()?.ProcessName ?? "Desktop";
                                    if (b64 is not null)
                                        await _firebase.UploadSnapshotAsync(b64, activeProc, stoppingToken);
                                }
                            }
                            else
                            {
                                _lockEnforcer.ApplyCommand(cmd);
                            }

                            await _firebase.MarkCommandExecutedAsync(cmd.Id, stoppingToken);
                        }
                    }

                    if (!_config.DevMode)
                    {
                        _lockEnforcer.EnsureEnforcement();
                    }
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    _logger.LogError(ex, "Error during agent loop.");
                }

                await Task.Delay(TimeSpan.FromSeconds(_config.PollIntervalSeconds), stoppingToken);
            }
        }
        finally
        {
            _appTracker.Flush();
            _extensionListener.Dispose();
        }
    }
}
