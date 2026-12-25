using System.Net;
using System.Text.Json;
using Agent.Shared;

namespace Agent.Service.Tracking;

/// <summary>
/// Loopback-only HTTP listener receiving real-time URL events from the browser extension
/// and serving lock/PIN IPC for Agent.LockUI running in the child's desktop session.
/// </summary>
public sealed class LocalExtensionListener : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly LocalBufferStore _store;
    private readonly string _deviceId;
    private readonly ILogger<LocalExtensionListener> _logger;
    private CancellationTokenSource? _cts;
    private Task? _listenTask;

    public Func<string, string, Task>? OnSnapshotReceived { get; set; }

    public LocalExtensionListener(
        LocalBufferStore store,
        string deviceId,
        ILogger<LocalExtensionListener> logger,
        int port = 17429)
    {
        _store = store;
        _deviceId = deviceId;
        _logger = logger;
        _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
    }

    public void Start()
    {
        if (_listener.IsListening)
            return;

        try
        {
            _listener.Start();
            _cts = new CancellationTokenSource();
            _listenTask = Task.Run(() => ListenLoopAsync(_cts.Token));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not start LocalExtensionListener; falling back to SQLite history sync only.");
        }
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _listener.GetContextAsync();
            }
            catch
            {
                break;
            }

            _ = Task.Run(() => HandleRequestAsync(ctx), ct);
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext ctx)
    {
        try
        {
            string path = ctx.Request.Url?.AbsolutePath ?? "";

            if (ctx.Request.HttpMethod == "POST" && path == "/history")
            {
                using var doc = await JsonDocument.ParseAsync(ctx.Request.InputStream);
                var root = doc.RootElement;
                string url = root.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
                string title = root.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
                string browser = root.TryGetProperty("browser", out var b) ? b.GetString() ?? "Browser" : "Browser";
                DateTimeOffset visitedAt = root.TryGetProperty("visitedAtUtc", out var v) && DateTimeOffset.TryParse(v.GetString(), out var parsed)
                    ? parsed
                    : DateTimeOffset.UtcNow;

                if (!string.IsNullOrWhiteSpace(url) && (url.StartsWith("http://") || url.StartsWith("https://")))
                {
                    _store.EnqueueBrowsingHistory(new BrowsingHistoryRecord(
                        Id: 0,
                        DeviceId: _deviceId,
                        Browser: browser,
                        Url: url,
                        Title: title,
                        VisitedAtUtc: visitedAt,
                        Source: "extension"));
                }

                ctx.Response.StatusCode = 204;
            }
            else if (ctx.Request.HttpMethod == "GET" && path == "/lock-state")
            {
                var state = _store.GetDeviceState(_deviceId);
                await WriteJsonAsync(ctx, 200, new { isLocked = state.IsLocked, lockReason = state.LockReason });
            }
            else if (ctx.Request.HttpMethod == "POST" && path == "/verify-pin")
            {
                using var doc = await JsonDocument.ParseAsync(ctx.Request.InputStream);
                string pin = doc.RootElement.TryGetProperty("pin", out var p) ? p.GetString() ?? "" : "";
                var state = _store.GetDeviceState(_deviceId);
                bool valid = SecurityHelper.VerifyPin(pin, state.OfflinePinHash);
                if (valid)
                    _store.SetLockState(_deviceId, false, null);

                await WriteJsonAsync(ctx, 200, new { valid });
            }
            else if (ctx.Request.HttpMethod == "POST" && path == "/request-time")
            {
                _store.SetCursor("pending_time_request", DateTimeOffset.UtcNow.ToString("O"));
                ctx.Response.StatusCode = 204;
            }
            else if (ctx.Request.HttpMethod == "POST" && path == "/snapshot")
            {
                using var doc = await JsonDocument.ParseAsync(ctx.Request.InputStream);
                string img = doc.RootElement.TryGetProperty("imageBase64", out var i) ? i.GetString() ?? "" : "";
                string proc = doc.RootElement.TryGetProperty("activeProcess", out var p) ? p.GetString() ?? "Desktop" : "Desktop";
                if (!string.IsNullOrEmpty(img) && OnSnapshotReceived is not null)
                {
                    await OnSnapshotReceived(img, proc);
                }
                ctx.Response.StatusCode = 204;
            }
            else
            {
                ctx.Response.StatusCode = 404;
            }
        }
        catch
        {
            ctx.Response.StatusCode = 400;
        }
        finally
        {
            try { ctx.Response.Close(); } catch { /* ignore */ }
        }
    }

    private static async Task WriteJsonAsync(HttpListenerContext ctx, int statusCode, object payload)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        ctx.Response.StatusCode = statusCode;
        ctx.Response.ContentType = "application/json";
        ctx.Response.ContentLength64 = bytes.Length;
        await ctx.Response.OutputStream.WriteAsync(bytes);
    }

    public void Dispose()
    {
        _cts?.Cancel();
        try { _listener.Stop(); } catch { /* ignore */ }
        try { _listener.Close(); } catch { /* ignore */ }
        _cts?.Dispose();
    }
}
