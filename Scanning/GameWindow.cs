using System.Diagnostics;
using System.Drawing;
using ZZZManager.Interop;

namespace ZZZManager.Scanning;

public sealed class GameWindow : IDisposable
{
    private readonly IntPtr _handle;
    private readonly CaptureSourceCoordinator _captureSource = new(new GdiCaptureSource());
    private Action? _inputGuard;
    private Rectangle _clientScreenRect;
    private float _coordinateScale = 1f;
    private Point _cursor;
    private long _wheelEpoch;
    private long _clickSequence;
    private bool _disposed;

    private GameWindow(IntPtr handle, ClientMetrics metrics)
    {
        _handle = handle;
        _clientScreenRect = metrics.ScreenRect;
        _coordinateScale = metrics.Scale;
        Dpi = NativeMethods.TryGetDpiForWindow(handle);
    }

    public Rectangle ClientScreenRect => _clientScreenRect;
    public int Dpi { get; }
    public float CoordinateScale => _coordinateScale;
    public string ActiveCaptureMode => _captureSource.Name;
    public string ActiveFrameBackend => _captureSource.FrameBackendName;
    internal long WheelEpoch => _wheelEpoch;
    internal LeftClickRecord? LastLeftClick { get; private set; }
    internal string LastCaptureDiagnostic => _captureSource.LastFrameDiagnostic;

    public static GameWindow Find(string processName)
    {
        NativeMethods.TryEnablePerMonitorDpiAwareness();

        var process = Process.GetProcesses()
            .FirstOrDefault(p =>
            {
                try
                {
                    return string.Equals(p.ProcessName, processName, StringComparison.OrdinalIgnoreCase)
                        && p.MainWindowHandle != IntPtr.Zero;
                }
                catch
                {
                    return false;
                }
            });

        if (process is null)
        {
            throw new InvalidOperationException($"Game window not found for process: {processName}");
        }

        using (process)
        {
            if (NativeMethods.RequiresElevationForProcess(process.Id))
            {
                throw new ScannerElevationRequiredException(
                    $"The game process {processName} runs with higher privileges than ZZZ Manager. Restart ZZZ Manager as administrator so screenshots and input can reach the game.");
            }

            return new GameWindow(process.MainWindowHandle, GetClientMetrics(process.MainWindowHandle));
        }
    }

    public bool BringToFront()
    {
        var ok = NativeMethods.ForceForegroundWindow(_handle);
        var metrics = GetClientMetrics(_handle);
        _clientScreenRect = metrics.ScreenRect;
        _coordinateScale = metrics.Scale;
        return ok;
    }

    public void ConfigureCaptureMode(CaptureMode mode, Action<string>? log = null)
    {
        _captureSource.ConfigureLog(log);
        if (mode == CaptureMode.Gdi)
        {
            SwitchCaptureSource(new GdiCaptureSource());
            log?.Invoke($"Capture backend active: gdi. captureFrameBackend={_captureSource.FrameBackendName}");
            return;
        }

        var requested = mode.ToString().ToLowerInvariant();
        try
        {
            SwitchCaptureSource(WgcWindowCaptureSource.Create(_handle));
            log?.Invoke($"Capture backend active: wgc. client={_clientScreenRect}, captureFrameBackend={_captureSource.FrameBackendName}");
            return;
        }
        catch (Exception ex)
        {
            log?.Invoke($"Capture backend fallback: requested={requested}, active=pending-dxgi, reason={ex.GetType().Name}: {ex.Message}");
        }

        try
        {
            var framePolicy = DxgiFrameBackendPolicy.Current;
            SwitchCaptureSource(DxgiDesktopCaptureSource.Create(_clientScreenRect));
            log?.Invoke($"Capture backend active: dxgi. client={_clientScreenRect}, dxgiFramePolicy={framePolicy.Name}, captureFrameBackend={_captureSource.FrameBackendName}");
        }
        catch (Exception ex)
        {
            var framePolicy = DxgiFrameBackendPolicy.Current;
            SwitchCaptureSource(new GdiCaptureSource());
            log?.Invoke($"Capture backend fallback: requested={requested}, active=gdi, dxgiFramePolicy={framePolicy.Name}, captureFrameBackend={_captureSource.FrameBackendName}, reason={ex.GetType().Name}: {ex.Message}");
        }
    }

    public void LeftClick(Point point, int durationMs = 0)
    {
        EnsureInputAllowed();
        _cursor = point;
        NativeMethods.SetCursorPos(point.X, point.Y);
        SendLeftClick(durationMs);
    }

    public void LeftClickCurrent(int durationMs = 0)
    {
        EnsureInputAllowed();
        SendLeftClick(durationMs);
    }

    private void SendLeftClick(int durationMs)
    {
        NativeMethods.mouse_event(NativeMethods.MouseEventLeftDown, 0, 0, 0, UIntPtr.Zero);
        if (durationMs > 0)
        {
            Thread.Sleep(durationMs);
        }

        NativeMethods.mouse_event(NativeMethods.MouseEventLeftUp, 0, 0, 0, UIntPtr.Zero);
        LastLeftClick = new LeftClickRecord(_cursor, _wheelEpoch, ++_clickSequence, Stopwatch.GetTimestamp());
    }

    public void MouseWheel(int delta)
    {
        EnsureInputAllowed();
        _wheelEpoch++;
        NativeMethods.mouse_event(NativeMethods.MouseEventWheel, 0, 0, delta, UIntPtr.Zero);
    }

    public void PressKey(char key, int holdMs = 40)
    {
        EnsureInputAllowed();
        var virtualKey = key switch
        {
            'T' or 't' => (byte)0x54,
            'R' or 'r' => (byte)0x52,
            'C' or 'c' => (byte)0x43,
            'B' or 'b' => (byte)0x42,
            _ => throw new ArgumentException($"No hardcoded key binding for '{key}'.", nameof(key)),
        };
        var scanCode = (byte)NativeMethods.MapVirtualKey(virtualKey, 0);
        NativeMethods.SendKeyPress(virtualKey, scanCode);
    }

    public void PressEscape()
    {
        EnsureInputAllowed();
        var virtualKey = (byte)0x1B;
        var scanCode = (byte)NativeMethods.MapVirtualKey(virtualKey, 0);
        NativeMethods.SendKeyPress(virtualKey, scanCode);
    }

    public void LeftDrag(Point start, Point end, int durationMs = 120)
    {
        EnsureInputAllowed();
        _wheelEpoch++;
        _cursor = start;
        NativeMethods.SetCursorPos(start.X, start.Y);
        NativeMethods.mouse_event(NativeMethods.MouseEventLeftDown, 0, 0, 0, UIntPtr.Zero);
        var steps = Math.Max(4, durationMs / 16);
        for (var i = 1; i <= steps; i++)
        {
            var x = start.X + (end.X - start.X) * i / steps;
            var y = start.Y + (end.Y - start.Y) * i / steps;
            _cursor = new Point(x, y);
            NativeMethods.SetCursorPos(x, y);
            Thread.Sleep(Math.Max(1, durationMs / steps));
        }

        NativeMethods.mouse_event(NativeMethods.MouseEventLeftUp, 0, 0, 0, UIntPtr.Zero);
    }

    public void MoveCursor(Point point)
    {
        _cursor = point;
        NativeMethods.SetCursorPos(point.X, point.Y);
    }

    public Bitmap Capture(Rectangle screenRect)
    {
        return _captureSource.Capture(screenRect);
    }

    internal CapturedFrame CaptureFrame(Rectangle screenRect)
    {
        return _captureSource.CaptureFrame(screenRect);
    }

    internal bool TryCapture(Rectangle screenRect, out Bitmap? image)
    {
        return _captureSource.TryCapture(screenRect, out image);
    }

    public Color GetPixel(Point point)
    {
        return _captureSource.GetPixel(point);
    }

    public Point ToScreenPoint(PointF normalized, bool clientToScreen = true)
    {
        return MapToScreenPoint(_clientScreenRect, normalized, Dpi, clientToScreen);
    }

    internal void ConfigureInputGuard(Action? inputGuard)
    {
        _inputGuard = inputGuard;
    }

    private void EnsureInputAllowed()
    {
        _inputGuard?.Invoke();
    }

    internal static Point MapToScreenPoint(
        Rectangle clientScreenRect,
        PointF normalized,
        int dpi,
        bool clientToScreen = true)
    {
        _ = dpi;
        var x = (int)Math.Round(normalized.X * clientScreenRect.Width);
        var y = (int)Math.Round(normalized.Y * clientScreenRect.Height);
        return clientToScreen ? new Point(clientScreenRect.X + x, clientScreenRect.Y + y) : new Point(x, y);
    }

    public Rectangle ToScreenRectangle(RectangleF normalized)
    {
        var x = (int)Math.Round(normalized.X * _clientScreenRect.Width);
        var y = (int)Math.Round(normalized.Y * _clientScreenRect.Height);
        var width = Math.Max(1, (int)Math.Round(normalized.Width * _clientScreenRect.Width));
        var height = Math.Max(1, (int)Math.Round(normalized.Height * _clientScreenRect.Height));
        return new Rectangle(_clientScreenRect.X + x, _clientScreenRect.Y + y, width, height);
    }

    public Size ToClientSize(SizeF normalized)
    {
        return new Size(
            Math.Max(1, (int)Math.Round(normalized.Width * _clientScreenRect.Width)),
            Math.Max(1, (int)Math.Round(normalized.Height * _clientScreenRect.Height)));
    }

    private static ClientMetrics GetClientMetrics(IntPtr handle)
    {
        if (!NativeMethods.GetClientRect(handle, out var nativeRect))
        {
            throw new InvalidOperationException("Cannot read the game client area.");
        }

        Rectangle client = nativeRect;
        var point = new NativePoint { X = client.X, Y = client.Y };
        if (!NativeMethods.ClientToScreen(handle, ref point))
        {
            throw new InvalidOperationException("Cannot convert game window coordinates to screen coordinates.");
        }

        var logicalClientScreen = new Rectangle(point.X, point.Y, client.Width, client.Height);
        // CopyFromScreen and SetCursorPos operate in the same coordinate space that
        // ClientToScreen returns for this process. Converting it again by DPI makes
        // high-DPI secondary monitors overshoot the lower rows.
        return new ClientMetrics(logicalClientScreen, 1f);
    }

    private void SwitchCaptureSource(IWindowCaptureSource captureSource)
    {
        _captureSource.Replace(captureSource);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _captureSource.Dispose();
    }

    private readonly record struct ClientMetrics(Rectangle ScreenRect, float Scale);
}

public sealed class ScannerElevationRequiredException : InvalidOperationException, IScannerFailureException
{
    public ScannerElevationRequiredException(string message)
        : base(message)
    {
    }

    public string Code => "elevation_required";
    public string Title => "Administrator privileges required";
    public string Remedy => "Restart ZZZ Manager as administrator; Windows will show a UAC prompt once.";
    public bool Retryable => true;
    public IReadOnlyDictionary<string, object?> DiagnosticDetails { get; } =
        new Dictionary<string, object?>();
}
