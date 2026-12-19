using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using ExamAnalyticsDashboard.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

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
    private readonly TitleBarButton _maxBtn;
    private readonly WebView2 _webView;
    private readonly ToolTip _toolTip;
    private readonly Icon? _appIcon;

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
        int initWidth = Math.Min(1320, Math.Max(860, (int)(workArea.Width * 0.88)));
        int initHeight = Math.Min(840, Math.Max(580, (int)(workArea.Height * 0.88)));

        Text = "EduLens — Phân tích kết quả kiểm tra";
        AutoScaleMode = AutoScaleMode.Dpi;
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
            using var pen = new Pen(Color.FromArgb(226, 232, 240), 1f);
            e.Graphics.DrawLine(pen, 0, _titleBar.Height - 1, _titleBar.Width, _titleBar.Height - 1);
        };
        _titleBar.MouseDown += OnTitleBarMouseDown;
        _titleBar.DoubleClick += (_, _) => ToggleMaximize();

        // Trái: Icon + Tên ứng dụng
        var leftPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Left,
            AutoSize = true,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = new Padding(10, 0, 0, 0),
            BackColor = Color.Transparent
        };
        leftPanel.MouseDown += OnTitleBarMouseDown;
        leftPanel.DoubleClick += (_, _) => ToggleMaximize();

        if (_appIcon is not null)
        {
            var iconBox = new PictureBox
            {
                Size = new Size(18, 18),
                SizeMode = PictureBoxSizeMode.Zoom,
                Image = _appIcon.ToBitmap(),
                Margin = new Padding(0, 9, 8, 0),
                BackColor = Color.Transparent
            };
            iconBox.MouseDown += OnTitleBarMouseDown;
            iconBox.DoubleClick += (_, _) => ToggleMaximize();
            leftPanel.Controls.Add(iconBox);
        }

        var titleLabel = new Label
        {
            Text = "EduLens — Phân tích kết quả kiểm tra",
            AutoSize = true,
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular),
            ForeColor = Color.FromArgb(15, 23, 42),
            Margin = new Padding(0, 9, 0, 0),
            BackColor = Color.Transparent
        };
        titleLabel.MouseDown += OnTitleBarMouseDown;
        titleLabel.DoubleClick += (_, _) => ToggleMaximize();
        leftPanel.Controls.Add(titleLabel);

        // Phải: [Ổ khóa nhanh] | [Thu nhỏ] [Phóng to] [Đóng]
        var rightPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = Padding.Empty,
            Margin = Padding.Empty,
            BackColor = Color.Transparent
        };

        var lockBtn = new TitleBarButton(TitleBarGlyph.Lock)
        {
            Width = 44,
            Height = TitleBarHeight - 1,
            HoverBackColor = Color.FromArgb(239, 246, 255),
            HoverGlyphColor = Color.FromArgb(29, 78, 216),
            GlyphColor = Color.FromArgb(51, 65, 85),
            Cursor = Cursors.Hand
        };
        lockBtn.Click += (_, _) => TriggerQuickLock();
        _toolTip.SetToolTip(lockBtn, "Khóa ứng dụng ngay (hoặc cài mã khóa)");

        var minBtn = new TitleBarButton(TitleBarGlyph.Minimize)
        {
            Width = 46,
            Height = TitleBarHeight - 1,
            HoverBackColor = Color.FromArgb(241, 245, 249),
            HoverGlyphColor = Color.FromArgb(15, 23, 42),
            GlyphColor = Color.FromArgb(71, 85, 105)
        };
        minBtn.Click += (_, _) => WindowState = FormWindowState.Minimized;
        _toolTip.SetToolTip(minBtn, "Thu nhỏ");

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

        var closeBtn = new TitleBarButton(TitleBarGlyph.Close)
        {
            Width = 46,
            Height = TitleBarHeight - 1,
            HoverBackColor = Color.FromArgb(232, 17, 35),
            HoverGlyphColor = Color.White,
            GlyphColor = Color.FromArgb(71, 85, 105)
        };
        closeBtn.Click += (_, _) => Close();
        _toolTip.SetToolTip(closeBtn, "Đóng");

        rightPanel.Controls.Add(lockBtn);
        rightPanel.Controls.Add(minBtn);
        rightPanel.Controls.Add(_maxBtn);
        rightPanel.Controls.Add(closeBtn);

        _titleBar.Controls.Add(leftPanel);
        _titleBar.Controls.Add(rightPanel);

        // 3. WebView2 nhúng toàn bộ phần còn lại
        _webView = new WebView2
        {
            Dock = DockStyle.Fill
        };

        _contentHost.Controls.Add(_webView);
        _contentHost.Controls.Add(_titleBar);
        Controls.Add(_contentHost);

        Resize += (_, _) => SyncLayoutAfterResize();
        SizeChanged += (_, _) => SyncLayoutAfterResize();
        DpiChanged += (_, _) => BeginInvoke(SyncLayoutAfterResize);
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
        ApplyWindowCornerPreference(WindowState == FormWindowState.Maximized);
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
        if (m.Msg == WmGetMinMaxInfo)
        {
            var monitor = MonitorFromWindow(Handle, MonitorDefaultToNearest);
            if (monitor != IntPtr.Zero)
            {
                var monitorInfo = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
                if (GetMonitorInfo(monitor, ref monitorInfo))
                {
                    var rcWork = monitorInfo.rcWork;
                    var rcMonitor = monitorInfo.rcMonitor;
                    var mmi = Marshal.PtrToStructure<MinMaxInfo>(m.LParam);
                    mmi.ptMaxPosition.X = rcWork.Left - rcMonitor.Left;
                    mmi.ptMaxPosition.Y = rcWork.Top - rcMonitor.Top;
                    mmi.ptMaxSize.X = rcWork.Right - rcWork.Left;
                    mmi.ptMaxSize.Y = rcWork.Bottom - rcWork.Top;
                    mmi.ptMinTrackSize.X = MinimumSize.Width;
                    mmi.ptMinTrackSize.Y = MinimumSize.Height;
                    Marshal.StructureToPtr(mmi, m.LParam, true);
                    m.Result = IntPtr.Zero;
                    return;
                }
            }
        }
        else if (m.Msg == WmNcHitTest && WindowState == FormWindowState.Normal)
        {
            long lp = m.LParam.ToInt64();
            int x = (short)(lp & 0xFFFF);
            int y = (short)((lp >> 16) & 0xFFFF);
            var pt = PointToClient(new Point(x, y));
            bool left = pt.X <= ResizeBorder;
            bool right = pt.X >= ClientSize.Width - ResizeBorder;
            bool top = pt.Y <= ResizeBorder;
            bool bottom = pt.Y >= ClientSize.Height - ResizeBorder;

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
            _toolTip.Dispose();
            _appIcon?.Dispose();
        }
        base.Dispose(disposing);
    }

    private void OnTitleBarMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && e.Clicks == 1)
        {
            ReleaseCapture();
            SendMessage(Handle, WmNcLButtonDown, HtCaption, 0);
        }
    }

    private void ToggleMaximize()
    {
        WindowState = WindowState == FormWindowState.Maximized
            ? FormWindowState.Normal
            : FormWindowState.Maximized;
        SyncLayoutAfterResize();
        if (IsHandleCreated)
        {
            BeginInvoke(SyncLayoutAfterResize);
        }
    }

    private void SyncLayoutAfterResize()
    {
        if (IsDisposed || WindowState == FormWindowState.Minimized)
            return;

        UpdateWindowStateVisuals();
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
        bool isMax = WindowState == FormWindowState.Maximized;
        Padding = isMax ? Padding.Empty : new Padding(1);
        ApplyWindowCornerPreference(isMax);
        _maxBtn.Glyph = isMax ? TitleBarGlyph.Restore : TitleBarGlyph.Maximize;
        _maxBtn.Invalidate();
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
            using (var bg = new SolidBrush(_hovered ? HoverBackColor : Color.White))
            {
                g.FillRectangle(bg, ClientRectangle);
            }

            g.SmoothingMode = SmoothingMode.AntiAlias;
            var color = _hovered ? HoverGlyphColor : GlyphColor;
            int cx = Width / 2;
            int cy = Height / 2;

            switch (Glyph)
            {
                case TitleBarGlyph.Lock:
                {
                    using var pen = new Pen(color, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                    // Vòng cung móc khóa
                    g.DrawArc(pen, cx - 3.5f, cy - 7f, 7f, 7f, 180, 180);
                    g.DrawLine(pen, cx - 3.5f, cy - 3.5f, cx - 3.5f, cy - 1.5f);
                    g.DrawLine(pen, cx + 3.5f, cy - 3.5f, cx + 3.5f, cy - 1.5f);
                    // Thân ổ khóa bo góc
                    var body = new RectangleF(cx - 5.5f, cy - 1.5f, 11f, 8.5f);
                    using var path = CreateRoundedRect(body, 2f);
                    g.DrawPath(pen, path);
                    // Lỗ chìa khóa ở giữa
                    using var dotBrush = new SolidBrush(color);
                    g.FillEllipse(dotBrush, cx - 1.2f, cy + 1.5f, 2.4f, 2.4f);
                    break;
                }
                case TitleBarGlyph.Minimize:
                {
                    using var pen = new Pen(color, 1.2f);
                    g.DrawLine(pen, cx - 5, cy, cx + 5, cy);
                    break;
                }
                case TitleBarGlyph.Maximize:
                {
                    g.SmoothingMode = SmoothingMode.None;
                    using var pen = new Pen(color, 1.1f);
                    g.DrawRectangle(pen, cx - 5, cy - 5, 9, 9);
                    break;
                }
                case TitleBarGlyph.Restore:
                {
                    g.SmoothingMode = SmoothingMode.None;
                    using var pen = new Pen(color, 1.1f);
                    g.DrawRectangle(pen, cx - 5, cy - 3, 8, 8);
                    g.DrawLine(pen, cx - 3, cy - 5, cx + 5, cy - 5);
                    g.DrawLine(pen, cx + 5, cy - 5, cx + 5, cy + 3);
                    g.DrawLine(pen, cx + 3, cy + 3, cx + 5, cy + 3);
                    g.DrawLine(pen, cx - 3, cy - 5, cx - 3, cy - 3);
                    break;
                }
                case TitleBarGlyph.Close:
                {
                    using var pen = new Pen(color, 1.3f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                    g.DrawLine(pen, cx - 4.5f, cy - 4.5f, cx + 4.5f, cy + 4.5f);
                    g.DrawLine(pen, cx + 4.5f, cy - 4.5f, cx - 4.5f, cy + 4.5f);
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
