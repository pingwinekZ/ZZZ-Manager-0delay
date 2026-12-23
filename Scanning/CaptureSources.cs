using System.Buffers;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;
using ZZZManager.Interop;
using static Vortice.Direct3D11.D3D11;
using static Vortice.DXGI.DXGI;

namespace ZZZManager.Scanning;

internal interface IWindowCaptureSource : IDisposable
{
    string Name { get; }
    string FrameBackendName { get; }
    string LastFrameDiagnostic => "na";
    CapturedFrame CaptureFrame(Rectangle screenRect);
    Bitmap Capture(Rectangle screenRect);
    Color GetPixel(Point point);
}

internal readonly record struct DxgiFrameBackendPolicy(bool UseRawFrames, string Name)
{
    public static DxgiFrameBackendPolicy Resolve(string? configuredValue)
    {
        if (string.Equals(configuredValue, "0", StringComparison.OrdinalIgnoreCase))
        {
            return new DxgiFrameBackendPolicy(false, "forced-bitmap");
        }

        if (string.Equals(configuredValue, "1", StringComparison.OrdinalIgnoreCase))
        {
            return new DxgiFrameBackendPolicy(true, "forced-raw");
        }

        return new DxgiFrameBackendPolicy(true, "default-raw");
    }

    public static DxgiFrameBackendPolicy Current =>
        Resolve(Environment.GetEnvironmentVariable("ZZZ_MANAGER_DXGI_RAW"));
}

internal sealed class CaptureSourceCoordinator : IDisposable
{
    private readonly object _sync = new();
    private readonly Func<IWindowCaptureSource> _fallbackFactory;
    private IWindowCaptureSource _source;
    private Action<string>? _log;
    private int _foregroundWaiters;
    private bool _disposed;

    public CaptureSourceCoordinator(
        IWindowCaptureSource source,
        Func<IWindowCaptureSource>? fallbackFactory = null)
    {
        _source = source;
        _fallbackFactory = fallbackFactory ?? (static () => new GdiCaptureSource());
    }

    public string Name
    {
        get
        {
            lock (_sync)
            {
                return _source.Name;
            }
        }
    }

    public string FrameBackendName
    {
        get
        {
            lock (_sync)
            {
                return _source.FrameBackendName;
            }
        }
    }

    public string LastFrameDiagnostic
    {
        get
        {
            lock (_sync)
            {
                return _source.LastFrameDiagnostic;
            }
        }
    }

    public void ConfigureLog(Action<string>? log)
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            _log = log;
        }
    }

    public void Replace(IWindowCaptureSource source)
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            ReplaceCore(source);
        }
    }

    public Bitmap Capture(Rectangle screenRect) =>
        Execute("Capture", source => source.Capture(screenRect));

    public CapturedFrame CaptureFrame(Rectangle screenRect) =>
        Execute("CaptureFrame", source => source.CaptureFrame(screenRect));

    public Color GetPixel(Point point) =>
        Execute("GetPixel", source => source.GetPixel(point));

    public bool TryCapture(Rectangle screenRect, out Bitmap? image)
    {
        image = null;
        if (Volatile.Read(ref _foregroundWaiters) != 0)
        {
            return false;
        }

        if (!Monitor.TryEnter(_sync))
        {
            return false;
        }

        try
        {
            if (Volatile.Read(ref _foregroundWaiters) != 0)
            {
                return false;
            }

            image = ExecuteCore("Capture", source => source.Capture(screenRect));
            return true;
        }
        finally
        {
            Monitor.Exit(_sync);
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _source.Dispose();
        }
    }

    private T Execute<T>(string operation, Func<IWindowCaptureSource, T> action)
    {
        Interlocked.Increment(ref _foregroundWaiters);
        Monitor.Enter(_sync);
        Interlocked.Decrement(ref _foregroundWaiters);
        try
        {
            return ExecuteCore(operation, action);
        }
        finally
        {
            Monitor.Exit(_sync);
        }
    }

    private T ExecuteCore<T>(string operation, Func<IWindowCaptureSource, T> action)
    {
        ThrowIfDisposed();
        try
        {
            return action(_source);
        }
        catch (Exception ex) when (_source is not GdiCaptureSource)
        {
            var activeName = _source.Name;
            ReplaceCore(_fallbackFactory());
            var frameDetail = operation == "CaptureFrame"
                ? $", captureFrameBackend={_source.FrameBackendName}"
                : string.Empty;
            _log?.Invoke($"Capture backend fallback during {operation}: active={activeName}, fallback={_source.Name}{frameDetail}, reason={ex.GetType().Name}: {ex.Message}");
            return action(_source);
        }
    }

    private void ReplaceCore(IWindowCaptureSource source)
    {
        var previous = _source;
        _source = source;
        previous.Dispose();
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}

internal abstract class CapturedFrame : IDisposable
{
    public abstract int Width { get; }
    public abstract int Height { get; }
    public abstract string BackendName { get; }
    public Size Size => new(Width, Height);
    public abstract Color GetPixel(int x, int y);
    public abstract Bitmap ToBitmap();
    public abstract void Dispose();
}

internal sealed class GdiCaptureSource : IWindowCaptureSource
{
    public string Name => "gdi";
    public string FrameBackendName => "bitmap-fallback";

    public CapturedFrame CaptureFrame(Rectangle screenRect)
    {
        return new BitmapCapturedFrame(Capture(screenRect), FrameBackendName);
    }

    public Bitmap Capture(Rectangle screenRect)
    {
        var image = new Bitmap(screenRect.Width, screenRect.Height);
        using var graphics = Graphics.FromImage(image);
        graphics.CopyFromScreen(screenRect.Location, Point.Empty, screenRect.Size);
        return image;
    }

    public Color GetPixel(Point point)
    {
        using var image = new Bitmap(1, 1);
        using var graphics = Graphics.FromImage(image);
        graphics.CopyFromScreen(point, Point.Empty, image.Size);
        return image.GetPixel(0, 0);
    }

    public void Dispose()
    {
    }
}

internal sealed class DxgiDesktopCaptureSource : IWindowCaptureSource
{
    private readonly IDXGIFactory1 _factory;
    private readonly IDXGIAdapter1 _adapter;
    private readonly IDXGIOutput _output;
    private readonly IDXGIOutput1 _output1;
    private IDXGIOutputDuplication _duplication;
    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly Rectangle _desktopBounds;
    private ID3D11Texture2D? _stagingTexture;
    private Size _stagingSize;
    private bool _needsDuplicationReset;
    private bool _disposed;
    private string _lastFrameDiagnostic = "na";

    private DxgiDesktopCaptureSource(
        IDXGIFactory1 factory,
        IDXGIAdapter1 adapter,
        IDXGIOutput output,
        IDXGIOutput1 output1,
        IDXGIOutputDuplication duplication,
        ID3D11Device device,
        ID3D11DeviceContext context,
        Rectangle desktopBounds)
    {
        _factory = factory;
        _adapter = adapter;
        _output = output;
        _output1 = output1;
        _duplication = duplication;
        _device = device;
        _context = context;
        _desktopBounds = desktopBounds;
    }

    public string Name => "dxgi";
    public string FrameBackendName => FramePolicy.UseRawFrames ? "dxgi-raw" : "bitmap-fallback";
    public string LastFrameDiagnostic => _lastFrameDiagnostic;

    private static DxgiFrameBackendPolicy FramePolicy => DxgiFrameBackendPolicy.Current;

    public static DxgiDesktopCaptureSource Create(Rectangle clientScreenRect)
    {
        var factory = CreateDXGIFactory1<IDXGIFactory1>();
        IDXGIAdapter1? selectedAdapter = null;
        IDXGIOutput? selectedOutput = null;
        Rectangle selectedBounds = Rectangle.Empty;
        var selectedArea = 0;

        for (var adapterIndex = 0u; factory.EnumAdapters1(adapterIndex, out var adapter).Success; adapterIndex++)
        {
            try
            {
                for (var outputIndex = 0u; adapter.EnumOutputs(outputIndex, out var output).Success; outputIndex++)
                {
                    var desc = output.Description;
                    var bounds = Rectangle.FromLTRB(
                        desc.DesktopCoordinates.Left,
                        desc.DesktopCoordinates.Top,
                        desc.DesktopCoordinates.Right,
                        desc.DesktopCoordinates.Bottom);
                    var area = IntersectionArea(bounds, clientScreenRect);
                    if (area <= selectedArea)
                    {
                        output.Dispose();
                        continue;
                    }

                    selectedOutput?.Dispose();
                    if (selectedAdapter is not null && !ReferenceEquals(selectedAdapter, adapter))
                    {
                        selectedAdapter.Dispose();
                    }

                    selectedAdapter = adapter;
                    selectedOutput = output;
                    selectedBounds = bounds;
                    selectedArea = area;
                }
            }
            finally
            {
                if (!ReferenceEquals(adapter, selectedAdapter))
                {
                    adapter?.Dispose();
                }
            }
        }

        if (selectedAdapter is null || selectedOutput is null || selectedArea <= 0)
        {
            selectedAdapter?.Dispose();
            selectedOutput?.Dispose();
            factory.Dispose();
            throw new InvalidOperationException($"DXGI initialization failed: no display covers the game client area {clientScreenRect}.");
        }

        ID3D11Device? device = null;
        ID3D11DeviceContext? context = null;
        IDXGIOutput1? output1 = null;
        IDXGIOutputDuplication? duplication = null;
        try
        {
            var result = D3D11CreateDevice(
                selectedAdapter,
                DriverType.Unknown,
                DeviceCreationFlags.BgraSupport,
                [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0],
                out device,
                out _,
                out context);
            result.CheckError();
            output1 = selectedOutput.QueryInterface<IDXGIOutput1>();
            duplication = output1.DuplicateOutput(device);
            return new DxgiDesktopCaptureSource(factory, selectedAdapter, selectedOutput, output1, duplication, device, context, selectedBounds);
        }
        catch
        {
            duplication?.Dispose();
            output1?.Dispose();
            context?.Dispose();
            device?.Dispose();
            selectedOutput.Dispose();
            selectedAdapter.Dispose();
            factory.Dispose();
            throw;
        }
    }

    public Bitmap Capture(Rectangle screenRect)
    {
        return CaptureBitmap(screenRect);
    }

    public CapturedFrame CaptureFrame(Rectangle screenRect)
    {
        return FramePolicy.UseRawFrames
            ? CaptureRawFrame(screenRect)
            : new BitmapCapturedFrame(CaptureBitmap(screenRect), FrameBackendName);
    }

    private Bitmap CaptureBitmap(Rectangle screenRect)
    {
        return CaptureFromDesktop(screenRect, CopyTextureToBitmap);
    }

    private CapturedFrame CaptureRawFrame(Rectangle screenRect)
    {
        return CaptureFromDesktop(screenRect, CopyTextureToFrame);
    }

    private T CaptureFromDesktop<T>(Rectangle screenRect, Func<ID3D11Texture2D, Size, T> copy)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(DxgiDesktopCaptureSource));
        }

        var localRect = Rectangle.FromLTRB(
            screenRect.Left - _desktopBounds.Left,
            screenRect.Top - _desktopBounds.Top,
            screenRect.Right - _desktopBounds.Left,
            screenRect.Bottom - _desktopBounds.Top);
        if (localRect.Left < 0 || localRect.Top < 0 || localRect.Right > _desktopBounds.Width || localRect.Bottom > _desktopBounds.Height)
        {
            throw new InvalidOperationException($"DXGI capture rectangle {screenRect} is outside the current display bounds {_desktopBounds}.");
        }

        IDXGIResource? resource = null;
        var frameAcquired = false;
        try
        {
            if (_needsDuplicationReset)
            {
                ResetDuplication();
            }

            var result = _duplication.AcquireNextFrame(80, out var frameInfo, out resource);
            if (result == Vortice.DXGI.ResultCode.InvalidCall)
            {
                ResetDuplication();
                result = _duplication.AcquireNextFrame(80, out frameInfo, out resource);
            }

            if (result == Vortice.DXGI.ResultCode.WaitTimeout)
            {
                throw new TimeoutException("DXGI AcquireNextFrame timed out.");
            }

            result.CheckError();
            if (resource is null)
            {
                throw new InvalidOperationException("DXGI AcquireNextFrame did not return a desktop resource.");
            }

            frameAcquired = true;
            _lastFrameDiagnostic = $"dxgiPresent={frameInfo.LastPresentTime};dxgiAccumulated={frameInfo.AccumulatedFrames}";
            using var texture = resource.QueryInterface<ID3D11Texture2D>();
            var staging = EnsureStagingTexture(screenRect.Size);
            var sourceBox = new Vortice.Mathematics.Box(localRect.Left, localRect.Top, 0, localRect.Right, localRect.Bottom, 1);
            _context.CopySubresourceRegion(staging, 0, 0, 0, 0, texture, 0, sourceBox);
            return copy(staging, screenRect.Size);
        }
        catch (SharpGenException ex) when (ex.ResultCode == Vortice.DXGI.ResultCode.WaitTimeout)
        {
            throw new TimeoutException("DXGI AcquireNextFrame timed out.", ex);
        }
        finally
        {
            if (frameAcquired)
            {
                try
                {
                    _duplication.ReleaseFrame().CheckError();
                }
                catch
                {
                    // A release failure should not invalidate an already copied frame.
                    // The next capture rebuilds the duplication session before acquiring.
                    _needsDuplicationReset = true;
                }
            }

            resource?.Dispose();
        }
    }

    public Color GetPixel(Point point)
    {
        using var image = new Bitmap(1, 1);
        using var graphics = Graphics.FromImage(image);
        graphics.CopyFromScreen(point, Point.Empty, image.Size);
        return image.GetPixel(0, 0);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        SafeDispose(_stagingTexture);
        SafeDispose(_duplication);
        SafeDispose(_output1);
        SafeDispose(_output);
        SafeDispose(_context);
        SafeDispose(_device);
        SafeDispose(_adapter);
        SafeDispose(_factory);
    }

    private static void SafeDispose(IDisposable? disposable)
    {
        try
        {
            disposable?.Dispose();
        }
        catch
        {
        }
    }

    private void ResetDuplication()
    {
        SafeDispose(_duplication);

        _duplication = _output1.DuplicateOutput(_device);
        _needsDuplicationReset = false;
    }

    private ID3D11Texture2D EnsureStagingTexture(Size size)
    {
        if (_stagingTexture is not null && _stagingSize == size)
        {
            return _stagingTexture;
        }

        _stagingTexture?.Dispose();
        _stagingSize = size;
        _stagingTexture = _device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)size.Width,
            Height = (uint)size.Height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
            MiscFlags = ResourceOptionFlags.None
        });
        return _stagingTexture;
    }

    private CapturedFrame CopyTextureToFrame(ID3D11Texture2D texture, Size size)
    {
        var mapped = _context.Map(texture, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            var rowBytes = checked(size.Width * 4);
            var byteLength = checked(rowBytes * size.Height);
            var buffer = ArrayPool<byte>.Shared.Rent(byteLength);
            for (var y = 0; y < size.Height; y++)
            {
                Marshal.Copy(IntPtr.Add(mapped.DataPointer, checked((int)(y * mapped.RowPitch))), buffer, y * rowBytes, rowBytes);
            }

            return new BgraCapturedFrame(size.Width, size.Height, rowBytes, buffer, byteLength, FrameBackendName);
        }
        finally
        {
            try
            {
                _context.Unmap(texture, 0);
            }
            catch
            {
                // Cleanup failures are handled by the next capture attempt or GDI fallback.
            }
        }
    }

    private Bitmap CopyTextureToBitmap(ID3D11Texture2D texture, Size size)
    {
        var mapped = _context.Map(texture, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            var bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
            var bounds = new Rectangle(0, 0, size.Width, size.Height);
            var data = bitmap.LockBits(bounds, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                var rowBytes = size.Width * 4;
                var buffer = new byte[rowBytes];
                for (var y = 0; y < size.Height; y++)
                {
                    Marshal.Copy(IntPtr.Add(mapped.DataPointer, checked((int)(y * mapped.RowPitch))), buffer, 0, rowBytes);
                    Marshal.Copy(buffer, 0, IntPtr.Add(data.Scan0, y * data.Stride), rowBytes);
                }
            }
            finally
            {
                bitmap.UnlockBits(data);
            }

            return bitmap;
        }
        finally
        {
            try
            {
                _context.Unmap(texture, 0);
            }
            catch
            {
                // Cleanup failures are handled by the next capture attempt or GDI fallback.
            }
        }
    }

    private static int IntersectionArea(Rectangle a, Rectangle b)
    {
        var left = Math.Max(a.Left, b.Left);
        var top = Math.Max(a.Top, b.Top);
        var right = Math.Min(a.Right, b.Right);
        var bottom = Math.Min(a.Bottom, b.Bottom);
        return Math.Max(0, right - left) * Math.Max(0, bottom - top);
    }

}

internal sealed partial class WgcWindowCaptureSource : IWindowCaptureSource
{
    private static readonly Guid GraphicsCaptureItemIid = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid Texture2DIid = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");
    private static readonly Guid InteropGuid = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    private static readonly Guid DxgiInterfaceAccessIid = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");

    [GeneratedComInterface]
    [Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
    internal partial interface IGraphicsCaptureItemInterop
    {
        [PreserveSig]
        int CreateForWindow(IntPtr window, in Guid iid, out IntPtr result);

        [PreserveSig]
        int CreateForMonitor(IntPtr monitor, in Guid iid, out IntPtr result);
    }

    [GeneratedComInterface]
    [Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1")]
    internal partial interface IDirect3DDxgiInterfaceAccess
    {
        [PreserveSig]
        int GetInterface(in Guid iid, out IntPtr result);
    }

    [DllImport("d3d11.dll", EntryPoint = "CreateDirect3D11DeviceFromDXGIDevice", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    private readonly IntPtr _hwnd;
    private readonly object _sync = new();
    private readonly object _frameLock = new();
    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly IDirect3DDevice _winrtDevice;
    private readonly AutoResetEvent _frameArrived = new(false);
    private GraphicsCaptureItem? _item;
    private Direct3D11CaptureFramePool? _framePool;
    private Direct3D11CaptureFrame? _pendingFrame;
    private GraphicsCaptureSession? _session;
    private ID3D11Texture2D? _staging;
    private Size _stagingSize;
    private Format _stagingFormat;
    private Point _contentOffset;
    private Point _clientOrigin;
    private Size _clientSize;
    private Size _itemSize;
    private bool _hasFrame;
    private volatile bool _itemClosed;
    private bool _disposed;
    private string _lastFrameDiagnostic = "na";

    private WgcWindowCaptureSource(IntPtr hwnd, ID3D11Device device, ID3D11DeviceContext context, IDirect3DDevice winrtDevice)
    {
        _hwnd = hwnd;
        _device = device;
        _context = context;
        _winrtDevice = winrtDevice;
    }

    public string Name => "wgc";
    public string FrameBackendName => "wgc-raw";
    public string LastFrameDiagnostic => _lastFrameDiagnostic;

    public static WgcWindowCaptureSource Create(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            throw new ArgumentException("Game window handle is empty.", nameof(hwnd));
        }

        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362) || !GraphicsCaptureSession.IsSupported())
        {
            throw new NotSupportedException("Windows Graphics Capture is not supported on this system.");
        }

        ID3D11Device? device = null;
        ID3D11DeviceContext? context = null;
        IDirect3DDevice? winrtDevice = null;
        try
        {
            var result = D3D11CreateDevice(
                null,
                DriverType.Hardware,
                DeviceCreationFlags.BgraSupport,
                [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0],
                out device,
                out _,
                out context);
            result.CheckError();

            using (var dxgiDevice = device.QueryInterface<IDXGIDevice>())
            {
                var hr = CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.NativePointer, out var devicePointer);
                if (hr != 0 || devicePointer == IntPtr.Zero)
                {
                    throw new InvalidOperationException($"CreateDirect3D11DeviceFromDXGIDevice failed: 0x{hr:X8}");
                }

                try
                {
                    winrtDevice = MarshalInterface<IDirect3DDevice>.FromAbi(devicePointer);
                }
                finally
                {
                    Marshal.Release(devicePointer);
                }
            }

            var source = new WgcWindowCaptureSource(hwnd, device, context, winrtDevice);
            device = null;
            context = null;
            winrtDevice = null;
            source.StartSession();
            return source;
        }
        catch
        {
            winrtDevice?.Dispose();
            context?.Dispose();
            device?.Dispose();
            throw;
        }
    }

    public Bitmap Capture(Rectangle screenRect)
    {
        lock (_sync)
        {
            var rect = PrepareFrameLocked(screenRect);
            var mapped = _context.Map(_staging!, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                var bitmap = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
                var data = bitmap.LockBits(new Rectangle(0, 0, rect.Width, rect.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try
                {
                    var rowBytes = checked(rect.Width * 4);
                    var buffer = new byte[rowBytes];
                    for (var y = 0; y < rect.Height; y++)
                    {
                        var source = IntPtr.Add(mapped.DataPointer, checked((int)((rect.Top + y) * mapped.RowPitch) + (rect.Left * 4)));
                        Marshal.Copy(source, buffer, 0, rowBytes);
                        Marshal.Copy(buffer, 0, IntPtr.Add(data.Scan0, y * data.Stride), rowBytes);
                    }
                }
                finally
                {
                    bitmap.UnlockBits(data);
                }

                return bitmap;
            }
            finally
            {
                _context.Unmap(_staging!, 0);
            }
        }
    }

    public CapturedFrame CaptureFrame(Rectangle screenRect)
    {
        lock (_sync)
        {
            var rect = PrepareFrameLocked(screenRect);
            var mapped = _context.Map(_staging!, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                var rowBytes = checked(rect.Width * 4);
                var byteLength = checked(rowBytes * rect.Height);
                var buffer = ArrayPool<byte>.Shared.Rent(byteLength);
                for (var y = 0; y < rect.Height; y++)
                {
                    var source = IntPtr.Add(mapped.DataPointer, checked((int)((rect.Top + y) * mapped.RowPitch) + (rect.Left * 4)));
                    Marshal.Copy(source, buffer, y * rowBytes, rowBytes);
                }

                return new BgraCapturedFrame(rect.Width, rect.Height, rowBytes, buffer, byteLength, FrameBackendName);
            }
            finally
            {
                _context.Unmap(_staging!, 0);
            }
        }
    }

    public Color GetPixel(Point point)
    {
        using var bitmap = Capture(new Rectangle(point.X, point.Y, 1, 1));
        return bitmap.GetPixel(0, 0);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CloseSessionCore();
            _staging?.Dispose();
            _staging = null;
            _frameArrived.Dispose();
            _context.Dispose();
            _device.Dispose();
        }
    }

    private void StartSession()
    {
        lock (_sync)
        {
            StartSessionCore();
        }
    }

    private void StartSessionCore()
    {
        CloseSessionCore();
        if (!NativeMethods.GetClientRect(_hwnd, out var clientRect))
        {
            throw new InvalidOperationException("Cannot read the game client area for window capture.");
        }

        Rectangle client = clientRect;
        var item = CreateItemForWindow(_hwnd);
        try
        {
            var itemSize = new Size(item.Size.Width, item.Size.Height);
            if (itemSize.Width <= 0 || itemSize.Height <= 0)
            {
                throw new InvalidOperationException("Windows Graphics Capture reports an empty window size.");
            }

            var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                _winrtDevice,
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                2,
                item.Size);
            Volatile.Write(ref _framePool, pool);
            pool.FrameArrived += OnFrameArrived;
            var session = pool.CreateCaptureSession(item);
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            {
                session.IsCursorCaptureEnabled = false;
            }

            TryDisableBorder(session);
            item.Closed += OnItemClosed;
            session.StartCapture();
            var clientOrigin = ClientOrigin(_hwnd);
            _item = item;
            _session = session;
            _itemClosed = false;
            _itemSize = itemSize;
            _clientSize = client.Size;
            _clientOrigin = clientOrigin;
            _contentOffset = ResolveContentOffset(_hwnd, clientOrigin, itemSize);
            _hasFrame = false;
        }
        catch
        {
            throw;
        }
    }

    private void CloseSessionCore()
    {
        _itemClosed = true;
        if (_session is not null)
        {
            try
            {
                _session.Dispose();
            }
            catch
            {
            }

            _session = null;
        }

        var framePool = Interlocked.Exchange(ref _framePool, null);
        if (framePool is not null)
        {
            try
            {
                framePool.FrameArrived -= OnFrameArrived;
                framePool.Dispose();
            }
            catch
            {
            }
        }

        Direct3D11CaptureFrame? pending;
        lock (_frameLock)
        {
            pending = _pendingFrame;
            _pendingFrame = null;
        }

        pending?.Dispose();
        try
        {
            _frameArrived.Reset();
        }
        catch (ObjectDisposedException)
        {
        }

        if (_item is not null)
        {
            try
            {
                _item.Closed -= OnItemClosed;
            }
            catch
            {
            }

            _item = null;
        }

        _hasFrame = false;
    }

    private void EnsureSessionLocked()
    {
        if (_session is null || _itemClosed || _item is null || _framePool is null)
        {
            StartSessionCore();
            return;
        }

        if (!NativeMethods.GetClientRect(_hwnd, out var clientRect))
        {
            StartSessionCore();
            return;
        }

        Rectangle client = clientRect;
        Size itemSize;
        try
        {
            itemSize = new Size(_item.Size.Width, _item.Size.Height);
        }
        catch
        {
            StartSessionCore();
            return;
        }

        if (client.Size != _clientSize || itemSize != _itemSize)
        {
            StartSessionCore();
        }
    }

    private Rectangle PrepareFrameLocked(Rectangle screenRect)
    {
        ThrowIfDisposedLocked();
        EnsureSessionLocked();
        RefreshFrameLocked(500);
        if (!_hasFrame || _staging is null)
        {
            throw new TimeoutException("Windows Graphics Capture did not deliver a frame in time.");
        }

        var origin = _clientOrigin;
        var x = screenRect.X - origin.X + _contentOffset.X;
        var y = screenRect.Y - origin.Y + _contentOffset.Y;
        if (screenRect.Width <= 0 || screenRect.Height <= 0 || x < 0 || y < 0 || x + screenRect.Width > _stagingSize.Width || y + screenRect.Height > _stagingSize.Height)
        {
            throw new InvalidOperationException($"Window capture rectangle {screenRect} is outside the captured window content {_stagingSize}.");
        }

        return new Rectangle(x, y, screenRect.Width, screenRect.Height);
    }

    private void RefreshFrameLocked(int waitMs)
    {
        var pending = TakePendingFrame();
        if (pending is null && !_hasFrame)
        {
            _frameArrived.WaitOne(waitMs);
            pending = TakePendingFrame();
        }

        if (pending is null)
        {
            return;
        }

        using (pending)
        {
            using var texture = GetTexture(pending.Surface);
            var size = new Size((int)texture.Description.Width, (int)texture.Description.Height);
            EnsureStagingLocked(size, texture.Description.Format);
            _context.CopyResource(_staging!, texture);
            _hasFrame = true;
            _lastFrameDiagnostic = $"wgcFrame={size.Width}x{size.Height}";
        }
    }

    private Direct3D11CaptureFrame? TakePendingFrame()
    {
        lock (_frameLock)
        {
            var frame = _pendingFrame;
            _pendingFrame = null;
            return frame;
        }
    }

    private void EnsureStagingLocked(Size size, Format format)
    {
        if (_staging is not null && _stagingSize == size && _stagingFormat == format)
        {
            return;
        }

        _staging?.Dispose();
        _stagingSize = size;
        _stagingFormat = format;
        _staging = _device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)size.Width,
            Height = (uint)size.Height,
            MipLevels = 1,
            ArraySize = 1,
            Format = format,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
            MiscFlags = ResourceOptionFlags.None
        });
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        try
        {
            // Keep draining the pool so it never stalls with old frames between captures.
            Direct3D11CaptureFrame? newest = null;
            while (true)
            {
                var frame = sender.TryGetNextFrame();
                if (frame is null)
                {
                    break;
                }

                newest?.Dispose();
                newest = frame;
            }

            if (newest is null)
            {
                return;
            }

            Direct3D11CaptureFrame? previous;
            lock (_frameLock)
            {
                if (_disposed || !ReferenceEquals(sender, Volatile.Read(ref _framePool)))
                {
                    newest.Dispose();
                    return;
                }

                previous = _pendingFrame;
                _pendingFrame = newest;
            }

            previous?.Dispose();
            _frameArrived.Set();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception)
        {
            // The capture session may be closing while a frame callback is in flight.
        }
    }

    private void OnItemClosed(GraphicsCaptureItem sender, object args)
    {
        _itemClosed = true;
    }

    private void ThrowIfDisposedLocked()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(WgcWindowCaptureSource));
        }
    }

    private static unsafe GraphicsCaptureItem CreateItemForWindow(IntPtr hwnd)
    {
        using var factory = ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem");
        var interopGuid = InteropGuid;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(factory.ThisPtr, in interopGuid, out var interopPointer));
        var itemPointer = IntPtr.Zero;
        try
        {
            var interop = ComInterfaceMarshaller<IGraphicsCaptureItemInterop>.ConvertToManaged((void*)interopPointer)!;
            var iid = GraphicsCaptureItemIid;
            var hr = interop.CreateForWindow(hwnd, in iid, out itemPointer);
            if (hr < 0)
            {
                throw new COMException($"GraphicsCaptureItem.CreateForWindow failed for the game window: 0x{hr:X8}", hr);
            }

            if (itemPointer == IntPtr.Zero)
            {
                throw new InvalidOperationException("GraphicsCaptureItem.CreateForWindow returned no item.");
            }

            return MarshalInterface<GraphicsCaptureItem>.FromAbi(itemPointer);
        }
        finally
        {
            if (itemPointer != IntPtr.Zero)
            {
                Marshal.Release(itemPointer);
            }

            if (interopPointer != IntPtr.Zero)
            {
                Marshal.Release(interopPointer);
            }
        }
    }

    private static unsafe ID3D11Texture2D GetTexture(IDirect3DSurface surface)
    {
        var surfacePointer = ((IWinRTObject)surface).NativeObject.ThisPtr;
        var accessGuid = DxgiInterfaceAccessIid;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(surfacePointer, in accessGuid, out var accessPointer));
        try
        {
            var access = ComInterfaceMarshaller<IDirect3DDxgiInterfaceAccess>.ConvertToManaged((void*)accessPointer)!;
            var iid = Texture2DIid;
            Marshal.ThrowExceptionForHR(access.GetInterface(in iid, out var texturePointer));
            if (texturePointer == IntPtr.Zero)
            {
                throw new InvalidOperationException("Windows Graphics Capture returned no texture.");
            }

            return new ID3D11Texture2D(texturePointer);
        }
        finally
        {
            Marshal.Release(accessPointer);
        }
    }

    private static void TryDisableBorder(GraphicsCaptureSession session)
    {
        try
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            {
                session.IsBorderRequired = false;
            }
        }
        catch
        {
            // Unpackaged apps may not get borderless capture; the thin capture border is cosmetic.
        }
    }

    private static Point ResolveContentOffset(IntPtr hwnd, Point clientOrigin, Size frameSize)
    {
        var windowRect = NativeMethods.TryGetWindowRect(hwnd);
        if (windowRect is Rectangle window && window.Size == frameSize)
        {
            return new Point(clientOrigin.X - window.X, clientOrigin.Y - window.Y);
        }

        var extended = NativeMethods.TryGetExtendedFrameBounds(hwnd);
        if (extended is Rectangle bounds && bounds.Size == frameSize)
        {
            return new Point(clientOrigin.X - bounds.X, clientOrigin.Y - bounds.Y);
        }

        // Frame size matches the client area.
        return Point.Empty;
    }

    private static Point ClientOrigin(IntPtr hwnd)
    {
        var point = new NativePoint { X = 0, Y = 0 };
        if (!NativeMethods.ClientToScreen(hwnd, ref point))
        {
            throw new InvalidOperationException("Cannot convert the game client origin to screen coordinates.");
        }

        return new Point(point.X, point.Y);
    }
}

internal sealed class BitmapCapturedFrame : CapturedFrame
{
    internal Bitmap BorrowBitmap => _bitmap ?? throw new ObjectDisposedException(nameof(BitmapCapturedFrame));
    private readonly string _backendName;
    private Bitmap? _bitmap;
    private bool _bitmapTaken;

    public BitmapCapturedFrame(Bitmap bitmap, string backendName)
    {
        _bitmap = bitmap;
        _backendName = backendName;
    }

    public override int Width => _bitmap?.Width ?? 0;
    public override int Height => _bitmap?.Height ?? 0;
    public override string BackendName => _backendName;

    public override Color GetPixel(int x, int y)
    {
        var bitmap = _bitmap ?? throw new ObjectDisposedException(nameof(BitmapCapturedFrame));
        return bitmap.GetPixel(x, y);
    }

    public override Bitmap ToBitmap()
    {
        var bitmap = _bitmap ?? throw new ObjectDisposedException(nameof(BitmapCapturedFrame));
        _bitmapTaken = true;
        return bitmap;
    }

    public override void Dispose()
    {
        if (!_bitmapTaken)
        {
            _bitmap?.Dispose();
        }

        _bitmap = null;
    }
}

internal sealed class BgraCapturedFrame : CapturedFrame
{
    private byte[]? _buffer;
    private readonly int _length;
    private readonly string _backendName;

    public BgraCapturedFrame(int width, int height, int stride, byte[] buffer, int length, string backendName)
    {
        Width = width;
        Height = height;
        Stride = stride;
        _buffer = buffer;
        _length = length;
        _backendName = backendName;
    }

    public override int Width { get; }
    public override int Height { get; }
    public int Stride { get; }
    public override string BackendName => _backendName;

    public override Color GetPixel(int x, int y)
    {
        var buffer = _buffer ?? throw new ObjectDisposedException(nameof(BgraCapturedFrame));
        x = Math.Clamp(x, 0, Width - 1);
        y = Math.Clamp(y, 0, Height - 1);
        var offset = (y * Stride) + (x * 4);
        return Color.FromArgb(buffer[offset + 3], buffer[offset + 2], buffer[offset + 1], buffer[offset]);
    }

    public override Bitmap ToBitmap()
    {
        var buffer = _buffer ?? throw new ObjectDisposedException(nameof(BgraCapturedFrame));
        var bitmap = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        var bounds = new Rectangle(0, 0, Width, Height);
        var data = bitmap.LockBits(bounds, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            var rowBytes = Width * 4;
            for (var y = 0; y < Height; y++)
            {
                Marshal.Copy(buffer, y * Stride, IntPtr.Add(data.Scan0, y * data.Stride), rowBytes);
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        return bitmap;
    }

    public override void Dispose()
    {
        var buffer = Interlocked.Exchange(ref _buffer, null);
        if (buffer is not null)
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
