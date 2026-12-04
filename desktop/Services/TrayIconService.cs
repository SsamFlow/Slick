using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Drawing.Imaging;
using System.Globalization;
using System.Windows.Media.Imaging;
using Media = System.Windows.Media;
using System.Windows.Forms;
using Slick.Models;
using Slick.Native;

namespace Slick.Services;

public enum TrayVisualState
{
    Active,
    Paused,
    Warning
}

public sealed class TrayIconService : IDisposable
{
    internal const string PauseLabel = "일시정지";
    internal const string PowerPointLabel = "PowerPoint";
    internal const string WebLabel = "웹 슬라이드";
    internal const string OtherAppLabel = "다른 프로그램";

    internal static string ModeLabel(TargetMode mode) => mode switch
    {
        TargetMode.PowerPoint => PowerPointLabel,
        TargetMode.WebSlide => WebLabel,
        _ => OtherAppLabel
    };
    internal const string RemoteLabel = "휴대폰 리모컨…";
    internal const string SettingsLabel = "설정…";
    internal const string CheckUpdateLabel = "업데이트 확인";
    internal const string ExitLabel = "종료";
    internal const string MonitorMenuLabel = "발표 모니터";
    internal const string IdentifyLabel = "화면 번호 보기";
    internal const string MissingMonitorHint = "연결 안 됨";

    internal static string MonitorItemLabel(MonitorInfo monitor) =>
        $"{monitor.Number} · {(monitor.Name.Length > 18 ? monitor.Name[..17] + "…" : monitor.Name)}";
    internal static string MonitorItemHint(MonitorInfo monitor) => monitor.Primary ? "주 모니터" : monitor.Resolution;

    internal static string InstallUpdateLabel(Version version) => $"새 버전 {version}으로 업데이트";
    internal const string HotkeyLabel = "Ctrl+Alt+P";

    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly Bitmap _baseBitmap;
    private IntPtr _currentIconHandle = IntPtr.Zero;
    private TrayVisualState? _visualState;

    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _toggleItem;
    private readonly ToolStripMenuItem _pptModeItem;
    private readonly ToolStripMenuItem _webModeItem;
    private readonly ToolStripMenuItem _otherModeItem;
    private readonly ToolStripMenuItem _toggleWebWindowItem;
    private readonly ToolStripMenuItem _installUpdateItem;
    private readonly ToolStripMenuItem _monitorItem;
    private string _monitorSummary = "";

    /// <summary>하위 메뉴를 열 때마다 모니터 목록을 새로 읽어요.</summary>
    public Func<MonitorTarget>? MonitorProvider { get; set; }

    public event Action<MonitorInfo>? MonitorRequested;
    public event Action? IdentifyMonitorsRequested;
    public event Action? ToggleActiveRequested;
    public event Action<TargetMode>? TargetModeRequested;
    public event Action? ToggleWebWindowRequested;
    public event Action? OpenQrRequested;
    public event Action? OpenSettingsRequested;
    public event Action? CheckUpdateRequested;
    public event Action? InstallUpdateRequested;
    public event Action? ExitRequested;

    public TrayIconService()
    {
        _baseBitmap = LoadBaseIconBitmap();

        _menu = new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = false };
        _statusItem = new ToolStripMenuItem("Slick") { Enabled = false };
        _toggleItem = new ToolStripMenuItem(PauseLabel, null, (_, _) => ToggleActiveRequested?.Invoke());
        _pptModeItem = new ToolStripMenuItem(PowerPointLabel, null, (_, _) => TargetModeRequested?.Invoke(TargetMode.PowerPoint));
        _webModeItem = new ToolStripMenuItem(WebLabel, null, (_, _) => TargetModeRequested?.Invoke(TargetMode.WebSlide));
        _otherModeItem = new ToolStripMenuItem(OtherAppLabel, null, (_, _) => TargetModeRequested?.Invoke(TargetMode.OtherApp));
        _toggleWebWindowItem = new ToolStripMenuItem("웹 슬라이드 창 열기", null, (_, _) => ToggleWebWindowRequested?.Invoke());
        var qrItem = new ToolStripMenuItem(RemoteLabel, null, (_, _) => OpenQrRequested?.Invoke());
        var settingsItem = new ToolStripMenuItem(SettingsLabel, null, (_, _) => OpenSettingsRequested?.Invoke());
        var checkUpdateItem = new ToolStripMenuItem(CheckUpdateLabel, null, (_, _) => CheckUpdateRequested?.Invoke());
        _installUpdateItem = new ToolStripMenuItem("", null, (_, _) => InstallUpdateRequested?.Invoke())
        {
            Available = false
        };
        var exitItem = new ToolStripMenuItem(ExitLabel, null, (_, _) => ExitRequested?.Invoke());
        _monitorItem = new ToolStripMenuItem(MonitorMenuLabel);
        // 빈 하위 메뉴는 화살표가 안 보여서 자리표시 항목을 하나 넣어 두고, 열 때 다시 채워요.
        _monitorItem.DropDownItems.Add(new ToolStripMenuItem(MonitorMenuLabel) { Enabled = false });
        _monitorItem.DropDownOpening += (_, _) => BuildMonitorMenu();

        _menu.Items.AddRange(new ToolStripItem[]
        {
            _statusItem,
            new ToolStripSeparator(),
            _toggleItem,
            new ToolStripSeparator(),
            _pptModeItem,
            _webModeItem,
            _otherModeItem,
            _toggleWebWindowItem,
            _monitorItem,
            new ToolStripSeparator(),
            qrItem,
            settingsItem,
            checkUpdateItem,
            _installUpdateItem,
            new ToolStripSeparator(),
            exitItem
        });
        _menu.Renderer = new MenuRenderer(this);
        if (_monitorItem.DropDown is ToolStripDropDownMenu monitorMenu)
        {
            monitorMenu.ShowImageMargin = false;
            monitorMenu.ShowCheckMargin = false;
        }
        // 하위 메뉴는 부모의 렌더러를 늘 물려받지 않아서 직접 지정해요.
        _monitorItem.DropDown.Renderer = _menu.Renderer;
        _menu.Opening += (_, _) => LayoutMenu();

        _notifyIcon = new NotifyIcon
        {
            ContextMenuStrip = _menu,
            Visible = true,
            Text = "Slick"
        };
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                ToggleActiveRequested?.Invoke();
        };
        _notifyIcon.BalloonTipClicked += (_, _) => CheckUpdateRequested?.Invoke();

        UpdateState(TrayVisualState.Active, TargetMode.PowerPoint, 0, false);
    }

    public void UpdateRelease(Version? version, bool canInstall)
    {
        _installUpdateItem.Available = version is not null;
        _installUpdateItem.Enabled = canInstall;
        if (version is not null)
            _installUpdateItem.Text = InstallUpdateLabel(version);
        _menu.Invalidate();
    }

    public void NotifyUpdateAvailable(Version version) =>
        _notifyIcon.ShowBalloonTip(4000, "Slick", $"{version} 새 버전이 있어요", ToolTipIcon.Info);

    internal static string StatusTitle(TrayVisualState state) =>
        state == TrayVisualState.Paused ? "Slick 일시정지" : "Slick 켜짐";

    internal static string StatusSummary(TargetMode mode, int monitorIndex, bool monitorMissing = false) =>
        $"{ModeLabel(mode)} · " +
        (monitorMissing ? $"발표 모니터 {MissingMonitorHint}" : $"모니터 {monitorIndex + 1}");

    private void BuildMonitorMenu()
    {
        MonitorTarget? target = null;
        try
        {
            target = MonitorProvider?.Invoke();
        }
        catch
        {
            // 목록을 못 읽으면 자리표시만 남겨요.
        }

        var menu = _monitorItem.DropDown;
        menu.SuspendLayout();
        _monitorItem.DropDownItems.Clear();
        if (target is not null)
        {
            foreach (MonitorInfo monitor in target.All)
            {
                bool selected = !target.Missing && target.Monitor?.DeviceName == monitor.DeviceName;
                var item = new ToolStripMenuItem(MonitorItemLabel(monitor), null, (_, _) => MonitorRequested?.Invoke(monitor))
                {
                    Checked = selected,
                    Tag = MonitorItemHint(monitor),
                    ToolTipText = $"{monitor.Name} · {monitor.Resolution}{(monitor.Primary ? " · 주 모니터" : "")}"
                };
                _monitorItem.DropDownItems.Add(item);
            }
            if (target.Missing)
            {
                _monitorItem.DropDownItems.Add(new ToolStripMenuItem(target.SavedName)
                {
                    Checked = true,
                    Enabled = false,
                    Tag = MissingMonitorHint
                });
            }
        }
        _monitorItem.DropDownItems.Add(new ToolStripSeparator());
        _monitorItem.DropDownItems.Add(new ToolStripMenuItem(IdentifyLabel, null, (_, _) => IdentifyMonitorsRequested?.Invoke()));

        int Scale(int pixels) => (int)Math.Round(pixels * _menu.DeviceDpi / 96.0);
        menu.Padding = new Padding(Scale(6));
        foreach (ToolStripItem item in _monitorItem.DropDownItems)
        {
            if (item is ToolStripSeparator) continue;
            item.AutoSize = false;
            item.Size = new Size(Scale(288), Scale(36));
        }
        menu.ResumeLayout();
    }

    public void UpdateState(TrayVisualState state, TargetMode mode, int monitorIndex, bool isWebWindowOpen,
        bool monitorMissing = false)
    {
        if (_visualState != state)
        {
            Icon newIcon = BuildStatusIcon(state);
            Icon? prev = _notifyIcon.Icon;
            _notifyIcon.Icon = newIcon;
            prev?.Dispose();
            _visualState = state;
        }

        _statusItem.Text = $"{StatusTitle(state)}\n{StatusSummary(mode, monitorIndex, monitorMissing)}";
        _toggleItem.Text = state == TrayVisualState.Paused ? "다시 켜기" : PauseLabel;
        _toggleItem.AccessibleDescription = HotkeyLabel;
        _pptModeItem.Checked = mode == TargetMode.PowerPoint;
        _webModeItem.Checked = mode == TargetMode.WebSlide;
        _otherModeItem.Checked = mode == TargetMode.OtherApp;
        _toggleWebWindowItem.Available = mode == TargetMode.WebSlide || isWebWindowOpen;
        _toggleWebWindowItem.Text = isWebWindowOpen ? "웹 슬라이드 창 닫기" : "웹 슬라이드 창 열기";
        _monitorSummary = monitorMissing ? MissingMonitorHint : $"모니터 {monitorIndex + 1}";

        string tip = $"{StatusTitle(state)} · {StatusSummary(mode, monitorIndex, monitorMissing)}";
        _notifyIcon.Text = tip.Length > 63 ? tip[..63] : tip;
        _menu.Invalidate();
    }

    private void LayoutMenu()
    {
        int Scale(int pixels) => (int)Math.Round(pixels * _menu.DeviceDpi / 96.0);
        _menu.MinimumSize = new Size(Scale(270), 0);
        _menu.Padding = new Padding(Scale(6));

        foreach (ToolStripItem item in _menu.Items)
        {
            if (item is ToolStripSeparator) continue;
            item.AutoSize = false;
            item.Size = new Size(Scale(258), Scale(item == _statusItem ? 52 : 36));
            if (item is ToolStripMenuItem command)
                command.ShowShortcutKeys = false;
        }
    }

    private sealed class MenuRenderer(TrayIconService owner) : ToolStripRenderer
    {
        private void DrawText(Graphics graphics, string text, Rectangle area, string color,
            double size = 13.5, bool bold = false, bool right = false)
        {
            if (area.Width <= 0 || area.Height <= 0) return;
            int dpi = owner._menu.DeviceDpi;
            double scale = dpi / 96.0;
            var app = System.Windows.Application.Current;
            var family = (Media.FontFamily)app.FindResource("AppFont");
            Media.Brush brush = (Media.Brush)app.FindResource(color);
            var typeface = new Media.Typeface(family, System.Windows.FontStyles.Normal,
                bold ? System.Windows.FontWeights.Bold : System.Windows.FontWeights.Normal, System.Windows.FontStretches.Normal);
            var formatted = new Media.FormattedText(text, CultureInfo.GetCultureInfo("ko-KR"),
                System.Windows.FlowDirection.LeftToRight, typeface, size, brush, scale);

            var visual = new Media.DrawingVisual();
            using (Media.DrawingContext drawing = visual.RenderOpen())
            {
                double x = right ? area.Width / scale - formatted.Width : 0;
                double y = (area.Height / scale - formatted.Height) / 2;
                drawing.DrawText(formatted, new System.Windows.Point(x, y));
            }

            // ToolStrip uses GDI. Give it premultiplied pixels from the same WPF font used by the windows.
            var rendered = new RenderTargetBitmap(area.Width, area.Height, dpi, dpi, Media.PixelFormats.Pbgra32);
            rendered.Render(visual);
            using var image = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppPArgb);
            BitmapData data = image.LockBits(new Rectangle(0, 0, area.Width, area.Height),
                ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try
            {
                rendered.CopyPixels(System.Windows.Int32Rect.Empty, data.Scan0, data.Stride * area.Height, data.Stride);
            }
            finally
            {
                image.UnlockBits(data);
            }
            graphics.DrawImageUnscaled(image, area.Location);
        }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            e.Graphics.Clear(Theme.DrawingColor("Surface"));
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using var pen = new Pen(Theme.DrawingColor("Line"));
            e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using var pen = new Pen(Theme.DrawingColor("Line"));
            int y = e.Item.Height / 2;
            e.Graphics.DrawLine(pen, 6, y, e.Item.Width - 6, y);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected) return;
            using var fill = new SolidBrush(Theme.DrawingColor("BrandSoft"));
            using var path = new GraphicsPath();
            int width = e.Item.Width - 1;
            int height = e.Item.Height - 1;
            int diameter = (int)Math.Round(12 * owner._menu.DeviceDpi / 96.0);
            if (width <= diameter || height <= diameter) return;
            path.AddArc(1, 1, diameter, diameter, 180, 90);
            path.AddArc(width - diameter, 1, diameter, diameter, 270, 90);
            path.AddArc(width - diameter, height - diameter, diameter, diameter, 0, 90);
            path.AddArc(1, height - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.FillPath(fill, path);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            // 어두운 테마에서도 «발표 모니터» 하위 메뉴 화살표가 보이게 해요.
            e.ArrowColor = Theme.DrawingColor("Ink3");
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            // The two target rows draw their check mark in the same column as their text.
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            if (e.Item is not ToolStripMenuItem item)
            {
                base.OnRenderItemText(e);
                return;
            }

            int Scale(int pixels) => (int)Math.Round(pixels * owner._menu.DeviceDpi / 96.0);
            int inset = Scale(10);
            int width = item.Width - 2 * inset;
            var area = new Rectangle(inset, 0, width, item.Height);

            if (item == owner._statusItem)
            {
                string[] heading = item.Text.Split('\n', 2);
                string dotColor = owner._visualState switch
                {
                    TrayVisualState.Active => "StatusDot",
                    TrayVisualState.Warning => "Warn",
                    _ => "Ink3"
                };
                using var dot = new SolidBrush(Theme.DrawingColor(dotColor));
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                int dotSize = Scale(12);
                int haloSize = Scale(22);
                using var halo = new SolidBrush(Color.FromArgb(46, dot.Color));
                e.Graphics.FillEllipse(halo, inset, (item.Height - haloSize) / 2, haloSize, haloSize);
                e.Graphics.FillEllipse(dot, inset + (haloSize - dotSize) / 2, (item.Height - dotSize) / 2, dotSize, dotSize);
                int offset = Scale(30);
                int line = item.Height / 2;
                DrawText(e.Graphics, heading[0], new Rectangle(inset + offset, Scale(3), width - offset, line), "Ink", size: 14, bold: true);
                if (heading.Length > 1)
                    DrawText(e.Graphics, heading[1], new Rectangle(inset + offset, line - Scale(3), width - offset, line), "Ink3", size: 12);
                return;
            }

            bool monitorRow = item.OwnerItem == owner._monitorItem && item.Text != IdentifyLabel;
            if (item == owner._pptModeItem || item == owner._webModeItem || item == owner._otherModeItem || monitorRow)
            {
                int mark = Scale(18);
                if (item.Checked)
                    DrawText(e.Graphics, "✓", new Rectangle(inset, 0, mark, item.Height), item.Enabled ? "Brand" : "Ink3");
                area.X += mark;
                area.Width -= mark;
            }

            if (item == owner._monitorItem)
            {
                // 오른쪽 화살표 자리를 비우고 지금 고른 모니터를 흐리게 보여 줘요.
                var summaryArea = new Rectangle(area.X, area.Y, area.Width - Scale(14), area.Height);
                DrawText(e.Graphics, owner._monitorSummary, summaryArea, "Ink3", size: 12, right: true);
            }
            else if (monitorRow && item.Tag is string hint)
            {
                DrawText(e.Graphics, hint, area, "Ink3", size: 12, right: true);
            }

            if (item == owner._installUpdateItem)
                DrawText(e.Graphics, item.Text, area, item.Enabled ? "Brand" : "Ink3", bold: true);
            else
                DrawText(e.Graphics, item.Text, area, item.Enabled ? "Ink" : "Ink3");
            if (item == owner._toggleItem)
                DrawText(e.Graphics, HotkeyLabel, area, "Ink3", size: 12, right: true);
        }
    }

    private Icon BuildStatusIcon(TrayVisualState state)
    {
        using var bmp = new Bitmap(32, 32);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.Clear(Color.Transparent);

            if (state == TrayVisualState.Paused)
            {
                using var attrs = new System.Drawing.Imaging.ImageAttributes();
                var matrix = new System.Drawing.Imaging.ColorMatrix(new[]
                {
                    new[] { 0.35f, 0.35f, 0.35f, 0f, 0f },
                    new[] { 0.35f, 0.35f, 0.35f, 0f, 0f },
                    new[] { 0.35f, 0.35f, 0.35f, 0f, 0f },
                    new[] { 0f,    0f,    0f,    0.7f, 0f },
                    new[] { 0f,    0f,    0f,    0f, 1f }
                });
                attrs.SetColorMatrix(matrix);
                g.DrawImage(_baseBitmap, new Rectangle(0, 0, 32, 32), 0, 0, _baseBitmap.Width, _baseBitmap.Height, GraphicsUnit.Pixel, attrs);
            }
            else
            {
                g.DrawImage(_baseBitmap, 0, 0, 32, 32);
            }

            Color dotColor = state switch
            {
                TrayVisualState.Active => Color.FromArgb(34, 197, 94),
                TrayVisualState.Paused => Color.FromArgb(148, 163, 184),
                _ => Color.FromArgb(239, 68, 68)
            };

            using var borderBrush = new SolidBrush(Color.FromArgb(230, 15, 23, 42));
            using var dotBrush = new SolidBrush(dotColor);
            g.FillEllipse(borderBrush, 19, 19, 12, 12);
            g.FillEllipse(dotBrush, 21, 21, 8, 8);
        }

        if (_currentIconHandle != IntPtr.Zero)
        {
            NativeMethods.DestroyIcon(_currentIconHandle);
            _currentIconHandle = IntPtr.Zero;
        }

        _currentIconHandle = bmp.GetHicon();
        return Icon.FromHandle(_currentIconHandle);
    }

    private static Bitmap LoadBaseIconBitmap()
    {
        try
        {
            var uri = new Uri("pack://application:,,,/Assets/slick-icon.png");
            var streamInfo = System.Windows.Application.GetResourceStream(uri);
            if (streamInfo?.Stream is not null)
            {
                using Stream s = streamInfo.Stream;
                using var source = new Bitmap(s);
                return new Bitmap(source);
            }
        }
        catch
        {
            // Fall back to simple geometric bitmap if resource load fails.
        }

        var fallback = new Bitmap(32, 32);
        using Graphics g = Graphics.FromImage(fallback);
        g.Clear(Color.FromArgb(15, 23, 42));
        g.FillRectangle(Brushes.DeepSkyBlue, 6, 8, 20, 16);
        return fallback;
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Icon?.Dispose();
        _notifyIcon.Dispose();
        _menu.Dispose();
        if (_currentIconHandle != IntPtr.Zero)
        {
            NativeMethods.DestroyIcon(_currentIconHandle);
            _currentIconHandle = IntPtr.Zero;
        }
        _baseBitmap.Dispose();
    }
}
