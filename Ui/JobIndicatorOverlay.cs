using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using ZZZManager.Core;

namespace ZZZManager.Ui;

/// <summary>
/// Small always-on-top animated GIF shown while a job is running or a min-max run is between
/// jobs. The window is click-through
/// (<c>WS_EX_TRANSPARENT</c> + <c>WM_NCHITTEST</c>), never activates (<c>WS_EX_NOACTIVATE</c>,
/// no taskbar button) and is excluded from screen capture (<c>WDA_EXCLUDEFROMCAPTURE</c>). It is
/// never hidden or re-shown during game capture, so the animation stays steady. If Windows does
/// not support capture exclusion, the indicator stays hidden so it can never cover the game
/// capture used by OCR. It bounces inside the primary screen working area.
/// </summary>
public sealed class JobIndicatorOverlay : Form
{
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExLayered = 0x00080000;
    private const int WsExNoActivate = 0x08000000;
    private const int WmNcHitTest = 0x0084;
    private const int WmMouseActivate = 0x0021;
    private const int HtTransparent = -1;
    private const int MaNoActivate = 3;
    private const uint WdaExcludeFromCapture = 0x00000011;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoOwnerZOrder = 0x0200;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    // 16 ms rounds up to two 15.6 ms system timer ticks (~31 fps); 10 ms fires once per tick (~64 fps).
    private readonly System.Windows.Forms.Timer _bounceTimer = new() { Interval = 10 };
    private readonly PictureBox _picture = new();
    private readonly Random _random = new();

    private Image? _image;
    private EventHandler? _frameHandler;
    private bool _captureExcluded;
    private bool _captureCheckDone;
    private bool _warned;
    private bool _bouncing;
    private long _lastBounceTick;
    private double _x;
    private double _y;
    private double _vx = 150;
    private double _vy = -125;

    public event Action<string>? Log;

    public JobIndicatorOverlay()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        ControlBox = false;
        MaximizeBox = false;
        MinimizeBox = false;
        Text = "ZZZ Manager job indicator";
        BackColor = Color.Fuchsia;
        TransparencyKey = Color.Fuchsia;

        LoadIndicatorImage();

        if (_image is not null)
        {
            ClientSize = _image.Size;
            _picture.Dock = DockStyle.Fill;
            _picture.BackColor = Color.Fuchsia;
            _picture.SizeMode = PictureBoxSizeMode.CenterImage;
            _picture.Image = _image;
            Controls.Add(_picture);
        }
        else
        {
            ClientSize = new Size(52, 52);
        }

        _bounceTimer.Tick += (_, _) => BounceTick();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= WsExTransparent | WsExToolWindow | WsExLayered | WsExNoActivate;
            return parameters;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _captureExcluded = SetWindowDisplayAffinity(Handle, WdaExcludeFromCapture);
        _captureCheckDone = true;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmNcHitTest)
        {
            m.Result = (IntPtr)HtTransparent;
            return;
        }

        if (m.Msg == WmMouseActivate)
        {
            m.Result = (IntPtr)MaNoActivate;
            return;
        }

        base.WndProc(ref m);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (_image is not null)
        {
            base.OnPaint(e);
            return;
        }

        // Fallback when Data\indicator.gif is missing or unreadable: a small Catppuccin orb.
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.Clear(Color.Fuchsia);
        var rect = new Rectangle(4, 4, Width - 9, Height - 9);
        using (var body = new SolidBrush(Color.FromArgb(0x89, 0xb4, 0xfa)))
        using (var eyes = new SolidBrush(Color.FromArgb(0x11, 0x11, 0x1b)))
        {
            e.Graphics.FillEllipse(body, rect);
            e.Graphics.FillEllipse(eyes, rect.X + 12, rect.Y + 16, 6, 8);
            e.Graphics.FillEllipse(eyes, rect.Right - 18, rect.Y + 16, 6, 8);
        }
    }

    /// <summary>Shows and starts bouncing the indicator while a job is running.</summary>
    public void ShowForJob()
    {
        if (!IsHandleCreated)
        {
            _ = Handle;
        }

        if (_captureCheckDone && !_captureExcluded)
        {
            if (!_warned)
            {
                _warned = true;
                SafeLog("Job indicator is disabled: Windows capture exclusion is not supported on this system.");
            }

            return;
        }

        if (_bouncing)
        {
            return;
        }

        _bouncing = true;
        var area = Screen.PrimaryScreen?.WorkingArea ?? SystemInformation.WorkingArea;
        var maxX = Math.Max(area.Left, area.Right - Width);
        var maxY = Math.Max(area.Top, area.Bottom - Height);
        if (_x < area.Left || _x > maxX || _y < area.Top || _y > maxY)
        {
            _x = area.Left + _random.Next(0, Math.Max(1, maxX - area.Left + 1));
            _y = area.Top + _random.Next(0, Math.Max(1, maxY - area.Top + 1));
            _vx = (_random.Next(2) == 0 ? -1 : 1) * (120 + _random.NextDouble() * 50);
            _vy = (_random.Next(2) == 0 ? -1 : 1) * (105 + _random.NextDouble() * 45);
        }

        MoveTo((int)Math.Round(_x), (int)Math.Round(_y));
        if (!Visible)
        {
            Show();
        }

        _lastBounceTick = Stopwatch.GetTimestamp();
        _bounceTimer.Start();
    }

    /// <summary>Hides the indicator when no job is running.</summary>
    public void HideForJob()
    {
        _bouncing = false;
        _bounceTimer.Stop();
        try
        {
            if (!IsDisposed && IsHandleCreated && Visible)
            {
                Hide();
            }
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void BounceTick()
    {
        if (!_bouncing || IsDisposed)
        {
            return;
        }

        var area = Screen.PrimaryScreen?.WorkingArea ?? SystemInformation.WorkingArea;
        var minX = (double)area.Left;
        var maxX = Math.Max(minX, area.Right - Width);
        var minY = (double)area.Top;
        var maxY = Math.Max(minY, area.Bottom - Height);

        var now = Stopwatch.GetTimestamp();
        var elapsed = _lastBounceTick == 0
            ? 1.0 / 64.0
            : (now - _lastBounceTick) / (double)Stopwatch.Frequency;
        _lastBounceTick = now;
        if (elapsed <= 0)
        {
            return;
        }

        // A stalled UI thread should not teleport the indicator across the screen.
        elapsed = Math.Min(elapsed, 0.05);

        if (_x <= minX)
        {
            _x = minX;
            _vx = Math.Abs(_vx);
        }
        else if (_x >= maxX)
        {
            _x = maxX;
            _vx = -Math.Abs(_vx);
        }

        if (_y <= minY)
        {
            _y = minY;
            _vy = Math.Abs(_vy);
        }
        else if (_y >= maxY)
        {
            _y = maxY;
            _vy = -Math.Abs(_vy);
        }

        _x += _vx * elapsed;
        _y += _vy * elapsed;
        if (_x < minX)
        {
            _x = minX;
            _vx = Math.Abs(_vx);
        }
        else if (_x > maxX)
        {
            _x = maxX;
            _vx = -Math.Abs(_vx);
        }

        if (_y < minY)
        {
            _y = minY;
            _vy = Math.Abs(_vy);
        }
        else if (_y > maxY)
        {
            _y = maxY;
            _vy = -Math.Abs(_vy);
        }

        MoveTo((int)Math.Round(_x), (int)Math.Round(_y));
    }

    private void MoveTo(int x, int y)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            Location = new Point(x, y);
            return;
        }

        // Move the layered overlay without activation or a z-order change to avoid timer/repaint jitter.
        SetWindowPos(Handle, IntPtr.Zero, x, y, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpNoOwnerZOrder);
    }

    private void LoadIndicatorImage()
    {
        try
        {
            var path = AppPaths.DataFile("indicator.gif");
            if (!File.Exists(path))
            {
                return;
            }

            var image = Image.FromFile(path);
            _image = image;
            if (ImageAnimator.CanAnimate(image))
            {
                _frameHandler = OnAnimationFrameChanged;
                ImageAnimator.Animate(image, _frameHandler);
            }
        }
        catch (Exception ex)
        {
            _image?.Dispose();
            _image = null;
            SafeLog($"Job indicator GIF could not be loaded: {ex.Message}");
        }
    }

    private void OnAnimationFrameChanged(object? sender, EventArgs e)
    {
        if (IsDisposed || Disposing || !IsHandleCreated)
        {
            return;
        }

        try
        {
            BeginInvoke(() =>
            {
                if (!IsDisposed)
                {
                    _picture.Invalidate();
                }
            });
        }
        catch (InvalidOperationException)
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

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _bounceTimer.Stop();
            _bounceTimer.Dispose();
            if (_image is not null)
            {
                if (_frameHandler is not null)
                {
                    ImageAnimator.StopAnimate(_image, _frameHandler);
                    _frameHandler = null;
                }

                _image.Dispose();
                _image = null;
            }
        }

        base.Dispose(disposing);
    }
}
