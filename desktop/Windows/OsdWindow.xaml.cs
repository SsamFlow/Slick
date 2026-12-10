using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Slick.Models;
using Slick.Native;
using Slick.Services;

namespace Slick.Windows;

public partial class OsdWindow : Window
{
    private readonly DispatcherTimer _hideTimer = new();

    /// <summary>알림을 띄울 작업 모니터의 작업 영역(픽셀). 없으면 주 모니터를 써요.</summary>
    public Func<System.Drawing.Rectangle?>? WorkAreaProvider { get; set; }

    public OsdWindow()
    {
        InitializeComponent();
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            ScreenContent.BeginAnimation(OpacityProperty, null);
            Hide();
        };
        Closed += (_, _) => _hideTimer.Stop();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        exStyle |= NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_TOOLWINDOW;
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));
    }

    public void ShowToast(string message, string icon)
    {
        SetContent(icon, message, null);
        ShowForOneSecond();
    }

    public void ShowAction(SlideAction action, PowerPointStatus? powerPoint, string detail)
    {
        SetAction(action, powerPoint, detail);
        ShowForOneSecond();
    }

    internal void SetAction(SlideAction action, PowerPointStatus? powerPoint, string detail)
    {
        (string icon, string label) = action switch
        {
            SlideAction.Next => ("▶", "다음"),
            SlideAction.Prev => ("◀", "이전"),
            SlideAction.FirstSlide => ("⏮", "처음"),
            SlideAction.LastSlide => ("⏭", "마지막"),
            SlideAction.BlackScreen when detail.Contains("복귀") || detail.Contains("해제") => ("□", "화면 다시 보기"),
            SlideAction.BlackScreen => ("■", "화면 가리기"),
            _ => ("•", detail)
        };
        string? number = powerPoint is { HasSlideShow: true }
            ? $"{powerPoint.CurrentSlide} / {powerPoint.TotalSlides}" : null;
        SetContent(icon, label, number);
    }

    private void SetContent(string icon, string message, string? number)
    {
        IconText.Text = icon;
        MessageText.Text = message;
        SlideNumber.Text = number;
        SlideNumber.Visibility = number is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowForOneSecond()
    {
        ScreenContent.BeginAnimation(OpacityProperty, null);
        var displayTime = TimeSpan.FromSeconds(1);
        if (SystemParameters.ClientAreaAnimation)
        {
            var duration = (Duration)FindResource("OsdFadeDuration");
            ScreenContent.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration));
            displayTime += duration.TimeSpan;
        }

        if (!IsVisible) Show();
        UpdateLayout();
        PlaceOnWorkMonitor();

        _hideTimer.Stop();
        _hideTimer.Interval = displayTime;
        _hideTimer.Start();
    }

    /// <summary>
    /// 알림은 발표 모니터가 아니라 작업 모니터(마우스가 있는 모니터 또는 주 모니터) 오른쪽 아래에 띄워요.
    /// 청중이 보는 화면에 알림이 겹치지 않게 하려는 거예요. 모니터가 하나면 그 모니터에 띄워요.
    /// </summary>
    private void PlaceOnWorkMonitor()
    {
        System.Drawing.Rectangle? area = null;
        try
        {
            area = WorkAreaProvider?.Invoke();
        }
        catch
        {
            // 모니터 정보를 못 읽으면 주 모니터 작업 영역을 써요.
        }

        if (area is not { } workArea)
        {
            var primary = SystemParameters.WorkArea;
            Left = primary.Right - ActualWidth - 16;
            Top = primary.Bottom - ActualHeight - 16;
            return;
        }

        // Screen 좌표(픽셀)와 같은 단위로 SetWindowPos를 써서 다른 배율의 모니터에서도 자리가 맞게 해요.
        var dpi = VisualTreeHelper.GetDpi(this);
        int width = (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX);
        int height = (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY);
        int inset = (int)Math.Round(16 * dpi.DpiScaleX);
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, workArea.Right - width - inset, workArea.Bottom - height - inset, 0, 0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
    }
}
