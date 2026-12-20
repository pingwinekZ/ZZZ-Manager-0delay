using System.Diagnostics;
using System.Drawing.Drawing2D;
using ZZZManager.Calibration;
using ZZZManager.Core;
using ZZZManager.Interop;
using ZZZManager.Ocr;
using ZZZManager.Scanning;

namespace ZZZManager.Ui;

/// <summary>
/// M0 calibration / capture tool. It detects the running game window, captures the client area
/// into the calibration folder for each checklist shot, previews the layout profile overlay and
/// optionally runs the PP-OCRv5 recognizer over the profile rectangles of the last capture.
/// </summary>
public sealed class MainForm : Form
{
    private const int CaptureHotKeyId = 0x5A5A;
    private const string DefaultProcessName = "ZenlessZoneZero";
    private const string CaptureHotKeyText = "Ctrl+Shift+F9";

    private readonly ScanProfileFile _profiles;
    private readonly string _captureRoot;

    private readonly TextBox _processBox = new();
    private readonly ComboBox _backendCombo = new();
    private readonly ComboBox _profileCombo = new();
    private readonly CheckBox _bringFrontCheck = new();
    private readonly Label _windowStatusLabel = new();
    private readonly Button _findButton = new();

    private readonly ListView _shotList = new();
    private readonly Label _summaryLabel = new();
    private readonly TextBox _instructionBox = new();
    private readonly TextBox _noteBox = new();
    private readonly Button _captureButton = new();
    private readonly Button _openFolderButton = new();
    private readonly Button _ocrButton = new();
    private readonly CheckBox _overlayCheck = new();
    private readonly CheckBox _autoAdvanceCheck = new();

    private readonly Label _ocrStatusLabel = new();
    private readonly PreviewPanel _preview = new();
    private readonly TextBox _ocrBox = new();
    private readonly TextBox _logBox = new();

    private PaddleOcrRecognizer? _recognizer;
    private ScanProfile _profile;
    private string _currentImagePath = "";
    private string? _currentShotId;
    private bool _busy;
    private bool _ready;
    private bool _syncingSelection;

    public MainForm()
    {
        _captureRoot = CalibrationPaths.ResolveCaptureRoot();
        _profiles = ScanProfileFile.Load();
        _profile = _profiles.ResolveRequired(ScanOptions.DefaultProfileName);

        Text = "ZZZ Manager — Calibration (M0)";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(1180, 760);
        Size = new Size(1480, 940);
        Font = new Font("Segoe UI", 9f);
        KeyPreview = true;

        BuildLayout();
        _ready = true;

        PopulateProfiles();
        PopulateWindowControls();
        PopulateShotList();
        RefreshShotStatuses();
        RefreshWindowStatus(probeBackend: false);
        RefreshOcrStatus();

        SelectShot(_currentShotId ?? FirstMissingShotId() ?? CalibrationChecklist.Shots[0].Id);
        AppendLog($"Calibration captures folder: {_captureRoot}");
        AppendLog($"Profile file version {_profiles.Version}; {_profiles.Profiles.Count} profile(s).");
    }

    // ---------------------------------------------------------------------------------------------
    // Layout construction
    // ---------------------------------------------------------------------------------------------

    private void BuildLayout()
    {
        var mainSplit = new SplitContainer
        {
            Dock = DockStyle.Fill,
            FixedPanel = FixedPanel.Panel1,
            SplitterWidth = 6,
            BackColor = Color.FromArgb(60, 60, 66)
        };
        Controls.Add(mainSplit);
        mainSplit.SplitterDistance = 620;

        // ----- Left panel: game window, OCR runtime, screenshot checklist, selected shot -----
        var left = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(8),
            BackColor = SystemColors.Control
        };
        left.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        mainSplit.Panel1.Controls.Add(left);

        left.Controls.Add(BuildGameGroup(), 0, 0);
        left.Controls.Add(BuildOcrStatusGroup(), 0, 1);
        left.Controls.Add(BuildShotsGroup(), 0, 2);
        left.Controls.Add(BuildSelectedShotGroup(), 0, 3);

        // ----- Right panel: preview, OCR output, log -----
        var right = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(8),
            BackColor = SystemColors.Control
        };
        right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 190));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 150));
        mainSplit.Panel2.Controls.Add(right);

        _preview.Dock = DockStyle.Fill;
        right.Controls.Add(_preview, 0, 0);

        var ocrGroup = new GroupBox { Text = "OCR test (selected profile rectangles)", Dock = DockStyle.Fill };
        _ocrBox.Dock = DockStyle.Fill;
        _ocrBox.Multiline = true;
        _ocrBox.ReadOnly = true;
        _ocrBox.ScrollBars = ScrollBars.Both;
        _ocrBox.WordWrap = false;
        _ocrBox.BackColor = Color.FromArgb(250, 250, 250);
        _ocrBox.Font = new Font("Consolas", 9f);
        ocrGroup.Controls.Add(_ocrBox);
        ocrGroup.Padding = new Padding(6);
        right.Controls.Add(ocrGroup, 0, 1);

        var logGroup = new GroupBox { Text = "Log", Dock = DockStyle.Fill };
        _logBox.Dock = DockStyle.Fill;
        _logBox.Multiline = true;
        _logBox.ReadOnly = true;
        _logBox.ScrollBars = ScrollBars.Vertical;
        _logBox.BackColor = Color.FromArgb(250, 250, 250);
        _logBox.Font = new Font("Consolas", 8.5f);
        logGroup.Controls.Add(_logBox);
        logGroup.Padding = new Padding(6);
        right.Controls.Add(logGroup, 0, 2);
    }

    private Control BuildGameGroup()
    {
        var group = new GroupBox
        {
            Text = "Game window",
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(8)
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 4,
            RowCount = 4
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (var i = 0; i < 4; i++)
        {
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        }

        // Row 0: process name + find.
        layout.Controls.Add(MakeLabel("Process:"), 0, 0);
        _processBox.Text = DefaultProcessName;
        _processBox.Dock = DockStyle.Fill;
        _processBox.Margin = new Padding(3, 3, 3, 3);
        layout.Controls.Add(_processBox, 1, 0);
        _findButton.Text = "Find window";
        _findButton.AutoSize = true;
        _findButton.Click += (_, _) => RefreshWindowStatus(probeBackend: true);
        layout.Controls.Add(_findButton, 2, 0);
        layout.SetColumnSpan(_findButton, 2);

        // Row 1: capture backend + bring to front.
        layout.Controls.Add(MakeLabel("Capture:"), 0, 1);
        _backendCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _backendCombo.Items.AddRange(["gdi", "dxgi"]);
        _backendCombo.SelectedIndex = 0;
        _backendCombo.Dock = DockStyle.Fill;
        layout.Controls.Add(_backendCombo, 1, 1);
        _bringFrontCheck.Text = "Bring game to front before capture";
        _bringFrontCheck.Checked = true;
        _bringFrontCheck.AutoSize = true;
        _bringFrontCheck.Anchor = AnchorStyles.Left;
        layout.Controls.Add(_bringFrontCheck, 2, 1);
        layout.SetColumnSpan(_bringFrontCheck, 2);

        // Row 2: layout profile.
        layout.Controls.Add(MakeLabel("Profile:"), 0, 2);
        _profileCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _profileCombo.Dock = DockStyle.Fill;
        _profileCombo.SelectedIndexChanged += (_, _) => OnProfileChanged();
        layout.Controls.Add(_profileCombo, 1, 2);
        layout.SetColumnSpan(_profileCombo, 3);

        // Row 3: window status.
        _windowStatusLabel.AutoSize = true;
        _windowStatusLabel.ForeColor = Color.DimGray;
        _windowStatusLabel.Margin = new Padding(3, 6, 3, 3);
        layout.Controls.Add(_windowStatusLabel, 0, 3);
        layout.SetColumnSpan(_windowStatusLabel, 4);

        group.Controls.Add(layout);
        return group;
    }

    private Control BuildOcrStatusGroup()
    {
        var group = new GroupBox
        {
            Text = "OCR runtime (PP-OCRv5 mobile recognizer)",
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(8)
        };
        _ocrStatusLabel.AutoSize = true;
        _ocrStatusLabel.MaximumSize = new Size(1000, 0);
        group.Controls.Add(_ocrStatusLabel);
        return group;
    }

    private Control BuildShotsGroup()
    {
        var group = new GroupBox
        {
            Text = "Screenshot checklist (1920×1080 English client)",
            Dock = DockStyle.Fill,
            Padding = new Padding(8)
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _summaryLabel.AutoSize = true;
        _summaryLabel.Font = new Font(Font, FontStyle.Bold);
        _summaryLabel.Margin = new Padding(3, 0, 3, 6);
        layout.Controls.Add(_summaryLabel, 0, 0);

        _shotList.Dock = DockStyle.Fill;
        _shotList.View = View.Details;
        _shotList.FullRowSelect = true;
        _shotList.HideSelection = false;
        _shotList.MultiSelect = false;
        _shotList.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        _shotList.Columns.Add("Shot", 190);
        _shotList.Columns.Add("Required", 70);
        _shotList.Columns.Add("Captured", 78);
        _shotList.Columns.Add("Title", 240);
        _shotList.SelectedIndexChanged += (_, _) =>
        {
            if (_ready && !_syncingSelection && _shotList.SelectedItems.Count > 0 && _shotList.SelectedItems[0].Tag is string shotId)
            {
                SelectShot(shotId);
            }
        };
        layout.Controls.Add(_shotList, 0, 1);

        group.Controls.Add(layout);
        return group;
    }

    private Control BuildSelectedShotGroup()
    {
        var group = new GroupBox
        {
            Text = "Selected shot",
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(8)
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 4
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < 4; i++)
        {
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        }

        _instructionBox.Multiline = true;
        _instructionBox.ReadOnly = true;
        _instructionBox.Height = 86;
        _instructionBox.Dock = DockStyle.Fill;
        _instructionBox.BackColor = SystemColors.Control;
        _instructionBox.BorderStyle = BorderStyle.FixedSingle;
        _instructionBox.ScrollBars = ScrollBars.Vertical;
        layout.Controls.Add(_instructionBox, 0, 0);

        var noteLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 6, 0, 0)
        };
        noteLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        noteLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        noteLayout.Controls.Add(MakeLabel("Note:"), 0, 0);
        _noteBox.Dock = DockStyle.Fill;
        _noteBox.PlaceholderText = "Optional note stored in the capture's JSON sidecar";
        noteLayout.Controls.Add(_noteBox, 1, 0);
        layout.Controls.Add(noteLayout, 0, 1);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            WrapContents = true,
            Margin = new Padding(0, 6, 0, 0)
        };
        _captureButton.Text = $"Capture selected shot ({CaptureHotKeyText})";
        _captureButton.AutoSize = true;
        _captureButton.Padding = new Padding(6, 3, 6, 3);
        _captureButton.Click += (_, _) => _ = CaptureSelectedShotAsync();
        buttons.Controls.Add(_captureButton);

        _openFolderButton.Text = "Open captures folder";
        _openFolderButton.AutoSize = true;
        _openFolderButton.Click += (_, _) => OpenCapturesFolder();
        buttons.Controls.Add(_openFolderButton);

        _ocrButton.Text = "Run OCR on preview";
        _ocrButton.AutoSize = true;
        _ocrButton.Click += (_, _) => _ = RunOcrOnPreviewAsync();
        buttons.Controls.Add(_ocrButton);

        _overlayCheck.Text = "Show profile overlay";
        _overlayCheck.AutoSize = true;
        _overlayCheck.Checked = true;
        _overlayCheck.Margin = new Padding(8, 6, 3, 3);
        _overlayCheck.CheckedChanged += (_, _) =>
        {
            _preview.SetOverlay(_overlayCheck.Checked);
            UpdatePreviewProfile();
        };
        buttons.Controls.Add(_overlayCheck);

        _autoAdvanceCheck.Text = "Auto-advance to next missing shot";
        _autoAdvanceCheck.AutoSize = true;
        _autoAdvanceCheck.Checked = true;
        _autoAdvanceCheck.Margin = new Padding(8, 6, 3, 3);
        buttons.Controls.Add(_autoAdvanceCheck);
        layout.Controls.Add(buttons, 0, 2);

        var previewHint = new Label
        {
            AutoSize = true,
            ForeColor = Color.DimGray,
            Text = $"Captures are saved as PNG + JSON to: {_captureRoot}",
            Margin = new Padding(3, 6, 3, 0)
        };
        layout.Controls.Add(previewHint, 0, 3);

        group.Controls.Add(layout);
        return group;
    }

    private static Label MakeLabel(string text)
    {
        return new Label
        {
            Text = text,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(3, 6, 3, 3)
        };
    }

    // ---------------------------------------------------------------------------------------------
    // Populate / refresh
    // ---------------------------------------------------------------------------------------------

    private void PopulateProfiles()
    {
        _profileCombo.Items.Clear();
        foreach (var profile in _profiles.Profiles)
        {
            _profileCombo.Items.Add(profile.Name);
        }

        var index = _profileCombo.Items.IndexOf(_profile.Name);
        _profileCombo.SelectedIndex = index >= 0 ? index : 0;
    }

    private void PopulateWindowControls()
    {
        _backendCombo.SelectedIndex = 0;
    }

    private void PopulateShotList()
    {
        _shotList.BeginUpdate();
        _shotList.Items.Clear();
        foreach (var shot in CalibrationChecklist.Shots)
        {
            var item = new ListViewItem(shot.Id) { Tag = shot.Id };
            item.SubItems.Add(shot.Required ? "required" : "optional");
            item.SubItems.Add("0");
            item.SubItems.Add(shot.Title);
            _shotList.Items.Add(item);
        }

        _shotList.EndUpdate();
    }

    private void RefreshShotStatuses()
    {
        var requiredCaptured = 0;
        foreach (ListViewItem item in _shotList.Items)
        {
            if (item.Tag is not string shotId)
            {
                continue;
            }

            var shot = CalibrationChecklist.Find(shotId);
            var count = CalibrationPaths.CountCaptures(_captureRoot, shotId);
            item.SubItems[2].Text = count == 0 ? "missing" : $"{count} saved";
            item.ForeColor = count > 0
                ? Color.FromArgb(0, 110, 60)
                : shot is { Required: true }
                    ? Color.FromArgb(170, 70, 0)
                    : SystemColors.ControlText;
            if (shot is { Required: true } && count > 0)
            {
                requiredCaptured++;
            }
        }

        _summaryLabel.Text = $"Required shots captured: {requiredCaptured} / {CalibrationChecklist.RequiredCount}";
    }

    private void RefreshWindowStatus(bool probeBackend)
    {
        var processName = _processBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(processName))
        {
            _windowStatusLabel.Text = "Enter the game process name (without .exe).";
            _windowStatusLabel.ForeColor = Color.Firebrick;
            return;
        }

        try
        {
            using var window = GameWindow.Find(processName);
            var backend = SelectedBackend();
            if (probeBackend)
            {
                window.ConfigureCaptureMode(backend, null);
            }

            var client = window.ClientScreenRect;
            var backendText = probeBackend
                ? $"capture active: {window.ActiveCaptureMode}/{window.ActiveFrameBackend}"
                : $"capture requested: {backend}";
            var sizeNote = client.Width == 1920 && client.Height == 1080
                ? "1920×1080 OK"
                : "not 1920×1080 — set the game to 1920×1080 windowed/borderless for calibration";
            _windowStatusLabel.Text =
                $"Window found: client {client.Width}×{client.Height} at ({client.X},{client.Y}), DPI {window.Dpi}, {backendText}. {sizeNote}.";
            _windowStatusLabel.ForeColor = client.Width == 1920 && client.Height == 1080
                ? Color.FromArgb(0, 110, 60)
                : Color.FromArgb(170, 70, 0);
            AppendLog($"Window status: {_windowStatusLabel.Text}");
        }
        catch (Exception ex)
        {
            _windowStatusLabel.Text = "Game window not usable: " + ex.Message;
            _windowStatusLabel.ForeColor = Color.Firebrick;
            AppendLog($"Window status: {_windowStatusLabel.Text}");
        }
    }

    private void RefreshOcrStatus()
    {
        var status = OcrModelPreflight.Check(loadSession: false);
        _ocrStatusLabel.Text = status.Ok
            ? $"{status.Summary} — {status.Detail.Replace(Environment.NewLine, "; ")}"
            : $"{status.Summary} — {status.Detail}";
        _ocrStatusLabel.ForeColor = status.Ok ? Color.FromArgb(0, 110, 60) : Color.Firebrick;
    }

    private void OnProfileChanged()
    {
        if (_profileCombo.SelectedItem is not string name)
        {
            return;
        }

        var resolved = _profiles.Find(name);
        if (resolved is null)
        {
            return;
        }

        _profile = resolved;
        UpdatePreviewProfile();
        AppendLog($"Layout profile selected: {_profile.Name} ({_profile.StandardScreen[0]}×{_profile.StandardScreen[1]}).");
    }

    private void UpdatePreviewProfile()
    {
        _preview.SetProfile(_profile);
        _preview.SetOverlay(_overlayCheck.Checked);
    }

    private CaptureMode SelectedBackend()
    {
        return string.Equals(_backendCombo.SelectedItem as string, "dxgi", StringComparison.OrdinalIgnoreCase)
            ? CaptureMode.Dxgi
            : CaptureMode.Gdi;
    }

    // ---------------------------------------------------------------------------------------------
    // Shot selection / preview
    // ---------------------------------------------------------------------------------------------

    private void SelectShot(string shotId)
    {
        var shot = CalibrationChecklist.Find(shotId);
        if (shot is null)
        {
            return;
        }

        if (_syncingSelection)
        {
            return;
        }

        _currentShotId = shot.Id;
        _syncingSelection = true;
        try
        {
            foreach (ListViewItem item in _shotList.Items)
            {
                if (item.Tag is string id && string.Equals(id, shot.Id, StringComparison.OrdinalIgnoreCase))
                {
                    if (!ReferenceEquals(_shotList.SelectedItems.Count > 0 ? _shotList.SelectedItems[0] : null, item))
                    {
                        item.Selected = true;
                    }

                    item.EnsureVisible();
                    break;
                }
            }
        }
        finally
        {
            _syncingSelection = false;
        }

        var saved = CalibrationPaths.CountCaptures(_captureRoot, shot.Id);
        _instructionBox.Text =
            $"{shot.Title}  [{shot.Group}] — {(shot.Required ? "required" : "optional")}, saved: {saved}{Environment.NewLine}{shot.Instructions}";

        // Show the newest capture for this shot if one exists.
        var latest = FindLatestCapture(shot.Id);
        if (latest is not null)
        {
            LoadPreview(latest);
        }
        else
        {
            ClearPreview($"{shot.Title}: no capture yet. Press {CaptureHotKeyText} while the game shows this screen.");
        }
    }

    private string? FindLatestCapture(string shotId)
    {
        if (!Directory.Exists(_captureRoot))
        {
            return null;
        }

        try
        {
            return Directory.EnumerateFiles(_captureRoot, "*-" + shotId + ".png", SearchOption.TopDirectoryOnly)
                .Select(path => new FileInfo(path))
                .Where(info => info.Exists)
                .OrderByDescending(info => info.Name, StringComparer.Ordinal)
                .Select(info => info.FullName)
                .FirstOrDefault();
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void LoadPreview(string imagePath)
    {
        try
        {
            var bitmap = new Bitmap(imagePath);
            _currentImagePath = imagePath;
            _preview.SetImage(bitmap);
            UpdatePreviewProfile();
        }
        catch (Exception ex)
        {
            AppendLog($"Preview failed for {imagePath}: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void ClearPreview(string message)
    {
        _currentImagePath = "";
        _preview.SetImage(null);
        _preview.SetPlaceholder(message);
        _ocrBox.Clear();
    }

    private string? FirstMissingShotId()
    {
        foreach (var shot in CalibrationChecklist.Shots.Where(shot => shot.Required))
        {
            if (CalibrationPaths.CountCaptures(_captureRoot, shot.Id) == 0)
            {
                return shot.Id;
            }
        }

        return CalibrationChecklist.Shots
            .FirstOrDefault(shot => CalibrationPaths.CountCaptures(_captureRoot, shot.Id) == 0)?.Id;
    }

    private string? NextMissingShotId(string afterShotId)
    {
        var shots = CalibrationChecklist.Shots;
        var start = -1;
        for (var i = 0; i < shots.Count; i++)
        {
            if (string.Equals(shots[i].Id, afterShotId, StringComparison.OrdinalIgnoreCase))
            {
                start = i;
                break;
            }
        }

        // Search forward, then wrap around; prefer required shots first.
        foreach (var requiredOnly in new[] { true, false })
        {
            for (var offset = 1; offset <= shots.Count; offset++)
            {
                var shot = shots[(start + offset + shots.Count) % shots.Count];
                if (requiredOnly && !shot.Required)
                {
                    continue;
                }

                if (CalibrationPaths.CountCaptures(_captureRoot, shot.Id) == 0)
                {
                    return shot.Id;
                }
            }
        }

        return null;
    }

    // ---------------------------------------------------------------------------------------------
    // Capture
    // ---------------------------------------------------------------------------------------------

    private async Task CaptureSelectedShotAsync()
    {
        if (_busy)
        {
            return;
        }

        if (_currentShotId is null || CalibrationChecklist.Find(_currentShotId) is not { } shot)
        {
            AppendLog("No shot selected.");
            return;
        }

        var processName = _processBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(processName))
        {
            AppendLog("Capture aborted: enter the game process name first.");
            return;
        }

        _busy = true;
        _captureButton.Enabled = false;
        Cursor = Cursors.WaitCursor;
        try
        {
            var request = new CaptureRequest(
                shot.Id,
                processName,
                SelectedBackend(),
                _captureRoot,
                _profile.Name,
                _noteBox.Text,
                _bringFrontCheck.Checked);
            AppendLog($"Capturing '{shot.Id}' (backend {request.Backend.ToString().ToLowerInvariant()}, profile {request.ProfileName})...");
            var outcome = await Task.Run(() => CalibrationCapturer.Capture(request));

            if (outcome.Success && outcome.Metadata is { } metadata)
            {
                AppendLog(outcome.Message);
                AppendLog($"  client {metadata.ClientWidth}×{metadata.ClientHeight}, DPI {metadata.Dpi}, " +
                    $"capture {metadata.CaptureModeActive}/{metadata.CaptureFrameBackend}, " +
                    $"health {(metadata.CaptureHealthPassed == "true" ? "PASS" : "FAIL")} " +
                    $"(score {metadata.CaptureHealthScore}, luminance {metadata.MeanLuminance}, edges {metadata.EdgeDensityPermille}‰)");
                if (metadata.ImageWidth != 1920 || metadata.ImageHeight != 1080)
                {
                    AppendLog($"  WARNING: capture is {metadata.ImageWidth}×{metadata.ImageHeight}, not 1920×1080.");
                }

                _noteBox.Text = "";
                RefreshShotStatuses();
                LoadPreview(outcome.ImagePath);
                _ocrBox.Text = "Capture saved. Use 'Run OCR on preview' to test the profile rectangles on this image.";

                var next = _autoAdvanceCheck.Checked ? NextMissingShotId(shot.Id) : null;
                if (next is not null)
                {
                    SelectShot(next);
                }
            }
            else
            {
                AppendLog($"Capture FAILED: {outcome.Message}");
            }
        }
        catch (Exception ex)
        {
            AppendLog($"Capture error: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            Cursor = Cursors.Default;
            _captureButton.Enabled = true;
            _busy = false;
        }
    }

    // ---------------------------------------------------------------------------------------------
    // OCR test
    // ---------------------------------------------------------------------------------------------

    private async Task RunOcrOnPreviewAsync()
    {
        if (_busy)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_currentImagePath) || !File.Exists(_currentImagePath))
        {
            _ocrBox.Text = "No capture loaded. Select a shot that has a saved capture first.";
            return;
        }

        var status = OcrModelPreflight.Check(loadSession: false);
        if (!status.Ok)
        {
            RefreshOcrStatus();
            var message = $"{status.Summary}: {status.Detail}";
            _ocrBox.Text = message;
            AppendLog(message);
            return;
        }

        _busy = true;
        _ocrButton.Enabled = false;
        Cursor = Cursors.WaitCursor;
        var imagePath = _currentImagePath;
        var profile = _profile;
        try
        {
            _ocrBox.Text = $"Running PP-OCRv5 on {Path.GetFileName(imagePath)}...";
            var inspectionText = await Task.Run(() =>
            {
                _recognizer ??= new PaddleOcrRecognizer(AppPaths.ModelFile, AppPaths.CharacterDictFile, intraOpThreads: 2);
                using var bitmap = new Bitmap(imagePath);
                var inspection = CaptureInspector.Inspect(bitmap, profile, _recognizer);
                return CaptureInspector.Format(inspection, profile);
            });
            _ocrBox.Text = inspectionText;
            AppendLog($"OCR test finished for {Path.GetFileName(imagePath)} using profile '{profile.Name}'.");
        }
        catch (Exception ex)
        {
            _ocrBox.Text = $"OCR test failed: {ex.GetType().Name}: {ex.Message}";
            AppendLog(_ocrBox.Text);
        }
        finally
        {
            Cursor = Cursors.Default;
            _ocrButton.Enabled = true;
            _busy = false;
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Misc UI helpers
    // ---------------------------------------------------------------------------------------------

    private void OpenCapturesFolder()
    {
        try
        {
            Directory.CreateDirectory(_captureRoot);
            Process.Start(new ProcessStartInfo
            {
                FileName = _captureRoot,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            AppendLog($"Cannot open captures folder: {ex.Message}");
        }
    }

    private void AppendLog(string message)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => AppendLog(message));
            return;
        }

        _logBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        _logBox.SelectionStart = _logBox.TextLength;
        _logBox.ScrollToCaret();
    }

    // ---------------------------------------------------------------------------------------------
    // Hotkey + lifetime
    // ---------------------------------------------------------------------------------------------

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!NativeMethods.RegisterHotKey(Handle, CaptureHotKeyId, NativeMethods.ModControl | NativeMethods.ModShift, NativeMethods.VkF9))
        {
            AppendLog($"WARNING: could not register global hotkey {CaptureHotKeyText}; use the Capture button instead.");
        }
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        NativeMethods.UnregisterHotKey(Handle, CaptureHotKeyId);
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == NativeMethods.WmHotKey && m.WParam.ToInt64() == CaptureHotKeyId)
        {
            if (!_busy)
            {
                // Marshal out of the hotkey message so the capture can bring the game window forward.
                BeginInvoke(() => _ = CaptureSelectedShotAsync());
            }

            return;
        }

        base.WndProc(ref m);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _recognizer?.Dispose();
        _recognizer = null;
        _preview.SetImage(null);
        base.OnFormClosed(e);
    }

    private sealed class PreviewPanel : Control
    {
        private Bitmap? _image;
        private ScanProfile? _profile;
        private bool _overlay;
        private string _placeholder = "No capture yet. Select a shot and capture with Ctrl+Shift+F9.";

        public PreviewPanel()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw,
                true);
            BackColor = Color.FromArgb(24, 24, 28);
            Dock = DockStyle.Fill;
        }

        public void SetImage(Bitmap? image)
        {
            _image?.Dispose();
            _image = image;
            Invalidate();
        }

        public void SetProfile(ScanProfile? profile)
        {
            _profile = profile;
            Invalidate();
        }

        public void SetOverlay(bool overlay)
        {
            _overlay = overlay;
            Invalidate();
        }

        public void SetPlaceholder(string text)
        {
            _placeholder = text;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var graphics = e.Graphics;
            if (_image is null)
            {
                TextRenderer.DrawText(
                    graphics,
                    _placeholder,
                    Font,
                    ClientRectangle,
                    Color.Gainsboro,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }

            var fit = FitRectangle(ClientRectangle, _image.Size, 8);
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            graphics.DrawImage(_image, fit);
            if (_overlay && _profile is not null)
            {
                LayoutOverlayRenderer.Draw(graphics, fit, _profile);
            }

            using var border = new Pen(Color.FromArgb(120, 120, 132), 1f);
            graphics.DrawRectangle(border, fit.X - 1, fit.Y - 1, fit.Width + 1, fit.Height + 1);
        }

        private static Rectangle FitRectangle(Rectangle bounds, Size imageSize, int padding)
        {
            var availableWidth = Math.Max(1, bounds.Width - (padding * 2));
            var availableHeight = Math.Max(1, bounds.Height - (padding * 2));
            var scale = Math.Min(availableWidth / (double)imageSize.Width, availableHeight / (double)imageSize.Height);
            var width = Math.Max(1, (int)Math.Round(imageSize.Width * scale));
            var height = Math.Max(1, (int)Math.Round(imageSize.Height * scale));
            var x = bounds.X + ((bounds.Width - width) / 2);
            var y = bounds.Y + ((bounds.Height - height) / 2);
            return new Rectangle(x, y, width, height);
        }
    }
}
