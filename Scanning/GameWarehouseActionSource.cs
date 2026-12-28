using ZZZManager.Core;
using ZZZManager.Ocr;

namespace ZZZManager.Scanning;

public sealed class GameWarehouseActionSource : IWarehouseActionSource, IWarehouseFilterSource, IDisposable
{
    private readonly ScanOptions _options;
    private readonly GameCatalogs _catalogs;
    private readonly Action<string>? _log;
    private readonly WaitTelemetry? _telemetry;
    private readonly object _gate = new();
    private GameWindow? _window;
    private PaddleOcrRecognizer? _recognizer;
    private WarehouseScanner? _scanner;
    private DriveDiscFilterController? _filterController;
    private GameScreenNavigator? _navigator;
    private bool _disposed;

    public GameWarehouseActionSource(
        ScanOptions options,
        GameCatalogs catalogs,
        Action<string>? log = null,
        WaitTelemetry? telemetry = null)
    {
        _options = options;
        _catalogs = catalogs;
        _log = log;
        _telemetry = telemetry;
    }

    public async Task<WarehouseScanReport> ScanAsync(
        CancellationToken cancellationToken,
        Func<ScannedDisc, bool>? shouldStop = null,
        bool filtered = false,
        Func<ScannedDisc, CancellationToken, Task<bool>>? onScanned = null)
    {
        var scanner = GetScanner();
        try
        {
            if (_options.BringToFront && _window is not null && !_window.BringToFront())
            {
                const string message = "The game window did not come to the foreground; no input was sent.";
                Log($"warehouse: warning: {message}");
                return WarehouseScanReport.Failed(WarehouseScanFailure.UiError, message);
            }

            await Task.Delay(200, cancellationToken).ConfigureAwait(false);
            var navError = await GetNavigator().EnsureStorageOpenAsync(cancellationToken).ConfigureAwait(false);
            if (navError is not null)
            {
                return WarehouseScanReport.Failed(WarehouseScanFailure.UiError, navError);
            }

            return await scanner.ScanAsync(cancellationToken, shouldStop, filtered, onScanned).ConfigureAwait(false);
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

    public async Task<FilterApplyResult> ApplyFilterAsync(
        IReadOnlyList<string> sets,
        IReadOnlyList<int> partitions,
        CancellationToken cancellationToken)
    {
        try
        {
            var controller = GetScannerAndFilter(out _);
            if (_options.BringToFront && _window is not null && !_window.BringToFront())
            {
                Log("warehouse filter: warning: the game window did not come to the foreground; the filter was not applied.");
                return FilterApplyResult.Failed(
                    "The game window did not come to the foreground; the filter was not applied.",
                    false);
            }

            // Let the activation settle so the filter clicks reach the game window.
            await Task.Delay(200, cancellationToken).ConfigureAwait(false);

            // The filter controls only exist on Drive Disc Storage. Filters are applied before the
            // warehouse scan, so open storage here too instead of relying on the scan to do it.
            var navError = await GetNavigator().EnsureStorageOpenAsync(cancellationToken).ConfigureAwait(false);
            if (navError is not null)
            {
                Log($"warehouse filter: {navError}");
                return FilterApplyResult.Failed(navError, false);
            }

            return await controller.ApplyAsync(FilterContext.Warehouse, sets, partitions, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log($"Warehouse filter apply failed: {ex.Message}");
            return FilterApplyResult.Failed($"Warehouse filter apply failed: {ex.Message}", false);
        }
    }

    public async Task<bool> ClearFilterAsync(CancellationToken cancellationToken)
    {
        try
        {
            DriveDiscFilterController? controller;
            lock (_gate)
            {
                controller = _filterController;
            }

            if (controller is null)
            {
                // No filter was ever used in this session, so the game is still unfiltered.
                return true;
            }

            return await controller.ResetAsync(FilterContext.Warehouse, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log($"Warehouse filter clear failed: {ex.Message}");
            return false;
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

    public Task<ScannedDisc?> PressSelectedKeyAsync(char key, int index, CancellationToken cancellationToken)
    {
        try
        {
            return GetScanner().PressKeyOnSelectionAsync(key, index, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log($"Warehouse action: could not press {key} on selected tile #{index + 1}: {ex.Message}");
            return Task.FromResult<ScannedDisc?>(null);
        }
    }

    private WarehouseScanner GetScanner()
    {
        GetScannerAndFilter(out var scanner);
        return scanner;
    }

    private GameScreenNavigator GetNavigator()
    {
        GetScannerAndFilter(out _);
        return _navigator!;
    }

    private DriveDiscFilterController GetScannerAndFilter(out WarehouseScanner scanner)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(GameWarehouseActionSource));
            }

            if (_scanner is not null && _filterController is not null)
            {
                scanner = _scanner;
                return _filterController;
            }

            var preflight = OcrModelPreflight.Check(loadSession: false);
            if (!preflight.Ok)
            {
                throw new InvalidOperationException($"OCR model not ready: {preflight.Summary} {preflight.Detail}".Trim());
            }

            var window = GameWindow.Find(_options.ProcessName);
            window.ConfigureCaptureMode(_options.CaptureMode, _log);
            if (_options.BringToFront && !window.BringToFront())
            {
                Log("warehouse: warning: the game window did not come to the foreground during initialization.");
            }

            _recognizer = new PaddleOcrRecognizer(AppPaths.ModelFile, AppPaths.CharacterDictFile, intraOpThreads: 2);
            var profiles = ScanProfileFile.Load();
            var warehouseProfile = profiles.ResolveRequired(_options.ProfileName);
            var agentProfile = profiles.Find("agent-en-1920x1080") ?? warehouseProfile;
            _scanner = new WarehouseScanner(
                window,
                warehouseProfile,
                _catalogs,
                _recognizer,
                _log);
            var device = new GameFilterDevice(window, warehouseProfile, _recognizer);
            _filterController = new DriveDiscFilterController(
                device,
                warehouseProfile,
                agentProfile,
                _catalogs,
                _log,
                telemetry: _telemetry);
            _navigator = new GameScreenNavigator(window, agentProfile, warehouseProfile, _catalogs, _recognizer, _log);
            _window = window;
            scanner = _scanner;
            return _filterController;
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
            _filterController = null;
            _navigator = null;
            _recognizer?.Dispose();
            _recognizer = null;
            _window?.Dispose();
            _window = null;
        }
    }
}