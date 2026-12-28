using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using ZZZManager.Core;
using ZZZManager.Interop;
using ZZZManager.Ocr;
using ZZZManager.Scanning;
using ZZZManager.Server;

namespace ZZZManager.Ui;

/// <summary>
/// End-user window shown by Release builds and the release package. It exposes only the local
/// manager server controls, the website origin setting, job status, cancellation and the activity
/// log. Calibration, OCR tests, filter/tune test groups and the HTTP test client live in the
/// developer window compiled into Debug builds only.
/// </summary>
public sealed class UserMainForm : Form
{
    private const int CancelHotKeyId = 0x5A5B;
    private const string CancelHotKeyText = "Ctrl+Alt+Q";
    private const string DefaultProcessName = "ZenlessZoneZero";

    // Catppuccin Mocha palette.
    private static class Palette
    {
        public static readonly Color Base = Color.FromArgb(0x1e, 0x1e, 0x2e);
        public static readonly Color Mantle = Color.FromArgb(0x18, 0x18, 0x25);
        public static readonly Color Crust = Color.FromArgb(0x11, 0x11, 0x1b);
        public static readonly Color Surface0 = Color.FromArgb(0x31, 0x32, 0x44);
        public static readonly Color Surface1 = Color.FromArgb(0x45, 0x47, 0x5a);
        public static readonly Color Surface2 = Color.FromArgb(0x58, 0x5b, 0x70);
        public static readonly Color Overlay0 = Color.FromArgb(0x6c, 0x70, 0x86);
        public static readonly Color Overlay1 = Color.FromArgb(0x7f, 0x84, 0x9c);
        public static readonly Color Subtext0 = Color.FromArgb(0xa6, 0xad, 0xc8);
        public static readonly Color Subtext1 = Color.FromArgb(0xba, 0xc2, 0xde);
        public static readonly Color Text = Color.FromArgb(0xcd, 0xd6, 0xf4);
        public static readonly Color Lavender = Color.FromArgb(0xb4, 0xbe, 0xfe);
        public static readonly Color Blue = Color.FromArgb(0x89, 0xb4, 0xfa);
        public static readonly Color Sapphire = Color.FromArgb(0x74, 0xc7, 0xec);
        public static readonly Color Green = Color.FromArgb(0xa6, 0xe3, 0xa1);
        public static readonly Color Yellow = Color.FromArgb(0xf9, 0xe2, 0xaf);
        public static readonly Color Maroon = Color.FromArgb(0xeb, 0xa0, 0xac);
        public static readonly Color Red = Color.FromArgb(0xf3, 0x8b, 0xa8);
    }

    private readonly ManagerSettings _managerSettings;
    private readonly GameCatalogs _catalogs;
    private readonly JobEngine _jobEngine;
    private readonly WarehouseActionExecutor _actionExecutor;
    private readonly GameWarehouseActionSource _actionSource;
    private readonly EquipmentActionExecutor _equipmentExecutor;
    private readonly GameEquipmentActionSource _equipmentSource;
    private readonly DriveDiscTuneExecutor _tuneExecutor;
    private readonly GameTuneActionSource _tuneSource;
    private readonly DiscUpgradeExecutor _upgradeExecutor;
    private readonly DiscDismantleExecutor _dismantleExecutor;
    private readonly GameDismantleActionSource _dismantleSource;
    private readonly ManagerInstructionExecutor _instructionExecutor;
    private readonly ManagerServer _managerServer;
    private readonly WaitTelemetry _waitTelemetry = new();
    private readonly FailureDiagnostics _diagnostics = new();
    private readonly System.Windows.Forms.Timer _statusTimer = new() { Interval = 500 };
    private JobIndicatorOverlay? _jobIndicator;

    private readonly TextBox _portBox = new();
    private readonly CheckBox _enabledCheck = new ThemedCheckBox();
    private readonly CheckBox _dryRunCheck = new ThemedCheckBox();
    private readonly CheckBox _filtersCheck = new ThemedCheckBox();
    private readonly ThemedButton _serverToggleButton = new();
    private readonly ThemedButton _cancelJobButton = new();
    private readonly Label _statusLabel = new();
    private readonly Label _hintLabel = new();
    private readonly TextBox _originsBox = new();
    private readonly TextBox _logBox = new();
    private readonly Label _updateLabel = new();
    private readonly ThemedButton _updateButton = new();
    private readonly CheckBox _autoUpdateCheck = new ThemedCheckBox();
    private readonly GitHubUpdateClient _updateClient = new();
    private CancellationTokenSource? _updateCts;
    private UpdateRelease? _pendingUpdate;
    private string? _pendingUpdateZip;
    private bool _updateBusy;

    private volatile string _serverProcessName = DefaultProcessName;
    private bool _populating;
    private bool _ready;
    private bool _serverButtonIsStop;

    public UserMainForm()
    {
        _managerSettings = ManagerSettings.Load();
        _catalogs = GameCatalogs.LoadDefault();
        var scanOptions = new ScanOptions();
        _actionSource = new GameWarehouseActionSource(scanOptions, _catalogs, AppendLog, _waitTelemetry);
        _actionExecutor = new WarehouseActionExecutor(_actionSource)
        {
            MaxSelectedSets = ScanProfileFile.Load().ResolveRequired(ScanOptions.DefaultProfileName).Filter?.MaxSelectedSets
                ?? DriveDiscFilterPlanner.DefaultMaxSelectedSets,
            TotalCatalogSets = _catalogs.DiscSetNames.Count,
            UseInGameFilters = _managerSettings.UseInGameFilters,
        };
        _equipmentSource = new GameEquipmentActionSource(scanOptions, _catalogs, AppendLog, _waitTelemetry);
        _equipmentExecutor = new EquipmentActionExecutor(_equipmentSource)
        {
            UseInGameFilters = _managerSettings.UseInGameFilters,
            Log = AppendLog,
        };
        _tuneSource = new GameTuneActionSource(scanOptions, _catalogs, AppendLog, _waitTelemetry);
        _tuneExecutor = new DriveDiscTuneExecutor(_tuneSource)
        {
            Log = AppendLog,
        };
        _upgradeExecutor = new DiscUpgradeExecutor(_equipmentSource)
        {
            UseInGameFilters = _managerSettings.UseInGameFilters,
            Log = AppendLog,
        };
        _dismantleSource = new GameDismantleActionSource(scanOptions, _catalogs, AppendLog, _waitTelemetry);
        _dismantleExecutor = new DiscDismantleExecutor(_dismantleSource)
        {
            Log = AppendLog,
        };
        _instructionExecutor = new ManagerInstructionExecutor(_actionExecutor, _equipmentExecutor, _tuneExecutor, _upgradeExecutor, _dismantleExecutor);
        _jobEngine = new JobEngine(_instructionExecutor, _catalogs, _managerSettings);
        _managerServer = new ManagerServer(_jobEngine, _managerSettings, IsGameProcessRunning);
        _jobEngine.Log += AppendLog;
        _managerServer.Log += AppendLog;
        _diagnostics.ProcessName = DefaultProcessName;
        _diagnostics.WaitTelemetry = _waitTelemetry;
        _diagnostics.Log += AppendLog;
        _jobEngine.InstructionFailed += failure => _diagnostics.CaptureFailure(failure);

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

        Text = $"ZZZ Manager {AppInfo.Version}";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(920, 640);
        Size = new Size(1080, 800);
        Font = new Font("Segoe UI", 9f);
        BackColor = Palette.Base;
        ForeColor = Palette.Text;
        KeyPreview = true;

        BuildLayout();
        PopulateControls();
        _ready = true;

        _statusTimer.Tick += (_, _) => RefreshStatus();
        _statusTimer.Start();
        RefreshStatus();
        Shown += async (_, _) =>
        {
            if (_managerSettings.AutoUpdate)
            {
                await CheckForUpdatesAsync(manual: false);
            }
        };

        AppendLog($"ZZZ Manager {AppInfo.Version} ready.");
        var ocr = OcrModelPreflight.Check(loadSession: false);
        if (!ocr.Ok)
        {
            AppendLog($"WARNING: OCR model is not ready ({ocr.Summary}: {ocr.Detail}). Jobs will fail until the app files are restored.");
        }

        AppendLog("Start the server, then use the website. Keep the game running in English at 1920x1080.");
    }

    // ---------------------------------------------------------------------------------------------
    // Theme helpers and custom controls
    // ---------------------------------------------------------------------------------------------

    private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return path;
        }

        var diameter = Math.Min(Math.Min(radius * 2, bounds.Width), bounds.Height);
        if (diameter <= 1)
        {
            path.AddRectangle(bounds);
            return path;
        }

        var arc = new Rectangle(bounds.Location, new Size(diameter, diameter));
        path.AddArc(arc, 180, 90);
        arc.X = bounds.Right - diameter;
        path.AddArc(arc, 270, 90);
        arc.Y = bounds.Bottom - diameter;
        path.AddArc(arc, 0, 90);
        arc.X = bounds.Left;
        path.AddArc(arc, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static Label MakeLabel(string text) => new()
    {
        Text = text,
        AutoSize = true,
        BackColor = Palette.Mantle,
        ForeColor = Palette.Subtext1,
        Margin = new Padding(3, 6, 3, 3)
    };

    private Panel WrapInput(TextBox box, bool fill, int height = 0, int width = 0)
    {
        var border = new Panel
        {
            BackColor = Palette.Surface1,
            Padding = new Padding(1),
            Dock = fill ? DockStyle.Fill : DockStyle.None,
            Height = height,
            Width = width
        };
        box.BorderStyle = BorderStyle.None;
        box.Dock = DockStyle.Fill;
        box.HandleCreated += (_, _) => HideVerticalScrollBar(box);
        border.Controls.Add(box);
        box.Enter += (_, _) => border.BackColor = Palette.Blue;
        box.Leave += (_, _) => border.BackColor = Palette.Surface1;
        return border;
    }

    private sealed class ThemedGroupBox : Panel
    {
        public ThemedGroupBox()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Palette.Mantle;
            ForeColor = Palette.Text;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var border = new Pen(Palette.Surface1, 1))
            using (var path = RoundedRect(rect, 8))
            {
                e.Graphics.DrawPath(border, path);
            }

            if (!string.IsNullOrEmpty(Text))
            {
                using var titleFont = new Font(Font, FontStyle.Bold);
                TextRenderer.DrawText(
                    e.Graphics,
                    Text,
                    titleFont,
                    new Point(14, 10),
                    Palette.Lavender,
                    Palette.Mantle,
                    TextFormatFlags.NoPrefix);
            }
        }
    }

    private sealed class ThemedButton : Button
    {
        private Color _normalColor = Palette.Blue;
        private Color _hoverColor = Palette.Sapphire;
        private Color _pressedColor = Palette.Surface2;
        private bool _hover;
        private bool _pressed;

        public ThemedButton()
        {
            SetStyle(
                ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw,
                true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false;
            Cursor = Cursors.Hand;
            ForeColor = Palette.Crust;
            BackColor = Palette.Mantle;
        }

        public void SetColors(Color normal, Color hover, Color pressed, Color text, Color? disabledText = null)
        {
            _normalColor = normal;
            _hoverColor = hover;
            _pressedColor = pressed;
            ForeColor = text;
            Tag = disabledText;
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = false;
            _pressed = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs mevent)
        {
            _pressed = true;
            Invalidate();
            base.OnMouseDown(mevent);
        }

        protected override void OnMouseUp(MouseEventArgs mevent)
        {
            _pressed = false;
            Invalidate();
            base.OnMouseUp(mevent);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            Invalidate();
            base.OnEnabledChanged(e);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            Invalidate();
            base.OnGotFocus(e);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            Invalidate();
            base.OnLostFocus(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent?.BackColor ?? Palette.Mantle);

            var rect = new Rectangle(0, 0, Width - 1, Height - 1);
            var fill = !Enabled
                ? Palette.Surface0
                : _pressed ? _pressedColor : _hover ? _hoverColor : _normalColor;
            var fore = !Enabled
                ? (Tag is Color disabled ? disabled : Palette.Overlay0)
                : ForeColor;

            using (var path = RoundedRect(rect, 6))
            using (var brush = new SolidBrush(fill))
            {
                g.FillPath(brush, path);
            }

            TextRenderer.DrawText(
                g,
                Text,
                Font,
                ClientRectangle,
                fore,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            if (Focused && ShowFocusCues && Enabled)
            {
                using var focusPen = new Pen(Color.FromArgb(150, Palette.Text), 1);
                using var focusPath = RoundedRect(Rectangle.Inflate(rect, -2, -2), 4);
                g.DrawPath(focusPen, focusPath);
            }
        }
    }

    private sealed class ThemedCheckBox : CheckBox
    {
        private bool _hover;

        public ThemedCheckBox()
        {
            SetStyle(
                ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw,
                true);
            BackColor = Palette.Mantle;
            ForeColor = Palette.Text;
            AutoSize = true;
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            var textSize = TextRenderer.MeasureText(string.IsNullOrEmpty(Text) ? " " : Text, Font);
            return new Size(16 + 8 + textSize.Width + 4, Math.Max(24, textSize.Height + 8));
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnCheckedChanged(EventArgs e)
        {
            Invalidate();
            base.OnCheckedChanged(e);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            Invalidate();
            base.OnEnabledChanged(e);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            Invalidate();
            base.OnGotFocus(e);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            Invalidate();
            base.OnLostFocus(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);

            const int boxSize = 16;
            var box = new Rectangle(1, Math.Max(0, (Height - boxSize) / 2), boxSize, boxSize);
            var fill = !Enabled
                ? Palette.Surface0
                : Checked
                    ? Palette.Blue
                    : _hover ? Palette.Surface1 : Palette.Surface0;
            var border = !Enabled
                ? Palette.Surface2
                : Checked
                    ? Palette.Blue
                    : _hover ? Palette.Overlay1 : Palette.Overlay0;

            using (var path = RoundedRect(box, 4))
            using (var brush = new SolidBrush(fill))
            using (var pen = new Pen(Focused ? Palette.Lavender : border, 1.4f))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }

            if (Checked)
            {
                using var checkPen = new Pen(Enabled ? Palette.Crust : Palette.Overlay0, 2f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round
                };
                g.DrawLines(checkPen, new[]
                {
                    new Point(box.Left + 4, box.Top + 8),
                    new Point(box.Left + 7, box.Top + 11),
                    new Point(box.Left + 12, box.Top + 5)
                });
            }

            var textRect = new Rectangle(box.Right + 7, 0, Math.Max(0, Width - box.Right - 7), Height);
            TextRenderer.DrawText(
                g,
                Text,
                Font,
                textRect,
                Enabled ? Palette.Text : Palette.Overlay0,
                BackColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Layout
    // ---------------------------------------------------------------------------------------------

    private void BuildLayout()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(14),
            BackColor = Palette.Base
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.Controls.Add(BuildServerGroup(), 0, 0);
        root.Controls.Add(BuildOriginsGroup(), 0, 1);
        root.Controls.Add(BuildLogGroup(), 0, 2);
        Controls.Add(root);
    }

    private Control BuildServerGroup()
    {
        var group = new ThemedGroupBox
        {
            Text = "Manager server",
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(12, 36, 12, 12),
            Margin = new Padding(0, 0, 0, 10)
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = Palette.Mantle
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var row = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = true,
            Margin = new Padding(0),
            BackColor = Palette.Mantle
        };

        row.Controls.Add(MakeLabel("Port:"));

        _portBox.TextAlign = HorizontalAlignment.Center;
        _portBox.MaxLength = 5;
        _portBox.BackColor = Palette.Surface0;
        _portBox.ForeColor = Palette.Text;
        _portBox.Font = new Font("Consolas", 9.5f);
        _portBox.AccessibleName = "Port";
        _portBox.KeyPress += (_, e) =>
        {
            if (!char.IsControl(e.KeyChar) && !char.IsDigit(e.KeyChar))
            {
                e.Handled = true;
            }
        };
        _portBox.TextChanged += (_, _) => OnSettingsChanged(save: false);
        _portBox.Leave += (_, _) =>
        {
            ApplySettingsFromControls();
            SaveSettingsQuietly();
        };
        var portWrap = WrapInput(_portBox, fill: false, height: 26, width: 74);
        portWrap.Margin = new Padding(1, 1, 10, 1);
        row.Controls.Add(portWrap);

        _serverToggleButton.Text = "Start server";
        _serverToggleButton.AutoSize = true;
        _serverToggleButton.Padding = new Padding(10, 4, 10, 4);
        _serverToggleButton.Margin = new Padding(3, 0, 14, 0);
        _serverToggleButton.AccessibleName = "Start server";
        _serverToggleButton.SetColors(
            Palette.Blue,
            Palette.Sapphire,
            ControlPaint.Dark(Palette.Blue, 0.12f),
            Palette.Crust);
        _serverToggleButton.Click += (_, _) => ToggleServer();
        row.Controls.Add(_serverToggleButton);

        _enabledCheck.Text = "Manager enabled (accept jobs)";
        _enabledCheck.Margin = new Padding(3, 5, 14, 3);
        _enabledCheck.CheckedChanged += (_, _) => OnSettingsChanged(save: true);
        row.Controls.Add(_enabledCheck);

        _dryRunCheck.Text = "Dry run (no game input)";
        _dryRunCheck.Margin = new Padding(3, 5, 14, 3);
        _dryRunCheck.CheckedChanged += (_, _) => OnSettingsChanged(save: true);
        row.Controls.Add(_dryRunCheck);

        _filtersCheck.Text = "Use in-game filters";
        _filtersCheck.Margin = new Padding(3, 5, 14, 3);
        _filtersCheck.CheckedChanged += (_, _) => OnSettingsChanged(save: true);
        row.Controls.Add(_filtersCheck);

        _cancelJobButton.Text = $"Cancel job ({CancelHotKeyText})";
        _cancelJobButton.AutoSize = true;
        _cancelJobButton.Padding = new Padding(8, 4, 8, 4);
        _cancelJobButton.Margin = new Padding(3, 0, 3, 0);
        _cancelJobButton.Enabled = false;
        _cancelJobButton.SetColors(Palette.Surface1, Palette.Surface2, Palette.Overlay0, Palette.Text, Palette.Overlay0);
        _cancelJobButton.Click += (_, _) => CancelJob();
        row.Controls.Add(_cancelJobButton);

        layout.Controls.Add(row, 0, 0);

        var updateRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = true,
            Margin = new Padding(0, 8, 0, 0),
            BackColor = Palette.Mantle
        };
        updateRow.Controls.Add(MakeLabel("Updates:"));
        _updateLabel.AutoSize = true;
        _updateLabel.MaximumSize = new Size(560, 0);
        _updateLabel.BackColor = Palette.Mantle;
        _updateLabel.ForeColor = Palette.Subtext0;
        _updateLabel.Margin = new Padding(3, 6, 14, 3);
        _updateLabel.Text = "not checked yet";
        updateRow.Controls.Add(_updateLabel);
        _updateButton.Text = "Check for updates";
        _updateButton.AutoSize = true;
        _updateButton.Padding = new Padding(8, 4, 8, 4);
        _updateButton.Margin = new Padding(3, 0, 14, 0);
        _updateButton.AccessibleName = "Check for updates";
        _updateButton.SetColors(Palette.Surface1, Palette.Surface2, Palette.Overlay0, Palette.Text, Palette.Overlay0);
        _updateButton.Click += async (_, _) => await OnUpdateButtonClickedAsync();
        updateRow.Controls.Add(_updateButton);
        _autoUpdateCheck.Text = "Check automatically";
        _autoUpdateCheck.AccessibleName = "Check for updates automatically";
        _autoUpdateCheck.Margin = new Padding(3, 5, 14, 3);
        _autoUpdateCheck.CheckedChanged += (_, _) => OnSettingsChanged(save: true);
        updateRow.Controls.Add(_autoUpdateCheck);
        layout.Controls.Add(updateRow, 0, 1);

        _statusLabel.AutoSize = true;
        _statusLabel.MaximumSize = new Size(980, 0);
        _statusLabel.Font = new Font(Font, FontStyle.Bold);
        _statusLabel.BackColor = Palette.Mantle;
        _statusLabel.ForeColor = Palette.Subtext0;
        _statusLabel.Margin = new Padding(3, 10, 3, 3);
        layout.Controls.Add(_statusLabel, 0, 2);

        _hintLabel.AutoSize = true;
        _hintLabel.MaximumSize = new Size(980, 0);
        _hintLabel.BackColor = Palette.Mantle;
        _hintLabel.ForeColor = Palette.Subtext0;
        _hintLabel.Margin = new Padding(3, 2, 3, 0);
        _hintLabel.Text =
            "Start the server, then use the website on this PC. Keep the game running in English at " +
            "1920x1080. If the game runs as administrator, run ZZZ Manager as administrator too. " +
            "If a job stops responding, press Cancel job.";
        layout.Controls.Add(_hintLabel, 0, 3);

        group.Controls.Add(layout);
        return group;
    }

    private Control BuildOriginsGroup()
    {
        var group = new ThemedGroupBox
        {
            Text = "Website address allowed to connect (origin only, for example https://your-site.example)",
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(12, 36, 12, 12),
            Margin = new Padding(0, 0, 0, 10)
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Palette.Mantle
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        _originsBox.Multiline = true;
        _originsBox.AcceptsReturn = true;
        _originsBox.ScrollBars = ScrollBars.Vertical;
        _originsBox.Font = new Font("Consolas", 9.5f);
        _originsBox.BackColor = Palette.Surface0;
        _originsBox.ForeColor = Palette.Text;
        _originsBox.AccessibleName = "Website address allowed to connect";
        _originsBox.TextChanged += (_, _) => OnSettingsChanged(save: false);
        _originsBox.Leave += (_, _) =>
        {
            ApplySettingsFromControls();
            SaveSettingsQuietly();
        };
        var originsWrap = WrapInput(_originsBox, fill: false, height: 62);
        originsWrap.Dock = DockStyle.Top;
        originsWrap.Margin = new Padding(0, 0, 0, 2);
        layout.Controls.Add(originsWrap, 0, 0);

        var hint = new Label
        {
            AutoSize = true,
            BackColor = Palette.Mantle,
            ForeColor = Palette.Subtext0,
            Margin = new Padding(3, 4, 3, 0),
            Text = "Paste the website address from the browser address bar. One address per line or comma separated. " +
                "Localhost addresses are always allowed."
        };
        layout.Controls.Add(hint, 0, 1);

        group.Controls.Add(layout);
        return group;
    }

    private Control BuildLogGroup()
    {
        var group = new ThemedGroupBox
        {
            Text = "Activity log",
            Dock = DockStyle.Fill,
            Padding = new Padding(12, 36, 12, 12),
            Margin = new Padding(0)
        };

        _logBox.Multiline = true;
        _logBox.ReadOnly = true;
        _logBox.ScrollBars = ScrollBars.Vertical;
        _logBox.Font = new Font("Consolas", 9f);
        _logBox.BackColor = Palette.Crust;
        _logBox.ForeColor = Palette.Subtext1;
        _logBox.AccessibleName = "Activity log";
        var logWrap = WrapInput(_logBox, fill: true);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Palette.Mantle
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Margin = new Padding(0, 0, 0, 6),
            BackColor = Palette.Mantle
        };
        var exportButton = new ThemedButton
        {
            Text = "Export diagnostics…",
            AutoSize = true,
            Padding = new Padding(8, 4, 8, 4),
            Margin = new Padding(6, 0, 0, 0),
            AccessibleName = "Export diagnostics"
        };
        exportButton.SetColors(Palette.Surface1, Palette.Surface2, Palette.Overlay0, Palette.Text, Palette.Overlay0);
        exportButton.Click += (_, _) => ExportDiagnostics();
        toolbar.Controls.Add(exportButton);

        var openButton = new ThemedButton
        {
            Text = "Open logs folder",
            AutoSize = true,
            Padding = new Padding(8, 4, 8, 4),
            Margin = new Padding(0),
            AccessibleName = "Open logs folder"
        };
        openButton.SetColors(Palette.Surface1, Palette.Surface2, Palette.Overlay0, Palette.Text, Palette.Overlay0);
        openButton.Click += (_, _) => OpenDiagnosticsFolder();
        toolbar.Controls.Add(openButton);

        var failureHint = new Label
        {
            AutoSize = true,
            BackColor = Palette.Mantle,
            ForeColor = Palette.Subtext0,
            Margin = new Padding(3, 8, 3, 0),
            Text = "Failure screenshots and logs are saved in Data\\diagnostics."
        };
        toolbar.Controls.Add(failureHint);

        layout.Controls.Add(toolbar, 0, 0);
        layout.Controls.Add(logWrap, 0, 1);
        group.Controls.Add(layout);
        return group;
    }

    // ---------------------------------------------------------------------------------------------
    // Settings and server controls
    // ---------------------------------------------------------------------------------------------

    private void PopulateControls()
    {
        _populating = true;
        try
        {
            _portBox.Text = Math.Clamp(_managerSettings.Port, 1, 65535).ToString();
            _enabledCheck.Checked = _managerSettings.Enabled;
            _dryRunCheck.Checked = _managerSettings.DryRun;
            _filtersCheck.Checked = _managerSettings.UseInGameFilters;
            _autoUpdateCheck.Checked = _managerSettings.AutoUpdate;
            _originsBox.Text = string.Join(Environment.NewLine, _managerSettings.AllowedOrigins);
        }
        finally
        {
            _populating = false;
        }
    }

    private void OnSettingsChanged(bool save)
    {
        if (!_ready || _populating)
        {
            return;
        }

        ApplySettingsFromControls();
        if (save)
        {
            SaveSettingsQuietly();
        }

        RefreshStatus();
    }

    private void ApplySettingsFromControls()
    {
        if (int.TryParse(_portBox.Text.Trim(), out var port) && port is >= 1 and <= 65535)
        {
            _managerSettings.Port = port;
        }

        _managerSettings.Enabled = _enabledCheck.Checked;
        _managerSettings.DryRun = _dryRunCheck.Checked;
        _managerSettings.UseInGameFilters = _filtersCheck.Checked;
        _managerSettings.AutoUpdate = _autoUpdateCheck.Checked;
        _actionExecutor.UseInGameFilters = _managerSettings.UseInGameFilters;
        _equipmentExecutor.UseInGameFilters = _managerSettings.UseInGameFilters;
        _upgradeExecutor.UseInGameFilters = _managerSettings.UseInGameFilters;

        var origins = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in _originsBox.Text.Split(
                     new[] { ',', ';', '\r', '\n' },
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (seen.Add(part))
            {
                origins.Add(part);
            }
        }

        _managerSettings.AllowedOrigins = origins;
        _managerSettings.Normalize();
    }

    private void SaveSettingsQuietly()
    {
        try
        {
            _managerSettings.Save();
        }
        catch (Exception ex)
        {
            AppendLog($"Cannot save settings: {ex.Message}");
        }
    }

    private void OpenDiagnosticsFolder()
    {
        try
        {
            Directory.CreateDirectory(_diagnostics.Directory);
            Process.Start(new ProcessStartInfo
            {
                FileName = _diagnostics.Directory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            AppendLog($"Cannot open diagnostics folder: {ex.Message}");
            MessageBox.Show(
                this,
                $"Cannot open the logs folder.\n\n{_diagnostics.Directory}\n\n{ex.Message}",
                "Open logs folder",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void ExportDiagnostics()
    {
        using var dialog = new SaveFileDialog
        {
            Title = "Export diagnostics",
            Filter = "Zip archive (*.zip)|*.zip",
            FileName = $"ZZZManager-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
            OverwritePrompt = true,
            AddExtension = true,
            DefaultExt = "zip"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        try
        {
            _diagnostics.ExportBundle(dialog.FileName);
            AppendLog($"Diagnostics exported: {dialog.FileName}");
            MessageBox.Show(
                this,
                $"Diagnostics exported to:\n{dialog.FileName}",
                "Export diagnostics",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            AppendLog($"Cannot export diagnostics: {ex.Message}");
            MessageBox.Show(
                this,
                $"Cannot export diagnostics.\n\n{ex.Message}",
                "Export diagnostics",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void ToggleServer()
    {
        ApplySettingsFromControls();
        if (_managerServer.IsRunning)
        {
            _managerServer.Stop();
        }
        else
        {
            if (!int.TryParse(_portBox.Text.Trim(), out var requestedPort) || requestedPort is < 1 or > 65535)
            {
                MessageBox.Show(
                    this,
                    "Port must be a number from 1 to 65535.",
                    "Manager server",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }

            _managerSettings.Port = requestedPort;
            try
            {
                _managerServer.Start();
            }
            catch (Exception ex)
            {
                AppendLog($"Cannot start server on 127.0.0.1:{_managerSettings.Port}: {ex.Message}");
                MessageBox.Show(
                    this,
                    $"Cannot start the manager server on 127.0.0.1:{_managerSettings.Port}.\n\n{ex.Message}\n\n" +
                    "Pick another port or stop the process already using it.",
                    "Manager server",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }

        SaveSettingsQuietly();
        RefreshStatus();
    }

    private async Task OnUpdateButtonClickedAsync()
    {
        if (_pendingUpdate is not null && _pendingUpdateZip is not null)
        {
            RestartForUpdate();
            return;
        }

        await CheckForUpdatesAsync(manual: true);
    }

    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (_updateBusy)
        {
            return;
        }

        _updateBusy = true;
        _updateButton.Enabled = false;
        SetUpdateLabel("Checking for updates…");
        _updateCts?.Dispose();
        _updateCts = new CancellationTokenSource();
        var cancellationToken = _updateCts.Token;
        try
        {
            var release = await _updateClient.GetLatestReleaseAsync(cancellationToken).ConfigureAwait(true);
            if (release is null)
            {
                throw new InvalidOperationException(
                    "The latest GitHub release has no ZZZManager win-x64 package.");
            }

            var current = AppUpdate.CurrentVersion;
            if (!AppUpdate.IsNewerVersion(current, release.Version))
            {
                var text = $"You have the latest version (v{current}).";
                SetUpdateLabel(text);
                AppendLog($"Update check: {text}");
                if (manual)
                {
                    MessageBox.Show(
                        this,
                        text,
                        "Updates",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }

                return;
            }

            AppendLog($"Update v{release.Version} is available; downloading {release.AssetName}.");
            SetUpdateLabel($"Update v{release.Version} available. Downloading…");
            var zipPath = await AppUpdatePackage
                .DownloadAndVerifyAsync(_updateClient, release, cancellationToken)
                .ConfigureAwait(true);
            if (IsDisposed || Disposing)
            {
                return;
            }

            _pendingUpdate = release;
            _pendingUpdateZip = zipPath;
            SetUpdateLabel($"Update v{release.Version} ready (checksum verified).");
            AppendLog($"Update v{release.Version} downloaded and verified: {zipPath}");
            _updateButton.Text = "Restart to update";
            var answer = MessageBox.Show(
                this,
                $"ZZZ Manager {release.Version} is ready to install.\n\nRestart now to apply the update?",
                "Update ready",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Information);
            if (answer == DialogResult.Yes)
            {
                RestartForUpdate();
                return;
            }

            AppendLog("Update ready. Click Restart to update when no job is running.");
        }
        catch (OperationCanceledException)
        {
            SetUpdateLabel("Update check cancelled.");
        }
        catch (Exception ex)
        {
            AppendLog($"Update check failed: {ex.Message}");
            SetUpdateLabel("Update check failed.");
            if (manual)
            {
                MessageBox.Show(
                    this,
                    $"Could not check for updates.\n\n{ex.Message}",
                    "Updates",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }
        finally
        {
            _updateBusy = false;
            if (!IsDisposed && !Disposing)
            {
                if (_pendingUpdate is null)
                {
                    _updateButton.Text = "Check for updates";
                }

                _updateButton.Enabled = true;
            }
        }
    }

    private void RestartForUpdate()
    {
        if (_pendingUpdate is null || _pendingUpdateZip is null)
        {
            return;
        }

        if (_jobEngine.IsBusy)
        {
            MessageBox.Show(
                this,
                "A job is still running. Wait for it to finish or cancel it before restarting.",
                "Update",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        try
        {
            var installDirectory = AppPaths.BaseDirectory.TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar);
            AppUpdateInstaller.Launch(_pendingUpdateZip, installDirectory, Environment.ProcessId);
            AppendLog($"Restarting to install update v{_pendingUpdate.Version}…");
            Close();
        }
        catch (Exception ex)
        {
            AppendLog($"Cannot start the update helper: {ex.Message}");
            MessageBox.Show(
                this,
                $"Could not start the update.\n\n{ex.Message}\n\n" +
                $"You can download the new version from {_pendingUpdate.ReleaseUrl}",
                "Update",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void SetUpdateLabel(string text)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }

        if (InvokeRequired)
        {
            try
            {
                BeginInvoke(() => SetUpdateLabel(text));
            }
            catch (InvalidOperationException)
            {
            }

            return;
        }

        _updateLabel.Text = text;
    }

    private void CancelJob()
    {
        if (_jobEngine.CancelCurrent())
        {
            AppendLog($"Cancel job ({CancelHotKeyText}) requested. Remaining instructions will be reported as aborted.");
        }
        else
        {
            AppendLog("No job is currently running.");
        }

        RefreshStatus();
    }

    private void RefreshStatus()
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
            "running" => $"running {status.Progress?.Completed ?? 0}/{status.Progress?.Total ?? 0}",
            "completed" => "last job completed",
            _ => "idle",
        };

        _statusLabel.Text =
            $"{(running ? $"Server listening on http://127.0.0.1:{_managerServer.Port}" : "Server stopped")} | " +
            $"{(_managerSettings.Enabled ? "Manager enabled" : "Manager paused")} | " +
            $"{(_managerSettings.DryRun ? "Dry run: on" : "Live actions")} | " +
            $"Game: {(gameAlive ? "running" : "not found")} | Job: {jobText}";
        _statusLabel.ForeColor = running
            ? (_managerSettings.DryRun ? Palette.Yellow : Palette.Green)
            : Palette.Subtext0;

        if (_serverButtonIsStop != running)
        {
            _serverButtonIsStop = running;
            _serverToggleButton.Text = running ? "Stop server" : "Start server";
            _serverToggleButton.AccessibleName = _serverToggleButton.Text;
            if (running)
            {
                _serverToggleButton.SetColors(
                    Palette.Red,
                    Palette.Maroon,
                    ControlPaint.Dark(Palette.Red, 0.12f),
                    Palette.Crust);
            }
            else
            {
                _serverToggleButton.SetColors(
                    Palette.Blue,
                    Palette.Sapphire,
                    ControlPaint.Dark(Palette.Blue, 0.12f),
                    Palette.Crust);
            }
        }

        _portBox.Enabled = !running && !_populating;
        _cancelJobButton.Enabled = _jobEngine.IsBusy;

        if (_jobEngine.IsIndicatorActive)
        {
            EnsureJobIndicator().ShowForJob();
        }
        else
        {
            _jobIndicator?.HideForJob();
        }
    }

    private JobIndicatorOverlay EnsureJobIndicator()
    {
        if (_jobIndicator is null)
        {
            _jobIndicator = new JobIndicatorOverlay();
            _jobIndicator.Log += AppendLog;
        }

        return _jobIndicator;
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

    private void AppendLog(string message)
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
                BeginInvoke(() => AppendLog(message));
            }
            catch (InvalidOperationException)
            {
            }

            return;
        }

        _logBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        _logBox.SelectionStart = _logBox.TextLength;
        _logBox.ScrollToCaret();
    }

    // ---------------------------------------------------------------------------------------------
    // Hotkey + lifetime + dark title bar
    // ---------------------------------------------------------------------------------------------

    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private static void TrySetDwmAttribute(IntPtr handle, int attribute, int value)
    {
        try
        {
            DwmSetWindowAttribute(handle, attribute, ref value, sizeof(int));
        }
        catch
        {
            // Older Windows builds do not support every DWM attribute.
        }
    }

    private static int ToColorRef(Color color) => color.R | (color.G << 8) | (color.B << 16);

    private const int SbVert = 1;

    [DllImport("user32.dll")]
    private static extern bool ShowScrollBar(IntPtr hWnd, int wBar, bool bShow);

    private static void HideVerticalScrollBar(TextBox box)
    {
        // The native scrollbar stays light even on a dark TextBox. Hide the visual bar; mouse
        // wheel, keyboard and ScrollToCaret still scroll the multiline text box.
        try
        {
            ShowScrollBar(box.Handle, SbVert, false);
        }
        catch
        {
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);

        TrySetDwmAttribute(Handle, DwmwaUseImmersiveDarkMode, 1);
        TrySetDwmAttribute(Handle, DwmwaUseImmersiveDarkModeBefore20H1, 1);
        TrySetDwmAttribute(Handle, DwmwaBorderColor, ToColorRef(Palette.Base));
        TrySetDwmAttribute(Handle, DwmwaCaptionColor, ToColorRef(Palette.Base));
        TrySetDwmAttribute(Handle, DwmwaTextColor, ToColorRef(Palette.Text));

        if (!NativeMethods.RegisterHotKey(
                Handle,
                CancelHotKeyId,
                NativeMethods.ModControl | NativeMethods.ModAlt,
                NativeMethods.VkQ))
        {
            AppendLog($"WARNING: could not register global hotkey {CancelHotKeyText}; use the Cancel job button instead.");
        }
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        NativeMethods.UnregisterHotKey(Handle, CancelHotKeyId);
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == NativeMethods.WmHotKey && m.WParam.ToInt64() == CancelHotKeyId)
        {
            CancelJob();
            return;
        }

        base.WndProc(ref m);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _statusTimer.Stop();
        _updateCts?.Cancel();
        _updateCts?.Dispose();
        _updateCts = null;
        _updateClient.Dispose();
        try
        {
            ApplySettingsFromControls();
            _managerSettings.Save();
        }
        catch
        {
            // Best-effort settings save while closing.
        }

        _managerServer.Dispose();
        _jobEngine.Dispose();
        _actionExecutor.Dispose();
        _actionSource.Dispose();
        _equipmentExecutor.Dispose();
        _equipmentSource.Dispose();
        _tuneExecutor.Dispose();
        _tuneSource.Dispose();
        _upgradeExecutor.Dispose();
        _dismantleExecutor.Dispose();
        _dismantleSource.Dispose();
        _jobIndicator?.HideForJob();
        _jobIndicator?.Dispose();
        _jobIndicator = null;
        _statusTimer.Dispose();
        base.OnFormClosed(e);
    }
}
