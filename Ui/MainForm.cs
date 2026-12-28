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
using ZZZManager.Server;

#if DEBUG
namespace ZZZManager.Ui;

/// <summary>
/// Calibration / capture tool (M0) plus the local Manager tab (M1): loopback HTTP server, job
/// queue controls, dry-run switch and an in-app test client that posts to the real endpoints.
/// The calibration view detects the running game window, captures the client area into the
/// calibration folder for each checklist shot, previews (and interactively edits) the layout
/// profile overlay and optionally runs the PP-OCRv5 recognizer over the profile rectangles of
/// the last capture.
/// </summary>
public sealed class MainForm : Form
{
    private const int CaptureHotKeyId = 0x5A5A;
    private const int CancelHotKeyId = 0x5A5B;
    private const string DefaultProcessName = "ZenlessZoneZero";
    private const string CaptureHotKeyText = "Ctrl+Shift+F9";
    private const string CancelHotKeyText = "Ctrl+Alt+Q";
    private const string BaseTitle = "ZZZ Manager — Calibration (M0) & Server (M1)";
    private const string TestHintDefault =
        "Send posts the JSON to the real local HTTP server, polls /status and fetches /result.";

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
    private readonly Button _showGrayButton = new();
    private readonly Button _agentCycleButton = new();
    private readonly CheckBox _overlayCheck = new();
    private readonly CheckBox _autoAdvanceCheck = new();

    // Equipment tab recognition test (M4).
    private readonly Button _equipTabButton = new();
    private readonly TextBox _equipAgentBox = new();
    private readonly NumericUpDown _equipSlotSpin = new();
    private readonly TextBox _equipSetBox = new();
    private readonly TextBox _equipRarityBox = new();
    private readonly TextBox _equipLevelBox = new();
    private readonly TextBox _equipMainStatBox = new();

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
    private readonly Button _addPointButton = new();
    private readonly Button _addRectButton = new();
    private readonly Button _removeTargetButton = new();
    private readonly Label _dirtyLabel = new();
    private readonly Label _selectionInfoLabel = new();

    // Manager server + test panel controls (M1).
    private readonly NumericUpDown _serverPortSpin = new();
    private readonly CheckBox _serverEnabledCheck = new();
    private readonly CheckBox _serverDryRunCheck = new();
    private readonly CheckBox _serverFiltersCheck = new();
    private readonly Button _serverToggleButton = new();
    private readonly Button _scanVerifyButton = new();
    private readonly Label _serverStatusLabel = new();
    private readonly ComboBox _filterContextCombo = new();
    private readonly TextBox _filterSetsBox = new();
    private readonly TextBox _filterPartitionsBox = new();
    private readonly CheckBox _filterAllSetsCheck = new();
    private readonly CheckBox _filterTestDryRunCheck = new();
    private readonly Button _filterTestButton = new();
    private readonly Label _filterTestStatusLabel = new();
    private readonly TextBox _tuneTestSetBox = new();
    private readonly ComboBox _tuneTestPartitionCombo = new();
    private readonly TextBox _tuneTestMainStatBox = new();
    private readonly ComboBox _tuneTestCountCombo = new();
    private readonly ComboBox _tuneTestAfterCombo = new();
    private readonly CheckBox _tuneTestDryRunCheck = new();
    private readonly Button _tuneTestButton = new();
    private readonly Label _tuneTestStatusLabel = new();
    private readonly TextBox _upgradeTestAgentBox = new();
    private readonly NumericUpDown _upgradeTestSlotSpin = new();
    private readonly TextBox _upgradeTestSetBox = new();
    private readonly TextBox _upgradeTestRarityBox = new();
    private readonly TextBox _upgradeTestLevelBox = new();
    private readonly TextBox _upgradeTestMainStatBox = new();
    private readonly TextBox _upgradeTestSubstatsBox = new();
    private readonly TextBox _upgradeTestTargetBox = new();
    private readonly CheckBox _upgradeTestDryRunCheck = new();
    private readonly Button _upgradeTestButton = new();
    private readonly Label _upgradeTestStatusLabel = new();
    private readonly CheckBox _dismantleTestDryRunCheck = new();
    private readonly Button _dismantleTestButton = new();
    private readonly Label _dismantleTestStatusLabel = new();
    private readonly TextBox _originsBox = new();
    private readonly ComboBox _testEndpointCombo = new();
    private readonly Button _testLoadExampleButton = new();
    private readonly Button _testSendButton = new();
    private readonly Button _testCancelButton = new();
    private readonly Label _testHintLabel = new();
    private readonly TextBox _testRequestBox = new();
    private readonly TextBox _testResponseBox = new();
    private readonly TextBox _managerLogBox = new();

    private readonly ManagerSettings _managerSettings;
    private readonly GameCatalogs _catalogs;
    private readonly JobEngine _jobEngine;
    private readonly WarehouseActionExecutor _actionExecutor;
    private readonly GameWarehouseActionSource _actionSource;
    private readonly EquipmentActionExecutor _equipmentExecutor;
    private readonly GameTuneActionSource _tuneSource;
    private readonly DriveDiscTuneExecutor _tuneExecutor;
    private readonly DiscUpgradeExecutor _upgradeExecutor;
    private readonly DiscDismantleExecutor _dismantleExecutor;
    private readonly GameDismantleActionSource _dismantleSource;
    private readonly GameEquipmentActionSource _equipmentSource;
    private readonly ManagerInstructionExecutor _instructionExecutor;
    private readonly ManagerServer _managerServer;
    private readonly WaitTelemetry _waitTelemetry = new();
    private readonly FailureDiagnostics _diagnostics = new();
    private readonly HttpClient _serverHttp = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(10),
    };
    private readonly System.Windows.Forms.Timer _managerTimer = new() { Interval = 500 };
    private CancellationTokenSource? _testJobPollCts;
    private volatile string _serverProcessName = DefaultProcessName;
    private bool _populatingManager;
    private bool _testJobRunning;
    private bool _verifyScanRunning;
    private bool _filterTestRunning;
    private bool _tuneTestRunning;
    private bool _upgradeTestRunning;
    private bool _dismantleTestRunning;
    private readonly ZodFeedClient _zodFeed = new();

    private CancellationTokenSource? _testCts;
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

        _managerSettings = ManagerSettings.Load();
        _catalogs = GameCatalogs.LoadDefault();
        var scanOptions = new ScanOptions();
        _actionSource = new GameWarehouseActionSource(scanOptions, _catalogs, AppendManagerLog, _waitTelemetry);
        _actionExecutor = new WarehouseActionExecutor(_actionSource)
        {
            MaxSelectedSets = _profile.Filter?.MaxSelectedSets ?? DriveDiscFilterPlanner.DefaultMaxSelectedSets,
            TotalCatalogSets = _catalogs.DiscSetNames.Count,
            UseInGameFilters = _managerSettings.UseInGameFilters,
        };
        _equipmentSource = new GameEquipmentActionSource(scanOptions, _catalogs, AppendManagerLog, _waitTelemetry);
        _equipmentExecutor = new EquipmentActionExecutor(_equipmentSource)
        {
            UseInGameFilters = _managerSettings.UseInGameFilters,
            Log = AppendManagerLog,
        };
        _tuneSource = new GameTuneActionSource(scanOptions, _catalogs, AppendManagerLog, _waitTelemetry);
        _tuneExecutor = new DriveDiscTuneExecutor(_tuneSource)
        {
            Log = AppendManagerLog,
        };
        _upgradeExecutor = new DiscUpgradeExecutor(_equipmentSource)
        {
            UseInGameFilters = _managerSettings.UseInGameFilters,
            Log = AppendManagerLog,
            LiveMaterialsProvider = () => _zodFeed.Status == ZodFeedStatus.Connected ? _zodFeed.Context.Materials : null,
        };
        _dismantleSource = new GameDismantleActionSource(scanOptions, _catalogs, AppendManagerLog, _waitTelemetry);
        _dismantleExecutor = new DiscDismantleExecutor(_dismantleSource)
        {
            Log = AppendManagerLog,
        };
        _instructionExecutor = new ManagerInstructionExecutor(_actionExecutor, _equipmentExecutor, _tuneExecutor, _upgradeExecutor, _dismantleExecutor);
        _jobEngine = new JobEngine(_instructionExecutor, _catalogs, _managerSettings);
        _managerServer = new ManagerServer(_jobEngine, _managerSettings, IsGameProcessRunning);
        _jobEngine.Log += AppendManagerLog;
        _managerServer.Log += AppendManagerLog;
        _diagnostics.ProcessName = DefaultProcessName;
        _diagnostics.WaitTelemetry = _waitTelemetry;
        _diagnostics.Log += AppendManagerLog;
        _jobEngine.InstructionFailed += failure => _diagnostics.CaptureFailure(failure);
        _zodFeed.Log += AppendManagerLog;
        _zodFeed.Start();

        try
        {
            if (Icon.ExtractAssociatedIcon(AppInfo.ExecutablePath) is { } appIcon)
            {
                Icon = appIcon;
            }
        }
        catch
        {
            // Keep the default window icon if the executable icon cannot be read.
        }

        Text = BaseTitle;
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
        SetDirty(false);
        PopulateManagerControls();
        _managerTimer.Tick += (_, _) => RefreshManagerStatus();
        _managerTimer.Start();
        RefreshManagerStatus();

        SelectShot(FirstMissingShotId() ?? CalibrationChecklist.Shots[0].Id);
        AppendLog($"Calibration captures folder: {_captureRoot}");
        AppendLog($"Profile file version {_profiles.Version}; {_profiles.Profiles.Count} profile(s).");
    }

    // ---------------------------------------------------------------------------------------------
    // Layout construction
    // ---------------------------------------------------------------------------------------------

    private void BuildLayout()
    {
        var tabs = new TabControl
        {
            Dock = DockStyle.Fill
        };
        var calibrationPage = new TabPage("Calibration & capture (M0)")
        {
            UseVisualStyleBackColor = true
        };
        var managerPage = new TabPage("Manager server & test panel (M1)")
        {
            UseVisualStyleBackColor = true
        };
        tabs.TabPages.Add(calibrationPage);
        tabs.TabPages.Add(managerPage);
        Controls.Add(tabs);

        var mainSplit = new SplitContainer
        {
            Dock = DockStyle.Fill,
            FixedPanel = FixedPanel.Panel1,
            SplitterWidth = 6,
            BackColor = Color.FromArgb(60, 60, 66)
        };
        calibrationPage.Controls.Add(mainSplit);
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

        managerPage.Controls.Add(BuildManagerTab());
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

        _showGrayButton.Text = "Show last agent-name grayscale crop";
        _showGrayButton.AutoSize = true;
        _showGrayButton.Enabled = false;
        _showGrayButton.Click += (_, _) => ShowLastGrayCrop();
        buttons.Controls.Add(_showGrayButton);

        _agentCycleButton.Text = "Agent-name cycle test (live)";
        _agentCycleButton.AutoSize = true;
        _agentCycleButton.Padding = new Padding(6, 3, 6, 3);
        _agentCycleButton.Click += (_, _) => _ = RunAgentCycleTestAsync();
        buttons.Controls.Add(_agentCycleButton);

        _equipTabButton.Text = "Equipment tab test (live)";
        _equipTabButton.AutoSize = true;
        _equipTabButton.Padding = new Padding(6, 3, 6, 3);
        _equipTabButton.Margin = new Padding(8, 0, 3, 0);
        _equipTabButton.Click += (_, _) => _ = RunEquipTabTestAsync();

        var equipLabel = new Label { AutoSize = true, Text = "Agent:", Margin = new Padding(6, 6, 3, 0) };
        _equipAgentBox.Text = "Ben";
        _equipAgentBox.Width = 80;
        _equipAgentBox.Margin = new Padding(0, 6, 8, 0);
        var slotLabel = new Label { AutoSize = true, Text = "Slot:", Margin = new Padding(6, 6, 3, 0) };
        _equipSlotSpin.Minimum = 1;
        _equipSlotSpin.Maximum = 6;
        _equipSlotSpin.Value = 1;
        _equipSlotSpin.Width = 50;
        _equipSlotSpin.Margin = new Padding(0, 6, 8, 0);
        var setLabel = new Label { AutoSize = true, Text = "Set:", Margin = new Padding(6, 6, 3, 0) };
        _equipSetBox.Text = "WoodpeckerElectro";
        _equipSetBox.Width = 110;
        _equipSetBox.Margin = new Padding(0, 6, 8, 0);
        var rarityLabel = new Label { AutoSize = true, Text = "Rarity:", Margin = new Padding(6, 6, 3, 0) };
        _equipRarityBox.Text = "S";
        _equipRarityBox.Width = 36;
        _equipRarityBox.Margin = new Padding(0, 6, 8, 0);
        var levelLabel = new Label { AutoSize = true, Text = "Level:", Margin = new Padding(6, 6, 3, 0) };
        _equipLevelBox.Text = "15";
        _equipLevelBox.Width = 40;
        _equipLevelBox.Margin = new Padding(0, 6, 8, 0);
        var mainStatLabel = new Label { AutoSize = true, Text = "MainStat:", Margin = new Padding(6, 6, 3, 0) };
        _equipMainStatBox.Text = "atk_";
        _equipMainStatBox.Width = 64;
        _equipMainStatBox.Margin = new Padding(0, 6, 0, 0);

        buttons.Controls.Add(_equipTabButton);
        buttons.Controls.Add(equipLabel);
        buttons.Controls.Add(_equipAgentBox);
        buttons.Controls.Add(slotLabel);
        buttons.Controls.Add(_equipSlotSpin);
        buttons.Controls.Add(setLabel);
        buttons.Controls.Add(_equipSetBox);
        buttons.Controls.Add(rarityLabel);
        buttons.Controls.Add(_equipRarityBox);
        buttons.Controls.Add(levelLabel);
        buttons.Controls.Add(_equipLevelBox);
        buttons.Controls.Add(mainStatLabel);
        buttons.Controls.Add(_equipMainStatBox);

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

        _addPointButton.Text = "Add point…";
        _addPointButton.AutoSize = true;
        _addPointButton.Margin = new Padding(8, 1, 3, 1);
        _addPointButton.Click += (_, _) => AddProfileTarget(isPoint: true);
        row.Controls.Add(_addPointButton);

        _addRectButton.Text = "Add rect…";
        _addRectButton.AutoSize = true;
        _addRectButton.Margin = new Padding(3, 1, 3, 1);
        _addRectButton.Click += (_, _) => AddProfileTarget(isPoint: false);
        row.Controls.Add(_addRectButton);

        _removeTargetButton.Text = "Remove";
        _removeTargetButton.AutoSize = true;
        _removeTargetButton.Margin = new Padding(3, 1, 3, 1);
        _removeTargetButton.Click += (_, _) => RemoveProfileTarget();
        row.Controls.Add(_removeTargetButton);

        _dirtyLabel.AutoSize = true;
        _dirtyLabel.Text = "Saved";
        _dirtyLabel.Margin = new Padding(8, 6, 3, 3);
        row.Controls.Add(_dirtyLabel);

        _selectionInfoLabel.AutoSize = true;
        _selectionInfoLabel.ForeColor = Color.FromArgb(0, 90, 150);
        _selectionInfoLabel.Margin = new Padding(10, 6, 3, 3);
        row.Controls.Add(_selectionInfoLabel);
        layout.Controls.Add(row, 0, 0);

        var hint = new Label
        {
            AutoSize = true,
            ForeColor = Color.DimGray,
            Margin = new Padding(3, 4, 3, 0),
            Text = "Click a rectangle/point to select it. Ctrl+click toggles targets in/out of the selection " +
                "(Shift+click adds); dragging any selected target, or using the arrow keys (Shift = 10 px), " +
                "moves every selected target together. Drag a white square handle to resize (single rectangle " +
                "only). Yellow dots are the disc grid cells: drag any dot to move the whole grid; drag the " +
                "yellow squares between the first two dots of the first row/column to change column/row " +
                "spacing (arrow keys fine-tune when driveDiscStep is selected). X1/Y1/X2/Y2 edit the primary " +
                "target. Esc clears the selection. Use Add point…/Add rect…/Remove to extend the profile. " +
                "Run OCR on preview to test."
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

        _serverProcessName = processName;
        _diagnostics.ProcessName = processName;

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
            _serverProcessName = processName;
            _diagnostics.ProcessName = processName;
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
        _preview.ClearSelection();
        UpdateSelectionInfo(0);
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

    private ProfileTarget? CurrentTarget => _targetCombo.SelectedItem is ProfileTarget target ? target : null;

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

    private static IEnumerable<ProfileTarget> EnumerateTargets(ScanProfile profile)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in profile.OrderedRoiKeys())
        {
            if (profile.Rectangles.ContainsKey(key) && seen.Add(key))
            {
                yield return new ProfileTarget(key, false);
            }
        }

        foreach (var key in profile.Rectangles.Keys.Where(key => !seen.Contains(key)).OrderBy(key => key, StringComparer.Ordinal))
        {
            seen.Add(key);
            yield return new ProfileTarget(key, false);
        }

        foreach (var key in profile.Points.Keys.OrderBy(key => key, StringComparer.Ordinal))
        {
            yield return new ProfileTarget(key, true);
        }
    }

    private void OnTargetComboChanged()
    {
        if (_updatingEditor)
        {
            return;
        }

        if (_targetCombo.SelectedItem is ProfileTarget target)
        {
            _preview.SetSelection(target);
            UpdateSelectionInfo(1);
        }
        else
        {
            _preview.ClearSelection();
            UpdateSelectionInfo(0);
        }

        UpdateEditorFieldsFromSelection();
    }

    private void OnPreviewSelectionChanged(ProfileTarget? primary, int count)
    {
        _updatingEditor = true;
        try
        {
            if (primary is null)
            {
                _targetCombo.SelectedIndex = -1;
            }
            else
            {
                for (var i = 0; i < _targetCombo.Items.Count; i++)
                {
                    if (_targetCombo.Items[i] is ProfileTarget target && target == primary.Value)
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

        UpdateSelectionInfo(count);
        UpdateEditorFieldsFromSelection();
    }

    private void UpdateSelectionInfo(int count)
    {
        _selectionInfoLabel.Text = count > 1
            ? $"{count} targets selected — drag or arrows move all"
            : "";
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

            if (target is not { } selected)
            {
                return;
            }

            if (selected.IsPoint && _profile.Points.TryGetValue(selected.Key, out var point))
            {
                _x1Spin.Value = Math.Clamp(point[0], 0, standardScreen[0]);
                _y1Spin.Value = Math.Clamp(point[1], 0, standardScreen[1]);
                _x2Spin.Value = 0;
                _y2Spin.Value = 0;
            }
            else if (!selected.IsPoint && _profile.Rectangles.TryGetValue(selected.Key, out var rect))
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
        if (target is not { } selected)
        {
            return;
        }

        var standardScreen = _profile.StandardScreen;
        if (selected.IsPoint && _profile.Points.TryGetValue(selected.Key, out var point))
        {
            var nextX = Math.Clamp((int)_x1Spin.Value, 0, standardScreen[0]);
            var nextY = Math.Clamp((int)_y1Spin.Value, 0, standardScreen[1]);
            if (selected.Key == "driveDiscStep"
                && _profile.Points.TryGetValue("driveDiscOffset", out var offset)
                && offset.Length >= 2
                && point.Length >= 2)
            {
                // The first grid cell is offset + step (+ selection center offset). Keep that
                // anchor fixed when the step is typed in, exactly like dragging the spacing handle.
                nextX = Math.Clamp(nextX, 1, Math.Max(1, point[0] + offset[0]));
                nextY = Math.Clamp(nextY, 1, Math.Max(1, point[1] + offset[1]));
                offset[0] += point[0] - nextX;
                offset[1] += point[1] - nextY;
            }

            point[0] = nextX;
            point[1] = nextY;
        }
        else if (!selected.IsPoint && _profile.Rectangles.TryGetValue(selected.Key, out var rect))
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

        _preview.InvalidateDisplayLayout();
        SetDirty(true);
    }

    private void AddProfileTarget(bool isPoint)
    {
        var baseName = isPoint ? "newPoint" : "newRect";
        var suggestion = baseName + "1";
        for (var index = 1; _profile.Points.ContainsKey(suggestion) || _profile.Rectangles.ContainsKey(suggestion); index++)
        {
            suggestion = baseName + (index + 1);
        }

        var key = PromptTargetKey(
            isPoint ? "Add point" : "Add rectangle",
            isPoint
                ? "Point key (for example driveDiscTab, scrollBarTop, discSlot1):"
                : "Rectangle key (for example warehouseTitle, detailPanel):",
            suggestion);
        if (key is null)
        {
            return;
        }

        key = key.Trim();
        if (key.Length == 0)
        {
            MessageBox.Show(this, "A target key is required.", "Add target", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (_profile.Points.ContainsKey(key) || _profile.Rectangles.ContainsKey(key))
        {
            MessageBox.Show(
                this,
                $"Target '{key}' already exists in profile '{_profile.Name}'.",
                "Add target",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        var centerX = _profile.StandardScreen[0] / 2;
        var centerY = _profile.StandardScreen[1] / 2;
        if (isPoint)
        {
            _profile.Points[key] = [centerX, centerY];
        }
        else
        {
            _profile.Rectangles[key] = [centerX - 100, centerY - 20, centerX + 100, centerY + 20];
        }

        SelectTarget(new ProfileTarget(key, isPoint));
        _preview.InvalidateDisplayLayout();
        SetDirty(true);
        AppendLog($"Added {(isPoint ? "point" : "rectangle")} '{key}' at screen centre — drag it into place, then Save profile.");
    }

    private void RemoveProfileTarget()
    {
        if (CurrentTarget is not { } target)
        {
            return;
        }

        var kind = target.IsPoint ? "point" : "rectangle";
        var answer = MessageBox.Show(
            this,
            $"Remove {kind} '{target.Key}' from profile '{_profile.Name}'?",
            "Remove target",
            MessageBoxButtons.OKCancel,
            MessageBoxIcon.Question);
        if (answer != DialogResult.OK)
        {
            return;
        }

        var removed = target.IsPoint
            ? _profile.Points.Remove(target.Key)
            : _profile.Rectangles.Remove(target.Key);
        if (!removed)
        {
            return;
        }

        _preview.ClearSelection();
        UpdateSelectionInfo(0);
        PopulateTargets();
        _preview.InvalidateDisplayLayout();
        SetDirty(true);
        AppendLog($"Removed {kind} '{target.Key}' from profile '{_profile.Name}'.");
    }

    private void SelectTarget(ProfileTarget target)
    {
        PopulateTargets();
        for (var i = 0; i < _targetCombo.Items.Count; i++)
        {
            if (_targetCombo.Items[i] is ProfileTarget item && item == target)
            {
                _targetCombo.SelectedIndex = i;
                break;
            }
        }
    }

    private string? PromptTargetKey(string title, string prompt, string suggested)
    {
        using var dialog = new Form
        {
            Text = title,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false,
            ClientSize = new Size(360, 108)
        };
        var label = new Label
        {
            Text = prompt,
            AutoSize = true,
            Location = new Point(12, 12)
        };
        var box = new TextBox
        {
            Text = suggested,
            Location = new Point(12, 36),
            Width = 336
        };
        var ok = new Button
        {
            Text = "OK",
            DialogResult = DialogResult.OK,
            Location = new Point(188, 72),
            AutoSize = true
        };
        var cancel = new Button
        {
            Text = "Cancel",
            DialogResult = DialogResult.Cancel,
            Location = new Point(272, 72),
            AutoSize = true
        };
        dialog.Controls.Add(label);
        dialog.Controls.Add(box);
        dialog.Controls.Add(ok);
        dialog.Controls.Add(cancel);
        dialog.AcceptButton = ok;
        dialog.CancelButton = cancel;
        return dialog.ShowDialog(this) == DialogResult.OK ? box.Text.Trim() : null;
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
            _preview.ClearSelection();
            UpdateSelectionInfo(0);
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

    private void ShowLastGrayCrop()
    {
        var gray = AgentNameRecognizer.LastGrayBitmap;
        if (gray is null)
        {
            _ocrBox.Text = "No agent-name grayscale crop available yet. Run the agent-name cycle test or equipment tab test first.";
            return;
        }

        _preview.SetImage((Bitmap)gray.Clone());
        _preview.SetPlaceholder("Agent-name header region (grayscale, segmented into lines before OCR). Run a test to refresh.");
        _ocrBox.Text = $"Showing last agent-name grayscale crop ({gray.Width}x{gray.Height}).";
        AppendLog(_ocrBox.Text);
        _showGrayButton.Enabled = true;
    }

    private async Task RunAgentCycleTestAsync()
    {
        if (_busy)
        {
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

        var profile = _profile;
        if (profile is null)
        {
            _ocrBox.Text = "No layout profile selected.";
            return;
        }

        if (!profile.Rectangles.TryGetValue("agentNameHeader", out var headerRect) ||
            !profile.Points.TryGetValue("agentBarRightArrow", out var arrow))
        {
            _ocrBox.Text = "Profile is missing agentNameHeader rectangle or agentBarRightArrow point. Add them in the profile editor.";
            AppendLog(_ocrBox.Text);
            return;
        }

        var maxClicks = 80;
        var settleMs = 400;
        var header = new Rectangle(headerRect[0], headerRect[1], headerRect[2] - headerRect[0], headerRect[3] - headerRect[1]);

        _testCts?.Dispose();
        _testCts = new CancellationTokenSource();

        _busy = true;
        _agentCycleButton.Enabled = false;
        _ocrButton.Enabled = false;
        Cursor = Cursors.WaitCursor;

        var sb = new StringBuilder();
        void LogLine(string line)
        {
            sb.AppendLine(line);
            AppendLog(line);
        }

        try
        {
            _recognizer ??= new PaddleOcrRecognizer(AppPaths.ModelFile, AppPaths.CharacterDictFile, intraOpThreads: 2);

            using var window = GameWindow.Find(_processBox.Text.Trim());
            window.ConfigureCaptureMode(CaptureMode.Gdi, null);
            window.BringToFront();

            string? firstKey = null;
            var consecutiveFailures = 0;

            for (var step = 0; step < maxClicks; step++)
            {
                _testCts.Token.ThrowIfCancellationRequested();
                using var frame = window.CaptureFrame(window.ClientScreenRect);
                using var bitmap = frame.ToBitmap();
                var scaled = CaptureInspector.ScaleProfileRect(profile, header, bitmap.Size);
                var match = AgentNameRecognizer.Recognize(bitmap, scaled, _catalogs, _recognizer);
                if (step == 0)
                {
                    LogLine($"header rect=[{scaled.X},{scaled.Y} {scaled.Width}x{scaled.Height}] on {bitmap.Width}x{bitmap.Height} capture");
                }
            var line = match.Recognized
                ? $"{match.AgentKey} ({match.AgentName}) raw=\"{match.RawText}\""
                : $"UNREADABLE ({match.Problem ?? "no text"})";
            LogLine($"step={step:D2} name={line}");
            if (match.Recognized)
            {
                consecutiveFailures = 0;
                if (firstKey is null)
                {
                    firstKey = match.AgentKey;
                    LogLine($"first={firstKey}");
                }
                else if (step > 0 && string.Equals(match.AgentKey, firstKey, StringComparison.OrdinalIgnoreCase))
                {
                    LogLine($"cycled back to {firstKey} after {step} right-arrow clicks");
                    _ocrBox.Text = sb.ToString();
                    return;
                }
            }
            else
            {
                consecutiveFailures++;
                if (consecutiveFailures >= 8)
                {
                    LogLine("error=too many consecutive unreadable agent names — tune the agentNameHeader rectangle.");
                    break;
                }
            }

                if (step + 1 < maxClicks)
                {
                    var cx = (int)Math.Round(arrow[0] * window.ClientScreenRect.Width / (double)profile.StandardScreen[0]);
                    var cy = (int)Math.Round(arrow[1] * window.ClientScreenRect.Height / (double)profile.StandardScreen[1]);
                    var screen = new Point(window.ClientScreenRect.X + cx, window.ClientScreenRect.Y + cy);
                    window.LeftClick(screen, Math.Max(0, profile.ClickDelayMs));
                    await Task.Delay(settleMs);
                }
            }

            LogLine($"error=did not cycle back to {firstKey} within {maxClicks} clicks");
        }
        catch (OperationCanceledException)
        {
            LogLine("agent-cycle test cancelled by user.");
        }
        catch (Exception ex)
        {
            LogLine($"agent-cycle test failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            _ocrBox.Text = sb.ToString();
            Cursor = Cursors.Default;
            _agentCycleButton.Enabled = true;
            _ocrButton.Enabled = true;
            _showGrayButton.Enabled = AgentNameRecognizer.LastGrayBitmap is not null;
            _busy = false;
            _testCts?.Dispose();
            _testCts = null;
        }
    }

    private async Task RunEquipTabTestAsync()
    {
        if (_busy)
        {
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

        var profile = _profile;
        if (profile is null)
        {
            _ocrBox.Text = "No layout profile selected.";
            return;
        }

        var requiredPoints = new[] { "equipmentTab", $"discSlot{(int)_equipSlotSpin.Value}" };
        var missing = new List<string>();
        foreach (var key in requiredPoints)
        {
            if (!profile.Points.ContainsKey(key)) missing.Add(key);
        }
        foreach (var key in new[] { "agentNameHeader", "discGridRect", "name", "level", "mainStat", "mainStatValue", "subStat1", "subStatValue1", "subStat2", "subStatValue2", "subStat3", "subStatValue3", "subStat4", "subStatValue4" })
        {
            if (!profile.Rectangles.ContainsKey(key)) missing.Add(key);
        }
        if (missing.Count > 0)
        {
            _ocrBox.Text = "Profile is missing: " + string.Join(", ", missing) + ". Add them in the profile editor.";
            AppendLog(_ocrBox.Text);
            return;
        }

        var agentKey = _equipAgentBox.Text.Trim();
        if (agentKey.Length == 0)
        {
            _ocrBox.Text = "Enter an agent key (e.g. Ben).";
            return;
        }

        var setKey = _equipSetBox.Text.Trim();
        var rarity = _equipRarityBox.Text.Trim();
        if (rarity.Length == 0) rarity = "S";
        var levelOpt = _equipLevelBox.Text.Trim();
        if (!int.TryParse(levelOpt, out var level) || level < 1 || level > 15)
        {
            _ocrBox.Text = "Enter a valid level (1-15).";
            return;
        }
        var mainStatKey = _equipMainStatBox.Text.Trim();
        if (mainStatKey.Length == 0)
        {
            _ocrBox.Text = "Enter a main stat key (e.g. atk_).";
            return;
        }

        var slotNumber = (int)_equipSlotSpin.Value;

        var sb = new StringBuilder();
        void LogLine(string line)
        {
            sb.AppendLine(line);
            AppendLog(line);
        }

        LogLine($"equip-tab test: agent={agentKey} slot={slotNumber} target={setKey}[{slotNumber}] {rarity} Lv.{level} {mainStatKey}");

        _testCts?.Dispose();
        _testCts = new CancellationTokenSource();

        _busy = true;
        _equipTabButton.Enabled = false;
        _ocrButton.Enabled = false;
        Cursor = Cursors.WaitCursor;

        try
        {
            using var recognizer = new PaddleOcrRecognizer(AppPaths.ModelFile, AppPaths.CharacterDictFile, intraOpThreads: 2);
            var catalogs = GameCatalogs.LoadDefault();

            using var window = GameWindow.Find(_processBox.Text.Trim());
            window.ConfigureCaptureMode(CaptureMode.Gdi, null);
            window.BringToFront();

            // 1. Confirm the expected agent is on screen via name header OCR.
            using var frame0 = window.CaptureFrame(window.ClientScreenRect);
            using var bitmap0 = frame0.ToBitmap();
            var headerRect = CaptureInspector.ScaleProfileRect(profile, new Rectangle(
                profile.Rectangles["agentNameHeader"][0], profile.Rectangles["agentNameHeader"][1],
                profile.Rectangles["agentNameHeader"][2] - profile.Rectangles["agentNameHeader"][0],
                profile.Rectangles["agentNameHeader"][3] - profile.Rectangles["agentNameHeader"][1]), bitmap0.Size);
            LogLine($"header rect=[{headerRect.X},{headerRect.Y} {headerRect.Width}x{headerRect.Height}] on {bitmap0.Width}x{bitmap0.Height} capture");
            var nameResult = AgentNameRecognizer.Recognize(bitmap0, headerRect, catalogs, recognizer);
            if (!nameResult.Recognized)
            {
                LogLine($"agent name not readable: {nameResult.Problem}");
                _ocrBox.Text = sb.ToString();
                return;
            }
            LogLine($"screen agent={nameResult.AgentKey} ({nameResult.AgentName}) raw=\"{nameResult.RawText}\"");
            if (!string.Equals(nameResult.AgentKey, agentKey, StringComparison.OrdinalIgnoreCase))
            {
                LogLine($"expected agent {agentKey}, screen shows {nameResult.AgentKey} — aborting.");
                _ocrBox.Text = sb.ToString();
                return;
            }

            // 2. Open the Equipment tab.
            var tabPoint = profile.Points["equipmentTab"];
            var tabScreen = new Point(
                window.ClientScreenRect.X + (int)Math.Round(tabPoint[0] * window.ClientScreenRect.Width / (double)profile.StandardScreen[0]),
                window.ClientScreenRect.Y + (int)Math.Round(tabPoint[1] * window.ClientScreenRect.Height / (double)profile.StandardScreen[1]));
            LogLine($"clicking Equipment tab at {tabScreen.X},{tabScreen.Y}");
            if (!await UiPanelWaits.ClickAndWaitForPanelChangeAsync(
                    window, profile, tabScreen, UiPanelWaits.EquipmentTabProbe, _testCts.Token))
            {
                LogLine("Equipment tab did not open — tune equipmentTab point.");
                _ocrBox.Text = sb.ToString();
                return;
            }
            LogLine("Equipment tab opened.");

            // 3. Select the target slot. Entering the Equipment tab does not show the disc list by
            //    itself: a disc slot (the six loadout slots on the wheel) must be clicked first.
            var slotKey = $"discSlot{slotNumber}";
            var slotPoint = profile.Points[slotKey];
            var slotScreen = new Point(
                window.ClientScreenRect.X + (int)Math.Round(slotPoint[0] * window.ClientScreenRect.Width / (double)profile.StandardScreen[0]),
                window.ClientScreenRect.Y + (int)Math.Round(slotPoint[1] * window.ClientScreenRect.Height / (double)profile.StandardScreen[1]));
            var gridCoords = profile.Rectangles["discGridRect"];
            var gridProbe = Rectangle.FromLTRB(gridCoords[0], gridCoords[1], gridCoords[2], gridCoords[3]);
            var listOpened = false;
            for (var attempt = 0; attempt < 2 && !listOpened; attempt++)
            {
                if (attempt > 0)
                {
                    LogLine($"slot {slotNumber} disc list still closed — retrying slot click.");
                    await Task.Delay(300, _testCts.Token);
                }

                LogLine($"clicking slot {slotNumber} at {slotScreen.X},{slotScreen.Y}");
                listOpened = await UiPanelWaits.ClickAndWaitForPanelChangeAsync(
                    window, profile, slotScreen, gridProbe, _testCts.Token);
            }
            if (!listOpened)
            {
                LogLine($"disc list for slot {slotNumber} did not open — tune discSlot{slotNumber} point.");
                _ocrBox.Text = sb.ToString();
                return;
            }
            LogLine($"slot {slotNumber} disc list opened.");

            // 4. Page through the disc list, reading each tile's detail panel.
            var gridRect = profile.Rectangles["discGridRect"];
            var grid = new Rectangle(gridRect[0], gridRect[1], gridRect[2] - gridRect[0], gridRect[3] - gridRect[1]);
            var columns = Math.Max(1, profile.VisibleColumns);
            var rows = Math.Max(1, profile.VisibleRows);
            var cellW = grid.Width / columns;
            var cellH = grid.Height / rows;

            // The agent Equipment disc list is a 4x5 viewport without game-driven auto-scroll.
            // One wheel notch scrolls one row, so advance one full page by rolling it by
            // `rows` notches (5 notches for the current 5-row page).
            var wheelArea = profile.Points.TryGetValue("listWheelArea", out var wheelAreaPoint)
                && wheelAreaPoint.Length == 2
                ? wheelAreaPoint
                : new[] { grid.Left + grid.Width / 2, grid.Top + grid.Height / 2 };
            var wheelScreen = new Point(
                window.ClientScreenRect.X + (int)Math.Round(wheelArea[0] * window.ClientScreenRect.Width / (double)profile.StandardScreen[0]),
                window.ClientScreenRect.Y + (int)Math.Round(wheelArea[1] * window.ClientScreenRect.Height / (double)profile.StandardScreen[1]));

            var target = new DiscDto
            {
                SetKey = setKey,
                SlotKey = slotNumber.ToString(),
                Rarity = rarity,
                Level = level,
                MainStatKey = mainStatKey,
                Substats = new List<DiscSubstatDto>()
            };

            var maxPages = 100;
            var pagesScanned = 0;
            var discsRead = 0;
            var found = false;

            for (var page = 0; page < maxPages; page++)
            {
                _testCts.Token.ThrowIfCancellationRequested();
                pagesScanned++;

                var pageFound = false;
                for (var row = 0; row < rows && !pageFound; row++)
                {
                    for (var col = 0; col < columns; col++)
                    {
                        var tileCenter = new Point(
                            grid.Left + col * cellW + cellW / 2,
                            grid.Top + row * cellH + cellH / 2);
                        var tileScaleX = window.ClientScreenRect.Width / (double)profile.StandardScreen[0];
                        var tileScaleY = window.ClientScreenRect.Height / (double)profile.StandardScreen[1];
                        var screenTile = new Point(
                            window.ClientScreenRect.X + (int)Math.Round(tileCenter.X * tileScaleX),
                            window.ClientScreenRect.Y + (int)Math.Round(tileCenter.Y * tileScaleY));
                        await UiPanelWaits.ClickAndWaitForPanelChangeAsync(
                            window, profile, screenTile, UiPanelWaits.DetailPanelProbe, _testCts.Token);

                        using var detailFrame = window.CaptureFrame(window.ClientScreenRect);
                        using var detailBitmap = detailFrame.ToBitmap();

                        var readings = CaptureInspector.RecognizeProfileRois(
                            detailBitmap, profile, recognizer,
                            new[] { "name", "level", "mainStat", "mainStatValue",
                                "subStat1", "subStatValue1", "subStat2", "subStatValue2",
                                "subStat3", "subStatValue3", "subStat4", "subStatValue4" });
                        var texts = readings.ToDictionary(r => r.Key, r => r.Text, StringComparer.Ordinal);
                        var state = DiscStateProbe.Read(detailBitmap, profile);
                        var panel = DiscPanelText.ParsePanel(key => texts.GetValueOrDefault(key));
                        var interpretation = DiscPanelInterpreter.Interpret(catalogs, panel, state.Rarity, slotNumber);

                        if (interpretation.Disc is { } observed)
                        {
                            discsRead++;
                            LogLine($"page {page} tile [{row},{col}]: {observed.SetKey}[{observed.SlotKey}] {observed.Rarity} Lv.{observed.Level} {observed.MainStatKey}");
                            if (DiscMatcher.Matches(target, observed))
                            {
                                LogLine($"MATCH on page {page} tile [{row},{col}]");
                                found = true;
                                pageFound = true;
                                break;
                            }
                        }
                        else
                        {
                            LogLine($"page {page} tile [{row},{col}]: UNREADABLE ({interpretation.ProblemSummary})");
                        }
                    }
                }

                if (found) break;

                if (page + 1 >= maxPages) break;

                // Scroll down by one full page (5 notches for the 5 visible rows) and stop when
                // the grid no longer changes (bottom of the disc list).
                var moved = await UiPanelWaits.ScrollListByNotchesAsync(
                    window, profile, wheelScreen, grid, rows, _testCts.Token);
                if (!moved)
                {
                    LogLine($"reached end of disc list after page {page}.");
                    break;
                }
            }

            LogLine(found ? $"TARGET FOUND after {pagesScanned} page(s), {discsRead} disc(s) read."
                : $"TARGET NOT FOUND after {pagesScanned} page(s), {discsRead} disc(s) read.");
        }
        catch (OperationCanceledException)
        {
            LogLine("equip-tab test cancelled by user.");
        }
        catch (Exception ex)
        {
            LogLine($"equip-tab test failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            _ocrBox.Text = sb.ToString();
            Cursor = Cursors.Default;
            _equipTabButton.Enabled = true;
            _ocrButton.Enabled = true;
            _showGrayButton.Enabled = AgentNameRecognizer.LastGrayBitmap is not null;
            _busy = false;
            _testCts?.Dispose();
            _testCts = null;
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
    // Manager tab (M1): loopback server controls + in-app HTTP test client
    // ---------------------------------------------------------------------------------------------

    private Control BuildManagerTab()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 8,
            Padding = new Padding(8),
            BackColor = SystemColors.Control
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        root.Controls.Add(BuildServerGroup(), 0, 0);
        root.Controls.Add(BuildFilterTestGroup(), 0, 1);
        root.Controls.Add(BuildTuneTestGroup(), 0, 2);
        root.Controls.Add(BuildUpgradeTestGroup(), 0, 3);
        root.Controls.Add(BuildDismantleTestGroup(), 0, 4);
        root.Controls.Add(BuildOriginsGroup(), 0, 5);
        root.Controls.Add(BuildTestPanelGroup(), 0, 6);
        root.Controls.Add(BuildManagerLogGroup(), 0, 7);
        return root;
    }

    private Control BuildServerGroup()
    {
        var group = new GroupBox
        {
            Text = "Local manager server",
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

        row.Controls.Add(MakeLabel("Port:"));
        _serverPortSpin.Minimum = 1;
        _serverPortSpin.Maximum = 65535;
        _serverPortSpin.Increment = 1;
        _serverPortSpin.Width = 80;
        _serverPortSpin.Margin = new Padding(1, 3, 8, 3);
        _serverPortSpin.ValueChanged += (_, _) => OnManagerSettingsChanged();
        row.Controls.Add(_serverPortSpin);

        _serverEnabledCheck.Text = "Manager enabled (accept jobs)";
        _serverEnabledCheck.AutoSize = true;
        _serverEnabledCheck.Margin = new Padding(3, 6, 12, 3);
        _serverEnabledCheck.CheckedChanged += (_, _) => OnManagerSettingsChanged();
        row.Controls.Add(_serverEnabledCheck);

        _serverDryRunCheck.Text = "Dry run (scan + verify, no game input)";
        _serverDryRunCheck.AutoSize = true;
        _serverDryRunCheck.Margin = new Padding(3, 6, 12, 3);
        _serverDryRunCheck.CheckedChanged += (_, _) => OnManagerSettingsChanged();
        row.Controls.Add(_serverDryRunCheck);

        _serverFiltersCheck.Text = "Use in-game filters";
        _serverFiltersCheck.AutoSize = true;
        _serverFiltersCheck.Margin = new Padding(3, 6, 12, 3);
        _serverFiltersCheck.CheckedChanged += (_, _) => OnManagerSettingsChanged();
        row.Controls.Add(_serverFiltersCheck);

        _serverToggleButton.Text = "Start server";
        _serverToggleButton.AutoSize = true;
        _serverToggleButton.Padding = new Padding(6, 2, 6, 2);
        _serverToggleButton.Margin = new Padding(3, 1, 8, 1);
        _serverToggleButton.Click += (_, _) => ToggleManagerServer();
        row.Controls.Add(_serverToggleButton);

        _scanVerifyButton.Text = "Scan warehouse (verify only)";
        _scanVerifyButton.AutoSize = true;
        _scanVerifyButton.Padding = new Padding(6, 2, 6, 2);
        _scanVerifyButton.Margin = new Padding(3, 1, 8, 1);
        _scanVerifyButton.Click += (_, _) => _ = RunVerifyScanAsync();
        row.Controls.Add(_scanVerifyButton);

        _serverStatusLabel.AutoSize = true;
        _serverStatusLabel.ForeColor = Color.DimGray;
        _serverStatusLabel.Margin = new Padding(3, 6, 3, 3);
        row.Controls.Add(_serverStatusLabel);
        layout.Controls.Add(row, 0, 0);

        var hint = new Label
        {
            AutoSize = true,
            ForeColor = Color.DimGray,
            Margin = new Padding(3, 4, 3, 0),
            Text = "The server binds 127.0.0.1 only. Loopback origins (localhost, 127.0.0.1, [::1]) on any port " +
                "are always allowed. Settings are stored in the output folder's Data\\manager_settings.json. " +
                "M3: /lock and /dismantle jobs scan the open Drive Disc storage, match the full fingerprint, " +
                "press T/R and re-read the panel to verify; /equip runs the equip flow; /tune runs Drive Disc Customization. " +
                "The ZOD live feed at ws://127.0.0.1:23313/ws is read for in-app context only."
        };
        layout.Controls.Add(hint, 0, 1);

        group.Controls.Add(layout);
        return group;
    }

    private Control BuildFilterTestGroup()
    {
        var group = new GroupBox
        {
            Text = "In-game Drive Disc filter test (warehouse drawer / agent list)",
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

        row.Controls.Add(MakeLabel("Context:"));
        _filterContextCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _filterContextCombo.Items.AddRange(["warehouse", "agent"]);
        _filterContextCombo.SelectedIndex = 0;
        _filterContextCombo.Width = 100;
        _filterContextCombo.Margin = new Padding(1, 3, 8, 3);
        _filterContextCombo.SelectedIndexChanged += (_, _) => UpdateFilterTestInputs();
        row.Controls.Add(_filterContextCombo);

        row.Controls.Add(MakeLabel("Sets:"));
        _filterSetsBox.PlaceholderText = "e.g. WoodpeckerElectro,MonumentOfTheStar";
        _filterSetsBox.Width = 280;
        _filterSetsBox.Margin = new Padding(1, 3, 8, 3);
        row.Controls.Add(_filterSetsBox);

        _filterAllSetsCheck.Text = "All sets (try every catalog set)";
        _filterAllSetsCheck.AutoSize = true;
        _filterAllSetsCheck.Margin = new Padding(3, 6, 8, 3);
        _filterAllSetsCheck.CheckedChanged += (_, _) => UpdateFilterTestInputs();
        row.Controls.Add(_filterAllSetsCheck);

        row.Controls.Add(MakeLabel("Partitions:"));
        _filterPartitionsBox.PlaceholderText = "e.g. 1,2 (0-5, warehouse only)";
        _filterPartitionsBox.Width = 160;
        _filterPartitionsBox.Margin = new Padding(1, 3, 8, 3);
        row.Controls.Add(_filterPartitionsBox);

        _filterTestDryRunCheck.Text = "Dry run (print plan only, no game input)";
        _filterTestDryRunCheck.AutoSize = true;
        _filterTestDryRunCheck.Margin = new Padding(3, 6, 8, 3);
        row.Controls.Add(_filterTestDryRunCheck);

        _filterTestButton.Text = "Test filter";
        _filterTestButton.AutoSize = true;
        _filterTestButton.Padding = new Padding(6, 2, 6, 2);
        _filterTestButton.Margin = new Padding(3, 1, 8, 1);
        _filterTestButton.Click += (_, _) => _ = RunFilterTestAsync();
        row.Controls.Add(_filterTestButton);

        _filterTestStatusLabel.AutoSize = true;
        _filterTestStatusLabel.ForeColor = Color.DimGray;
        _filterTestStatusLabel.Margin = new Padding(3, 6, 3, 3);
        _filterTestStatusLabel.Text = "Enter set keys and run the test.";
        row.Controls.Add(_filterTestStatusLabel);
        layout.Controls.Add(row, 0, 0);

        var hint = new Label
        {
            AutoSize = true,
            ForeColor = Color.DimGray,
            Margin = new Padding(3, 4, 3, 0),
            Text = "Live test applies the given sets and partitions, verifies the filter, then resets and verifies the empty " +
                "filter state. Leave Sets and Partitions empty to only reset and verify the empty filter. Tick All sets to " +
                "select every catalog set and check that all dialog pages can be read (the drawer set-row check is " +
                "skipped; the test stops at the first tile that does not show the selected check mark). The agent context " +
                "ignores partitions. The game must show the Drive Disc storage (warehouse) or the agent equipment list " +
                "(agent) at 1920x1080 English. The test always tries to leave the game unfiltered."
        };
        layout.Controls.Add(hint, 0, 1);

        group.Controls.Add(layout);
        UpdateFilterTestInputs();
        return group;
    }

    private Control BuildTuneTestGroup()
    {
        var group = new GroupBox
        {
            Text = "Drive Disc Customization (tune) test",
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

        row.Controls.Add(MakeLabel("Set:"));
        _tuneTestSetBox.Text = "BunnyInWonderland";
        _tuneTestSetBox.Width = 170;
        _tuneTestSetBox.Margin = new Padding(1, 3, 8, 3);
        row.Controls.Add(_tuneTestSetBox);

        row.Controls.Add(MakeLabel("Partition:"));
        _tuneTestPartitionCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _tuneTestPartitionCombo.Items.AddRange(["random", "1", "2", "3", "4", "5", "6"]);
        _tuneTestPartitionCombo.SelectedIndex = 0;
        _tuneTestPartitionCombo.Width = 70;
        _tuneTestPartitionCombo.Margin = new Padding(1, 3, 8, 3);
        row.Controls.Add(_tuneTestPartitionCombo);

        row.Controls.Add(MakeLabel("Main stat:"));
        _tuneTestMainStatBox.Text = "crit_";
        _tuneTestMainStatBox.PlaceholderText = "empty = random (4-6)";
        _tuneTestMainStatBox.Width = 100;
        _tuneTestMainStatBox.Margin = new Padding(1, 3, 8, 3);
        _tuneTestMainStatBox.TextChanged += (_, _) => UpdateTuneTestInputs();
        row.Controls.Add(_tuneTestMainStatBox);

        row.Controls.Add(MakeLabel("Count:"));
        _tuneTestCountCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _tuneTestCountCombo.Items.AddRange(["1 (x01)", "10 (x10)"]);
        _tuneTestCountCombo.SelectedIndex = 0;
        _tuneTestCountCombo.Width = 80;
        _tuneTestCountCombo.Margin = new Padding(1, 3, 8, 3);
        row.Controls.Add(_tuneTestCountCombo);

        row.Controls.Add(MakeLabel("After:"));
        _tuneTestAfterCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _tuneTestAfterCombo.Items.AddRange(["return", "again"]);
        _tuneTestAfterCombo.SelectedIndex = 0;
        _tuneTestAfterCombo.Width = 70;
        _tuneTestAfterCombo.Margin = new Padding(1, 3, 8, 3);
        row.Controls.Add(_tuneTestAfterCombo);

        _tuneTestDryRunCheck.Text = "Dry run (print plan only, no game input)";
        _tuneTestDryRunCheck.AutoSize = true;
        _tuneTestDryRunCheck.Margin = new Padding(3, 6, 8, 3);
        row.Controls.Add(_tuneTestDryRunCheck);

        _tuneTestButton.Text = "Test tune";
        _tuneTestButton.AutoSize = true;
        _tuneTestButton.Padding = new Padding(6, 2, 6, 2);
        _tuneTestButton.Margin = new Padding(3, 1, 8, 1);
        _tuneTestButton.Click += (_, _) => _ = RunTuneTestAsync();
        row.Controls.Add(_tuneTestButton);

        _tuneTestStatusLabel.AutoSize = true;
        _tuneTestStatusLabel.ForeColor = Color.DimGray;
        _tuneTestStatusLabel.Margin = new Padding(3, 6, 3, 3);
        _tuneTestStatusLabel.Text = "Enter set and run the test.";
        row.Controls.Add(_tuneTestStatusLabel);
        layout.Controls.Add(row, 0, 0);

        var hint = new Label
        {
            AutoSize = true,
            ForeColor = Color.DimGray,
            Margin = new Padding(3, 4, 3, 0),
            Text = "Live test opens Drive Disc Customization, selects the set, partition and main stat (no substat " +
                "is selected on the Stats Selection screen), presses Tune x01/x10, clicks Confirm if the main stat " +
                "confirmation prompt appears, clicks Skip, verifies Tuning Results and presses Return or Tune Again. " +
                "A live test creates a disc. Dry run prints the plan only and sends no game input. Leave Main stat " +
                "empty for a random main stat (partitions 4-6); Tune x10 is available only then. Partitions 1-3 have " +
                "a fixed main stat. The game must be at 1920x1080 English with an agent equipment slot list reachable."
        };
        layout.Controls.Add(hint, 0, 1);

        group.Controls.Add(layout);
        UpdateTuneTestInputs();
        return group;
    }

    private void UpdateTuneTestInputs()
    {
        if (_tuneTestMainStatBox.IsDisposed || _tuneTestCountCombo.IsDisposed)
        {
            return;
        }

        var hasMainStat = _tuneTestMainStatBox.Text.Trim().Length > 0;
        if (hasMainStat && _tuneTestCountCombo.SelectedIndex != 0)
        {
            _tuneTestCountCombo.SelectedIndex = 0;
        }

        _tuneTestCountCombo.Enabled = !_tuneTestRunning && !hasMainStat;
    }

    private async Task RunTuneTestAsync()
    {
        if (_tuneTestRunning || _filterTestRunning || _verifyScanRunning || _jobEngine.IsBusy)
        {
            return;
        }

        var setKey = _tuneTestSetBox.Text.Trim();
        var slotText = _tuneTestPartitionCombo.SelectedIndex <= 0
            ? string.Empty
            : _tuneTestPartitionCombo.SelectedItem as string ?? string.Empty;
        var mainStat = _tuneTestMainStatBox.Text.Trim();
        var count = mainStat.Length == 0 && _tuneTestCountCombo.SelectedIndex == 1 ? 10 : 1;
        var after = _tuneTestAfterCombo.SelectedIndex == 1 ? "again" : "return";
        var dryRun = _tuneTestDryRunCheck.Checked;
        var request = new TuneRequest
        {
            Tune =
            [
                new TuneInstruction
                {
                    Id = "gui-tune-test",
                    SetKey = setKey,
                    SlotKey = slotText,
                    MainStatKey = mainStat,
                    Substats = [],
                    Count = count,
                    After = after,
                },
            ],
        };
        var errors = JobValidation.ValidateTune(request, _catalogs);
        if (errors.Count > 0)
        {
            _tuneTestStatusLabel.ForeColor = Color.Firebrick;
            _tuneTestStatusLabel.Text = "Invalid input: " + errors[0];
            AppendManagerLog($"Tune test: invalid input: {string.Join("; ", errors)}");
            AppendTestResponse($"Tune test input errors:\n{string.Join("\n", errors.Select(error => "  " + error))}\n");
            return;
        }

        var disc = new DiscDto
        {
            Id = "gui-tune-test",
            SetKey = setKey,
            SlotKey = slotText,
            MainStatKey = mainStat,
            Substats = [],
            Location = string.Empty,
        };
        var instruction = new JobInstruction("gui-tune-test", JobAction.Tune, disc, string.Empty, count, after);
        var partitionText = slotText.Length == 0 ? "random" : slotText;
        var description = $"set={setKey} partition={partitionText} mainStat={(mainStat.Length == 0 ? "default" : mainStat)} substats=none count={count} after={after}";
        if (!dryRun)
        {
            var preflight = OcrModelPreflight.Check(loadSession: false);
            if (!preflight.Ok)
            {
                _tuneTestStatusLabel.ForeColor = Color.Firebrick;
                _tuneTestStatusLabel.Text = "OCR model is not ready.";
                AppendManagerLog($"Tune test: OCR model not ready: {preflight.Summary} {preflight.Detail}".Trim());
                AppendTestResponse($"{preflight.Summary}: {preflight.Detail}\n");
                return;
            }
        }

        _tuneTestRunning = true;
        _tuneTestStatusLabel.ForeColor = Color.DimGray;
        _tuneTestStatusLabel.Text = dryRun ? "Dry run: printing plan…" : "Tune test running…";
        RefreshManagerStatus();
        try
        {
            var result = await Task.Run(() => _tuneExecutor.ExecuteAsync(
                    instruction,
                    new InstructionExecutionContext("gui-tune-test", 0, 1, dryRun),
                    CancellationToken.None))
                .ConfigureAwait(true);
            var ok = result.Outcome is InstructionOutcome.Success or InstructionOutcome.AlreadyCorrect;
            _tuneTestStatusLabel.ForeColor = ok ? Color.FromArgb(0, 110, 60) : Color.Firebrick;
            _tuneTestStatusLabel.Text = dryRun
                ? "Dry run: plan printed (no game input)."
                : ok ? "Passed." : "Failed: " + result.Message;
            AppendManagerLog($"Tune test {(dryRun ? "dry run " : string.Empty)}finished: {description} outcome={result.Outcome.ToString().ToLowerInvariant()} message={result.Message ?? string.Empty}");
            AppendTestResponse(
                "type=tune-test\n" +
                $"{description.Replace(" ", "\n")}\n" +
                $"dryRun={dryRun.ToString().ToLowerInvariant()}\n" +
                $"outcome={result.Outcome.ToString().ToLowerInvariant()}\n" +
                $"message={result.Message ?? string.Empty}\n" +
                $"ok={ok.ToString().ToLowerInvariant()}\n");
        }
        catch (Exception ex)
        {
            _tuneTestStatusLabel.ForeColor = Color.Firebrick;
            _tuneTestStatusLabel.Text = "Failed: " + ex.Message;
            AppendManagerLog($"Tune test failed: {ex.GetType().Name}: {ex.Message}");
            AppendTestResponse($"Tune test failed: {ex.Message}\n");
        }
        finally
        {
            _tuneTestRunning = false;
            RefreshManagerStatus();
        }
    }

    private Control BuildUpgradeTestGroup()
    {
        var group = new GroupBox
        {
            Text = "Drive Disc upgrade (Enhance) test",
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

        row.Controls.Add(MakeLabel("Agent:"));
        _upgradeTestAgentBox.Text = "ZhuYuan";
        _upgradeTestAgentBox.Width = 90;
        _upgradeTestAgentBox.Margin = new Padding(1, 3, 8, 3);
        row.Controls.Add(_upgradeTestAgentBox);

        row.Controls.Add(MakeLabel("Slot:"));
        _upgradeTestSlotSpin.Minimum = 1;
        _upgradeTestSlotSpin.Maximum = 6;
        _upgradeTestSlotSpin.Value = 4;
        _upgradeTestSlotSpin.Width = 45;
        _upgradeTestSlotSpin.Margin = new Padding(1, 3, 8, 3);
        row.Controls.Add(_upgradeTestSlotSpin);

        row.Controls.Add(MakeLabel("Set:"));
        _upgradeTestSetBox.Text = "WoodpeckerElectro";
        _upgradeTestSetBox.Width = 140;
        _upgradeTestSetBox.Margin = new Padding(1, 3, 8, 3);
        row.Controls.Add(_upgradeTestSetBox);

        row.Controls.Add(MakeLabel("Rarity:"));
        _upgradeTestRarityBox.Text = "S";
        _upgradeTestRarityBox.Width = 30;
        _upgradeTestRarityBox.Margin = new Padding(1, 3, 8, 3);
        row.Controls.Add(_upgradeTestRarityBox);

        row.Controls.Add(MakeLabel("Level:"));
        _upgradeTestLevelBox.Text = "3";
        _upgradeTestLevelBox.Width = 35;
        _upgradeTestLevelBox.Margin = new Padding(1, 3, 8, 3);
        row.Controls.Add(_upgradeTestLevelBox);

        row.Controls.Add(MakeLabel("Main stat:"));
        _upgradeTestMainStatBox.Text = "crit_";
        _upgradeTestMainStatBox.Width = 70;
        _upgradeTestMainStatBox.Margin = new Padding(1, 3, 8, 3);
        row.Controls.Add(_upgradeTestMainStatBox);

        row.Controls.Add(MakeLabel("Substats:"));
        _upgradeTestSubstatsBox.PlaceholderText = "key:upgrades, … (optional)";
        _upgradeTestSubstatsBox.Width = 150;
        _upgradeTestSubstatsBox.Margin = new Padding(1, 3, 8, 3);
        row.Controls.Add(_upgradeTestSubstatsBox);

        row.Controls.Add(MakeLabel("Target:"));
        _upgradeTestTargetBox.Text = "15";
        _upgradeTestTargetBox.PlaceholderText = "empty = max";
        _upgradeTestTargetBox.Width = 60;
        _upgradeTestTargetBox.Margin = new Padding(1, 3, 8, 3);
        row.Controls.Add(_upgradeTestTargetBox);

        _upgradeTestDryRunCheck.Text = "Dry run (verify only, no game input beyond navigation)";
        _upgradeTestDryRunCheck.AutoSize = true;
        _upgradeTestDryRunCheck.Margin = new Padding(3, 6, 8, 3);
        row.Controls.Add(_upgradeTestDryRunCheck);

        _upgradeTestButton.Text = "Test upgrade";
        _upgradeTestButton.AutoSize = true;
        _upgradeTestButton.Padding = new Padding(6, 2, 6, 2);
        _upgradeTestButton.Margin = new Padding(3, 1, 8, 1);
        _upgradeTestButton.Click += (_, _) => _ = RunUpgradeTestAsync();
        row.Controls.Add(_upgradeTestButton);

        _upgradeTestStatusLabel.AutoSize = true;
        _upgradeTestStatusLabel.ForeColor = Color.DimGray;
        _upgradeTestStatusLabel.Margin = new Padding(3, 6, 3, 3);
        _upgradeTestStatusLabel.Text = "Enter the disc to upgrade and run the test.";
        row.Controls.Add(_upgradeTestStatusLabel);
        layout.Controls.Add(row, 0, 0);

        var hint = new Label
        {
            AutoSize = true,
            ForeColor = Color.DimGray,
            Margin = new Padding(3, 4, 3, 0),
            Text = "Live test opens the agent's Equipment slot list, selects the matching disc (equipped or not), clicks Enhance and " +
                "presses \"Add until next stage\" and Upgrade until the target level is reached (stage levels 3, " +
                "6, 9, 12, 15). This uses EXP materials and Credits. The target level is a stage level; leave it " +
                "empty for the rarity maximum (S 15, A 12, B 9). A level-cap disc reports Already correct. Dry run " +
                "finds the disc and checks the flow without clicking Enhance or the menu buttons. The disc is found by " +
                "Agent, Slot, Set, Rarity and Main stat, plus Substats when given (key:upgrades, comma separated); " +
                "the Level box only needs a valid value and is not used to find the disc."
        };
        layout.Controls.Add(hint, 0, 1);

        group.Controls.Add(layout);
        return group;
    }

    private static List<DiscSubstatDto> ParseUpgradeTestSubstats(string text)
    {
        var list = new List<DiscSubstatDto>();
        foreach (var part in text.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pieces = part.Split(':', StringSplitOptions.TrimEntries);
            var key = pieces[0];
            if (key.Length == 0)
            {
                continue;
            }

            int? upgrades = pieces.Length > 1 && int.TryParse(pieces[1], out var parsed) ? parsed : null;
            list.Add(new DiscSubstatDto { Key = key, Upgrades = upgrades });
        }

        return list;
    }

    private async Task RunUpgradeTestAsync()
    {
        if (_upgradeTestRunning || _tuneTestRunning || _filterTestRunning || _verifyScanRunning || _jobEngine.IsBusy)
        {
            return;
        }

        var agentKey = _upgradeTestAgentBox.Text.Trim();
        var setKey = _upgradeTestSetBox.Text.Trim();
        var rarity = _upgradeTestRarityBox.Text.Trim().ToUpperInvariant();
        if (!int.TryParse(_upgradeTestLevelBox.Text.Trim(), out var level) || level < 0)
        {
            _upgradeTestStatusLabel.ForeColor = Color.Firebrick;
            _upgradeTestStatusLabel.Text = "Invalid input: level must be a number";
            return;
        }

        var targetText = _upgradeTestTargetBox.Text.Trim();
        int? targetLevel = null;
        if (targetText.Length > 0)
        {
            if (!int.TryParse(targetText, out var parsedTarget) || parsedTarget <= 0)
            {
                _upgradeTestStatusLabel.ForeColor = Color.Firebrick;
                _upgradeTestStatusLabel.Text = "Invalid input: target must be a stage level (3, 6, 9, 12, 15)";
                return;
            }

            targetLevel = parsedTarget;
        }

        var slotNumber = (int)_upgradeTestSlotSpin.Value;
        var mainStat = _upgradeTestMainStatBox.Text.Trim();
        var substats = ParseUpgradeTestSubstats(_upgradeTestSubstatsBox.Text);
        var dryRun = _upgradeTestDryRunCheck.Checked;
        var disc = new DiscDto
        {
            Id = "gui-upgrade-test",
            SetKey = setKey,
            SlotKey = slotNumber.ToString(),
            Rarity = rarity,
            Level = level,
            MainStatKey = mainStat,
            Substats = substats,
            Location = agentKey,
        };
        var request = new UpgradeRequest
        {
            Upgrade = new()
            {
                new UpgradeInstruction { Disc = disc, Location = agentKey, TargetLevel = targetLevel },
            },
        };
        var errors = JobValidation.ValidateUpgrade(request, _catalogs);
        if (errors.Count > 0)
        {
            _upgradeTestStatusLabel.ForeColor = Color.Firebrick;
            _upgradeTestStatusLabel.Text = "Invalid input: " + errors[0];
            AppendManagerLog($"Upgrade test: invalid input: {string.Join("; ", errors)}");
            return;
        }

        var instruction = new JobInstruction(
            "gui-upgrade-test",
            JobAction.Upgrade,
            disc,
            agentKey,
            UpgradeTargetLevel: targetLevel ?? 0);
        var substatText = string.Join(",", substats.Select(s => s.Upgrades is { } u ? $"{s.Key}+{u}" : s.Key));
        var description = $"agent={agentKey} slot={slotNumber} set={setKey} rarity={rarity} level={level} mainStat={mainStat} substats=[{substatText}] target={(targetLevel?.ToString() ?? "max")}";
        if (!dryRun)
        {
            var preflight = OcrModelPreflight.Check(loadSession: false);
            if (!preflight.Ok)
            {
                _upgradeTestStatusLabel.ForeColor = Color.Firebrick;
                _upgradeTestStatusLabel.Text = "OCR model is not ready.";
                AppendManagerLog($"Upgrade test: OCR model not ready: {preflight.Summary} {preflight.Detail}".Trim());
                return;
            }
        }

        _upgradeTestRunning = true;
        _upgradeTestStatusLabel.ForeColor = Color.DimGray;
        _upgradeTestStatusLabel.Text = dryRun ? "Dry run: finding the disc…" : "Upgrade test running…";
        RefreshManagerStatus();
        try
        {
            var result = await Task.Run(() => _upgradeExecutor.ExecuteAsync(
                    instruction,
                    new InstructionExecutionContext("gui-upgrade-test", 0, 1, dryRun),
                    CancellationToken.None))
                .ConfigureAwait(true);
            var ok = result.Outcome is InstructionOutcome.Success or InstructionOutcome.AlreadyCorrect;
            _upgradeTestStatusLabel.ForeColor = ok ? Color.FromArgb(0, 110, 60) : Color.Firebrick;
            _upgradeTestStatusLabel.Text = ok
                ? (result.Outcome == InstructionOutcome.AlreadyCorrect ? "Already correct." : "Passed.")
                : "Failed: " + result.Message;
            AppendManagerLog($"Upgrade test {(dryRun ? "dry run " : string.Empty)}finished: {description} outcome={result.Outcome.ToString().ToLowerInvariant()} message={result.Message ?? string.Empty}");
            AppendTestResponse(
                "type=upgrade-test\n" +
                $"outcome={result.Outcome.ToString().ToLowerInvariant()}\n" +
                $"message={result.Message ?? string.Empty}\n" +
                $"ok={ok.ToString().ToLowerInvariant()}\n");
        }
        catch (Exception ex)
        {
            _upgradeTestStatusLabel.ForeColor = Color.Firebrick;
            _upgradeTestStatusLabel.Text = "Failed: " + ex.Message;
            AppendManagerLog($"Upgrade test failed: {ex.GetType().Name}: {ex.Message}");
            AppendTestResponse($"Upgrade test failed: {ex.Message}\n");
        }
        finally
        {
            _upgradeTestRunning = false;
            RefreshManagerStatus();
        }
    }

    private Control BuildDismantleTestGroup()
    {
        var group = new GroupBox
        {
            Text = "Drive Disc dismantle (discarded discs) test",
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

        _dismantleTestDryRunCheck.Text = "Dry run (print plan only, no game input)";
        _dismantleTestDryRunCheck.AutoSize = true;
        _dismantleTestDryRunCheck.Margin = new Padding(3, 6, 8, 3);
        row.Controls.Add(_dismantleTestDryRunCheck);

        _dismantleTestButton.Text = "Test dismantle";
        _dismantleTestButton.AutoSize = true;
        _dismantleTestButton.Padding = new Padding(6, 2, 6, 2);
        _dismantleTestButton.Margin = new Padding(3, 1, 8, 1);
        _dismantleTestButton.Click += (_, _) => _ = RunDismantleTestAsync();
        row.Controls.Add(_dismantleTestButton);

        _dismantleTestStatusLabel.AutoSize = true;
        _dismantleTestStatusLabel.ForeColor = Color.DimGray;
        _dismantleTestStatusLabel.Margin = new Padding(3, 6, 3, 3);
        _dismantleTestStatusLabel.Text = "Run the test to dismantle all discarded discs.";
        row.Controls.Add(_dismantleTestStatusLabel);
        layout.Controls.Add(row, 0, 0);

        var hint = new Label
        {
            AutoSize = true,
            ForeColor = Color.DimGray,
            Margin = new Padding(3, 4, 3, 0),
            Text = "Live test opens the Dismantle Drive Discs screen from the Dismantle button in Drive Disc Storage (warehouse) " +
                "or in the Drive Disc creation menu, clicks Quick Select, Select all discarded and Confirm, clicks Dismantle, " +
                "confirms the S-Rank prompt and the Obtained screen, and verifies that 0 discs are selected afterwards. " +
                "This removes every Drive Disc that is marked as discarded (destroyed discs cannot be restored). Dry run prints " +
                "the plan only and sends no game input. The game must be at 1920x1080 English."
        };
        layout.Controls.Add(hint, 0, 1);

        group.Controls.Add(layout);
        return group;
    }

    private async Task RunDismantleTestAsync()
    {
        if (_dismantleTestRunning || _upgradeTestRunning || _tuneTestRunning || _filterTestRunning || _verifyScanRunning || _jobEngine.IsBusy)
        {
            return;
        }

        var dryRun = _dismantleTestDryRunCheck.Checked;
        if (!dryRun)
        {
            var preflight = OcrModelPreflight.Check(loadSession: false);
            if (!preflight.Ok)
            {
                _dismantleTestStatusLabel.ForeColor = Color.Firebrick;
                _dismantleTestStatusLabel.Text = "OCR model is not ready.";
                AppendManagerLog($"Dismantle test: OCR model not ready: {preflight.Summary} {preflight.Detail}".Trim());
                return;
            }
        }

        _dismantleTestRunning = true;
        _dismantleTestStatusLabel.ForeColor = Color.DimGray;
        _dismantleTestStatusLabel.Text = dryRun ? "Dry run: printing plan…" : "Dismantle test running…";
        RefreshManagerStatus();
        try
        {
            var instruction = new JobInstruction(
                "gui-dismantle-test",
                JobAction.DismantleDiscarded,
                new DiscDto { Id = "gui-dismantle-test" },
                string.Empty);
            var result = await Task.Run(() => _dismantleExecutor.ExecuteAsync(
                    instruction,
                    new InstructionExecutionContext("gui-dismantle-test", 0, 1, dryRun),
                    CancellationToken.None))
                .ConfigureAwait(true);
            var ok = result.Outcome is InstructionOutcome.Success or InstructionOutcome.AlreadyCorrect;
            _dismantleTestStatusLabel.ForeColor = ok ? Color.FromArgb(0, 110, 60) : Color.Firebrick;
            _dismantleTestStatusLabel.Text = dryRun
                ? "Dry run: plan printed (no game input)."
                : ok
                    ? (result.Outcome == InstructionOutcome.AlreadyCorrect ? "Already correct." : "Passed.")
                    : "Failed: " + result.Message;
            AppendManagerLog($"Dismantle test {(dryRun ? "dry run " : string.Empty)}finished: outcome={result.Outcome.ToString().ToLowerInvariant()} message={result.Message ?? string.Empty}");
            AppendTestResponse(
                "type=dismantle-test\n" +
                $"dryRun={dryRun.ToString().ToLowerInvariant()}\n" +
                $"outcome={result.Outcome.ToString().ToLowerInvariant()}\n" +
                $"message={result.Message ?? string.Empty}\n" +
                $"ok={ok.ToString().ToLowerInvariant()}\n");
        }
        catch (Exception ex)
        {
            _dismantleTestStatusLabel.ForeColor = Color.Firebrick;
            _dismantleTestStatusLabel.Text = "Failed: " + ex.Message;
            AppendManagerLog($"Dismantle test failed: {ex.GetType().Name}: {ex.Message}");
            AppendTestResponse($"Dismantle test failed: {ex.Message}\n");
        }
        finally
        {
            _dismantleTestRunning = false;
            RefreshManagerStatus();
        }
    }

    private void UpdateFilterTestInputs()
    {
        if (_filterPartitionsBox.IsDisposed || _filterContextCombo.SelectedIndex < 0)
        {
            return;
        }

        var isWarehouse = _filterContextCombo.SelectedIndex == 0;
        _filterSetsBox.Enabled = !_filterAllSetsCheck.Checked;
        _filterPartitionsBox.Enabled = isWarehouse;
        if (!isWarehouse)
        {
            _filterPartitionsBox.Text = string.Empty;
        }
    }

    private Control BuildOriginsGroup()
    {
        var group = new GroupBox
        {
            Text = "Additional allowed origins (comma or newline separated, e.g. https://example.com)",
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(6)
        };
        _originsBox.Multiline = true;
        _originsBox.Height = 48;
        _originsBox.Dock = DockStyle.Top;
        _originsBox.ScrollBars = ScrollBars.Vertical;
        _originsBox.Font = new Font("Consolas", 9f);
        _originsBox.TextChanged += (_, _) => OnManagerSettingsChanged();
        _originsBox.Leave += (_, _) => SaveManagerSettingsQuietly();
        group.Controls.Add(_originsBox);
        return group;
    }

    private Control BuildTestPanelGroup()
    {
        var group = new GroupBox
        {
            Text = "Test client — exercises the real local HTTP endpoints",
            Dock = DockStyle.Fill,
            Padding = new Padding(6)
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var controls = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = true,
            Margin = new Padding(0)
        };
        controls.Controls.Add(MakeLabel("Endpoint:"));
        _testEndpointCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _testEndpointCombo.Width = 160;
        _testEndpointCombo.Margin = new Padding(1, 3, 8, 3);
        _testEndpointCombo.SelectedIndexChanged += (_, _) =>
        {
            if (!_populatingManager)
            {
                LoadTestExample();
            }
        };
        controls.Controls.Add(_testEndpointCombo);

        _testLoadExampleButton.Text = "Load example";
        _testLoadExampleButton.AutoSize = true;
        _testLoadExampleButton.Margin = new Padding(3, 1, 3, 1);
        _testLoadExampleButton.Click += (_, _) => LoadTestExample();
        controls.Controls.Add(_testLoadExampleButton);

        _testSendButton.Text = "Send job";
        _testSendButton.AutoSize = true;
        _testSendButton.Padding = new Padding(6, 2, 6, 2);
        _testSendButton.Margin = new Padding(8, 1, 3, 1);
        _testSendButton.Click += (_, _) => _ = SendTestJobAsync();
        controls.Controls.Add(_testSendButton);

        _testCancelButton.Text = $"Cancel job ({CancelHotKeyText})";
        _testCancelButton.AutoSize = true;
        _testCancelButton.Margin = new Padding(3, 1, 8, 1);
        _testCancelButton.Enabled = false;
        _testCancelButton.Click += (_, _) => CancelTestJob();
        controls.Controls.Add(_testCancelButton);

        _testHintLabel.AutoSize = true;
        _testHintLabel.ForeColor = Color.DimGray;
        _testHintLabel.Margin = new Padding(3, 6, 3, 3);
        _testHintLabel.Text = TestHintDefault;
        controls.Controls.Add(_testHintLabel);
        layout.Controls.Add(controls, 0, 0);

        var boxes = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 4, 0, 0)
        };
        boxes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        boxes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        boxes.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var requestGroup = new GroupBox { Text = "Request JSON", Dock = DockStyle.Fill, Padding = new Padding(4) };
        _testRequestBox.Dock = DockStyle.Fill;
        _testRequestBox.Multiline = true;
        _testRequestBox.AcceptsReturn = true;
        _testRequestBox.ScrollBars = ScrollBars.Both;
        _testRequestBox.WordWrap = false;
        _testRequestBox.Font = new Font("Consolas", 9f);
        _testRequestBox.BackColor = Color.White;
        requestGroup.Controls.Add(_testRequestBox);
        boxes.Controls.Add(requestGroup, 0, 0);

        var responseGroup = new GroupBox { Text = "Response (real /status + /result)", Dock = DockStyle.Fill, Padding = new Padding(4) };
        _testResponseBox.Dock = DockStyle.Fill;
        _testResponseBox.Multiline = true;
        _testResponseBox.ReadOnly = true;
        _testResponseBox.ScrollBars = ScrollBars.Both;
        _testResponseBox.WordWrap = false;
        _testResponseBox.Font = new Font("Consolas", 9f);
        _testResponseBox.BackColor = Color.FromArgb(250, 250, 250);
        responseGroup.Controls.Add(_testResponseBox);
        boxes.Controls.Add(responseGroup, 1, 0);
        layout.Controls.Add(boxes, 0, 1);

        var hint = new Label
        {
            AutoSize = true,
            ForeColor = Color.DimGray,
            Margin = new Padding(3, 4, 3, 0),
            Text = "Validated JSON posts return 202 {\"jobId\",\"total\"}; the client then polls /status until " +
                "completed and shows /result?jobId=... (same payload the website receives). Invalid requests " +
                "show the HTTP error body instead."
        };
        layout.Controls.Add(hint, 0, 2);

        group.Controls.Add(layout);
        return group;
    }

    private Control BuildManagerLogGroup()
    {
        var group = new GroupBox { Text = "Manager job log", Dock = DockStyle.Fill, Padding = new Padding(6) };
        _managerLogBox.Dock = DockStyle.Fill;
        _managerLogBox.Multiline = true;
        _managerLogBox.ReadOnly = true;
        _managerLogBox.ScrollBars = ScrollBars.Vertical;
        _managerLogBox.BackColor = Color.FromArgb(250, 250, 250);
        _managerLogBox.Font = new Font("Consolas", 8.5f);
        group.Controls.Add(_managerLogBox);
        return group;
    }

    private void PopulateManagerControls()
    {
        _populatingManager = true;
        try
        {
            _serverPortSpin.Minimum = 1;
            _serverPortSpin.Maximum = 65535;
            _serverPortSpin.Value = Math.Clamp(_managerSettings.Port, 1, 65535);
            _serverEnabledCheck.Checked = _managerSettings.Enabled;
            _serverDryRunCheck.Checked = _managerSettings.DryRun;
            _serverFiltersCheck.Checked = _managerSettings.UseInGameFilters;
            _originsBox.Text = string.Join(Environment.NewLine, _managerSettings.AllowedOrigins);
            _testEndpointCombo.Items.Clear();
            _testEndpointCombo.Items.AddRange(["POST /lock", "POST /dismantle", "POST /equip", "POST /tune", "POST /upgrade", "POST /dismantle-discarded"]);
            _testEndpointCombo.SelectedIndex = 0;
            LoadTestExample();
        }
        finally
        {
            _populatingManager = false;
        }
    }

    private void OnManagerSettingsChanged()
    {
        if (!_ready || _populatingManager)
        {
            return;
        }

        ApplyManagerSettingsFromControls(save: true);
        RefreshManagerStatus();
    }

    private void ApplyManagerSettingsFromControls(bool save)
    {
        _managerSettings.Port = (int)_serverPortSpin.Value;
        _managerSettings.Enabled = _serverEnabledCheck.Checked;
        _managerSettings.DryRun = _serverDryRunCheck.Checked;
        _managerSettings.UseInGameFilters = _serverFiltersCheck.Checked;
        _actionExecutor.UseInGameFilters = _managerSettings.UseInGameFilters;
        _equipmentExecutor.UseInGameFilters = _managerSettings.UseInGameFilters;
        _upgradeExecutor.UseInGameFilters = _managerSettings.UseInGameFilters;

        var origins = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in _originsBox.Text.Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (seen.Add(part))
            {
                origins.Add(part);
            }
        }

        _managerSettings.AllowedOrigins = origins;
        _managerSettings.Normalize();
        if (save)
        {
            SaveManagerSettingsQuietly();
        }
    }

    private void SaveManagerSettingsQuietly()
    {
        try
        {
            _managerSettings.Save();
        }
        catch (Exception ex)
        {
            AppendManagerLog($"Cannot save manager settings: {ex.Message}");
        }
    }

    private void ToggleManagerServer()
    {
        ApplyManagerSettingsFromControls(save: false);
        if (_managerServer.IsRunning)
        {
            _managerServer.Stop();
        }
        else
        {
            try
            {
                _managerServer.Start();
            }
            catch (Exception ex)
            {
                AppendManagerLog($"Cannot start server on 127.0.0.1:{_managerSettings.Port}: {ex.Message}");
                MessageBox.Show(
                    this,
                    $"Cannot start the manager server on 127.0.0.1:{_managerSettings.Port}.\n\n{ex.Message}\n\n" +
                    "Pick another port or stop the process already using it.",
                    "Manager server",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }

        SaveManagerSettingsQuietly();
        RefreshManagerStatus();
    }

    private void RefreshManagerStatus()
    {
        if (IsDisposed || Disposing)
        {
            return;
        }

        var running = _managerServer.IsRunning;
        var status = _jobEngine.GetStatus();
        var gameAlive = IsGameProcessRunning();
        var jobText = status.State switch
        {
            "running" => $"running {status.Progress?.Completed ?? 0}/{status.Progress?.Total ?? 0} ({status.JobId})",
            "completed" => $"last completed ({status.JobId})",
            _ => "idle",
        };
        var feed = _zodFeed;
        var feedText = feed.Status switch
        {
            ZodFeedStatus.Connected => $"connected ({feed.Context.Discs.Count} discs, {feed.Context.UpdatedAt:HH:mm:ss})",
            ZodFeedStatus.Connecting => "connecting (no feed yet)",
            _ => "off",
        };
        _serverStatusLabel.Text =
            $"{(running ? $"Listening on http://127.0.0.1:{_managerServer.Port}" : "Stopped")} | " +
            $"Manager: {(_managerSettings.Enabled ? "enabled" : "paused")} | " +
            $"Dry run: {(_managerSettings.DryRun ? "on" : "off")} | " +
            $"In-game filters: {(_managerSettings.UseInGameFilters ? "on" : "off")} | " +
            $"Game: {(gameAlive ? "running" : "not found")} | Job: {jobText} | ZOD feed: {feedText}";
        _serverStatusLabel.ForeColor = running ? Color.FromArgb(0, 110, 60) : Color.DimGray;
        _serverToggleButton.Text = running ? "Stop server" : "Start server";
        _serverPortSpin.Enabled = !running && !_populatingManager;
        _testCancelButton.Enabled = _jobEngine.IsBusy;
        _testSendButton.Enabled = running && !_jobEngine.IsBusy && !_testJobRunning && !_tuneTestRunning;
        _scanVerifyButton.Enabled = !_verifyScanRunning && !_filterTestRunning && !_tuneTestRunning && !_jobEngine.IsBusy;
        _filterTestButton.Enabled = !_filterTestRunning && !_verifyScanRunning && !_tuneTestRunning && !_jobEngine.IsBusy;
        _filterContextCombo.Enabled = !_filterTestRunning;
        _filterAllSetsCheck.Enabled = !_filterTestRunning;
        _filterSetsBox.Enabled = !_filterTestRunning && !_filterAllSetsCheck.Checked;
        _filterTestDryRunCheck.Enabled = !_filterTestRunning;
        _tuneTestButton.Enabled = !_tuneTestRunning && !_filterTestRunning && !_verifyScanRunning && !_jobEngine.IsBusy;
        _tuneTestSetBox.Enabled = !_tuneTestRunning;
        _tuneTestPartitionCombo.Enabled = !_tuneTestRunning;
        _tuneTestMainStatBox.Enabled = !_tuneTestRunning;
        _tuneTestCountCombo.Enabled = !_tuneTestRunning && _tuneTestMainStatBox.Text.Trim().Length == 0;
        _tuneTestAfterCombo.Enabled = !_tuneTestRunning;
        _tuneTestDryRunCheck.Enabled = !_tuneTestRunning;
        _dismantleTestButton.Enabled = !_dismantleTestRunning && !_upgradeTestRunning && !_tuneTestRunning && !_filterTestRunning && !_verifyScanRunning && !_jobEngine.IsBusy;
        _dismantleTestDryRunCheck.Enabled = !_dismantleTestRunning;
    }

    private async Task RunFilterTestAsync()
    {
        if (_filterTestRunning || _verifyScanRunning || _tuneTestRunning || _jobEngine.IsBusy)
        {
            return;
        }

        var isAgent = _filterContextCombo.SelectedIndex == 1;
        var contextText = isAgent ? "agent" : "warehouse";
        var context = isAgent ? FilterContext.Agent : FilterContext.Warehouse;
        var allSets = _filterAllSetsCheck.Checked;
        var sets = allSets
            ? _catalogs.DiscSetNames.Keys.OrderBy(key => key, StringComparer.Ordinal).ToList()
            : SplitFilterList(_filterSetsBox.Text);
        var partitions = new List<int>();
        if (!isAgent)
        {
            foreach (var value in SplitFilterList(_filterPartitionsBox.Text))
            {
                if (!int.TryParse(value, out var partition) || partition < 0 || partition > 5)
                {
                    _filterTestStatusLabel.ForeColor = Color.Firebrick;
                    _filterTestStatusLabel.Text = "Partitions must be comma-separated numbers 0-5.";
                    AppendManagerLog("Filter test: partitions must be comma-separated numbers 0-5.");
                    return;
                }

                partitions.Add(partition);
            }
        }

        if (_filterTestDryRunCheck.Checked)
        {
            var maxSelectedSets = _profile.Filter?.MaxSelectedSets ?? DriveDiscFilterPlanner.DefaultMaxSelectedSets;
            var setsPlan = allSets ? sets.ToArray() : DriveDiscFilterPlanner.NormalizeSets(sets, maxSelectedSets);
            var planText =
                $"context={contextText}\n" +
                $"sets={string.Join(",", setsPlan)}\n" +
                $"partitions={string.Join(",", partitions)}\n" +
                "result=dry-run\n";
            _filterTestStatusLabel.ForeColor = Color.DimGray;
            _filterTestStatusLabel.Text = "Dry run: plan printed (no game input).";
            AppendManagerLog($"Filter test dry run: context={contextText} sets={string.Join(",", setsPlan)} partitions={string.Join(",", partitions)}");
            AppendTestResponse(planText);
            return;
        }

        var preflight = OcrModelPreflight.Check(loadSession: false);
        if (!preflight.Ok)
        {
            _filterTestStatusLabel.ForeColor = Color.Firebrick;
            _filterTestStatusLabel.Text = "OCR model is not ready.";
            AppendManagerLog($"Filter test: OCR model not ready: {preflight.Summary} {preflight.Detail}".Trim());
            AppendTestResponse($"{preflight.Summary}: {preflight.Detail}\n");
            return;
        }

        _filterTestRunning = true;
        _filterTestStatusLabel.ForeColor = Color.DimGray;
        _filterTestStatusLabel.Text = "Filter test running…";
        RefreshManagerStatus();
        AppendTestResponse($"Filter test started: context={contextText} sets={string.Join(",", sets)} partitions={string.Join(",", partitions)}\n");
        try
        {
            var warehouseProfile = _profiles.ResolveRequired(ScanOptions.DefaultProfileName);
            var agentProfile = _profiles.Find("agent-en-1920x1080") ?? warehouseProfile;
            var activeProfile = isAgent ? agentProfile : warehouseProfile;
            var processName = string.IsNullOrWhiteSpace(_processBox.Text) ? DefaultProcessName : _processBox.Text.Trim();
            var result = await Task.Run(async () =>
            {
                using var recognizer = new PaddleOcrRecognizer(AppPaths.ModelFile, AppPaths.CharacterDictFile, intraOpThreads: 2);
                using var window = GameWindow.Find(processName);
                window.ConfigureCaptureMode(CaptureMode.Gdi, AppendManagerLog);
                window.BringToFront();

                var device = new GameFilterDevice(window, activeProfile, recognizer);
                var controller = new DriveDiscFilterController(device, warehouseProfile, agentProfile, _catalogs, AppendManagerLog, telemetry: _waitTelemetry)
                {
                    SkipSelectedRowVerification = allSets,
                };
                if (sets.Count == 0 && partitions.Count == 0)
                {
                    var cleared = await controller.ResetAsync(context, CancellationToken.None).ConfigureAwait(false);
                    return cleared
                        ? FilterApplyResult.Success("reset verified")
                        : FilterApplyResult.Failed("reset could not be verified", false);
                }

                var applied = await controller.ApplyAsync(context, sets, partitions, CancellationToken.None).ConfigureAwait(false);
                // Always try to leave the game unfiltered after the test.
                await controller.ResetAsync(context, CancellationToken.None).ConfigureAwait(false);
                return applied;
            }).ConfigureAwait(true);

            var appliedText = result.Applied.ToString().ToLowerInvariant();
            var emptyText = result.EmptyFilterVerified.ToString().ToLowerInvariant();
            _filterTestStatusLabel.ForeColor = result.Applied ? Color.FromArgb(0, 110, 60) : Color.Firebrick;
            _filterTestStatusLabel.Text = result.Applied ? "Passed." : "Failed: " + result.Message;
            AppendManagerLog($"Filter test finished: context={contextText} applied={appliedText} emptyFilterVerified={emptyText} message={result.Message}");
            AppendTestResponse(
                $"context={contextText}\n" +
                $"applied={appliedText}\n" +
                $"emptyFilterVerified={emptyText}\n" +
                $"sets={string.Join(",", sets)}\n" +
                $"partitions={string.Join(",", partitions)}\n" +
                $"message={result.Message}\n" +
                $"ok={appliedText}\n");
        }
        catch (Exception ex)
        {
            _filterTestStatusLabel.ForeColor = Color.Firebrick;
            _filterTestStatusLabel.Text = "Failed: " + ex.Message;
            AppendManagerLog($"Filter test failed: {ex.GetType().Name}: {ex.Message}");
            AppendTestResponse($"Filter test failed: {ex.Message}\n");
        }
        finally
        {
            _filterTestRunning = false;
            RefreshManagerStatus();
        }
    }

    private static List<string> SplitFilterList(string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? new List<string>()
            : value.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(item => item.Length > 0)
                .ToList();
    }

    private async Task RunVerifyScanAsync()
    {
        if (_verifyScanRunning || _filterTestRunning || _tuneTestRunning || _jobEngine.IsBusy)
        {
            return;
        }

        _verifyScanRunning = true;
        RefreshManagerStatus();
        AppendTestResponse("Warehouse verify-only scan started (opens Drive Disc storage with B from the in-game screen if needed; no action keys are pressed)…\n");
        try
        {
            var source = new GameWarehouseScanSource(new ScanOptions(), _catalogs, AppendManagerLog);
            var report = await Task.Run(() => source.ScanAsync(CancellationToken.None)).ConfigureAwait(true);
            AppendTestResponse(WarehouseVerifier.FormatReport(report, _zodFeed.Context));
        }
        catch (Exception ex)
        {
            AppendTestResponse($"Warehouse scan failed: {ex.Message}\n");
            AppendManagerLog($"Warehouse scan failed: {ex.Message}");
        }
        finally
        {
            _verifyScanRunning = false;
            RefreshManagerStatus();
        }
    }

    private bool IsGameProcessRunning()
    {
        var name = _serverProcessName;
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        try
        {
            var processes = Process.GetProcessesByName(name);
            var alive = false;
            foreach (var process in processes)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        alive = true;
                    }
                }
                catch
                {
                    // Process vanished between enumeration and probe.
                }
                finally
                {
                    process.Dispose();
                }
            }

            return alive;
        }
        catch
        {
            return false;
        }
    }

    private void LoadTestExample()
    {
        var endpoint = _testEndpointCombo.SelectedIndex;
        _testRequestBox.Text = endpoint switch
        {
            1 => """
                {
                  "dismantle": [
                    {
                      "id": "demo-1",
                      "setKey": "WoodpeckerElectro",
                      "slotKey": "4",
                      "rarity": "S",
                      "level": 15,
                      "mainStatKey": "crit_",
                      "substats": [
                        { "key": "crit_dmg_", "upgrades": 2 },
                        { "key": "atk_", "upgrades": 2 },
                        { "key": "def", "upgrades": 1 },
                        { "key": "hp", "upgrades": 1 }
                      ],
                      "location": "",
                      "lock": false
                    }
                  ]
                }
                """,
            2 => """
                {
                  "equip": [
                    {
                      "disc": {
                        "id": "demo-1",
                        "setKey": "WoodpeckerElectro",
                        "slotKey": "4",
                        "rarity": "S",
                        "level": 15,
                        "mainStatKey": "crit_",
                        "substats": [
                          { "key": "crit_dmg_", "upgrades": 2 },
                          { "key": "atk_", "upgrades": 2 },
                          { "key": "def", "upgrades": 1 },
                          { "key": "hp", "upgrades": 1 }
                        ],
                        "location": "",
                        "lock": false
                      },
                      "location": "ZhuYuan"
                    }
                  ]
                }
                """,
            3 => """
                {
                  "tune": [
                    {
                      "id": "demo-1",
                      "setKey": "BunnyInWonderland",
                      "slotKey": "4",
                      "mainStatKey": "crit_",
                      "substats": [],
                      "count": 1,
                      "after": "return"
                    }
                  ]
                }
                """,
            4 => """
                {
                  "upgrade": [
                    {
                      "disc": {
                        "id": "demo-1",
                        "setKey": "WoodpeckerElectro",
                        "slotKey": "4",
                        "rarity": "S",
                        "level": 3,
                        "mainStatKey": "crit_",
                        "substats": [
                          { "key": "crit_dmg_", "upgrades": 2 },
                          { "key": "atk_", "upgrades": 2 },
                          { "key": "def", "upgrades": 1 },
                          { "key": "hp", "upgrades": 1 }
                        ],
                        "location": "ZhuYuan"
                      },
                      "location": "ZhuYuan",
                      "targetLevel": 15
                    }
                  ]
                }
                """,
            5 => """
                {
                  "id": "demo-1"
                }
                """,
            _ => """
                {
                  "lock": [
                    {
                      "id": "demo-1",
                      "setKey": "WoodpeckerElectro",
                      "slotKey": "4",
                      "rarity": "S",
                      "level": 15,
                      "mainStatKey": "crit_",
                      "substats": [
                        { "key": "crit_dmg_", "upgrades": 2 },
                        { "key": "atk_", "upgrades": 2 },
                        { "key": "def", "upgrades": 1 },
                        { "key": "hp", "upgrades": 1 }
                      ],
                      "location": "",
                      "lock": false
                    }
                  ],
                  "unlock": []
                }
                """,
        };
    }

    private async Task SendTestJobAsync()
    {
        if (_testJobRunning)
        {
            return;
        }

        if (!_managerServer.IsRunning)
        {
            MessageBox.Show(
                this,
                "Start the manager server first (Start server on the Manager tab).",
                "Test client",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        ApplyManagerSettingsFromControls(save: false);
        var endpoint = _testEndpointCombo.SelectedIndex switch
        {
            1 => "/dismantle",
            2 => "/equip",
            3 => "/tune",
            4 => "/upgrade",
            5 => "/dismantle-discarded",
            _ => "/lock",
        };

        _testJobPollCts?.Cancel();
        _testJobPollCts?.Dispose();
        var cancellation = new CancellationTokenSource();
        _testJobPollCts = cancellation;
        _testJobRunning = true;
        _testResponseBox.Clear();
        _testSendButton.Enabled = false;
        _testCancelButton.Enabled = true;
        _testHintLabel.Text = $"POST {endpoint} …";
        var baseUri = $"http://127.0.0.1:{_managerServer.Port}";

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, baseUri + endpoint)
            {
                Content = new StringContent(_testRequestBox.Text, Encoding.UTF8, "application/json"),
            };
            using var response = await _serverHttp.SendAsync(request, cancellation.Token).ConfigureAwait(true);
            var responseText = await response.Content.ReadAsStringAsync(cancellation.Token).ConfigureAwait(true);
            AppendTestResponse($"POST {endpoint} -> {(int)response.StatusCode} {response.ReasonPhrase}\n{PrettyJson(responseText)}\n");
            if ((int)response.StatusCode != 202)
            {
                return;
            }

            string? jobId = null;
            try
            {
                using var accepted = JsonDocument.Parse(responseText);
                if (accepted.RootElement.ValueKind == JsonValueKind.Object
                    && accepted.RootElement.TryGetProperty("jobId", out var jobIdElement))
                {
                    jobId = jobIdElement.GetString();
                }
            }
            catch (JsonException)
            {
            }

            if (string.IsNullOrEmpty(jobId))
            {
                AppendTestResponse("Accepted response did not contain a jobId.\n");
                return;
            }

            while (!cancellation.IsCancellationRequested)
            {
                var statusJson = await _serverHttp.GetStringAsync($"{baseUri}/status", cancellation.Token).ConfigureAwait(true);
                string? state = null;
                string? jobIdFromStatus = null;
                string progressText = "";
                try
                {
                    using var statusDoc = JsonDocument.Parse(statusJson);
                    var root = statusDoc.RootElement;
                    if (root.ValueKind == JsonValueKind.Object)
                    {
                        if (root.TryGetProperty("state", out var stateElement))
                        {
                            state = stateElement.GetString();
                        }

                        if (root.TryGetProperty("jobId", out var idElement))
                        {
                            jobIdFromStatus = idElement.GetString();
                        }

                        if (root.TryGetProperty("progress", out var progress)
                            && progress.ValueKind == JsonValueKind.Object
                            && progress.TryGetProperty("completed", out var completedElement)
                            && progress.TryGetProperty("total", out var totalElement))
                        {
                            progressText = $" {completedElement.GetInt32()}/{totalElement.GetInt32()}";
                        }
                    }
                }
                catch (JsonException)
                {
                    // Shown verbatim below if it is not the expected shape.
                }

                if (string.Equals(state, "completed", StringComparison.Ordinal)
                    && string.Equals(jobIdFromStatus, jobId, StringComparison.Ordinal))
                {
                    AppendTestResponse($"GET /status -> {statusJson}\n");
                    var resultJson = await _serverHttp.GetStringAsync(
                        $"{baseUri}/result?jobId={Uri.EscapeDataString(jobId)}",
                        cancellation.Token).ConfigureAwait(true);
                    AppendTestResponse($"GET /result?jobId={jobId} -> 200\n{PrettyJson(resultJson)}\n");
                    return;
                }

                _testHintLabel.Text = $"Job {jobId}: {state ?? "unknown"}{progressText} …";
                await Task.Delay(150, cancellation.Token).ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
            AppendTestResponse("Test client stopped polling.\n");
        }
        catch (Exception ex)
        {
            AppendTestResponse($"Test request failed: {ex.Message}\n");
        }
        finally
        {
            if (ReferenceEquals(_testJobPollCts, cancellation))
            {
                _testJobPollCts = null;
            }

            cancellation.Dispose();
            _testJobRunning = false;
            _testHintLabel.Text = TestHintDefault;
            RefreshManagerStatus();
        }
    }

    private void CancelTestJob()
    {
        if (!_jobEngine.CancelCurrent())
        {
            AppendTestResponse("No job is currently running.\n");
        }
        else
        {
            AppendTestResponse("Cancellation requested (remaining instructions will be reported as aborted).\n");
        }
    }

    private static string PrettyJson(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return JsonSerializer.Serialize(document.RootElement, JsonDefaults.Write);
        }
        catch (JsonException)
        {
            return json;
        }
    }

    private void AppendTestResponse(string text)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }

        if (InvokeRequired)
        {
            try
            {
                BeginInvoke(() => AppendTestResponse(text));
            }
            catch (InvalidOperationException)
            {
            }

            return;
        }

        _testResponseBox.AppendText(text.EndsWith('\n') ? text : text + Environment.NewLine);
        _testResponseBox.SelectionStart = _testResponseBox.TextLength;
        _testResponseBox.ScrollToCaret();
    }

    private void AppendManagerLog(string message)
    {
        _diagnostics.AddLog(message);
        if (IsDisposed || Disposing)
        {
            return;
        }

        if (InvokeRequired)
        {
            try
            {
                BeginInvoke(() => AppendManagerLog(message));
            }
            catch (InvalidOperationException)
            {
            }

            return;
        }

        _managerLogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        _managerLogBox.SelectionStart = _managerLogBox.TextLength;
        _managerLogBox.ScrollToCaret();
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

        if (!NativeMethods.RegisterHotKey(Handle, CancelHotKeyId, NativeMethods.ModControl | NativeMethods.ModAlt, NativeMethods.VkQ))
        {
            AppendLog($"WARNING: could not register global hotkey {CancelHotKeyText}; use the Cancel job button instead.");
        }
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        NativeMethods.UnregisterHotKey(Handle, CaptureHotKeyId);
        NativeMethods.UnregisterHotKey(Handle, CancelHotKeyId);
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == NativeMethods.WmHotKey)
        {
            var id = m.WParam.ToInt64();
            if (id == CaptureHotKeyId)
            {
                if (!_busy)
                {
                    // Marshal out of the hotkey message so the capture can bring the game window forward.
                    BeginInvoke(() => _ = CaptureSelectedShotAsync());
                }

                return;
            }

            if (id == CancelHotKeyId)
            {
                var cancelled = _jobEngine.CancelCurrent();
                AppendManagerLog(cancelled
                    ? $"Cancel job hotkey ({CancelHotKeyText}) requested cancellation."
                    : $"Cancel job hotkey ({CancelHotKeyText}) pressed, but no job is running.");
                AppendTestResponse(cancelled
                    ? "Cancellation requested (remaining instructions will be reported as aborted).\n"
                    : "No job is currently running.\n");
                return;
            }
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
        _managerTimer.Stop();
        try
        {
            ApplyManagerSettingsFromControls(save: true);
        }
        catch
        {
            // Best-effort settings save while closing.
        }

        try
        {
            _testJobPollCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        _testJobPollCts?.Dispose();
        _testJobPollCts = null;
        _managerServer.Dispose();
        _jobEngine.Dispose();
        _zodFeed.Dispose();
        _actionExecutor.Dispose();
        _actionSource.Dispose();
        _equipmentExecutor.Dispose();
        _equipmentSource.Dispose();
        _tuneExecutor.Dispose();
        _tuneSource.Dispose();
        _upgradeExecutor.Dispose();
        _dismantleExecutor.Dispose();
        _dismantleSource.Dispose();
        _serverHttp.Dispose();
        _managerTimer.Dispose();

        _recognizer?.Dispose();
        _recognizer = null;
        _preview.SetImage(null);
        base.OnFormClosed(e);
    }

    /// <summary>Escape force-stops any running agent-name / equipment test.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape && _testCts is { IsCancellationRequested: false })
        {
            _testCts.Cancel();
            AppendLog("Test cancelled by user (Escape).");
            e.Handled = true;
        }
    }

    /// <summary>
    /// Preview of the last capture with the layout profile overlay. Rectangles and points can be
    /// selected (Ctrl+click toggles additional targets), dragged as a group and resized through
    /// handles when a single rectangle is selected; arrow keys nudge the whole selection.
    /// </summary>
    private sealed class PreviewPanel : Control
    {
        private const int MinimumGridStep = 16;

        private readonly record struct DragState(ProfileTarget Target, int[] Values);

        private Bitmap? _image;
        private ScanProfile? _profile;
        private bool _overlay = true;
        private string _placeholder = "No capture yet. Select a shot and capture with Ctrl+Shift+F9.";
        private readonly List<ProfileTarget> _selection = new();
        private ProfileTarget? _primary;

        private readonly List<DragState> _dragOriginals = new();
        private bool _dragging;
        private int _dragHandle = -1;
        private int[]? _dragDisplayOriginals;
        private int _dragDisplayOffsetX;
        private int _dragDisplayOffsetY;
        private int _dragGridHandle;
        private int[]? _dragGridOriginals;
        private Point _dragStartClient;
        private bool _dragMoved;
        private ProfileTarget? _collapseTargetOnClick;

        private bool _displayLayoutValid;
        private Dictionary<string, int[]>? _displayRects;
        private string? _displayLayoutNote;

        public event Action<ProfileTarget?, int>? SelectionChanged;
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
            _displayLayoutValid = false;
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
            _displayLayoutValid = false;
            Invalidate();
        }

        /// <summary>Call after editing profile values outside the preview (e.g. the spin boxes).</summary>
        public void InvalidateDisplayLayout()
        {
            _displayLayoutValid = false;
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

        /// <summary>Replaces the selection with a single target (used by the Target dropdown).</summary>
        public void SetSelection(ProfileTarget target)
        {
            _selection.Clear();
            _selection.Add(target);
            _primary = target;
            _collapseTargetOnClick = null;
            CancelDrag();
            Invalidate();
        }

        public void ClearSelection()
        {
            if (_selection.Count == 0 && _primary is null)
            {
                return;
            }

            _selection.Clear();
            _primary = null;
            _collapseTargetOnClick = null;
            CancelDrag();
            Invalidate();
        }

        /// <summary>True when exactly one rectangle is selected, which is the only case with resize handles.</summary>
        private ProfileTarget? SingleRectTarget =>
            _selection.Count == 1 && _primary is { IsPoint: false } target && _selection.Contains(target)
                ? target
                : null;

        private void ApplySelection(IEnumerable<ProfileTarget> targets, ProfileTarget? primary)
        {
            var next = new List<ProfileTarget>();
            foreach (var target in targets)
            {
                if (!next.Contains(target))
                {
                    next.Add(target);
                }
            }

            if (primary is { } preferred && !next.Contains(preferred))
            {
                primary = next.Count > 0 ? next[^1] : null;
            }

            if (primary is null && next.Count > 0)
            {
                primary = next[^1];
            }

            if (!_selection.SequenceEqual(next) || !Equals(_primary, primary))
            {
                CancelDrag();
            }

            _selection.Clear();
            _selection.AddRange(next);
            _primary = primary;
            _collapseTargetOnClick = null;
            Invalidate();
            SelectionChanged?.Invoke(_primary, _selection.Count);
        }

        private Rectangle Fit => _image is null ? Rectangle.Empty : FitRectangle(ClientRectangle, _image.Size, 8);

        /// <summary>
        /// Returns the rectangles as they are resolved for the current capture (row anchor applied)
        /// and a short legend note. Profiles without row anchoring use their stored rectangles
        /// directly, so no pixel scan is needed.
        /// </summary>
        private (Dictionary<string, int[]>? Rects, string? Note) ResolveDisplayLayout()
        {
            if (_displayLayoutValid)
            {
                return (_displayRects, _displayLayoutNote);
            }

            _displayLayoutValid = true;
            _displayRects = null;
            _displayLayoutNote = null;
            if (_image is null || _profile is null || _profile.RowAnchor is not { IsEnabled: true })
            {
                return (null, null);
            }

            var layout = ProfileRoiResolver.Resolve(_profile, _image, _profile.Rectangles.Keys.ToList());
            var map = new Dictionary<string, int[]>(StringComparer.Ordinal);
            foreach (var roi in layout.Rois)
            {
                map[roi.Key] = [roi.Rect.Left, roi.Rect.Top, roi.Rect.Right, roi.Rect.Bottom];
            }

            if (layout.Anchor is { } anchor)
            {
                _displayLayoutNote = anchor.Detected
                    ? $"row anchor y={anchor.AnchorTop} (dy {anchor.OffsetY:+0;-0;0}), title {anchor.TitleLineCount} line(s)"
                    : $"row anchor not detected (seed y={anchor.SeedAnchorTop}), title {anchor.TitleLineCount} line(s)";
            }

            _displayRects = map;
            return (map, _displayLayoutNote);
        }

        private static int[] ResolveRect(string key, int[] stored, Dictionary<string, int[]>? displayRects)
        {
            return displayRects is not null && displayRects.TryGetValue(key, out var resolved) ? resolved : stored;
        }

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
                var (displayRects, note) = ResolveDisplayLayout();
                LayoutOverlayRenderer.Draw(graphics, fit, _profile, _selection, _primary, displayRects, note);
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

        private ProfileTarget? HitTest(Point client)
        {
            if (_profile is null || _image is null || !_overlay)
            {
                return null;
            }

            var fit = Fit;
            var scaleX = fit.Width / (float)_profile.StandardScreen[0];
            var scaleY = fit.Height / (float)_profile.StandardScreen[1];

            // Grid cell dots are drawn on top of every rectangle, so they take priority over the
            // rectangle under the cursor; dragging a dot moves the whole grid (driveDiscOffset).
            if (GridGeometry.FromProfile(_profile) is { } geometry)
            {
                var radius = Math.Max(7f, (5f * Math.Max(scaleX, scaleY)) + 3f);
                for (var row = 1; row <= geometry.Rows; row++)
                {
                    for (var column = 1; column <= geometry.Columns; column++)
                    {
                        var (cx, cy) = geometry.CellCenter(row, column);
                        var px = fit.X + (cx * scaleX);
                        var py = fit.Y + (cy * scaleY);
                        var dx = px - client.X;
                        var dy = py - client.Y;
                        if ((dx * dx) + (dy * dy) <= radius * radius)
                        {
                            return new ProfileTarget("driveDiscOffset", true);
                        }
                    }
                }
            }

            var (displayRects, _) = ResolveDisplayLayout();
            string? bestRect = null;
            var bestArea = float.MaxValue;
            foreach (var (key, storedRect) in _profile.Rectangles)
            {
                var rect = ResolveRect(key, storedRect, displayRects);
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
                return new ProfileTarget(bestRect, false);
            }

            string? bestPoint = null;
            var bestDistance = 9f;
            foreach (var (key, point) in _profile.Points)
            {
                if (GridGeometry.IsDriverKey(key))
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

            return bestPoint is not null ? new ProfileTarget(bestPoint, true) : null;
        }

        /// <summary>
        /// Returns the handle index (0 NW, 1 N, 2 NE, 3 E, 4 SE, 5 S, 6 SW, 7 W) under the mouse
        /// for the single selected rectangle, or -1.
        /// </summary>
        private int HandleHit(Point client)
        {
            if (_profile is null || _image is null || !_overlay || SingleRectTarget is not { } target)
            {
                return -1;
            }

            if (!_profile.Rectangles.TryGetValue(target.Key, out var storedRect))
            {
                return -1;
            }

            var (displayRects, _) = ResolveDisplayLayout();
            var rect = ResolveRect(target.Key, storedRect, displayRects);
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

        /// <summary>
        /// Returns which grid spacing handle (column or row) is under the mouse, or 0.
        /// </summary>
        private int GridHandleHit(Point client)
        {
            if (_profile is null || _image is null || !_overlay || GridGeometry.FromProfile(_profile) is not { } geometry)
            {
                return 0;
            }

            var fit = Fit;
            var scaleX = fit.Width / (float)_profile.StandardScreen[0];
            var scaleY = fit.Height / (float)_profile.StandardScreen[1];
            const float hitRadius = 10f;
            var best = 0;
            var bestDistance = hitRadius;

            float Distance((double X, double Y) point)
            {
                var x = fit.X + ((float)point.X * scaleX);
                var y = fit.Y + ((float)point.Y * scaleY);
                var dx = x - client.X;
                var dy = y - client.Y;
                return MathF.Sqrt((dx * dx) + (dy * dy));
            }

            if (geometry.ColumnSpacingHandle is { } column)
            {
                var distance = Distance(column);
                if (distance <= bestDistance)
                {
                    bestDistance = distance;
                    best = GridGeometry.ColumnStepHandle;
                }
            }

            if (geometry.RowSpacingHandle is { } row)
            {
                var distance = Distance(row);
                if (distance <= bestDistance)
                {
                    bestDistance = distance;
                    best = GridGeometry.RowStepHandle;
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
            _collapseTargetOnClick = null;

            if (SingleRectTarget is not null)
            {
                var handle = HandleHit(e.Location);
                if (handle >= 0)
                {
                    BeginDrag(e.Location, handle);
                    return;
                }
            }

            var gridHandle = GridHandleHit(e.Location);
            if (gridHandle != 0)
            {
                var stepTarget = new ProfileTarget("driveDiscStep", true);
                if (!(_selection.Count == 1 && _selection.Contains(stepTarget) && Equals(_primary, stepTarget)))
                {
                    ApplySelection([stepTarget], stepTarget);
                }

                BeginDrag(e.Location, -1, gridHandle);
                return;
            }

            var ctrl = (ModifierKeys & Keys.Control) == Keys.Control;
            var shift = (ModifierKeys & Keys.Shift) == Keys.Shift;
            var hit = HitTest(e.Location);
            if (hit is not { } item)
            {
                if (!ctrl && !shift && _selection.Count > 0)
                {
                    ApplySelection([], null);
                }

                return;
            }

            if (ctrl)
            {
                var next = new List<ProfileTarget>(_selection);
                if (next.Remove(item))
                {
                    var primary = _primary == item
                        ? (next.Count > 0 ? next[^1] : (ProfileTarget?)null)
                        : _primary;
                    ApplySelection(next, primary);
                }
                else
                {
                    next.Add(item);
                    ApplySelection(next, item);
                }

                return;
            }

            if (shift)
            {
                var next = new List<ProfileTarget>(_selection);
                if (!next.Contains(item))
                {
                    next.Add(item);
                }

                ApplySelection(next, item);
                return;
            }

            if (_selection.Contains(item))
            {
                // Dragging any member of the current selection moves the whole group. If the click
                // turns out not to be a drag, releasing collapses the selection to the clicked target.
                if (_selection.Count > 1)
                {
                    _collapseTargetOnClick = item;
                }

                if (!Equals(_primary, item))
                {
                    _primary = item;
                    Invalidate();
                    SelectionChanged?.Invoke(_primary, _selection.Count);
                }

                BeginDrag(e.Location, -1);
                return;
            }

            ApplySelection([item], item);
            BeginDrag(e.Location, -1);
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
                var collapse = _collapseTargetOnClick;
                var moved = _dragMoved;
                EndDrag();
                UpdateCursor(e.Location);
                if (collapse is { } target && !moved && _selection.Count > 1 && _selection.Contains(target))
                {
                    ApplySelection([target], target);
                }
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
            if (_image is null || _profile is null || !_overlay || _selection.Count == 0)
            {
                return;
            }

            if (e.KeyCode == Keys.Escape)
            {
                ApplySelection([], null);
                e.Handled = true;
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

            if (SingleRectTarget is not null)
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

            var gridHandle = GridHandleHit(client);
            if (gridHandle != 0)
            {
                Cursor = gridHandle == GridGeometry.ColumnStepHandle ? Cursors.SizeWE : Cursors.SizeNS;
                return;
            }

            Cursor = HitTest(client) is null ? Cursors.Default : Cursors.SizeAll;
        }

        private void BeginDrag(Point client, int handle, int gridHandle = 0)
        {
            if (_profile is null || _selection.Count == 0)
            {
                return;
            }

            _dragOriginals.Clear();
            _dragDisplayOriginals = null;
            _dragDisplayOffsetX = 0;
            _dragDisplayOffsetY = 0;
            _dragGridHandle = 0;
            _dragGridOriginals = null;
            if (gridHandle != 0)
            {
                if (!_profile.Points.TryGetValue("driveDiscStep", out var step)
                    || !_profile.Points.TryGetValue("driveDiscOffset", out var offset))
                {
                    return;
                }

                // [stepX, stepY, offsetX, offsetY]
                _dragGridHandle = gridHandle;
                _dragGridOriginals = [step[0], step[1], offset[0], offset[1]];
            }
            else if (handle >= 0)
            {
                var target = SingleRectTarget;
                if (target is not { } rectTarget || !_profile.Rectangles.TryGetValue(rectTarget.Key, out var rect))
                {
                    return;
                }

                // Resize math works on the rectangle as currently displayed (row anchor applied),
                // then converts the result back to the stored seed coordinates.
                var displayed = ResolveRect(rectTarget.Key, rect, ResolveDisplayLayout().Rects);
                _dragOriginals.Add(new DragState(rectTarget, [rect[0], rect[1], rect[2], rect[3]]));
                _dragDisplayOriginals = [displayed[0], displayed[1], displayed[2], displayed[3]];
                _dragDisplayOffsetX = displayed[0] - rect[0];
                _dragDisplayOffsetY = displayed[1] - rect[1];
            }
            else
            {
                foreach (var target in _selection)
                {
                    if (target.IsPoint)
                    {
                        if (_profile.Points.TryGetValue(target.Key, out var point))
                        {
                            _dragOriginals.Add(new DragState(target, [point[0], point[1]]));
                        }
                    }
                    else if (_profile.Rectangles.TryGetValue(target.Key, out var rect))
                    {
                        _dragOriginals.Add(new DragState(target, [rect[0], rect[1], rect[2], rect[3]]));
                    }
                }
            }

            if (_dragOriginals.Count == 0 && _dragGridHandle == 0)
            {
                return;
            }

            _dragging = true;
            _dragHandle = handle;
            _dragStartClient = client;
            _dragMoved = false;
            Capture = true;
        }

        private void EndDrag()
        {
            _dragging = false;
            _dragOriginals.Clear();
            _dragDisplayOriginals = null;
            _dragDisplayOffsetX = 0;
            _dragDisplayOffsetY = 0;
            _dragHandle = -1;
            _dragGridHandle = 0;
            _dragGridOriginals = null;
            _dragMoved = false;
            _collapseTargetOnClick = null;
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
            if (!_dragging || _profile is null || (_dragOriginals.Count == 0 && _dragGridHandle == 0))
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
            if (deltaX != 0 || deltaY != 0)
            {
                _dragMoved = true;
            }

            if (_dragGridHandle != 0 && _dragGridOriginals is { Length: 4 } gridOriginals
                && GridGeometry.FromProfile(_profile) is { } geometry)
            {
                // The spacing handles sit halfway between the first two cells of the first
                // row/column, so moving a handle by delta changes the step by 2*delta. The
                // anchor (offset + step, i.e. the first cell) stays fixed.
                if (!_profile.Points.TryGetValue("driveDiscStep", out var step)
                    || !_profile.Points.TryGetValue("driveDiscOffset", out var offset))
                {
                    return;
                }

                var changed = false;
                if (_dragGridHandle == GridGeometry.ColumnStepHandle)
                {
                    var anchored = gridOriginals[0] + gridOriginals[2];
                    var maximum = MaxGridStep(geometry.FirstCenterX, geometry.Columns, standardWidth, anchored);
                    var next = Math.Clamp(gridOriginals[0] + (2 * deltaX), MinimumGridStep, maximum);
                    if (next != step[0])
                    {
                        step[0] = next;
                        offset[0] = anchored - next;
                        changed = true;
                    }
                }
                else
                {
                    var anchored = gridOriginals[1] + gridOriginals[3];
                    var maximum = MaxGridStep(geometry.FirstCenterY, geometry.Rows, standardHeight, anchored);
                    var next = Math.Clamp(gridOriginals[1] + (2 * deltaY), MinimumGridStep, maximum);
                    if (next != step[1])
                    {
                        step[1] = next;
                        offset[1] = anchored - next;
                        changed = true;
                    }
                }

                if (changed)
                {
                    NotifyGeometryChanged();
                }

                return;
            }

            if (_dragHandle >= 0)
            {
                if (_dragOriginals[0].Target.IsPoint
                    || !_profile.Rectangles.TryGetValue(_dragOriginals[0].Target.Key, out var rect))
                {
                    return;
                }

                const int minimumSize = 8;
                var original = _dragDisplayOriginals ?? _dragOriginals[0].Values;
                var x1 = original[0];
                var y1 = original[1];
                var x2 = original[2];
                var y2 = original[3];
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

                rect[0] = x1 - _dragDisplayOffsetX;
                rect[1] = y1 - _dragDisplayOffsetY;
                rect[2] = x2 - _dragDisplayOffsetX;
                rect[3] = y2 - _dragDisplayOffsetY;
                NotifyGeometryChanged();
                return;
            }

            // Group move: one shared, clamped delta keeps every selected target inside the screen
            // and preserves their relative offsets.
            var (dx, dy) = ClampGroupDelta(_dragOriginals, deltaX, deltaY, standardWidth, standardHeight);
            if (dx == 0 && dy == 0 && (deltaX != 0 || deltaY != 0))
            {
                return;
            }

            foreach (var state in _dragOriginals)
            {
                ApplyTranslation(state, dx, dy);
            }

            NotifyGeometryChanged();
        }

        private void Nudge(int deltaX, int deltaY)
        {
            if (_profile is null || _selection.Count == 0)
            {
                return;
            }

            if (_selection.Count == 1 && _selection[0] == new ProfileTarget("driveDiscStep", true))
            {
                NudgeGridStep(deltaX, deltaY);
                return;
            }

            var states = new List<DragState>();
            foreach (var target in _selection)
            {
                if (target.IsPoint)
                {
                    if (_profile.Points.TryGetValue(target.Key, out var point))
                    {
                        states.Add(new DragState(target, [point[0], point[1]]));
                    }
                }
                else if (_profile.Rectangles.TryGetValue(target.Key, out var rect))
                {
                    states.Add(new DragState(target, [rect[0], rect[1], rect[2], rect[3]]));
                }
            }

            if (states.Count == 0)
            {
                return;
            }

            var (dx, dy) = ClampGroupDelta(
                states, deltaX, deltaY, _profile.StandardScreen[0], _profile.StandardScreen[1]);
            if (dx == 0 && dy == 0)
            {
                return;
            }

            foreach (var state in states)
            {
                ApplyTranslation(state, dx, dy);
            }

            NotifyGeometryChanged();
        }

        /// <summary>
        /// Arrow keys on the selected driveDiscStep point adjust the column/row spacing by 1 px
        /// while compensating driveDiscOffset so the first grid cell stays anchored.
        /// </summary>
        private void NudgeGridStep(int deltaStepX, int deltaStepY)
        {
            if (_profile is null || GridGeometry.FromProfile(_profile) is not { } geometry
                || !_profile.Points.TryGetValue("driveDiscStep", out var step)
                || !_profile.Points.TryGetValue("driveDiscOffset", out var offset))
            {
                return;
            }

            var changed = false;
            if (deltaStepX != 0 && geometry.Columns >= 2)
            {
                var anchored = offset[0] + step[0];
                var maximum = MaxGridStep(geometry.FirstCenterX, geometry.Columns, _profile.StandardScreen[0], anchored);
                var next = Math.Clamp(step[0] + deltaStepX, MinimumGridStep, maximum);
                if (next != step[0])
                {
                    step[0] = next;
                    offset[0] = anchored - next;
                    changed = true;
                }
            }

            if (deltaStepY != 0 && geometry.Rows >= 2)
            {
                var anchored = offset[1] + step[1];
                var maximum = MaxGridStep(geometry.FirstCenterY, geometry.Rows, _profile.StandardScreen[1], anchored);
                var next = Math.Clamp(step[1] + deltaStepY, MinimumGridStep, maximum);
                if (next != step[1])
                {
                    step[1] = next;
                    offset[1] = anchored - next;
                    changed = true;
                }
            }

            if (changed)
            {
                NotifyGeometryChanged();
            }
        }

        /// <summary>
        /// Largest allowed grid step: keeps the last visible cell on screen and keeps
        /// driveDiscOffset non-negative (offset + step is the anchored first-cell driver).
        /// </summary>
        private static int MaxGridStep(int firstCenter, int count, int standardExtent, int anchoredOffsetPlusStep)
        {
            var lastCellLimit = count > 1
                ? (standardExtent - 4 - firstCenter) / (count - 1)
                : standardExtent - 4 - firstCenter;
            return Math.Max(MinimumGridStep, Math.Min(anchoredOffsetPlusStep, lastCellLimit));
        }

        private static (int Dx, int Dy) ClampGroupDelta(
            IReadOnlyList<DragState> states, int deltaX, int deltaY, int width, int height)
        {
            var dxMin = int.MinValue;
            var dxMax = int.MaxValue;
            var dyMin = int.MinValue;
            var dyMax = int.MaxValue;
            foreach (var state in states)
            {
                int left;
                int top;
                int right;
                int bottom;
                if (state.Target.IsPoint)
                {
                    left = right = state.Values[0];
                    top = bottom = state.Values[1];
                }
                else
                {
                    left = state.Values[0];
                    top = state.Values[1];
                    right = state.Values[2];
                    bottom = state.Values[3];
                }

                dxMin = Math.Max(dxMin, -left);
                dxMax = Math.Min(dxMax, width - right);
                dyMin = Math.Max(dyMin, -top);
                dyMax = Math.Min(dyMax, height - bottom);
            }

            if (dxMin > dxMax)
            {
                dxMin = 0;
                dxMax = 0;
            }

            if (dyMin > dyMax)
            {
                dyMin = 0;
                dyMax = 0;
            }

            return (Math.Clamp(deltaX, dxMin, dxMax), Math.Clamp(deltaY, dyMin, dyMax));
        }

        private void ApplyTranslation(DragState state, int dx, int dy)
        {
            if (_profile is null)
            {
                return;
            }

            if (state.Target.IsPoint)
            {
                if (_profile.Points.TryGetValue(state.Target.Key, out var point))
                {
                    point[0] = state.Values[0] + dx;
                    point[1] = state.Values[1] + dy;
                }
            }
            else if (_profile.Rectangles.TryGetValue(state.Target.Key, out var rect))
            {
                rect[0] = state.Values[0] + dx;
                rect[1] = state.Values[1] + dy;
                rect[2] = state.Values[2] + dx;
                rect[3] = state.Values[3] + dy;
            }
        }

        private void NotifyGeometryChanged()
        {
            _displayLayoutValid = false;
            Invalidate();
            GeometryChanged?.Invoke();
        }
    }
}
#endif
