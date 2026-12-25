using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Windows;

namespace Agent.LockUI;

public partial class App : Application
{
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Contains("--capture", StringComparer.OrdinalIgnoreCase))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                string? b64 = CaptureScreenBase64Jpeg();
                string proc = GetActiveProcessName();
                if (!string.IsNullOrEmpty(b64))
                {
                    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
                    await http.PostAsJsonAsync("http://127.0.0.1:17429/snapshot", new
                    {
                        imageBase64 = b64,
                        activeProcess = proc
                    });
                }
            }
            catch
            {
                // Ignore capture error and exit cleanly
            }
            finally
            {
                Shutdown(0);
            }
            return;
        }

        new MainWindow().Show();
    }

    private static string GetActiveProcessName()
    {
        try
        {
            IntPtr hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return "Desktop";
            _ = GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return "Desktop";
            using var proc = Process.GetProcessById((int)pid);
            return proc.ProcessName;
        }
        catch
        {
            return "Desktop";
        }
    }

    private static string? CaptureScreenBase64Jpeg(int maxWidth = 1024, long quality = 50L)
    {
        int width = GetSystemMetrics(0);
        int height = GetSystemMetrics(1);
        if (width <= 0 || height <= 0) return null;

        using var raw = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(raw))
        {
            g.CopyFromScreen(0, 0, 0, 0, new System.Drawing.Size(width, height), CopyPixelOperation.SourceCopy);
        }

        int targetWidth = Math.Min(width, maxWidth);
        int targetHeight = (int)Math.Round(height * (targetWidth / (double)width));

        using var scaled = new Bitmap(targetWidth, targetHeight);
        using (var g = Graphics.FromImage(scaled))
        {
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.DrawImage(raw, 0, 0, targetWidth, targetHeight);
        }

        var jpeg = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
        if (jpeg is null) return null;

        using var encParams = new EncoderParameters(1);
        encParams.Param[0] = new EncoderParameter(Encoder.Quality, quality);
        using var ms = new MemoryStream();
        scaled.Save(ms, jpeg, encParams);
        return Convert.ToBase64String(ms.ToArray());
    }
}
