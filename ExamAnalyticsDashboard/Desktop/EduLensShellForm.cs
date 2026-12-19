using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;
using ExamAnalyticsDashboard.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

namespace ExamAnalyticsDashboard.Desktop;

/// <summary>
/// Cửa sổ desktop EduLens với thanh tiêu đề tùy biến kiểu Zalo PC / Windows 11:
/// có nút ổ khóa nhanh ngay cạnh các nút thu nhỏ, phóng to, đóng.
/// </summary>
public sealed class EduLensShellForm : Form
{
    private const int TitleBarHeight = 36;
    private const int ResizeBorder = 6;
    private const int WmGetMinMaxInfo = 0x0024;
    private const int WmNcHitTest = 0x0084;
    private const int WmNcLButtonDown = 0x00A1;
    private const int WmSysCommand = 0x0112;
    private const int ScMaximize = 0xF030;
    private const int ScRestore = 0xF120;
    private const int HtCaption = 0x02;
    private const int HtLeft = 10;
    private const int HtRight = 11;
    private const int HtTop = 12;
    private const int HtTopLeft = 13;
    private const int HtTopRight = 14;
    private const int HtBottom = 15;
    private const int HtBottomLeft = 16;
    private const int HtBottomRight = 17;
    private const int WsMinimizeBox = 0x00020000;
    private const int WsMaximizeBox = 0x00010000;
    private const int CsDblClks = 0x0008;
    private const uint MonitorDefaultToNearest = 2;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpDoNotRound = 1;
    private const int DwmwcpRound = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint ptReserved;
        public NativePoint ptMaxSize;
        public NativePoint ptMaxPosition;
        public NativePoint ptMinTrackSize;
        public NativePoint ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int cbSize;
        public NativeRect rcMonitor;
        public NativeRect rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private readonly string _baseUrl;
    private readonly AppStoragePaths _storagePaths;
    private readonly bool _isDevelopment;
    private readonly Action<string> _openExternalBrowser;
    private readonly Func<string> _onQuickLockNavigate;

    private readonly Panel _contentHost;
    private readonly Panel _titleBar;
    private readonly FlowLayoutPanel _leftPanel;
    private readonly FlowLayoutPanel _rightPanel;
    private readonly PictureBox? _iconBox;
    private readonly Label _titleLabel;
    private readonly TitleBarButton _lockBtn;
    private readonly TitleBarButton _minBtn;
    private readonly TitleBarButton _maxBtn;
    private readonly TitleBarButton _closeBtn;
    private readonly WebView2 _webView;
    private readonly ToolTip _toolTip;
    private readonly Icon? _appIcon;

    private bool _isCustomMaximized;
    private Rectangle _restoreBounds;
    private bool _pendingMaximizedDrag;
    private Point _maximizedDragStartScreen;
    private bool _convertingNativeMaximize;
    private bool _isDarkTheme;
    private Color _titleDividerColor = Color.FromArgb(226, 232, 240);

    public EduLensShellForm(
        string baseUrl,
        AppStoragePaths storagePaths,
        bool isDevelopment,
        Action<string> openExternalBrowser,
        Func<string> onQuickLockNavigate)
    {
        _baseUrl = baseUrl.TrimEnd('/');
        _storagePaths = storagePaths;
        _isDevelopment = isDevelopment;
        _openExternalBrowser = openExternalBrowser;
        _onQuickLockNavigate = onQuickLockNavigate;

        var workArea = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        int initWidth = Math.Min(workArea.Width, Math.Min(1320, Math.Max(860, (int)(workArea.Width * 0.88))));
        int initHeight = Math.Min(workArea.Height, Math.Min(840, Math.Max(580, (int)(workArea.Height * 0.88))));

        Text = "EduLens — Phân tích kết quả kiểm tra";
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(initWidth, initHeight);
        MinimumSize = new Size(Math.Min(860, workArea.Width), Math.Min(560, workArea.Height));
        FormBorderStyle = FormBorderStyle.None;
        BackColor = Color.FromArgb(203, 213, 225); // Viền ngoài 1px #CBD5E1
        Padding = new Padding(1);
        DoubleBuffered = true;

        _appIcon = Icon.ExtractAssociatedIcon(System.Windows.Forms.Application.ExecutablePath);
        if (_appIcon is not null)
        {
            Icon = _appIcon;
        }

        _toolTip = new ToolTip
        {
            InitialDelay = 300,
            ReshowDelay = 150,
            AutoPopDelay = 5000,
            ShowAlways = true
        };

        // 1. Khung nội dung chính bên trong viền 1px
        _contentHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White
        };

        // 2. Thanh tiêu đề tùy biến
        _titleBar = new Panel
        {
            Dock = DockStyle.Top,
            Height = TitleBarHeight,
            BackColor = Color.White
        };
        _titleBar.Paint += (_, e) =>
        {
            using var pen = new Pen(_titleDividerColor, 1f);
            e.Graphics.DrawLine(pen, 0, _titleBar.Height - 1, _titleBar.Width, _titleBar.Height - 1);
        };
        AttachTitleBarDragHandlers(_titleBar);

        // Trái: Icon + Tên ứng dụng
        _leftPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Left,
            AutoSize = true,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = new Padding(10, 0, 0, 0),
            BackColor = Color.Transparent
        };
        AttachTitleBarDragHandlers(_leftPanel);

        if (_appIcon is not null)
        {
            _iconBox = new PictureBox
            {
                Size = new Size(18, 18),
                SizeMode = PictureBoxSizeMode.Zoom,
                Image = _appIcon.ToBitmap(),
                Margin = new Padding(0, 9, 8, 0),
                BackColor = Color.Transparent
            };
            AttachTitleBarDragHandlers(_iconBox);
            _leftPanel.Controls.Add(_iconBox);
        }

        _titleLabel = new Label
        {
            Text = "EduLens — Phân tích kết quả kiểm tra",
            AutoSize = true,
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular),
            ForeColor = Color.FromArgb(15, 23, 42),
            Margin = new Padding(0, 9, 0, 0),
            BackColor = Color.Transparent
        };
        AttachTitleBarDragHandlers(_titleLabel);
        _leftPanel.Controls.Add(_titleLabel);

        // Phải: [Ổ khóa nhanh] | [Thu nhỏ] [Phóng to] [Đóng]
        _rightPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = Padding.Empty,
            Margin = Padding.Empty,
            BackColor = Color.Transparent
        };

        _lockBtn = new TitleBarButton(TitleBarGlyph.Lock)
        {
            Width = 44,
            Height = TitleBarHeight - 1,
            HoverBackColor = Color.FromArgb(239, 246, 255),
            HoverGlyphColor = Color.FromArgb(29, 78, 216),
            GlyphColor = Color.FromArgb(51, 65, 85),
            Cursor = Cursors.Hand
        };
        _lockBtn.Click += (_, _) => TriggerQuickLock();
        _toolTip.SetToolTip(_lockBtn, "Khóa ứng dụng ngay (hoặc cài mã khóa)");

        _minBtn = new TitleBarButton(TitleBarGlyph.Minimize)
        {
            Width = 46,
            Height = TitleBarHeight - 1,
            HoverBackColor = Color.FromArgb(241, 245, 249),
            HoverGlyphColor = Color.FromArgb(15, 23, 42),
            GlyphColor = Color.FromArgb(71, 85, 105)
        };
        _minBtn.Click += (_, _) => WindowState = FormWindowState.Minimized;
        _toolTip.SetToolTip(_minBtn, "Thu nhỏ");

        _maxBtn = new TitleBarButton(TitleBarGlyph.Maximize)
        {
            Width = 46,
            Height = TitleBarHeight - 1,
            HoverBackColor = Color.FromArgb(241, 245, 249),
            HoverGlyphColor = Color.FromArgb(15, 23, 42),
            GlyphColor = Color.FromArgb(71, 85, 105)
        };
        _maxBtn.Click += (_, _) => ToggleMaximize();
        _toolTip.SetToolTip(_maxBtn, "Phóng to / Khôi phục");

        _closeBtn = new TitleBarButton(TitleBarGlyph.Close)
        {
            Width = 46,
            Height = TitleBarHeight - 1,
            HoverBackColor = Color.FromArgb(232, 17, 35),
            HoverGlyphColor = Color.White,
            GlyphColor = Color.FromArgb(71, 85, 105)
        };
        _closeBtn.Click += (_, _) => Close();
        _toolTip.SetToolTip(_closeBtn, "Đóng");

        _rightPanel.Controls.Add(_lockBtn);
        _rightPanel.Controls.Add(_minBtn);
        _rightPanel.Controls.Add(_maxBtn);
        _rightPanel.Controls.Add(_closeBtn);

        _titleBar.Controls.Add(_leftPanel);
        _titleBar.Controls.Add(_rightPanel);

        // 3. WebView2 nhúng toàn bộ phần còn lại
        _webView = new WebView2
        {
            Dock = DockStyle.Fill
        };

        _contentHost.Controls.Add(_webView);
        _contentHost.Controls.Add(_titleBar);
        Controls.Add(_contentHost);

        UpdateTitleBarMetrics();

        Resize += (_, _) => SyncLayoutAfterResize();
        SizeChanged += (_, _) => SyncLayoutAfterResize();
        DpiChanged += OnFormDpiChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        Shown += OnFormShownAsync;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.Style |= WsMinimizeBox | WsMaximizeBox;
            cp.ClassStyle |= CsDblClks;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UpdateTitleBarMetrics();
        ApplyWindowCornerPreference(_isCustomMaximized || WindowState == FormWindowState.Maximized);
    }

    private void AttachTitleBarDragHandlers(Control control)
    {
        control.MouseDown += OnTitleBarMouseDown;
        control.MouseMove += OnTitleBarMouseMove;
        control.MouseUp += OnTitleBarMouseUp;
        control.MouseCaptureChanged += (_, _) => _pendingMaximizedDrag = false;
        control.DoubleClick += (_, _) => ToggleMaximize();
    }

    private int ScaleDpi(int logicalPixels)
    {
        int dpi = DeviceDpi > 0 ? DeviceDpi : 96;
        return (int)Math.Round(logicalPixels * dpi / 96.0);
    }

    private void UpdateTitleBarMetrics()
    {
        if (IsDisposed)
            return;

        int barHeight = ScaleDpi(TitleBarHeight);
        int btnHeight = Math.Max(1, barHeight - 1);
        int lockWidth = ScaleDpi(44);
        int sysWidth = ScaleDpi(46);

        _titleBar.SuspendLayout();
        try
        {
            _titleBar.Height = barHeight;
            _leftPanel.Padding = new Padding(ScaleDpi(10), 0, 0, 0);

            if (_iconBox is not null)
            {
                int iconSize = ScaleDpi(18);
                _iconBox.Size = new Size(iconSize, iconSize);
                _iconBox.Margin = new Padding(0, Math.Max(0, (barHeight - iconSize) / 2), ScaleDpi(8), 0);
            }

            int labelTop = Math.Max(0, (barHeight - _titleLabel.PreferredHeight) / 2);
            _titleLabel.Margin = new Padding(0, labelTop, 0, 0);

            _lockBtn.Size = new Size(lockWidth, btnHeight);
            _minBtn.Size = new Size(sysWidth, btnHeight);
            _maxBtn.Size = new Size(sysWidth, btnHeight);
            _closeBtn.Size = new Size(sysWidth, btnHeight);
        }
        finally
        {
            _titleBar.ResumeLayout(true);
        }

        _lockBtn.Invalidate();
        _minBtn.Invalidate();
        _maxBtn.Invalidate();
        _closeBtn.Invalidate();
    }

    private void OnFormDpiChanged(object? sender, DpiChangedEventArgs e)
    {
        if (IsDisposed)
            return;

        UpdateTitleBarMetrics();
        if (_isCustomMaximized && WindowState != FormWindowState.Minimized)
        {
            EnsureCustomMaximizedBounds();
        }
        else if (IsHandleCreated)
        {
            BeginInvoke(SyncLayoutAfterResize);
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (IsDisposed || !IsHandleCreated)
            return;

        try
        {
            BeginInvoke(() =>
            {
                if (IsDisposed || WindowState == FormWindowState.Minimized)
                    return;

                UpdateTitleBarMetrics();
                if (_isCustomMaximized)
                {
                    EnsureCustomMaximizedBounds();
                }
                else
                {
                    SyncLayoutAfterResize();
                }
            });
        }
        catch
        {
            // Bỏ qua nếu cửa sổ đang đóng
        }
    }

    private void ApplyWindowCornerPreference(bool isMaximized)
    {
        if (!IsHandleCreated) return;
        try
        {
            int pref = isMaximized ? DwmwcpDoNotRound : DwmwcpRound;
            _ = DwmSetWindowAttribute(Handle, DwmwaWindowCornerPreference, ref pref, sizeof(int));
        }
        catch
        {
            // Bỏ qua trên Windows 10 cũ không hỗ trợ bo góc DWM
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmSysCommand)
        {
            int cmd = (int)(m.WParam.ToInt64() & 0xFFF0);
            if (cmd == ScMaximize)
            {
                if (!_isCustomMaximized)
                {
                    ToggleMaximize();
                }
                else
                {
                    EnsureCustomMaximizedBounds();
                }

                m.Result = IntPtr.Zero;
                return;
            }

            if (cmd == ScRestore && _isCustomMaximized)
            {
                if (WindowState == FormWindowState.Minimized)
                {
                    base.WndProc(ref m);
                    if (IsHandleCreated)
                    {
                        BeginInvoke(EnsureCustomMaximizedBounds);
                    }
                    return;
                }

                ToggleMaximize();
                m.Result = IntPtr.Zero;
                return;
            }
        }
        else if (m.Msg == WmGetMinMaxInfo)
        {
            var hwnd = m.HWnd != IntPtr.Zero ? m.HWnd : Handle;
            var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
            if (monitor != IntPtr.Zero)
            {
                var monitorInfo = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
                if (GetMonitorInfo(monitor, ref monitorInfo))
                {
                    var rcWork = monitorInfo.rcWork;
                    var rcMonitor = monitorInfo.rcMonitor;
                    int workW = rcWork.Right - rcWork.Left;
                    int workH = rcWork.Bottom - rcWork.Top;
                    var mmi = Marshal.PtrToStructure<MinMaxInfo>(m.LParam);
                    mmi.ptMaxPosition.X = rcWork.Left - rcMonitor.Left;
                    mmi.ptMaxPosition.Y = rcWork.Top - rcMonitor.Top;
                    mmi.ptMaxSize.X = workW;
                    mmi.ptMaxSize.Y = workH;
                    mmi.ptMinTrackSize.X = Math.Min(MinimumSize.Width, workW);
                    mmi.ptMinTrackSize.Y = Math.Min(MinimumSize.Height, workH);
                    mmi.ptMaxTrackSize.X = Math.Max(mmi.ptMaxTrackSize.X, workW);
                    mmi.ptMaxTrackSize.Y = Math.Max(mmi.ptMaxTrackSize.Y, workH);
                    Marshal.StructureToPtr(mmi, m.LParam, true);
                    m.Result = IntPtr.Zero;
                    return;
                }
            }
        }
        else if (m.Msg == WmNcHitTest && !_isCustomMaximized && WindowState == FormWindowState.Normal)
        {
            long lp = m.LParam.ToInt64();
            int x = (short)(lp & 0xFFFF);
            int y = (short)((lp >> 16) & 0xFFFF);
            var pt = PointToClient(new Point(x, y));
            int resizeBorder = ScaleDpi(ResizeBorder);
            bool left = pt.X <= resizeBorder;
            bool right = pt.X >= ClientSize.Width - resizeBorder;
            bool top = pt.Y <= resizeBorder;
            bool bottom = pt.Y >= ClientSize.Height - resizeBorder;

            if (top && left) { m.Result = (IntPtr)HtTopLeft; return; }
            if (top && right) { m.Result = (IntPtr)HtTopRight; return; }
            if (bottom && left) { m.Result = (IntPtr)HtBottomLeft; return; }
            if (bottom && right) { m.Result = (IntPtr)HtBottomRight; return; }
            if (left) { m.Result = (IntPtr)HtLeft; return; }
            if (right) { m.Result = (IntPtr)HtRight; return; }
            if (top) { m.Result = (IntPtr)HtTop; return; }
            if (bottom) { m.Result = (IntPtr)HtBottom; return; }
        }

        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            _toolTip.Dispose();
            _appIcon?.Dispose();
        }
        base.Dispose(disposing);
    }

    private void OnTitleBarMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left)
            return;

        if (e.Clicks != 1)
        {
            _pendingMaximizedDrag = false;
            return;
        }

        if (_isCustomMaximized)
        {
            _pendingMaximizedDrag = true;
            _maximizedDragStartScreen = Cursor.Position;
            return;
        }

        ReleaseCapture();
        SendMessage(Handle, WmNcLButtonDown, HtCaption, 0);
    }

    private void OnTitleBarMouseMove(object? sender, MouseEventArgs e)
    {
        if (!_pendingMaximizedDrag || !_isCustomMaximized)
            return;

        if ((e.Button & MouseButtons.Left) == 0)
        {
            _pendingMaximizedDrag = false;
            return;
        }

        var cursor = Cursor.Position;
        int dragThresholdX = Math.Max(4, SystemInformation.DragSize.Width / 2);
        int dragThresholdY = Math.Max(4, SystemInformation.DragSize.Height / 2);
        if (Math.Abs(cursor.X - _maximizedDragStartScreen.X) < dragThresholdX &&
            Math.Abs(cursor.Y - _maximizedDragStartScreen.Y) < dragThresholdY)
        {
            return;
        }

        _pendingMaximizedDrag = false;

        double ratioX = Bounds.Width > 0
            ? Math.Clamp((double)(cursor.X - Bounds.Left) / Bounds.Width, 0.0, 1.0)
            : 0.5;
        var restoreSize = GetSafeRestoreBounds().Size;

        _isCustomMaximized = false;
        Padding = new Padding(1);
        ApplyWindowCornerPreference(false);

        int maxOffsetX = Math.Max(ScaleDpi(24), restoreSize.Width - _rightPanel.Width - ScaleDpi(12));
        int offsetX = Math.Clamp((int)Math.Round(restoreSize.Width * ratioX), ScaleDpi(12), maxOffsetX);
        int newX = cursor.X - offsetX;
        int newY = cursor.Y - _titleBar.Height / 2;

        Bounds = new Rectangle(newX, newY, restoreSize.Width, restoreSize.Height);
        SyncLayoutAfterResize();

        ReleaseCapture();
        SendMessage(Handle, WmNcLButtonDown, HtCaption, 0);
    }

    private void OnTitleBarMouseUp(object? sender, MouseEventArgs e)
    {
        _pendingMaximizedDrag = false;
    }

    private void ToggleMaximize()
    {
        _pendingMaximizedDrag = false;

        if (!_isCustomMaximized)
        {
            if (WindowState == FormWindowState.Minimized)
            {
                WindowState = FormWindowState.Normal;
                if (Bounds.Width > 0 && Bounds.Height > 0)
                {
                    _restoreBounds = Bounds;
                }
                EnterCustomMaximize(Screen.FromHandle(Handle).WorkingArea);
            }
            else if (WindowState == FormWindowState.Maximized)
            {
                var targetWorkArea = Screen.FromHandle(Handle).WorkingArea;
                if (RestoreBounds.Width > 0 && RestoreBounds.Height > 0)
                {
                    _restoreBounds = RestoreBounds;
                }
                EnterCustomMaximize(targetWorkArea);
            }
            else
            {
                if (Bounds.Width > 0 && Bounds.Height > 0)
                {
                    _restoreBounds = Bounds;
                }
                EnterCustomMaximize(Screen.FromHandle(Handle).WorkingArea);
            }
        }
        else
        {
            _isCustomMaximized = false;
            if (WindowState != FormWindowState.Normal)
            {
                WindowState = FormWindowState.Normal;
            }
            Padding = new Padding(1);
            ApplyWindowCornerPreference(false);

            var targetBounds = GetSafeRestoreBounds();
            Bounds = targetBounds;
            if (Bounds != targetBounds)
            {
                Bounds = targetBounds;
            }

            SyncLayoutAfterResize();
            if (IsHandleCreated)
            {
                BeginInvoke(SyncLayoutAfterResize);
            }
        }
    }

    private void EnterCustomMaximize(Rectangle workArea)
    {
        _isCustomMaximized = true;
        if (WindowState != FormWindowState.Normal)
        {
            WindowState = FormWindowState.Normal;
        }
        Padding = Padding.Empty;
        ApplyWindowCornerPreference(true);
        Bounds = workArea;
        if (Bounds != workArea)
        {
            Bounds = workArea;
        }

        SyncLayoutAfterResize();
        if (IsHandleCreated)
        {
            BeginInvoke(SyncLayoutAfterResize);
        }
    }

    private void EnsureCustomMaximizedBounds()
    {
        if (IsDisposed || !_isCustomMaximized)
            return;

        if (WindowState != FormWindowState.Normal)
        {
            WindowState = FormWindowState.Normal;
        }

        var workArea = Screen.FromHandle(Handle).WorkingArea;
        if (Bounds != workArea)
        {
            Bounds = workArea;
        }
        SyncLayoutAfterResize();
    }

    private Rectangle GetSafeRestoreBounds()
    {
        var currentWorkArea = Screen.FromHandle(Handle).WorkingArea;

        if (_restoreBounds.Width <= 0 || _restoreBounds.Height <= 0)
        {
            int defaultW = Math.Min(currentWorkArea.Width, Math.Min(1320, Math.Max(MinimumSize.Width, (int)(currentWorkArea.Width * 0.85))));
            int defaultH = Math.Min(currentWorkArea.Height, Math.Min(840, Math.Max(MinimumSize.Height, (int)(currentWorkArea.Height * 0.85))));
            int x = currentWorkArea.Left + Math.Max(0, (currentWorkArea.Width - defaultW) / 2);
            int y = currentWorkArea.Top + Math.Max(0, (currentWorkArea.Height - defaultH) / 2);
            return new Rectangle(x, y, defaultW, defaultH);
        }

        bool isVisibleOnAnyScreen = Screen.AllScreens.Any(s =>
        {
            var intersection = Rectangle.Intersect(s.WorkingArea, _restoreBounds);
            return intersection.Width >= 100 && intersection.Height >= 60;
        });

        var targetWorkArea = isVisibleOnAnyScreen
            ? Screen.FromRectangle(_restoreBounds).WorkingArea
            : currentWorkArea;

        int width = Math.Clamp(_restoreBounds.Width, Math.Min(MinimumSize.Width, targetWorkArea.Width), targetWorkArea.Width);
        int height = Math.Clamp(_restoreBounds.Height, Math.Min(MinimumSize.Height, targetWorkArea.Height), targetWorkArea.Height);
        int left = Math.Clamp(_restoreBounds.Left, targetWorkArea.Left, targetWorkArea.Right - width);
        int top = Math.Clamp(_restoreBounds.Top, targetWorkArea.Top, targetWorkArea.Bottom - height);

        return new Rectangle(left, top, width, height);
    }

    private void SyncLayoutAfterResize()
    {
        if (IsDisposed || WindowState == FormWindowState.Minimized)
            return;

        if (WindowState == FormWindowState.Maximized && !_convertingNativeMaximize && IsHandleCreated)
        {
            _convertingNativeMaximize = true;
            BeginInvoke(() =>
            {
                try
                {
                    if (IsDisposed || WindowState != FormWindowState.Maximized)
                        return;

                    var targetWorkArea = Screen.FromHandle(Handle).WorkingArea;
                    if (RestoreBounds.Width > 0 && RestoreBounds.Height > 0)
                    {
                        _restoreBounds = RestoreBounds;
                    }
                    EnterCustomMaximize(targetWorkArea);
                }
                finally
                {
                    _convertingNativeMaximize = false;
                }
            });
            return;
        }

        UpdateWindowStateVisuals();
        PerformLayout();
        _contentHost.PerformLayout();

        if (!_webView.IsDisposed)
        {
            int targetW = Math.Max(1, _contentHost.ClientSize.Width);
            int targetH = Math.Max(1, _contentHost.ClientSize.Height - _titleBar.Height);
            var targetBounds = new Rectangle(0, _titleBar.Height, targetW, targetH);
            if (_webView.Bounds != targetBounds)
            {
                _webView.Bounds = targetBounds;
            }
            _webView.PerformLayout();
        }
        _titleBar.Invalidate();
    }

    private void UpdateWindowStateVisuals()
    {
        bool isMax = _isCustomMaximized || WindowState == FormWindowState.Maximized;
        var targetPadding = isMax ? Padding.Empty : new Padding(1);
        if (Padding != targetPadding)
        {
            Padding = targetPadding;
        }
        ApplyWindowCornerPreference(isMax);
        var targetGlyph = isMax ? TitleBarGlyph.Restore : TitleBarGlyph.Maximize;
        if (_maxBtn.Glyph != targetGlyph)
        {
            _maxBtn.Glyph = targetGlyph;
            _maxBtn.Invalidate();
        }
    }

    private void TriggerQuickLock()
    {
        var relativePath = _onQuickLockNavigate();
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            relativePath = "/Lock";
        }
        else if (!relativePath.StartsWith('/'))
        {
            relativePath = "/" + relativePath;
        }

        var targetUrl = $"{_baseUrl}{relativePath}";
        if (!_webView.IsDisposed && _webView.CoreWebView2 is not null)
        {
            _webView.CoreWebView2.Navigate(targetUrl);
        }
        else
        {
            _openExternalBrowser(targetUrl);
        }
    }

    private async void OnFormShownAsync(object? sender, EventArgs e)
    {
        try
        {
            var userDataFolder = Path.Combine(_storagePaths.DataDirectory, "webview2");
            Directory.CreateDirectory(userDataFolder);

            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: userDataFolder);
            await _webView.EnsureCoreWebView2Async(environment);
            SyncLayoutAfterResize();

            if (_webView.CoreWebView2 is not null)
            {
                _webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
                _webView.CoreWebView2.Settings.AreDevToolsEnabled = _isDevelopment;
                _webView.CoreWebView2.Settings.IsStatusBarEnabled = false;
                _webView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
                _webView.CoreWebView2.Navigate(_baseUrl);
            }
        }
        catch (WebView2RuntimeNotFoundException)
        {
            ShowBrowserFallback("Không tìm thấy Microsoft Edge WebView2 Runtime trên máy tính này.");
        }
        catch (Exception ex)
        {
            ShowBrowserFallback($"Không thể khởi tạo giao diện nhúng WebView2 ({ex.Message}).");
        }
    }

    private void ShowBrowserFallback(string reason)
    {
        if (IsDisposed)
            return;

        var host = _webView.Parent;
        host?.Controls.Remove(_webView);
        _webView.Dispose();

        _openExternalBrowser(_baseUrl);

        MessageBox.Show(
            this,
            $"{reason}\n\nEduLens đã mở trong trình duyệt mặc định tại:\n{_baseUrl}\n\nVui lòng giữ cửa sổ EduLens mở trong khi sử dụng.",
            "EduLens — Chế độ trình duyệt mặc định",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);

        var panel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            Padding = new Padding(32),
            AutoScroll = true,
            BackColor = Color.White
        };

        var label = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(760, 0),
            Font = new Font("Segoe UI", 11F, FontStyle.Regular),
            Text = $"{reason}\n\nEduLens đang chạy cục bộ tại: {_baseUrl}\nGiữ cửa sổ này mở khi làm việc trên trình duyệt, và đóng cửa sổ này để tắt máy chủ cục bộ."
        };

        var reopenButton = new Button
        {
            Text = "Mở lại trong trình duyệt mặc định",
            AutoSize = true,
            Margin = new Padding(0, 16, 0, 0),
            Padding = new Padding(12, 6, 12, 6)
        };
        reopenButton.Click += (_, _) => _openExternalBrowser(_baseUrl);

        panel.Controls.Add(label);
        panel.Controls.Add(reopenButton);
        host?.Controls.Add(panel);
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("type", out var typeProp) &&
                string.Equals(typeProp.GetString(), "theme", StringComparison.OrdinalIgnoreCase) &&
                root.TryGetProperty("theme", out var themeProp))
            {
                var isDark = string.Equals(themeProp.GetString(), "dark", StringComparison.OrdinalIgnoreCase);
                if (InvokeRequired)
                    BeginInvoke(() => ApplyShellTheme(isDark));
                else
                    ApplyShellTheme(isDark);
            }
        }
        catch
        {
            // Bỏ qua thông điệp WebView2 không phải JSON giao diện
        }
    }

    private void ApplyShellTheme(bool isDark)
    {
        if (IsDisposed || _isDarkTheme == isDark)
            return;

        _isDarkTheme = isDark;

        var titleBg = isDark ? Color.FromArgb(17, 24, 39) : Color.White;
        var borderOuter = isDark ? Color.FromArgb(31, 41, 55) : Color.FromArgb(203, 213, 225);
        _titleDividerColor = isDark ? Color.FromArgb(31, 41, 55) : Color.FromArgb(226, 232, 240);
        var titleFg = isDark ? Color.FromArgb(241, 245, 249) : Color.FromArgb(15, 23, 42);
        var btnHoverBg = isDark ? Color.FromArgb(30, 41, 59) : Color.FromArgb(241, 245, 249);
        var btnGlyph = isDark ? Color.FromArgb(148, 163, 184) : Color.FromArgb(71, 85, 105);
        var btnHoverGlyph = isDark ? Color.FromArgb(241, 245, 249) : Color.FromArgb(15, 23, 42);

        BackColor = borderOuter;
        _contentHost.BackColor = titleBg;
        _titleBar.BackColor = titleBg;
        _titleLabel.ForeColor = titleFg;

        _lockBtn.BackColor = titleBg;
        _lockBtn.HoverBackColor = isDark ? Color.FromArgb(30, 58, 138) : Color.FromArgb(239, 246, 255);
        _lockBtn.GlyphColor = isDark ? Color.FromArgb(147, 197, 253) : Color.FromArgb(51, 65, 85);
        _lockBtn.HoverGlyphColor = isDark ? Color.White : Color.FromArgb(29, 78, 216);

        foreach (var btn in new[] { _minBtn, _maxBtn })
        {
            btn.BackColor = titleBg;
            btn.HoverBackColor = btnHoverBg;
            btn.GlyphColor = btnGlyph;
            btn.HoverGlyphColor = btnHoverGlyph;
            btn.Invalidate();
        }

        _closeBtn.BackColor = titleBg;
        _closeBtn.GlyphColor = btnGlyph;
        _closeBtn.Invalidate();
        _lockBtn.Invalidate();
        _titleBar.Invalidate(true);

        if (IsHandleCreated)
        {
            try
            {
                int darkMode = isDark ? 1 : 0;
                _ = DwmSetWindowAttribute(Handle, 20, ref darkMode, sizeof(int));
            }
            catch
            {
                // Bỏ qua trên Windows 10 cũ
            }
        }
    }

    private enum TitleBarGlyph
    {
        Lock,
        Minimize,
        Maximize,
        Restore,
        Close
    }

    private sealed class TitleBarButton : Control
    {
        private bool _hovered;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public TitleBarGlyph Glyph { get; set; }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color HoverBackColor { get; set; } = Color.FromArgb(241, 245, 249);

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color GlyphColor { get; set; } = Color.FromArgb(71, 85, 105);

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color HoverGlyphColor { get; set; } = Color.FromArgb(15, 23, 42);

        public TitleBarButton(TitleBarGlyph glyph)
        {
            Glyph = glyph;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            BackColor = Color.White;
            Margin = Padding.Empty;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            _hovered = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hovered = false;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            using (var bg = new SolidBrush(_hovered ? HoverBackColor : BackColor))
            {
                g.FillRectangle(bg, ClientRectangle);
            }

            g.SmoothingMode = SmoothingMode.AntiAlias;
            var color = _hovered ? HoverGlyphColor : GlyphColor;
            float scale = Math.Max(1f, (DeviceDpi > 0 ? DeviceDpi : 96) / 96f);
            int cx = Width / 2;
            int cy = Height / 2;

            switch (Glyph)
            {
                case TitleBarGlyph.Lock:
                {
                    using var pen = new Pen(color, 1.5f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                    // Vòng cung móc khóa
                    g.DrawArc(pen, cx - 3.5f * scale, cy - 7f * scale, 7f * scale, 7f * scale, 180, 180);
                    g.DrawLine(pen, cx - 3.5f * scale, cy - 3.5f * scale, cx - 3.5f * scale, cy - 1.5f * scale);
                    g.DrawLine(pen, cx + 3.5f * scale, cy - 3.5f * scale, cx + 3.5f * scale, cy - 1.5f * scale);
                    // Thân ổ khóa bo góc
                    var body = new RectangleF(cx - 5.5f * scale, cy - 1.5f * scale, 11f * scale, 8.5f * scale);
                    using var path = CreateRoundedRect(body, 2f * scale);
                    g.DrawPath(pen, path);
                    // Lỗ chìa khóa ở giữa
                    using var dotBrush = new SolidBrush(color);
                    g.FillEllipse(dotBrush, cx - 1.2f * scale, cy + 1.5f * scale, 2.4f * scale, 2.4f * scale);
                    break;
                }
                case TitleBarGlyph.Minimize:
                {
                    using var pen = new Pen(color, 1.2f * scale);
                    float half = 5f * scale;
                    g.DrawLine(pen, cx - half, cy, cx + half, cy);
                    break;
                }
                case TitleBarGlyph.Maximize:
                {
                    g.SmoothingMode = SmoothingMode.None;
                    using var pen = new Pen(color, Math.Max(1f, 1.1f * scale));
                    int half = (int)Math.Round(5f * scale);
                    int size = (int)Math.Round(9f * scale);
                    g.DrawRectangle(pen, cx - half, cy - half, size, size);
                    break;
                }
                case TitleBarGlyph.Restore:
                {
                    g.SmoothingMode = SmoothingMode.None;
                    using var pen = new Pen(color, Math.Max(1f, 1.1f * scale));
                    int backOffset = Math.Max(2, (int)Math.Round(2f * scale));
                    int size = (int)Math.Round(8f * scale);
                    int frontLeft = cx - (size + backOffset) / 2;
                    int frontTop = cy - (size - backOffset) / 2;
                    int frontRight = frontLeft + size;
                    int backLeft = frontLeft + backOffset;
                    int backTop = frontTop - backOffset;
                    int backRight = backLeft + size;
                    int backBottom = backTop + size;
                    g.DrawRectangle(pen, frontLeft, frontTop, size, size);
                    g.DrawLine(pen, backLeft, backTop, backRight, backTop);
                    g.DrawLine(pen, backRight, backTop, backRight, backBottom);
                    g.DrawLine(pen, frontRight, backBottom, backRight, backBottom);
                    g.DrawLine(pen, backLeft, backTop, backLeft, frontTop);
                    break;
                }
                case TitleBarGlyph.Close:
                {
                    using var pen = new Pen(color, 1.3f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                    float half = 4.5f * scale;
                    g.DrawLine(pen, cx - half, cy - half, cx + half, cy + half);
                    g.DrawLine(pen, cx + half, cy - half, cx - half, cy + half);
                    break;
                }
            }
        }

        private static GraphicsPath CreateRoundedRect(RectangleF rect, float radius)
        {
            var path = new GraphicsPath();
            float d = radius * 2f;
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
