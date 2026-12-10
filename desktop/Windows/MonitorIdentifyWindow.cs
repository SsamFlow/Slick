using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Slick.Native;
using Slick.Services;

namespace Slick.Windows;

/// <summary>
/// «화면 번호 보기»: 모니터 한 대를 덮는 투명 창 가운데에 큰 번호와 이름을 2초 동안 보여 줘요.
/// 포커스를 가져가지 않고 마우스도 통과해요. 코드로만 만들어 XAML이 없어요.
/// </summary>
public sealed class MonitorIdentifyWindow : Window
{
    private static readonly List<MonitorIdentifyWindow> Open = new();
    private readonly System.Drawing.Rectangle _bounds;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool _closed;

    private MonitorIdentifyWindow(MonitorInfo monitor, bool presenting)
    {
        _bounds = monitor.Bounds;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;
        SetResourceReference(StyleProperty, "AppWindow");

        var number = new TextBlock
        {
            Text = monitor.Number.ToString(),
            FontSize = 150,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            LineHeight = 160,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight
        };
        number.SetResourceReference(TextBlock.ForegroundProperty, "White");
        var name = new TextBlock
        {
            Text = monitor.Name,
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 420
        };
        name.SetResourceReference(TextBlock.ForegroundProperty, "White");
        var detail = new TextBlock
        {
            Text = presenting ? $"{monitor.Resolution} · 발표 화면" : monitor.Resolution,
            FontSize = 15,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0)
        };
        detail.SetResourceReference(TextBlock.ForegroundProperty, "OsdPage");

        var stack = new StackPanel();
        stack.Children.Add(number);
        stack.Children.Add(name);
        stack.Children.Add(detail);

        var card = new Border
        {
            Child = stack,
            Padding = new Thickness(48, 20, 48, 28),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(presenting ? 4 : 0),
            CornerRadius = new CornerRadius(28)
        };
        card.SetResourceReference(Border.BackgroundProperty, "OsdBg");
        card.SetResourceReference(Border.BorderBrushProperty, "Brand");
        Content = card;

        _timer.Tick += (_, _) => FadeOutAndClose();
        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
            Open.Remove(this);
        };
    }

    /// <summary>모든 모니터에 번호를 띄워요. 다시 누르면 앞의 창을 닫고 새로 띄워요.</summary>
    public static void ShowAll(MonitorTarget target)
    {
        foreach (var window in Open.ToArray())
            window.Close();

        foreach (MonitorInfo monitor in target.All)
        {
            bool presenting = !target.Missing && target.Monitor?.DeviceName == monitor.DeviceName;
            var window = new MonitorIdentifyWindow(monitor, presenting);
            Open.Add(window);
            window.ShowOnMonitor();
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        exStyle |= NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_TOOLWINDOW;
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));
    }

    private void ShowOnMonitor()
    {
        // 픽셀 단위 Bounds로 창을 모니터 전체에 맞추고 내용은 가운데에 둬요(DPI 계산을 피해요).
        IntPtr hwnd = new WindowInteropHelper(this).EnsureHandle();
        Place(hwnd);
        bool animate = SystemParameters.ClientAreaAnimation;
        if (animate) Opacity = 0;
        Show();
        Place(hwnd);
        if (animate)
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        _timer.Start();
    }

    private void Place(IntPtr hwnd) => NativeMethods.SetWindowPos(hwnd, IntPtr.Zero,
        _bounds.Left, _bounds.Top, _bounds.Width, _bounds.Height,
        NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);

    private void FadeOutAndClose()
    {
        _timer.Stop();
        if (_closed) return;
        if (!SystemParameters.ClientAreaAnimation)
        {
            Close();
            return;
        }
        var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(180));
        fade.Completed += (_, _) =>
        {
            if (!_closed) Close();
        };
        BeginAnimation(OpacityProperty, fade);
    }
}
