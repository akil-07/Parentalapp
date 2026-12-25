using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using Agent.Shared;

namespace Agent.LockUI;

public partial class MainWindow : Window
{
    private const string AgentIpcBase = "http://127.0.0.1:17429";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(3) };

    private readonly bool _devMode;
    private readonly LocalBufferStore? _devStore;
    private readonly string _deviceId;
    private bool _allowClose;

    public MainWindow()
    {
        InitializeComponent();

        string[] args = Environment.GetCommandLineArgs();
        _devMode = !args.Contains("--prod", StringComparer.OrdinalIgnoreCase);
        _deviceId = Environment.MachineName;

        if (_devMode)
        {
            string dataDir = Path.Combine(AppContext.BaseDirectory, "dev-data");
            _devStore = new LocalBufferStore(Path.Combine(dataDir, "agent_buffer.db"));
            var state = _devStore.GetDeviceState(_deviceId);
            if (!string.IsNullOrWhiteSpace(state.LockReason))
                ReasonText.Text = state.LockReason;

            DevBanner.Visibility = Visibility.Visible;
            DevExitButton.Visibility = Visibility.Visible;
            Width = 640;
            Height = 480;
            ShowInTaskbar = true;
        }
        else
        {
            WindowState = WindowState.Maximized;
            _ = LoadLockReasonFromServiceAsync();
        }

        PreviewKeyDown += MainWindow_PreviewKeyDown;
        Closing += MainWindow_Closing;
    }

    private async Task LoadLockReasonFromServiceAsync()
    {
        try
        {
            using var doc = await Http.GetFromJsonAsync<JsonDocument>($"{AgentIpcBase}/lock-state");
            if (doc is not null &&
                doc.RootElement.TryGetProperty("lockReason", out var reason) &&
                !string.IsNullOrWhiteSpace(reason.GetString()))
            {
                ReasonText.Text = reason.GetString()!;
            }
        }
        catch
        {
            // Keep default message if service is still starting
        }
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_devMode
            && e.Key == Key.U
            && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            SafeClose();
        }
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!_allowClose && !_devMode)
        {
            e.Cancel = true;
        }
    }

    private async void UnlockButton_Click(object sender, RoutedEventArgs e)
    {
        string pin = PinBox.Password;
        bool valid = false;

        if (_devMode && _devStore is not null)
        {
            var state = _devStore.GetDeviceState(_deviceId);
            valid = SecurityHelper.VerifyPin(pin, state.OfflinePinHash);
            if (valid)
                _devStore.SetLockState(_deviceId, false, null);
        }
        else
        {
            try
            {
                var resp = await Http.PostAsJsonAsync($"{AgentIpcBase}/verify-pin", new { pin });
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = await resp.Content.ReadFromJsonAsync<JsonDocument>();
                    valid = doc?.RootElement.TryGetProperty("valid", out var v) == true && v.GetBoolean();
                }
            }
            catch
            {
                ErrorText.Text = "Agent service unavailable.";
                ErrorText.Visibility = Visibility.Visible;
                return;
            }
        }

        if (valid)
        {
            SafeClose();
            return;
        }

        ErrorText.Text = "Incorrect parent PIN.";
        ErrorText.Visibility = Visibility.Visible;
        PinBox.Clear();
    }

    private void DevExitButton_Click(object sender, RoutedEventArgs e)
    {
        SafeClose();
    }

    private async void RequestTimeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_devMode && _devStore is not null)
        {
            _devStore.SetCursor("pending_time_request", DateTimeOffset.UtcNow.ToString("O"));
        }
        else
        {
            try
            {
                await Http.PostAsync($"{AgentIpcBase}/request-time", null);
            }
            catch
            {
                // Ignore transient IPC error
            }
        }

        RequestTimeButton.IsEnabled = false;
        RequestStatusText.Text = "Request sent to parent's phone.";
        RequestStatusText.Visibility = Visibility.Visible;
    }

    private void SafeClose()
    {
        _allowClose = true;
        _devStore?.Dispose();
        Close();
    }
}
