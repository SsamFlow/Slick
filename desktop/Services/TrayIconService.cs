using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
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
    private readonly NotifyIcon _notifyIcon;
    private readonly Bitmap _baseBitmap;
    private IntPtr _currentIconHandle = IntPtr.Zero;

    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _toggleItem;
    private readonly ToolStripMenuItem _pptModeItem;
    private readonly ToolStripMenuItem _webModeItem;
    private readonly ToolStripMenuItem _toggleWebWindowItem;

    public event Action? ToggleActiveRequested;
    public event Action<TargetMode>? TargetModeRequested;
    public event Action? ToggleWebWindowRequested;
    public event Action? OpenQrRequested;
    public event Action? OpenSettingsRequested;
    public event Action? ExitRequested;

    public TrayIconService()
    {
        _baseBitmap = LoadBaseIconBitmap();

        var menu = new ContextMenuStrip();
        _statusItem = new ToolStripMenuItem("Slick") { Enabled = false };
        _toggleItem = new ToolStripMenuItem("일시정지 (Ctrl+Alt+P)", null, (_, _) => ToggleActiveRequested?.Invoke());
        _pptModeItem = new ToolStripMenuItem("PowerPoint 제어", null, (_, _) => TargetModeRequested?.Invoke(TargetMode.PowerPoint));
        _webModeItem = new ToolStripMenuItem("웹 슬라이드 제어", null, (_, _) => TargetModeRequested?.Invoke(TargetMode.WebSlide));
        _toggleWebWindowItem = new ToolStripMenuItem("웹 슬라이드 창 열기", null, (_, _) => ToggleWebWindowRequested?.Invoke());
        var qrItem = new ToolStripMenuItem("모바일 QR 리모컨", null, (_, _) => OpenQrRequested?.Invoke());
        var settingsItem = new ToolStripMenuItem("설정", null, (_, _) => OpenSettingsRequested?.Invoke());
        var exitItem = new ToolStripMenuItem("종료", null, (_, _) => ExitRequested?.Invoke());

        menu.Items.AddRange(new ToolStripItem[]
        {
            _statusItem,
            _toggleItem,
            new ToolStripSeparator(),
            _pptModeItem,
            _webModeItem,
            _toggleWebWindowItem,
            new ToolStripSeparator(),
            qrItem,
            settingsItem,
            new ToolStripSeparator(),
            exitItem
        });

        _notifyIcon = new NotifyIcon
        {
            ContextMenuStrip = menu,
            Visible = true,
            Text = "Slick"
        };
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                ToggleActiveRequested?.Invoke();
        };

        UpdateState(TrayVisualState.Active, TargetMode.PowerPoint, false, 0);
    }

    public void UpdateState(TrayVisualState state, TargetMode mode, bool isWebWindowOpen, int remoteCount)
    {
        Icon newIcon = BuildStatusIcon(state);
        Icon? prev = _notifyIcon.Icon;
        _notifyIcon.Icon = newIcon;
        prev?.Dispose();

        string stateLabel = state switch
        {
            TrayVisualState.Active => "활성 중",
            TrayVisualState.Paused => "일시정지",
            _ => "대상 대기"
        };
        string modeLabel = mode == TargetMode.PowerPoint ? "PowerPoint" : "웹 슬라이드";
        string remoteSuffix = remoteCount > 0 ? $" · QR {remoteCount}대" : "";

        _statusItem.Text = $"Slick · {stateLabel} ({modeLabel}{remoteSuffix})";
        _toggleItem.Text = state == TrayVisualState.Paused
            ? "활성화 (Ctrl+Alt+P)"
            : "일시정지 (Ctrl+Alt+P)";

        _pptModeItem.Checked = mode == TargetMode.PowerPoint;
        _webModeItem.Checked = mode == TargetMode.WebSlide;
        _toggleWebWindowItem.Text = isWebWindowOpen ? "웹 슬라이드 창 닫기" : "웹 슬라이드 창 열기";

        string tip = $"Slick - {stateLabel} ({modeLabel})";
        _notifyIcon.Text = tip.Length > 63 ? tip[..63] : tip;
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
                return new Bitmap(s);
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
        if (_currentIconHandle != IntPtr.Zero)
        {
            NativeMethods.DestroyIcon(_currentIconHandle);
            _currentIconHandle = IntPtr.Zero;
        }
        _baseBitmap.Dispose();
    }
}
