using System.Net.WebSockets;
using System.Text;

namespace ZZZManager.Core;

public enum ZodFeedStatus
{
    Disabled,
    Connecting,
    Connected,
}

/// <summary>
/// Minimal live feed client for the ZOD WebSocket of the packet-capture app
/// (<c>ws://127.0.0.1:23313/ws</c>). The capture app sends the whole inventory on connect and on
/// every change; a quiet feed is normal. The client reconnects every 5 seconds while enabled.
/// Context only — never used instead of on-screen verification.
/// </summary>
public sealed class ZodFeedClient : IDisposable
{
    private const int MaxSnapshotBytes = 32 * 1024 * 1024;

    private readonly Uri _uri;
    private readonly TimeSpan _reconnectDelay;
    private readonly object _gate = new();
    private CancellationTokenSource? _cancellation;
    private Task? _loop;
    private ZodFeedStatus _status = ZodFeedStatus.Disabled;
    private ZodInventoryContext _context = ZodInventoryContext.Empty;
    private string? _lastError;
    private bool _disposed;

    public ZodFeedClient(string url = "ws://127.0.0.1:23313/ws", TimeSpan? reconnectDelay = null)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed)
            || (parsed.Scheme != "ws" && parsed.Scheme != "wss"))
        {
            throw new ArgumentException($"Invalid ZOD feed URL: {url}", nameof(url));
        }

        _uri = parsed;
        _reconnectDelay = reconnectDelay ?? TimeSpan.FromSeconds(5);
    }

    /// <summary>Raised on the client's background thread when a new snapshot arrives.</summary>
    public event Action<ZodInventoryContext>? SnapshotReceived;

    /// <summary>Raised on the client's background thread when the connection state changes.</summary>
    public event Action<ZodFeedStatus>? StatusChanged;

    public event Action<string>? Log;

    public ZodFeedStatus Status
    {
        get
        {
            lock (_gate)
            {
                return _status;
            }
        }
    }

    public ZodInventoryContext Context
    {
        get
        {
            lock (_gate)
            {
                return _context;
            }
        }
    }

    public string? LastError
    {
        get
        {
            lock (_gate)
            {
                return _lastError;
            }
        }
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _loop is not null)
            {
                return;
            }

            _cancellation = new CancellationTokenSource();
            _status = ZodFeedStatus.Connecting;
            _lastError = null;
            _loop = Task.Run(() => RunAsync(_cancellation.Token));
        }

        SafeLog($"ZOD feed client connecting to {_uri}.");
        RaiseStatusChanged();
    }

    public void Stop()
    {
        CancellationTokenSource? cancellation;
        Task? loop;
        lock (_gate)
        {
            cancellation = _cancellation;
            loop = _loop;
            _cancellation = null;
            _loop = null;
            _status = ZodFeedStatus.Disabled;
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
            loop?.Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Shutdown only.
        }

        cancellation?.Dispose();
        SafeLog("ZOD feed client stopped.");
        RaiseStatusChanged();
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            using var socket = new ClientWebSocket();
            try
            {
                SetStatus(ZodFeedStatus.Connecting);
                await socket.ConnectAsync(_uri, cancellationToken).ConfigureAwait(false);
                SetStatus(ZodFeedStatus.Connected);
                SafeLog($"ZOD feed connected: {_uri}.");

                var buffer = new byte[64 * 1024];
                using var message = new MemoryStream();
                while (!cancellationToken.IsCancellationRequested
                    && socket.State == WebSocketState.Open)
                {
                    var result = await socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        break;
                    }

                    if (result.MessageType != WebSocketMessageType.Text)
                    {
                        continue;
                    }

                    if (message.Length + result.Count > MaxSnapshotBytes)
                    {
                        // Oversized or garbled message: drop it and wait for the next snapshot.
                        message.SetLength(0);
                        continue;
                    }

                    message.Write(buffer, 0, result.Count);
                    if (!result.EndOfMessage)
                    {
                        continue;
                    }

                    var json = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                    message.SetLength(0);
                    HandleMessage(json);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                lock (_gate)
                {
                    _lastError = $"{ex.GetType().Name}: {ex.Message}";
                }

                SafeLog($"ZOD feed: {_lastError}");
            }

            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            SetStatus(ZodFeedStatus.Connecting);
            try
            {
                await Task.Delay(_reconnectDelay, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void HandleMessage(string json)
    {
        var snapshot = ZodSnapshot.Parse(json);
        if (snapshot is null)
        {
            SafeLog("ZOD feed: ignored a message that is not a valid ZOD snapshot.");
            return;
        }

        var context = ZodInventoryContext.FromSnapshot(snapshot);
        lock (_gate)
        {
            _context = context;
            _lastError = null;
        }

        SafeLog($"ZOD feed snapshot: {context.Discs.Count} disc(s), {snapshot.Characters?.Count ?? 0} character(s).");
        try
        {
            SnapshotReceived?.Invoke(context);
        }
        catch
        {
            // Subscribers must never break the feed loop.
        }
    }

    private void SetStatus(ZodFeedStatus status)
    {
        lock (_gate)
        {
            if (_status == status)
            {
                return;
            }

            _status = status;
        }

        RaiseStatusChanged();
    }

    private void RaiseStatusChanged()
    {
        try
        {
            StatusChanged?.Invoke(Status);
        }
        catch
        {
        }
    }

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
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        Stop();
    }
}
