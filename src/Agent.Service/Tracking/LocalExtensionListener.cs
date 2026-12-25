using System.Net;
using System.Text.Json;
using Agent.Shared;

namespace Agent.Service.Tracking;

/// <summary>
/// Loopback-only HTTP listener receiving real-time URL events from the force-installed browser extension.
/// </summary>
public sealed class LocalExtensionListener : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly LocalBufferStore _store;
    private readonly string _deviceId;
    private readonly ILogger<LocalExtensionListener> _logger;
    private CancellationTokenSource? _cts;
    private Task? _listenTask;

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
            if (ctx.Request.HttpMethod == "POST" && ctx.Request.Url?.AbsolutePath == "/history")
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

    public void Dispose()
    {
        _cts?.Cancel();
        try { _listener.Stop(); } catch { /* ignore */ }
        try { _listener.Close(); } catch { /* ignore */ }
        _cts?.Dispose();
    }
}
