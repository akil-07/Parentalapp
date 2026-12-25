using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Agent.Service.Tracking;

/// <summary>
/// Captures a lightweight, resized JPEG snapshot of the primary screen (~35-60 KB) on demand.
/// </summary>
[SupportedOSPlatform("windows")]
public static class ScreenCaptureService
{
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    private const int SmCxScreen = 0;
    private const int SmCyScreen = 1;

    public static string? CapturePrimaryScreenBase64Jpeg(int maxWidth = 1024, long quality = 50L)
    {
        if (!OperatingSystem.IsWindows())
            return null;

        try
        {
            int width = GetSystemMetrics(SmCxScreen);
            int height = GetSystemMetrics(SmCyScreen);
            if (width <= 0 || height <= 0)
                return null;

            using var raw = new Bitmap(width, height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(raw))
            {
                g.CopyFromScreen(0, 0, 0, 0, new Size(width, height), CopyPixelOperation.SourceCopy);
            }

            int targetWidth = Math.Min(width, maxWidth);
            int targetHeight = (int)Math.Round(height * (targetWidth / (double)width));

            using var scaled = new Bitmap(targetWidth, targetHeight);
            using (var g = Graphics.FromImage(scaled))
            {
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.DrawImage(raw, 0, 0, targetWidth, targetHeight);
            }

            var jpegEncoder = ImageCodecInfo.GetImageEncoders()
                .FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
            if (jpegEncoder is null)
                return null;

            using var encParams = new EncoderParameters(1);
            encParams.Param[0] = new EncoderParameter(Encoder.Quality, quality);

            using var ms = new MemoryStream();
            scaled.Save(ms, jpegEncoder, encParams);
            return Convert.ToBase64String(ms.ToArray());
        }
        catch
        {
            return null;
        }
    }
}
