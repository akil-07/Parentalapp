using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Agent.Shared;

namespace Agent.Service.Tracking;

public sealed record ActiveWindowInfo(string ProcessName, string WindowTitle);

public interface IActiveWindowProvider
{
    ActiveWindowInfo? GetActiveWindow();
}

/// <summary>
/// Native Win32 foreground window inspector (zero external dependencies, minimal RAM).
/// </summary>
public sealed class Win32ActiveWindowProvider : IActiveWindowProvider
{
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    public ActiveWindowInfo? GetActiveWindow()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd != IntPtr.Zero)
        {
            _ = GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid != 0)
            {
                try
                {
                    using var proc = Process.GetProcessById((int)pid);
                    var sb = new StringBuilder(512);
                    int length = GetWindowText(hwnd, sb, sb.Capacity);
                    string title = length > 0 ? sb.ToString() : string.Empty;
                    return new ActiveWindowInfo(proc.ProcessName, title);
                }
                catch { /* fall through to Session 0 fallback */ }
            }
        }

        // Session 0 Windows Service fallback: find active interactive window via MainWindowTitle
        try
        {
            foreach (var proc in Process.GetProcesses())
            {
                try
                {
                    if (proc.SessionId > 0 &&
                        proc.MainWindowHandle != IntPtr.Zero &&
                        !string.IsNullOrWhiteSpace(proc.MainWindowTitle))
                    {
                        return new ActiveWindowInfo(proc.ProcessName, proc.MainWindowTitle);
                    }
                }
                catch { /* ignore protected process */ }
                finally { proc.Dispose(); }
            }
        }
        catch { /* ignore */ }

        return null;
    }
}

/// <summary>
/// Tracks active foreground application sessions and flushes completed sessions to SQLite.
/// </summary>
public sealed class ForegroundAppTracker
{
    private readonly IActiveWindowProvider _windowProvider;
    private readonly LocalBufferStore _store;
    private readonly string _deviceId;
    private readonly Func<DateTimeOffset> _clock;

    private ActiveWindowInfo? _currentWindow;
    private DateTimeOffset _sessionStart;

    public ForegroundAppTracker(
        IActiveWindowProvider windowProvider,
        LocalBufferStore store,
        string deviceId,
        Func<DateTimeOffset>? clock = null)
    {
        _windowProvider = windowProvider;
        _store = store;
        _deviceId = deviceId;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public void Sample()
    {
        var now = _clock();
        var active = _windowProvider.GetActiveWindow();

        if (_currentWindow is null)
        {
            if (active is not null)
            {
                _currentWindow = active;
                _sessionStart = now;
            }
            return;
        }

        if (active is null || active != _currentWindow)
        {
            FlushCurrentSession(now);
            _currentWindow = active;
            _sessionStart = now;
        }
    }

    public void Flush() => FlushCurrentSession(_clock());

    private void FlushCurrentSession(DateTimeOffset endedAt)
    {
        if (_currentWindow is null)
            return;

        int duration = (int)Math.Round((endedAt - _sessionStart).TotalSeconds);
        if (duration >= 1)
        {
            _store.EnqueueAppUsage(new AppUsageRecord(
                Id: 0,
                DeviceId: _deviceId,
                ProcessName: _currentWindow.ProcessName,
                WindowTitle: _currentWindow.WindowTitle,
                StartedAtUtc: _sessionStart,
                EndedAtUtc: endedAt,
                DurationSeconds: duration));
        }

        _currentWindow = null;
    }
}
