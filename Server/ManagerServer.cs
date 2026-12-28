using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using ZZZManager.Core;

namespace ZZZManager.Server;

/// <summary>
/// Small loopback HTTP/1.1 server implementing the website's local API contract:
/// <c>GET /health</c>, <c>GET /status</c>, <c>GET /result?jobId=</c>, <c>POST /lock</c>,
/// <c>POST /dismantle</c>, <c>POST /equip</c>, <c>POST /tune</c>, <c>POST /upgrade</c> and
/// <c>POST /minmax</c> (min-max indicator hold). Uses a plain <see cref="TcpListener"/> on
/// 127.0.0.1 so it needs no admin rights and no ASP.NET runtime. One request per connection
/// (<c>Connection: close</c>).
/// </summary>
public sealed class ManagerServer : IDisposable
{
    private const int MaxHeaderBytes = 64 * 1024;
    private const int MaxConcurrentClients = 16;

    private readonly JobEngine _engine;
    private readonly ManagerSettings _settings;
    private readonly Func<bool> _gameAlive;
    private readonly Func<bool, HealthCapabilities>? _capabilities;
    private readonly object _gate = new();

    private TcpListener? _listener;
    private CancellationTokenSource? _cancellation;
    private Task? _acceptLoop;
    private int _boundPort;
    private readonly SemaphoreSlim _clientSlots = new(MaxConcurrentClients, MaxConcurrentClients);

    public event Action<string>? Log;

    public ManagerServer(
        JobEngine engine,
        ManagerSettings settings,
        Func<bool> gameAlive,
        Func<bool, HealthCapabilities>? capabilityProbe = null)
    {
        _engine = engine;
        _settings = settings;
        _gameAlive = gameAlive;
        _capabilities = capabilityProbe;
    }

    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _listener is not null;
            }
        }
    }

    public int Port
    {
        get
        {
            lock (_gate)
            {
                return _boundPort;
            }
        }
    }

    /// <summary>Starts listening on 127.0.0.1:<see cref="ManagerSettings.Port"/> (0 picks an ephemeral port for tests).</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_listener is not null)
            {
                throw new InvalidOperationException("Server is already running.");
            }

            var port = _settings.Port;
            if (port is < 0 or > 65535)
            {
                throw new ArgumentOutOfRangeException(nameof(port), $"Invalid port {port}.");
            }

            var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start(64);
            _listener = listener;
            _boundPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            _cancellation = new CancellationTokenSource();
            _acceptLoop = Task.Run(() => AcceptLoopAsync(listener, _cancellation.Token));
        }

        SafeLog($"Manager server listening on http://127.0.0.1:{Port}");
    }

    public void Stop()
    {
        TcpListener? listener;
        CancellationTokenSource? cancellation;
        Task? acceptLoop;
        lock (_gate)
        {
            listener = _listener;
            cancellation = _cancellation;
            acceptLoop = _acceptLoop;
            _listener = null;
            _cancellation = null;
            _acceptLoop = null;
        }

        if (listener is null)
        {
            return;
        }

        try
        {
            cancellation?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        try
        {
            listener.Stop();
        }
        catch (SocketException)
        {
        }

        try
        {
            acceptLoop?.Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Shutdown only.
        }

        cancellation?.Dispose();
        SafeLog("Manager server stopped.");
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                continue;
            }

            _ = Task.Run(async () =>
            {
                var acquired = false;
                try
                {
                    acquired = await _clientSlots.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
                    if (!acquired)
                    {
                        client.Dispose();
                        return;
                    }

                    await HandleClientAsync(client, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    client.Dispose();
                }
                catch (ObjectDisposedException)
                {
                }
                finally
                {
                    if (acquired)
                    {
                        _clientSlots.Release();
                    }
                }
            }, CancellationToken.None);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken serverCancellation)
    {
        using (client)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(serverCancellation))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            var token = timeout.Token;
            try
            {
                client.NoDelay = true;
                await using var stream = client.GetStream();
                var request = await ReadRequestAsync(stream, token).ConfigureAwait(false);
                if (request is null)
                {
                    return;
                }

                var response = Route(request);
                var allowedOrigin = !string.IsNullOrEmpty(request.Origin) && _settings.IsOriginAllowed(request.Origin)
                    ? request.Origin
                    : null;
                await WriteResponseAsync(stream, response, allowedOrigin, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Client or server went away.
            }
            catch (IOException)
            {
                // Client disconnected.
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception ex)
            {
                SafeLog($"HTTP handler error: {ex.Message}");
                try
                {
                    await using var stream = client.GetStream();
                    var response = Response.Json(500, new ErrorResponse("Internal server error"));
                    await WriteResponseAsync(stream, response, null, CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                }
            }
        }
    }

    private static async Task<HttpRequest?> ReadRequestAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[8192];
        using var headerBytes = new MemoryStream();
        var headerEnd = -1;

        while (headerEnd < 0)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return null;
            }

            headerBytes.Write(buffer, 0, read);
            if (headerBytes.Length > MaxHeaderBytes)
            {
                return HttpRequest.Invalid(431, "Request headers too large");
            }

            var data = headerBytes.GetBuffer();
            var length = (int)headerBytes.Length;
            headerEnd = IndexOfHeaderEnd(data, length);
        }

        var allBytes = headerBytes.GetBuffer();
        var headerText = Encoding.ASCII.GetString(allBytes, 0, headerEnd);
        var lines = headerText.Split("\r\n");
        if (lines.Length == 0)
        {
            return HttpRequest.Invalid(400, "Malformed request");
        }

        var requestLineParts = lines[0].Split(' ');
        if (requestLineParts.Length < 3)
        {
            return HttpRequest.Invalid(400, "Malformed request line");
        }

        var method = requestLineParts[0].ToUpperInvariant();
        var target = requestLineParts[1];
        var version = requestLineParts[2];
        if (!version.StartsWith("HTTP/1.", StringComparison.Ordinal))
        {
            return HttpRequest.Invalid(400, "Unsupported HTTP version");
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Length == 0)
            {
                continue;
            }

            var colon = line.IndexOf(':');
            if (colon <= 0)
            {
                return HttpRequest.Invalid(400, "Malformed header");
            }

            var name = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            headers[name] = headers.TryGetValue(name, out var existing) ? existing + ", " + value : value;
        }

        headers.TryGetValue("Origin", out var originHeader);
        if (headers.TryGetValue("Transfer-Encoding", out var transferEncoding)
            && transferEncoding.Contains("chunked", StringComparison.OrdinalIgnoreCase))
        {
            return HttpRequest.Invalid(411, "Length required (chunked request bodies are not supported)");
        }

        var contentLength = 0;
        if (headers.TryGetValue("Content-Length", out var contentLengthHeader))
        {
            if (!int.TryParse(contentLengthHeader, out contentLength) || contentLength < 0)
            {
                return HttpRequest.Invalid(400, "Invalid Content-Length");
            }

            if (contentLength > JobLimits.MaxBodyBytes)
            {
                return HttpRequest.Invalid(413, "Request body too large");
            }
        }

        if (contentLength > 0
            && headers.TryGetValue("Expect", out var expect)
            && expect.Contains("100-continue", StringComparison.OrdinalIgnoreCase))
        {
            var continueBytes = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
            await stream.WriteAsync(continueBytes, cancellationToken).ConfigureAwait(false);
        }

        var bodyStart = headerEnd + 4;
        var body = new byte[contentLength];
        var alreadyHave = Math.Max(0, Math.Min(contentLength, allBytes.Length - bodyStart));
        if (alreadyHave > 0)
        {
            Buffer.BlockCopy(allBytes, bodyStart, body, 0, alreadyHave);
        }

        var bodyRead = alreadyHave;
        while (bodyRead < contentLength)
        {
            var read = await stream.ReadAsync(body.AsMemory(bodyRead, contentLength - bodyRead), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
            {
                return HttpRequest.Invalid(400, "Incomplete request body");
            }

            bodyRead += read;
        }

        var (path, query) = SplitTarget(target);
        return new HttpRequest(method, path, query, headers, body, originHeader);
    }

    private static int IndexOfHeaderEnd(byte[] data, int length)
    {
        for (var i = 0; i + 3 < length; i++)
        {
            if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
            {
                return i;
            }
        }

        return -1;
    }

    private static bool IsAllowedHost(Dictionary<string, string> headers)
    {
        if (!headers.TryGetValue("Host", out var hostHeader) || string.IsNullOrWhiteSpace(hostHeader))
        {
            return true;
        }

        var host = hostHeader.Trim();
        if (host.Length == 0 || host.Contains('/') || host.Contains('\\') || host.Contains('@'))
        {
            return false;
        }

        return Uri.TryCreate($"http://{host}", UriKind.Absolute, out var uri)
            && uri.IsLoopback
            && string.IsNullOrEmpty(uri.UserInfo)
            && (uri.AbsolutePath.Length == 0 || uri.AbsolutePath == "/")
            && string.IsNullOrEmpty(uri.Query)
            && string.IsNullOrEmpty(uri.Fragment);
    }

    private static (string Path, string Query) SplitTarget(string target)
    {
        if (Uri.TryCreate(target, UriKind.Absolute, out var absolute)
            && (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps))
        {
            return (absolute.AbsolutePath, absolute.Query.TrimStart('?'));
        }

        var question = target.IndexOf('?');
        return question < 0
            ? (target, string.Empty)
            : (target[..question], target[(question + 1)..]);
    }

    private Response Route(HttpRequest request)
    {
        if (request.InvalidStatus is { } invalidStatus)
        {
            return Response.Json(invalidStatus, new ErrorResponse(request.InvalidMessage ?? "Bad request"));
        }

        // DNS rebinding defence: browsers send the requested hostname in Host. Only loopback
        // hostnames are accepted so a public page cannot reach the local server through a
        // rebound DNS name. Requests without Host (HTTP/1.0, local tools) are allowed.
        if (!IsAllowedHost(request.Headers))
        {
            return Response.Json(403, new ErrorResponse("Host not allowed"));
        }

        // Origin policy: loopback origins and configured origins are allowed; cross-origin browser
        // requests from anywhere else are rejected with 403. Requests without an Origin header
        // (curl, tests, local tools) are allowed.
        if (!string.IsNullOrEmpty(request.Origin) && !_settings.IsOriginAllowed(request.Origin))
        {
            return Response.Json(403, new ErrorResponse("Origin not allowed"));
        }

        if (request.Method == "OPTIONS")
        {
            return Response.Preflight();
        }

        var path = request.Path.Length > 1 ? request.Path.TrimEnd('/') : request.Path;

        if (request.Method == "GET")
        {
            return path switch
            {
                "/health" => Response.Json(200, BuildHealth()),
                "/status" => Response.Json(200, _engine.GetStatus()),
                "/result" => HandleResult(request.Query),
                "/lock" or "/dismantle" or "/equip" or "/tune" or "/upgrade" or "/dismantle-discarded" or "/minmax" => Response.Json(405, new ErrorResponse("Method not allowed")),
                _ => Response.Json(404, new ErrorResponse("Not found")),
            };
        }

        if (request.Method == "POST")
        {
            var isMinMax = path == "/minmax";
            if (!isMinMax && path is not ("/lock" or "/dismantle" or "/equip" or "/tune" or "/upgrade" or "/dismantle-discarded"))
            {
                return path is "/health" or "/status" or "/result"
                    ? Response.Json(405, new ErrorResponse("Method not allowed"))
                    : Response.Json(404, new ErrorResponse("Not found"));
            }

            if (!isMinMax && !_settings.Enabled)
            {
                return Response.Json(503, new ErrorResponse("Manager is paused"));
            }

            if (!isMinMax && _engine.IsBusy)
            {
                return Response.Json(409, new ErrorResponse("Manager is busy with another job"));
            }

            if (request.Body.Length == 0 || string.IsNullOrWhiteSpace(Encoding.UTF8.GetString(request.Body)))
            {
                return Response.Json(400, new ErrorResponse("Request body is required"));
            }

            if (isMinMax)
            {
                return HandleMinMax(request.Body);
            }

            return path switch
            {
                "/lock" => HandlePost(request.Body, body => _engine.AcceptLock(
                    Deserialize<LockRequest>(body))),
                "/dismantle" => HandlePost(request.Body, body => _engine.AcceptDismantle(
                    Deserialize<DismantleRequest>(body))),
                "/equip" => HandlePost(request.Body, body => _engine.AcceptEquip(
                    Deserialize<EquipRequest>(body))),
                "/tune" => HandlePost(request.Body, body => _engine.AcceptTune(
                    Deserialize<TuneRequest>(body))),
                "/upgrade" => HandlePost(request.Body, body => _engine.AcceptUpgrade(
                    Deserialize<UpgradeRequest>(body))),
                "/dismantle-discarded" => HandlePost(request.Body, body => _engine.AcceptDismantleDiscarded(
                    Deserialize<DismantleDiscardedRequest>(body))),
                _ => Response.Json(404, new ErrorResponse("Not found")),
            };
        }

        return Response.Json(405, new ErrorResponse("Method not allowed"));
    }

    private static T? Deserialize<T>(byte[] body)
    {
        return JsonSerializer.Deserialize<T>(body, JsonDefaults.Read);
    }

    private Response HandleMinMax(byte[] body)
    {
        MinMaxRequest? request;
        try
        {
            request = Deserialize<MinMaxRequest>(body);
        }
        catch (JsonException ex)
        {
            return Response.Json(400, new ErrorResponse($"Invalid JSON: {ex.Message}"));
        }
        catch (NotSupportedException ex)
        {
            return Response.Json(400, new ErrorResponse($"Invalid request: {ex.Message}"));
        }

        if (request?.Active is not { } active)
        {
            return Response.Json(400, new ErrorResponse("active is required"));
        }

        _engine.SetMinMaxHold(active);
        return Response.Json(200, new MinMaxStateResponse { Active = active });
    }

    private Response HandlePost(byte[] body, Func<byte[], JobAcceptResult> accept)
    {
        JobAcceptResult result;
        try
        {
            result = accept(body);
        }
        catch (JsonException ex)
        {
            return Response.Json(400, new ErrorResponse($"Invalid JSON: {ex.Message}"));
        }
        catch (NotSupportedException ex)
        {
            return Response.Json(400, new ErrorResponse($"Invalid request: {ex.Message}"));
        }

        if (result.Accepted && result.Job is not null)
        {
            return Response.Json(202, result.Job);
        }

        return Response.Json(result.StatusCode, new ErrorResponse(result.Error ?? "Request rejected"));
    }

    private Response HandleResult(string query)
    {
        string? jobId = null;
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=');
            var name = equals < 0 ? pair : pair[..equals];
            if (!string.Equals(name, "jobId", StringComparison.Ordinal))
            {
                continue;
            }

            var raw = equals < 0 ? string.Empty : pair[(equals + 1)..];
            jobId = Uri.UnescapeDataString(raw.Replace('+', ' '));
            break;
        }

        if (string.IsNullOrWhiteSpace(jobId))
        {
            return Response.Json(400, new ErrorResponse("Missing jobId"));
        }

        var result = _engine.GetResult(jobId);
        return result is null
            ? Response.Json(404, new ErrorResponse("Unknown job"))
            : Response.Json(200, result);
    }

    private HealthResponse BuildHealth()
    {
        var gameAlive = ProbeGameAlive();
        HealthCapabilities capabilities;
        try
        {
            capabilities = _capabilities is not null
                ? _capabilities(gameAlive)
                : CapabilityProbe.Evaluate(gameAlive, _settings.DryRun);
        }
        catch (Exception ex)
        {
            capabilities = new HealthCapabilities { DryRun = _settings.DryRun };
            foreach (var action in new[]
            {
                capabilities.Lock, capabilities.Dismantle, capabilities.Equip,
                capabilities.Tune, capabilities.Upgrade, capabilities.DismantleDiscarded,
            })
            {
                action.Supported = true;
                action.Reason = $"capability check failed: {ex.Message}";
            }
        }

        capabilities.DryRun = _settings.DryRun;
        return new HealthResponse
        {
            Status = "ok",
            Enabled = _settings.Enabled,
            Busy = _engine.IsBusy,
            GameAlive = gameAlive,
            Capabilities = capabilities,
        };
    }

    private bool ProbeGameAlive()
    {
        try
        {
            return _gameAlive();
        }
        catch
        {
            return false;
        }
    }

    private static async Task WriteResponseAsync(
        NetworkStream stream,
        Response response,
        string? origin,
        CancellationToken cancellationToken)
    {
        var body = response.Body is null
            ? Array.Empty<byte>()
            : JsonSerializer.SerializeToUtf8Bytes(response.Body, JsonDefaults.Wire);

        var builder = new StringBuilder();
        builder.Append("HTTP/1.1 ").Append(response.StatusCode).Append(' ').Append(ReasonPhrase(response.StatusCode)).Append("\r\n");
        if (response.Body is not null)
        {
            builder.Append("Content-Type: application/json; charset=utf-8\r\n");
        }

        builder.Append("Content-Length: ").Append(body.Length).Append("\r\n");
        builder.Append("Connection: close\r\n");
        if (!string.IsNullOrEmpty(origin))
        {
            builder.Append("Access-Control-Allow-Origin: ").Append(origin).Append("\r\n");
            builder.Append("Vary: Origin\r\n");
            builder.Append("Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n");
            builder.Append("Access-Control-Allow-Headers: Content-Type\r\n");
            builder.Append("Access-Control-Allow-Private-Network: true\r\n");
        }

        builder.Append("\r\n");
        var headerBytes = Encoding.ASCII.GetBytes(builder.ToString());
        await stream.WriteAsync(headerBytes, cancellationToken).ConfigureAwait(false);
        if (body.Length > 0)
        {
            await stream.WriteAsync(body, cancellationToken).ConfigureAwait(false);
        }

        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string ReasonPhrase(int statusCode) => statusCode switch
    {
        200 => "OK",
        202 => "Accepted",
        204 => "No Content",
        400 => "Bad Request",
        403 => "Forbidden",
        404 => "Not Found",
        405 => "Method Not Allowed",
        409 => "Conflict",
        411 => "Length Required",
        413 => "Payload Too Large",
        431 => "Request Header Fields Too Large",
        500 => "Internal Server Error",
        503 => "Service Unavailable",
        _ => "Response",
    };

    private void SafeLog(string message)
    {
        try
        {
            Log?.Invoke(message);
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        Stop();
    }

    private sealed record HttpRequest(
        string Method,
        string Path,
        string Query,
        Dictionary<string, string> Headers,
        byte[] Body,
        string? Origin,
        int? InvalidStatus = null,
        string? InvalidMessage = null)
    {
        public static HttpRequest Invalid(int status, string message) =>
            new("GET", "/", string.Empty, new Dictionary<string, string>(), Array.Empty<byte>(), null, status, message);
    }

    private sealed record Response(int StatusCode, object? Body)
    {
        public static Response Json(int statusCode, object body) => new(statusCode, body);
        public static Response Preflight() => new(204, null);
    }
}
