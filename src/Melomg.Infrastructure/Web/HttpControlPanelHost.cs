using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Melomg.Application.Abstractions;
using Melomg.Application.UseCases.Config;
using Melomg.Application.UseCases.Diagnostics;
using Melomg.Application.UseCases.Models;
using Melomg.Domain.Common;
using Melomg.Infrastructure.Serialization;
using Microsoft.Extensions.DependencyInjection;

namespace Melomg.Infrastructure.Web;

/// <summary>
/// Loopback-only <see cref="HttpListener"/> server hosting the <c>melomg config ui</c> Control Panel.
/// Enforces 24-byte random CSRF token on all POST endpoints, bounded 64 KB request bodies,
/// and source-generated JSON serialization for full trim/AOT compatibility.
/// </summary>
public sealed class HttpControlPanelHost(IServiceScopeFactory scopeFactory) : IControlPanelHost
{
    private const int MaxRequestBodyBytes = 64 * 1024;
    private const string CsrfHeaderName = "X-Melomg-Csrf";

    public Uri ReserveEphemeralUri(int? preferredPort = null)
    {
        int port = preferredPort is >= 1024 and <= 65535
            ? preferredPort.Value
            : FindFreeLoopbackPort();
        return new Uri($"http://127.0.0.1:{port}/");
    }

    public Task<Result<IControlPanelServerHandle>> StartAsync(int? preferredPort = null, CancellationToken cancellationToken = default)
    {
        HttpListener listener;
        string prefix;
        try
        {
            (listener, prefix) = StartListenerWithRetry(preferredPort);
        }
        catch (Exception ex)
        {
            return Task.FromResult(Result<IControlPanelServerHandle>.Failure(
                new Error("ControlPanel.StartFailed", $"Failed to start localhost control panel: {ex.Message}", ErrorType.Failure)));
        }

        string csrfToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        var loopTask = Task.Run(async () =>
        {
            using (listener)
            using (linkedCts)
            {
                await RunServerLoopAsync(listener, csrfToken, linkedCts.Token);
            }
        }, CancellationToken.None);

        IControlPanelServerHandle handle = new ControlPanelServerHandle(new Uri(prefix), listener, linkedCts, loopTask);
        return Task.FromResult(Result<IControlPanelServerHandle>.Success(handle));
    }

    private async Task RunServerLoopAsync(HttpListener listener, string csrfToken, CancellationToken ct)
    {
        using var reg = ct.Register(() =>
        {
            try { listener.Stop(); } catch { }
        });

        while (!ct.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await listener.GetContextAsync();
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                break;
            }

            try
            {
                await HandleRequestAsync(ctx, csrfToken, ct);
            }
            catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException or OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                await TryWriteJsonAsync(
                    ctx.Response, 500,
                    new ControlPanelApiError(false, ex.Message, "ControlPanel.UnhandledError"),
                    ControlPanelJsonContext.Default.ControlPanelApiError, ct);
            }
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext ctx, string csrfToken, CancellationToken ct)
    {
        string path = ctx.Request.Url?.AbsolutePath ?? "/";
        string method = ctx.Request.HttpMethod ?? "GET";

        if (string.Equals(path, "/", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(path, "/index.html", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase))
            {
                await WriteStatusAsync(ctx.Response, 405, ct);
                return;
            }
            ctx.Response.AddHeader("Cache-Control", "no-store");
            string html = ControlPanelPageBuilder.BuildHtml(csrfToken);
            await WriteBytesAsync(ctx.Response, 200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(html), ct);
            return;
        }

        if (string.Equals(path, "/favicon.ico", StringComparison.OrdinalIgnoreCase))
        {
            await WriteStatusAsync(ctx.Response, 204, ct);
            return;
        }

        if (string.Equals(path, "/api/state", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase))
            {
                await WriteStatusAsync(ctx.Response, 405, ct);
                return;
            }
            using var scope = scopeFactory.CreateScope();
            var handler = scope.ServiceProvider.GetRequiredService<GetControlPanelStateHandler>();
            var res = await handler.HandleAsync(ct);
            if (!res.IsSuccess)
            {
                await TryWriteJsonAsync(ctx.Response, 400, new ControlPanelApiError(false, res.Error!.Description, res.Error.Code), ControlPanelJsonContext.Default.ControlPanelApiError, ct);
                return;
            }
            await TryWriteJsonAsync(ctx.Response, 200, res.Value, ControlPanelJsonContext.Default.ControlPanelStateResponse, ct);
            return;
        }

        if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase))
            {
                await WriteStatusAsync(ctx.Response, 405, ct);
                return;
            }

            if (!IsValidCsrf(ctx.Request, csrfToken))
            {
                await TryWriteJsonAsync(ctx.Response, 403, new ControlPanelApiError(false, "Invalid or missing CSRF token.", "ControlPanel.InvalidCsrf"), ControlPanelJsonContext.Default.ControlPanelApiError, ct);
                return;
            }

            var (tooLarge, body) = await ReadBodyBoundedAsync(ctx.Request, ct);
            if (tooLarge)
            {
                await TryWriteJsonAsync(ctx.Response, 413, new ControlPanelApiError(false, "Request body exceeds 64 KB limit.", "ControlPanel.PayloadTooLarge"), ControlPanelJsonContext.Default.ControlPanelApiError, ct);
                return;
            }

            using var scope = scopeFactory.CreateScope();
            switch (path.ToLowerInvariant())
            {
                case "/api/defaults":
                {
                    var cmd = DeserializeOrDefault(body, ControlPanelJsonContext.Default.UpdateDefaultsCommand);
                    if (cmd is null)
                    {
                        await TryWriteJsonAsync(ctx.Response, 400, new ControlPanelApiError(false, "Invalid JSON body."), ControlPanelJsonContext.Default.ControlPanelApiError, ct);
                        return;
                    }
                    var res = await scope.ServiceProvider.GetRequiredService<UpdateDefaultsHandler>().HandleAsync(cmd, ct);
                    await WriteResultAsync(ctx.Response, res, ControlPanelJsonContext.Default.MelomgDefaultsDto, ct);
                    return;
                }
                case "/api/defaults/reset":
                {
                    var res = await scope.ServiceProvider.GetRequiredService<ResetDefaultsHandler>().HandleAsync(new ResetDefaultsCommand(), ct);
                    await WriteResultAsync(ctx.Response, res, ControlPanelJsonContext.Default.MelomgDefaultsDto, ct);
                    return;
                }
                case "/api/model/set":
                {
                    var req = DeserializeOrDefault(body, ControlPanelJsonContext.Default.ControlPanelModelSetRequest);
                    if (req is null || string.IsNullOrWhiteSpace(req.ModelPath))
                    {
                        await TryWriteJsonAsync(ctx.Response, 400, new ControlPanelApiError(false, "'modelPath' is required."), ControlPanelJsonContext.Default.ControlPanelApiError, ct);
                        return;
                    }
                    var res = await scope.ServiceProvider.GetRequiredService<SetModelHandler>()
                        .HandleAsync(new SetModelCommand(req.ModelPath, req.ConfidenceThreshold, req.IouThreshold, req.Role), ct);
                    await WriteResultAsync(ctx.Response, res, ControlPanelJsonContext.Default.ModelInfoResponse, ct);
                    return;
                }
                case "/api/model/threshold":
                {
                    var req = DeserializeOrDefault(body, ControlPanelJsonContext.Default.ControlPanelModelThresholdRequest);
                    if (req is null)
                    {
                        await TryWriteJsonAsync(ctx.Response, 400, new ControlPanelApiError(false, "Invalid threshold payload."), ControlPanelJsonContext.Default.ControlPanelApiError, ct);
                        return;
                    }
                    var res = await scope.ServiceProvider.GetRequiredService<SetModelThresholdHandler>()
                        .HandleAsync(new SetModelThresholdCommand(req.ConfidenceThreshold, req.IouThreshold, req.Role), ct);
                    await WriteResultAsync(ctx.Response, res, ControlPanelJsonContext.Default.ModelInfoResponse, ct);
                    return;
                }
                case "/api/model/reset":
                {
                    var req = DeserializeOrDefault(body, ControlPanelJsonContext.Default.ControlPanelModelResetRequest);
                    var res = await scope.ServiceProvider.GetRequiredService<ResetModelHandler>()
                        .HandleAsync(new ResetModelCommand(req?.Role), ct);
                    await WriteResultAsync(ctx.Response, res, ControlPanelJsonContext.Default.ModelInfoResponse, ct);
                    return;
                }
                case "/api/runtime/install":
                {
                    var req = DeserializeOrDefault(body, ControlPanelJsonContext.Default.ControlPanelRuntimeInstallRequest);
                    var res = await scope.ServiceProvider.GetRequiredService<InstallRuntimeHandler>()
                        .HandleAsync(new InstallRuntimeCommand(req?.Provider ?? "directml", req?.IncludeModel ?? true, req?.Force ?? false), onProgress: null, ct);
                    await WriteResultAsync(ctx.Response, res, ControlPanelJsonContext.Default.OnnxRuntimeStatus, ct);
                    return;
                }
                case "/api/runtime/uninstall":
                {
                    var req = DeserializeOrDefault(body, ControlPanelJsonContext.Default.ControlPanelRuntimeUninstallRequest);
                    var res = await scope.ServiceProvider.GetRequiredService<UninstallRuntimeHandler>()
                        .HandleAsync(new UninstallRuntimeCommand(req?.KeepModel ?? false), ct);
                    await WriteResultAsync(ctx.Response, res, ControlPanelJsonContext.Default.OnnxRuntimeUninstallResult, ct);
                    return;
                }
                case "/api/cache/clear":
                {
                    var req = DeserializeOrDefault(body, ControlPanelJsonContext.Default.ControlPanelCacheClearRequest);
                    var res = await scope.ServiceProvider.GetRequiredService<ClearCacheHandler>()
                        .HandleAsync(new ClearCacheCommand(req?.IncludeProjects ?? false), ct);
                    await WriteResultAsync(ctx.Response, res, ControlPanelJsonContext.Default.CacheClearResultDto, ct);
                    return;
                }
                default:
                    await TryWriteJsonAsync(ctx.Response, 404, new ControlPanelApiError(false, $"Endpoint '{path}' not found."), ControlPanelJsonContext.Default.ControlPanelApiError, ct);
                    return;
            }
        }

        await WriteBytesAsync(ctx.Response, 404, "text/plain; charset=utf-8", "Not Found"u8.ToArray(), ct);
    }

    private static async Task WriteResultAsync<T>(HttpListenerResponse response, Result<T> result, JsonTypeInfo<T> typeInfo, CancellationToken ct)
    {
        if (!result.IsSuccess)
        {
            int status = result.Error!.Type switch
            {
                ErrorType.NotFound => 404,
                ErrorType.Conflict => 409,
                ErrorType.Validation => 400,
                _ => 500
            };
            await TryWriteJsonAsync(response, status, new ControlPanelApiError(false, result.Error.Description, result.Error.Code), ControlPanelJsonContext.Default.ControlPanelApiError, ct);
            return;
        }
        await TryWriteJsonAsync(response, 200, result.Value, typeInfo, ct);
    }

    private static T? DeserializeOrDefault<T>(string body, JsonTypeInfo<T> typeInfo) where T : class
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try { return JsonSerializer.Deserialize(body, typeInfo); }
        catch (JsonException) { return null; }
    }

    private static bool IsValidCsrf(HttpListenerRequest request, string expected)
    {
        string? supplied = request.Headers[CsrfHeaderName];
        if (string.IsNullOrWhiteSpace(supplied)) return false;
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(supplied.Trim()),
            Encoding.UTF8.GetBytes(expected));
    }

    private static async Task<(bool TooLarge, string Body)> ReadBodyBoundedAsync(HttpListenerRequest request, CancellationToken ct)
    {
        if (request.ContentLength64 > MaxRequestBodyBytes)
            return (true, string.Empty);

        using var ms = new MemoryStream();
        var buf = new byte[4096];
        int total = 0;
        int read;
        while ((read = await request.InputStream.ReadAsync(buf.AsMemory(0, buf.Length), ct)) > 0)
        {
            total += read;
            if (total > MaxRequestBodyBytes)
                return (true, string.Empty);
            ms.Write(buf, 0, read);
        }
        return (false, Encoding.UTF8.GetString(ms.ToArray()));
    }

    private static async Task TryWriteJsonAsync<T>(HttpListenerResponse response, int statusCode, T payload, JsonTypeInfo<T> typeInfo, CancellationToken ct)
    {
        response.AddHeader("Cache-Control", "no-store");
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(payload, typeInfo);
        await WriteBytesAsync(response, statusCode, "application/json; charset=utf-8", bytes, ct);
    }

    private static async Task WriteBytesAsync(HttpListenerResponse response, int statusCode, string contentType, byte[] bytes, CancellationToken ct)
    {
        try
        {
            response.StatusCode = statusCode;
            response.ContentType = contentType;
            response.ContentLength64 = bytes.Length;
            await response.OutputStream.WriteAsync(bytes, ct);
            response.OutputStream.Close();
        }
        catch { }
    }

    private static Task WriteStatusAsync(HttpListenerResponse response, int statusCode, CancellationToken ct)
    {
        try
        {
            response.StatusCode = statusCode;
            response.ContentLength64 = 0;
            response.OutputStream.Close();
        }
        catch { }
        return Task.CompletedTask;
    }

    private static (HttpListener Listener, string Prefix) StartListenerWithRetry(int? preferredPort)
    {
        Exception? lastErr = null;
        for (int attempt = 0; attempt < 8; attempt++)
        {
            int port = (attempt == 0 && preferredPort is >= 1024 and <= 65535)
                ? preferredPort.Value
                : FindFreeLoopbackPort();
            string prefix = $"http://127.0.0.1:{port}/";
            var listener = new HttpListener();
            listener.Prefixes.Add(prefix);
            try
            {
                listener.Start();
                return (listener, prefix);
            }
            catch (HttpListenerException ex)
            {
                lastErr = ex;
                try { listener.Close(); } catch { }
            }
        }
        throw lastErr ?? new InvalidOperationException("Unable to bind an ephemeral loopback HTTP port.");
    }

    private static int FindFreeLoopbackPort()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        int port = ((IPEndPoint)tcp.LocalEndpoint).Port;
        tcp.Stop();
        return port;
    }

    private sealed class ControlPanelServerHandle(
        Uri baseUrl,
        HttpListener listener,
        CancellationTokenSource cts,
        Task loopTask) : IControlPanelServerHandle
    {
        public Uri BaseUrl => baseUrl;
        public Task Completion => loopTask;

        public async ValueTask DisposeAsync()
        {
            try { cts.Cancel(); } catch { }
            try { listener.Stop(); } catch { }
            try { await loopTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        }
    }
}
