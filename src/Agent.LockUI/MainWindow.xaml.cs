using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Agent.Shared;

namespace Agent.LockUI;

public partial class MainWindow : Window
{
    private readonly bool _devMode;
    private readonly LocalBufferStore _store;
    private readonly string _deviceId;
    private bool _allowClose;

    public MainWindow()
    {
        InitializeComponent();

        string[] args = Environment.GetCommandLineArgs();
        _devMode = !args.Contains("--prod", StringComparer.OrdinalIgnoreCase);
        _deviceId = Environment.MachineName;

        string dataDir = _devMode
            ? Path.Combine(AppContext.BaseDirectory, "dev-data")
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "ParentalControlAgent");

        _store = new LocalBufferStore(Path.Combine(dataDir, "agent_buffer.db"));

        var state = _store.GetDeviceState(_deviceId);
        if (!string.IsNullOrWhiteSpace(state.LockReason))
            ReasonText.Text = state.LockReason;

        if (_devMode)
        {
            DevBanner.Visibility = Visibility.Visible;
            DevExitButton.Visibility = Visibility.Visible;
            Width = 640;
            Height = 460;
            ShowInTaskbar = true;
        }
        else
        {
            WindowState = WindowState.Maximized;
        }

        PreviewKeyDown += MainWindow_PreviewKeyDown;
        Closing += MainWindow_Closing;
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

    private void UnlockButton_Click(object sender, RoutedEventArgs e)
    {
        var state = _store.GetDeviceState(_deviceId);
        if (SecurityHelper.VerifyPin(PinBox.Password, state.OfflinePinHash))
        {
            _store.SetLockState(_deviceId, false, null);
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

    private void RequestTimeButton_Click(object sender, RoutedEventArgs e)
    {
        _store.SetCursor("pending_time_request", DateTimeOffset.UtcNow.ToString("O"));
        RequestTimeButton.IsEnabled = false;
        RequestStatusText.Text = "Request sent to parent's phone.";
        RequestStatusText.Visibility = Visibility.Visible;
    }

    private void SafeClose()
    {
        _allowClose = true;
        _store.Dispose();
        Close();
    }
}
