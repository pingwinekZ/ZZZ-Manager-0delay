using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ZZZManager.Calibration;
using ZZZManager.Core;
using ZZZManager.Interop;
using ZZZManager.Ocr;
using ZZZManager.Scanning;

namespace ZZZManager.Ui;

/// <summary>
/// M0 calibration / capture tool. It detects the running game window, captures the client area
/// into the calibration folder for each checklist shot, previews (and interactively edits) the
/// layout profile overlay and optionally runs the PP-OCRv5 recognizer over the profile rectangles
/// of the last capture.
/// </summary>
public sealed class MainForm : Form
{
    private const int CaptureHotKeyId = 0x5A5A;
    private const string DefaultProcessName = "ZenlessZoneZero";
    private const string CaptureHotKeyText = "Ctrl+Shift+F9";
    private const string BaseTitle = "ZZZ Manager — Calibration (M0)";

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

    // Layout profile editor controls.
    private readonly ComboBox _targetCombo = new();
    private readonly NumericUpDown _x1Spin = new();
    private readonly NumericUpDown _y1Spin = new();
    private readonly NumericUpDown _x2Spin = new();
    private readonly NumericUpDown _y2Spin = new();
    private readonly Label _x1Label = new();
    private readonly Label _y1Label = new();
    private readonly Label _x2Label = new();
    private readonly Label _y2Label = new();
    private readonly Button _saveProfileButton = new();
    private readonly Button _reloadProfileButton = new();
    private readonly Label _dirtyLabel = new();

    private PaddleOcrRecognizer? _recognizer;
    private ScanProfile _profile;
    private string _currentImagePath = "";
    private string? _currentShotId;
    private bool _busy;
    private bool _ready;
    private bool _syncingSelection;
    private bool _updatingEditor;
    private bool _dirty;

    public MainForm()
    {
        _captureRoot = CalibrationPaths.ResolveCaptureRoot();
        _profiles = ScanProfileFile.Load();
        _profile = _profiles.ResolveRequired(ScanOptions.DefaultProfileName);

        Text = BaseTitle;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(1180, 760);
        Size = new Size(1480, 940);
        Font = new Font("Segoe UI", 9f);
        KeyPreview = false;

        BuildLayout();
        _ready = true;

        PopulateProfiles();
        PopulateWindowControls();
        PopulateShotList();
        RefreshShotStatuses();
        RefreshWindowStatus(probeBackend: false);
        RefreshOcrStatus();
        SetDirty(false);

        SelectShot(FirstMissingShotId() ?? CalibrationChecklist.Shots[0].Id);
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

        // ----- Right panel: layout editor, preview, OCR output, log -----
        var right = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(8),
            BackColor = SystemColors.Control
        };
        right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 180));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 130));
        mainSplit.Panel2.Controls.Add(right);

        right.Controls.Add(BuildProfileEditorGroup(), 0, 0);

        _preview.Dock = DockStyle.Fill;
        _preview.SelectionChanged += OnPreviewSelectionChanged;
        _preview.GeometryChanged += OnPreviewGeometryChanged;
        right.Controls.Add(_preview, 0, 1);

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
        right.Controls.Add(ocrGroup, 0, 2);

        var logGroup = new GroupBox { Text = "Log", Dock = DockStyle.Fill };
        _logBox.Dock = DockStyle.Fill;
        _logBox.Multiline = true;
        _logBox.ReadOnly = true;
        _logBox.ScrollBars = ScrollBars.Vertical;
        _logBox.BackColor = Color.FromArgb(250, 250, 250);
        _logBox.Font = new Font("Consolas", 8.5f);
        logGroup.Controls.Add(_logBox);
        logGroup.Padding = new Padding(6);
        right.Controls.Add(logGroup, 0, 3);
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
        layout.SetColumnSpan(_bringFrontCheck, 3);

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

        _overlayCheck.Text = "Show profile overlay (drag to edit)";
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

    private Control BuildProfileEditorGroup()
    {
        var group = new GroupBox
        {
            Text = "Layout profile editor",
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
            RowCount = 2
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var row = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = true,
            Margin = new Padding(0)
        };
        row.Controls.Add(MakeLabel("Target:"));
        _targetCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _targetCombo.Width = 240;
        _targetCombo.Margin = new Padding(3, 3, 10, 3);
        _targetCombo.SelectedIndexChanged += (_, _) => OnTargetComboChanged();
        row.Controls.Add(_targetCombo);

        AddSpin(row, _x1Label, "X1", _x1Spin);
        AddSpin(row, _y1Label, "Y1", _y1Spin);
        AddSpin(row, _x2Label, "X2", _x2Spin);
        AddSpin(row, _y2Label, "Y2", _y2Spin);

        _saveProfileButton.Text = "Save profile";
        _saveProfileButton.AutoSize = true;
        _saveProfileButton.Padding = new Padding(6, 2, 6, 2);
        _saveProfileButton.Margin = new Padding(10, 1, 3, 1);
        _saveProfileButton.Click += (_, _) => SaveProfile();
        row.Controls.Add(_saveProfileButton);

        _reloadProfileButton.Text = "Reload";
        _reloadProfileButton.AutoSize = true;
        _reloadProfileButton.Margin = new Padding(3, 1, 3, 1);
        _reloadProfileButton.Click += (_, _) => ReloadProfile();
        row.Controls.Add(_reloadProfileButton);

        _dirtyLabel.AutoSize = true;
        _dirtyLabel.Text = "Saved";
        _dirtyLabel.Margin = new Padding(8, 6, 3, 3);
        row.Controls.Add(_dirtyLabel);
        layout.Controls.Add(row, 0, 0);

        var hint = new Label
        {
            AutoSize = true,
            ForeColor = Color.DimGray,
            Margin = new Padding(3, 4, 3, 0),
            Text = "Click a rectangle/point in the preview to select it; drag to move, drag a handle to resize; " +
                "arrow keys nudge (Shift = 10 px). Run OCR on preview to test."
        };
        layout.Controls.Add(hint, 0, 1);

        group.Controls.Add(layout);
        return group;
    }

    private void AddSpin(FlowLayoutPanel row, Label label, string text, NumericUpDown spin)
    {
        label.Text = text;
        label.AutoSize = true;
        label.Anchor = AnchorStyles.Left;
        label.Margin = new Padding(4, 6, 0, 3);
        row.Controls.Add(label);

        spin.Minimum = 0;
        spin.Maximum = 10000;
        spin.Increment = 1;
        spin.Width = 64;
        spin.Margin = new Padding(1, 3, 4, 3);
        spin.ValueChanged += OnEditorValueChanged;
        row.Controls.Add(spin);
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
        _profileCombo.SelectedIndex = index >= 0 ? index : (_profileCombo.Items.Count > 0 ? 0 : -1);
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
        _preview.SetSelection(null, false);
        PopulateTargets();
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
    // Layout profile editor
    // ---------------------------------------------------------------------------------------------

    private sealed record EditorTarget(string Key, bool IsPoint)
    {
        public override string ToString() => $"{(IsPoint ? "Point" : "Rect")}: {Key}";
    }

    private EditorTarget? CurrentTarget => _targetCombo.SelectedItem as EditorTarget;

    private void PopulateTargets()
    {
        _updatingEditor = true;
        try
        {
            _targetCombo.Items.Clear();
            foreach (var target in EnumerateTargets(_profile))
            {
                _targetCombo.Items.Add(target);
            }

            _targetCombo.SelectedIndex = -1;
        }
        finally
        {
            _updatingEditor = false;
        }

        UpdateEditorFieldsFromSelection();
    }

    private static IEnumerable<EditorTarget> EnumerateTargets(ScanProfile profile)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in profile.OrderedRoiKeys())
        {
            if (profile.Rectangles.ContainsKey(key) && seen.Add(key))
            {
                yield return new EditorTarget(key, false);
            }
        }

        foreach (var key in profile.Rectangles.Keys.Where(key => !seen.Contains(key)).OrderBy(key => key, StringComparer.Ordinal))
        {
            seen.Add(key);
            yield return new EditorTarget(key, false);
        }

        foreach (var key in profile.Points.Keys.OrderBy(key => key, StringComparer.Ordinal))
        {
            yield return new EditorTarget(key, true);
        }
    }

    private void OnTargetComboChanged()
    {
        if (_updatingEditor)
        {
            return;
        }

        if (_targetCombo.SelectedItem is EditorTarget target)
        {
            _preview.SetSelection(target.Key, target.IsPoint);
        }

        UpdateEditorFieldsFromSelection();
    }

    private void OnPreviewSelectionChanged(string? key, bool isPoint)
    {
        _updatingEditor = true;
        try
        {
            if (key is null)
            {
                _targetCombo.SelectedIndex = -1;
            }
            else
            {
                for (var i = 0; i < _targetCombo.Items.Count; i++)
                {
                    if (_targetCombo.Items[i] is EditorTarget target
                        && target.IsPoint == isPoint
                        && string.Equals(target.Key, key, StringComparison.OrdinalIgnoreCase))
                    {
                        _targetCombo.SelectedIndex = i;
                        break;
                    }
                }
            }
        }
        finally
        {
            _updatingEditor = false;
        }

        UpdateEditorFieldsFromSelection();
    }

    private void OnPreviewGeometryChanged()
    {
        UpdateEditorFieldsFromSelection();
        SetDirty(true);
    }

    private void UpdateEditorFieldsFromSelection()
    {
        var previous = _updatingEditor;
        _updatingEditor = true;
        try
        {
            var target = CurrentTarget;
            var standardScreen = _profile.StandardScreen;
            _x1Spin.Maximum = standardScreen[0];
            _x2Spin.Maximum = standardScreen[0];
            _y1Spin.Maximum = standardScreen[1];
            _y2Spin.Maximum = standardScreen[1];

            var enabled = target is not null;
            _x1Spin.Enabled = enabled;
            _y1Spin.Enabled = enabled;
            _x2Spin.Enabled = enabled && target is { IsPoint: false };
            _y2Spin.Enabled = enabled && target is { IsPoint: false };
            _x1Label.Text = target is { IsPoint: true } ? "X" : "X1";
            _y1Label.Text = target is { IsPoint: true } ? "Y" : "Y1";
            _x2Label.Text = "X2";
            _y2Label.Text = "Y2";

            if (target is null)
            {
                _x1Spin.Value = 0;
                _y1Spin.Value = 0;
                _x2Spin.Value = 0;
                _y2Spin.Value = 0;
                return;
            }

            if (target.IsPoint && _profile.Points.TryGetValue(target.Key, out var point))
            {
                _x1Spin.Value = Math.Clamp(point[0], 0, standardScreen[0]);
                _y1Spin.Value = Math.Clamp(point[1], 0, standardScreen[1]);
                _x2Spin.Value = 0;
                _y2Spin.Value = 0;
            }
            else if (!target.IsPoint && _profile.Rectangles.TryGetValue(target.Key, out var rect))
            {
                _x1Spin.Value = Math.Clamp(rect[0], 0, standardScreen[0]);
                _y1Spin.Value = Math.Clamp(rect[1], 0, standardScreen[1]);
                _x2Spin.Value = Math.Clamp(rect[2], 0, standardScreen[0]);
                _y2Spin.Value = Math.Clamp(rect[3], 0, standardScreen[1]);
            }
        }
        finally
        {
            _updatingEditor = previous;
        }
    }

    private void OnEditorValueChanged(object? sender, EventArgs e)
    {
        if (_updatingEditor)
        {
            return;
        }

        var target = CurrentTarget;
        if (target is null)
        {
            return;
        }

        var standardScreen = _profile.StandardScreen;
        if (target.IsPoint && _profile.Points.TryGetValue(target.Key, out var point))
        {
            point[0] = Math.Clamp((int)_x1Spin.Value, 0, standardScreen[0]);
            point[1] = Math.Clamp((int)_y1Spin.Value, 0, standardScreen[1]);
        }
        else if (!target.IsPoint && _profile.Rectangles.TryGetValue(target.Key, out var rect))
        {
            var x1 = Math.Clamp((int)_x1Spin.Value, 0, standardScreen[0]);
            var y1 = Math.Clamp((int)_y1Spin.Value, 0, standardScreen[1]);
            var x2 = Math.Clamp((int)_x2Spin.Value, 0, standardScreen[0]);
            var y2 = Math.Clamp((int)_y2Spin.Value, 0, standardScreen[1]);
            if (x2 <= x1)
            {
                x2 = Math.Min(standardScreen[0], x1 + 1);
            }

            if (y2 <= y1)
            {
                y2 = Math.Min(standardScreen[1], y1 + 1);
            }

            if (x2 <= x1)
            {
                x1 = Math.Max(0, x2 - 1);
            }

            if (y2 <= y1)
            {
                y1 = Math.Max(0, y2 - 1);
            }

            rect[0] = x1;
            rect[1] = y1;
            rect[2] = x2;
            rect[3] = y2;

            var previous = _updatingEditor;
            _updatingEditor = true;
            try
            {
                if (_x1Spin.Value != x1) _x1Spin.Value = x1;
                if (_y1Spin.Value != y1) _y1Spin.Value = y1;
                if (_x2Spin.Value != x2) _x2Spin.Value = x2;
                if (_y2Spin.Value != y2) _y2Spin.Value = y2;
            }
            finally
            {
                _updatingEditor = previous;
            }
        }

        _preview.Invalidate();
        SetDirty(true);
    }

    private void SetDirty(bool dirty)
    {
        _dirty = dirty;
        _dirtyLabel.Text = dirty ? "Unsaved changes" : "Saved";
        _dirtyLabel.ForeColor = dirty ? Color.FromArgb(190, 90, 0) : Color.FromArgb(0, 110, 60);
        Text = dirty ? BaseTitle + " *" : BaseTitle;
    }

    private bool SaveProfile()
    {
        try
        {
            var options = new JsonSerializerOptions(JsonDefaults.Write)
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            };
            var json = JsonSerializer.Serialize(_profiles, options);
            // Keep numeric arrays on one line so the profile file stays compact and diff friendly.
            json = Regex.Replace(
                json,
                @"\[\s*(-?\d+(?:\s*,\s*-?\d+)*)\s*\]",
                match => "[ " + string.Join(", ", match.Groups[1].Value.Split(',').Select(part => part.Trim())) + " ]");
            json += Environment.NewLine;

            var outputPath = AppPaths.DataFile("scan_profiles.json");
            var projectDirectory = AppPaths.FindProjectDirectory();
            var sourcePath = Path.Combine(projectDirectory, "Data", "scan_profiles.json");
            // Prefer the repository source file so edits survive the next rebuild; the build output copy
            // is updated as well so the running app and "Reload" see the new data.
            var target = File.Exists(sourcePath) ? sourcePath : outputPath;
            WriteAllTextAtomic(target, json);
            if (!string.Equals(Path.GetFullPath(target), Path.GetFullPath(outputPath), StringComparison.OrdinalIgnoreCase))
            {
                WriteAllTextAtomic(outputPath, json);
            }

            SetDirty(false);
            AppendLog($"Layout profile saved: {target}");
            return true;
        }
        catch (Exception ex)
        {
            AppendLog($"Saving the layout profile failed: {ex.GetType().Name}: {ex.Message}");
            MessageBox.Show(this, $"Could not save scan_profiles.json:\n{ex.Message}", "Save failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    private static void WriteAllTextAtomic(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
        var temp = path + ".tmp";
        File.WriteAllText(temp, text, new UTF8Encoding(false));
        File.Move(temp, path, overwrite: true);
    }

    private void ReloadProfile()
    {
        if (_dirty)
        {
            var answer = MessageBox.Show(
                this,
                "Discard unsaved layout profile changes and reload Data\\scan_profiles.json from disk?",
                "Reload profile",
                MessageBoxButtons.OKCancel,
                MessageBoxIcon.Question);
            if (answer != DialogResult.OK)
            {
                return;
            }
        }

        try
        {
            var fresh = ScanProfileFile.Load();
            if (fresh.Profiles.Count == 0)
            {
                throw new InvalidDataException("scan_profiles.json does not contain any profiles.");
            }

            var currentName = _profile.Name;
            _profiles.Version = fresh.Version;
            _profiles.Profiles.Clear();
            _profiles.Profiles.AddRange(fresh.Profiles);
            _profile = _profiles.Find(currentName) ?? _profiles.Profiles[0];
            _preview.SetSelection(null, false);
            PopulateProfiles();
            SetDirty(false);
            AppendLog("Layout profile reloaded from disk.");
        }
        catch (Exception ex)
        {
            AppendLog($"Reloading the layout profile failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Shot selection / preview
    // ---------------------------------------------------------------------------------------------

    private void SelectShot(string shotId)
    {
        var shot = CalibrationChecklist.Find(shotId);
        if (shot is null || _syncingSelection)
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

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_dirty)
        {
            var result = MessageBox.Show(
                this,
                "Save changes to the layout profile (Data\\scan_profiles.json)?",
                "Unsaved profile changes",
                MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Question);
            if (result == DialogResult.Cancel || (result == DialogResult.Yes && !SaveProfile()))
            {
                e.Cancel = true;
                return;
            }
        }

        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _recognizer?.Dispose();
        _recognizer = null;
        _preview.SetImage(null);
        base.OnFormClosed(e);
    }

    /// <summary>
    /// Preview of the last capture with the layout profile overlay. Rectangles and points can be
    /// selected, dragged (moved) and resized through handles; arrow keys nudge the selection.
    /// </summary>
    private sealed class PreviewPanel : Control
    {
        private static readonly string[] GridDriverKeys =
            ["driveDiscOffset", "driveDiscStep", "selectionTileCenterOffset", "statBackgroundOffset"];

        private Bitmap? _image;
        private ScanProfile? _profile;
        private bool _overlay = true;
        private string _placeholder = "No capture yet. Select a shot and capture with Ctrl+Shift+F9.";
        private string? _selectedKey;
        private bool _selectedIsPoint;

        private bool _dragging;
        private string? _dragKey;
        private bool _dragIsPoint;
        private int _dragHandle = -1;
        private Point _dragStartClient;
        private int[]? _dragOriginal;

        public event Action<string?, bool>? SelectionChanged;
        public event Action? GeometryChanged;

        public PreviewPanel()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                ControlStyles.Selectable,
                true);
            TabStop = true;
            BackColor = Color.FromArgb(24, 24, 28);
            Dock = DockStyle.Fill;
        }

        public void SetImage(Bitmap? image)
        {
            _image?.Dispose();
            _image = image;
            CancelDrag();
            Invalidate();
        }

        public void SetProfile(ScanProfile? profile)
        {
            if (!ReferenceEquals(_profile, profile))
            {
                CancelDrag();
            }

            _profile = profile;
            Invalidate();
        }

        public void SetOverlay(bool overlay)
        {
            _overlay = overlay;
            if (!overlay)
            {
                CancelDrag();
            }

            Invalidate();
        }

        public void SetPlaceholder(string text)
        {
            _placeholder = text;
            Invalidate();
        }

        public void SetSelection(string? key, bool isPoint)
        {
            if (string.Equals(_selectedKey, key, StringComparison.Ordinal) && _selectedIsPoint == isPoint)
            {
                return;
            }

            _selectedKey = key;
            _selectedIsPoint = isPoint && key is not null;
            CancelDrag();
            Invalidate();
        }

        private Rectangle Fit => _image is null ? Rectangle.Empty : FitRectangle(ClientRectangle, _image.Size, 8);

        // ----- Painting ------------------------------------------------------------------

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

            var fit = Fit;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            graphics.DrawImage(_image, fit);
            if (_overlay && _profile is not null)
            {
                LayoutOverlayRenderer.Draw(graphics, fit, _profile, _selectedKey, _selectedIsPoint);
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

        // ----- Hit testing ---------------------------------------------------------------

        private PointF ToProfile(Point client)
        {
            var fit = Fit;
            var standardScreen = _profile!.StandardScreen;
            return new PointF(
                (client.X - fit.X) / (float)fit.Width * standardScreen[0],
                (client.Y - fit.Y) / (float)fit.Height * standardScreen[1]);
        }

        private (string? Key, bool IsPoint) HitTest(Point client)
        {
            if (_profile is null || _image is null || !_overlay)
            {
                return (null, false);
            }

            var fit = Fit;
            var scaleX = fit.Width / (float)_profile.StandardScreen[0];
            var scaleY = fit.Height / (float)_profile.StandardScreen[1];

            string? bestRect = null;
            var bestArea = float.MaxValue;
            foreach (var (key, rect) in _profile.Rectangles)
            {
                var x = fit.X + (rect[0] * scaleX);
                var y = fit.Y + (rect[1] * scaleY);
                var width = (rect[2] - rect[0]) * scaleX;
                var height = (rect[3] - rect[1]) * scaleY;
                var bounds = RectangleF.FromLTRB(x - 3f, y - 3f, x + width + 3f, y + height + 3f);
                if (!bounds.Contains(client))
                {
                    continue;
                }

                var area = width * height;
                if (area < bestArea)
                {
                    bestArea = area;
                    bestRect = key;
                }
            }

            if (bestRect is not null)
            {
                return (bestRect, false);
            }

            string? bestPoint = null;
            var bestDistance = 9f;
            foreach (var (key, point) in _profile.Points)
            {
                if (GridDriverKeys.Contains(key))
                {
                    continue;
                }

                var x = fit.X + (point[0] * scaleX);
                var y = fit.Y + (point[1] * scaleY);
                var distance = MathF.Sqrt(((x - client.X) * (x - client.X)) + ((y - client.Y) * (y - client.Y)));
                if (distance <= bestDistance)
                {
                    bestDistance = distance;
                    bestPoint = key;
                }
            }

            return bestPoint is not null ? (bestPoint, true) : (null, false);
        }

        /// <summary>
        /// Returns the handle index (0 NW, 1 N, 2 NE, 3 E, 4 SE, 5 S, 6 SW, 7 W) under the mouse
        /// for the selected rectangle, or -1.
        /// </summary>
        private int HandleHit(Point client)
        {
            if (_profile is null || _image is null || _overlay || _selectedKey is null || _selectedIsPoint)
            {
                return -1;
            }

            if (!_overlay || !_profile.Rectangles.TryGetValue(_selectedKey, out var rect))
            {
                return -1;
            }

            var fit = Fit;
            var scaleX = fit.Width / (float)_profile.StandardScreen[0];
            var scaleY = fit.Height / (float)_profile.StandardScreen[1];
            var x1 = fit.X + (rect[0] * scaleX);
            var y1 = fit.Y + (rect[1] * scaleY);
            var x2 = fit.X + (rect[2] * scaleX);
            var y2 = fit.Y + (rect[3] * scaleY);
            var midX = (x1 + x2) / 2f;
            var midY = (y1 + y2) / 2f;
            (float X, float Y)[] handles =
            [
                (x1, y1), (midX, y1), (x2, y1), (x2, midY),
                (x2, y2), (midX, y2), (x1, y2), (x1, midY)
            ];

            var best = -1;
            var bestDistance = LayoutOverlayRenderer.HandleSize; // half-size hit radius (8 px)
            for (var i = 0; i < handles.Length; i++)
            {
                var dx = handles[i].X - client.X;
                var dy = handles[i].Y - client.Y;
                var distance = MathF.Sqrt((dx * dx) + (dy * dy));
                if (distance <= bestDistance)
                {
                    bestDistance = distance;
                    best = i;
                }
            }

            return best;
        }

        // ----- Mouse / keyboard editing --------------------------------------------------

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || _image is null || _profile is null || !_overlay)
            {
                return;
            }

            Focus();

            if (_selectedKey is not null && !_selectedIsPoint)
            {
                var handle = HandleHit(e.Location);
                if (handle >= 0)
                {
                    BeginDrag(e.Location, _selectedKey, false, handle);
                    return;
                }
            }

            var (key, isPoint) = HitTest(e.Location);
            if (key is null)
            {
                if (_selectedKey is not null)
                {
                    _selectedKey = null;
                    _selectedIsPoint = false;
                    Invalidate();
                    SelectionChanged?.Invoke(null, false);
                }

                return;
            }

            if (!string.Equals(key, _selectedKey, StringComparison.Ordinal) || isPoint != _selectedIsPoint)
            {
                _selectedKey = key;
                _selectedIsPoint = isPoint;
                Invalidate();
                SelectionChanged?.Invoke(key, isPoint);
            }

            BeginDrag(e.Location, key, isPoint, -1);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging)
            {
                ApplyDrag(e.Location);
                return;
            }

            UpdateCursor(e.Location);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left && _dragging)
            {
                EndDrag();
                UpdateCursor(e.Location);
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (!_dragging)
            {
                Cursor = Cursors.Default;
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (_image is null || _profile is null || !_overlay || _selectedKey is null)
            {
                return;
            }

            var step = e.Shift ? 10 : 1;
            switch (e.KeyCode)
            {
                case Keys.Left:
                    Nudge(-step, 0);
                    e.Handled = true;
                    break;
                case Keys.Right:
                    Nudge(step, 0);
                    e.Handled = true;
                    break;
                case Keys.Up:
                    Nudge(0, -step);
                    e.Handled = true;
                    break;
                case Keys.Down:
                    Nudge(0, step);
                    e.Handled = true;
                    break;
            }
        }

        protected override bool IsInputKey(Keys keyData)
        {
            var code = keyData & Keys.KeyCode;
            return code is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(keyData);
        }

        private void UpdateCursor(Point client)
        {
            if (_image is null || _profile is null || !_overlay)
            {
                Cursor = Cursors.Default;
                return;
            }

            if (_selectedKey is not null && !_selectedIsPoint)
            {
                var handle = HandleHit(client);
                if (handle >= 0)
                {
                    Cursor = handle switch
                    {
                        0 or 4 => Cursors.SizeNWSE,
                        2 or 6 => Cursors.SizeNESW,
                        1 or 5 => Cursors.SizeNS,
                        _ => Cursors.SizeWE
                    };
                    return;
                }
            }

            var (key, _) = HitTest(client);
            Cursor = key is null ? Cursors.Default : Cursors.SizeAll;
        }

        private void BeginDrag(Point client, string key, bool isPoint, int handle)
        {
            if (_profile is null)
            {
                return;
            }

            int[]? original = null;
            if (isPoint)
            {
                if (_profile.Points.TryGetValue(key, out var point))
                {
                    original = [point[0], point[1]];
                }
            }
            else if (_profile.Rectangles.TryGetValue(key, out var rect))
            {
                original = [rect[0], rect[1], rect[2], rect[3]];
            }

            if (original is null)
            {
                return;
            }

            _dragging = true;
            _dragKey = key;
            _dragIsPoint = isPoint;
            _dragHandle = isPoint ? -1 : handle;
            _dragStartClient = client;
            _dragOriginal = original;
            Capture = true;
        }

        private void EndDrag()
        {
            _dragging = false;
            _dragKey = null;
            _dragOriginal = null;
            _dragHandle = -1;
            if (Capture)
            {
                Capture = false;
            }
        }

        private void CancelDrag()
        {
            if (_dragging)
            {
                EndDrag();
            }
        }

        private void ApplyDrag(Point client)
        {
            if (!_dragging || _profile is null || _dragKey is null || _dragOriginal is null)
            {
                return;
            }

            var fit = Fit;
            var standardWidth = _profile.StandardScreen[0];
            var standardHeight = _profile.StandardScreen[1];
            var scaleX = fit.Width / (float)standardWidth;
            var scaleY = fit.Height / (float)standardHeight;
            var deltaX = (int)Math.Round((client.X - _dragStartClient.X) / scaleX);
            var deltaY = (int)Math.Round((client.Y - _dragStartClient.Y) / scaleY);

            if (_dragIsPoint)
            {
                if (!_profile.Points.TryGetValue(_dragKey, out var point))
                {
                    return;
                }

                point[0] = Math.Clamp(_dragOriginal[0] + deltaX, 0, standardWidth);
                point[1] = Math.Clamp(_dragOriginal[1] + deltaY, 0, standardHeight);
                NotifyGeometryChanged();
                return;
            }

            if (!_profile.Rectangles.TryGetValue(_dragKey, out var rect))
            {
                return;
            }

            if (_dragHandle < 0)
            {
                var width = _dragOriginal[2] - _dragOriginal[0];
                var height = _dragOriginal[3] - _dragOriginal[1];
                var x1 = Math.Clamp(_dragOriginal[0] + deltaX, 0, Math.Max(0, standardWidth - width));
                var y1 = Math.Clamp(_dragOriginal[1] + deltaY, 0, Math.Max(0, standardHeight - height));
                rect[0] = x1;
                rect[1] = y1;
                rect[2] = x1 + width;
                rect[3] = y1 + height;
            }
            else
            {
                const int minimumSize = 8;
                var x1 = _dragOriginal[0];
                var y1 = _dragOriginal[1];
                var x2 = _dragOriginal[2];
                var y2 = _dragOriginal[3];
                var left = _dragHandle is 0 or 6 or 7;
                var right = _dragHandle is 2 or 3 or 4;
                var top = _dragHandle is 0 or 1 or 2;
                var bottom = _dragHandle is 4 or 5 or 6;
                if (left)
                {
                    x1 = Math.Clamp(x1 + deltaX, 0, x2 - minimumSize);
                }

                if (right)
                {
                    x2 = Math.Clamp(x2 + deltaX, x1 + minimumSize, standardWidth);
                }

                if (top)
                {
                    y1 = Math.Clamp(y1 + deltaY, 0, y2 - minimumSize);
                }

                if (bottom)
                {
                    y2 = Math.Clamp(y2 + deltaY, y1 + minimumSize, standardHeight);
                }

                rect[0] = x1;
                rect[1] = y1;
                rect[2] = x2;
                rect[3] = y2;
            }

            NotifyGeometryChanged();
        }

        private void Nudge(int deltaX, int deltaY)
        {
            if (_profile is null || _selectedKey is null)
            {
                return;
            }

            var standardWidth = _profile.StandardScreen[0];
            var standardHeight = _profile.StandardScreen[1];
            if (_selectedIsPoint)
            {
                if (!_profile.Points.TryGetValue(_selectedKey, out var point))
                {
                    return;
                }

                point[0] = Math.Clamp(point[0] + deltaX, 0, standardWidth);
                point[1] = Math.Clamp(point[1] + deltaY, 0, standardHeight);
            }
            else
            {
                if (!_profile.Rectangles.TryGetValue(_selectedKey, out var rect))
                {
                    return;
                }

                var width = rect[2] - rect[0];
                var height = rect[3] - rect[1];
                var x1 = Math.Clamp(rect[0] + deltaX, 0, Math.Max(0, standardWidth - width));
                var y1 = Math.Clamp(rect[1] + deltaY, 0, Math.Max(0, standardHeight - height));
                rect[0] = x1;
                rect[1] = y1;
                rect[2] = x1 + width;
                rect[3] = y1 + height;
            }

            NotifyGeometryChanged();
        }

        private void NotifyGeometryChanged()
        {
            Invalidate();
            GeometryChanged?.Invoke();
        }
    }
}
