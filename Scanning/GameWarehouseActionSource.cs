using ZZZManager.Core;
using ZZZManager.Ocr;

namespace ZZZManager.Scanning;

public sealed class GameWarehouseActionSource : IWarehouseActionSource, IDisposable
{
    private readonly ScanOptions _options;
    private readonly GameCatalogs _catalogs;
    private readonly Action<string>? _log;
    private readonly object _gate = new();
    private GameWindow? _window;
    private PaddleOcrRecognizer? _recognizer;
    private WarehouseScanner? _scanner;
    private bool _disposed;

    public GameWarehouseActionSource(ScanOptions options, GameCatalogs catalogs, Action<string>? log = null)
    {
        _options = options;
        _catalogs = catalogs;
        _log = log;
    }

    public async Task<WarehouseScanReport> ScanAsync(CancellationToken cancellationToken, Func<ScannedDisc, bool>? shouldStop = null)
    {
        var scanner = GetScanner();
        try
        {
            await Task.Delay(200, cancellationToken).ConfigureAwait(false);
            return await scanner.ScanAsync(cancellationToken, shouldStop).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return WarehouseScanReport.Failed(WarehouseScanFailure.Cancelled, "Scan cancelled.");
        }
        catch (Exception ex)
        {
            Log($"Warehouse action scan failed: {ex.Message}");
            return WarehouseScanReport.Failed(WarehouseScanFailure.UiError, $"Warehouse scan failed: {ex.Message}");
        }
    }

    public Task<ScannedDisc?> SelectTileAsync(int index, CancellationToken cancellationToken)
    {
        try
        {
            return GetScanner().SelectTileByIndexAsync(index, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log($"Warehouse action: could not re-read tile #{index + 1}: {ex.Message}");
            return Task.FromResult<ScannedDisc?>(null);
        }
    }

    public Task<ScannedDisc?> PressKeyAsync(char key, int index, CancellationToken cancellationToken)
    {
        try
        {
            return GetScanner().PressKeyAsync(key, index, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log($"Warehouse action: could not press {key} on tile #{index + 1}: {ex.Message}");
            return Task.FromResult<ScannedDisc?>(null);
        }
    }

    private WarehouseScanner GetScanner()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(GameWarehouseActionSource));
            }

            if (_scanner is not null)
            {
                return _scanner;
            }

            var preflight = OcrModelPreflight.Check(loadSession: false);
            if (!preflight.Ok)
            {
                throw new InvalidOperationException($"OCR model not ready: {preflight.Summary} {preflight.Detail}".Trim());
            }

            var window = GameWindow.Find(_options.ProcessName);
            window.ConfigureCaptureMode(_options.CaptureMode, _log);
            if (_options.BringToFront)
            {
                window.BringToFront();
            }

            _recognizer = new PaddleOcrRecognizer(AppPaths.ModelFile, AppPaths.CharacterDictFile, intraOpThreads: 2);
            _scanner = new WarehouseScanner(
                window,
                ScanProfileFile.Load().ResolveRequired(_options.ProfileName),
                _catalogs,
                _recognizer,
                _log);
            _window = window;
            return _scanner;
        }
    }

    private void Log(string message)
    {
        try
        {
            _log?.Invoke(message);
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
            _scanner = null;
            _recognizer?.Dispose();
            _recognizer = null;
            _window?.Dispose();
            _window = null;
        }
    }
}