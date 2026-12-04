using System.Windows;
using System.Windows.Interop;
using Slick.Native;

namespace Slick.Windows;

/// <summary>
/// 발표 모니터를 덮는 검은 창. 웹 슬라이드와 다른 프로그램 모드가 함께 써요.
/// 맨 위(topmost)에 뜨지만 포커스를 가져가지 않고(WS_EX_NOACTIVATE) 작업 표시줄·Alt+Tab에 보이지 않아요(WS_EX_TOOLWINDOW).
/// 덮인 프로그램이나 웹 페이지는 건드리지 않아요(포커스·표시 상태가 바뀌지 않게).
/// </summary>
public sealed class BlackCoverWindow : Window
{
    private static readonly IntPtr HwndTopmost = new(-1);
    private System.Drawing.Rectangle _bounds;

    public BlackCoverWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        Background = System.Windows.Media.Brushes.Black;
        Title = "Slick 블랙스크린";
    }

    public bool IsCovering => IsVisible;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        long ex = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        ex |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(ex));
    }

    /// <summary>
    /// 주어진 영역(이 앱의 Screen 좌표, Screen.Bounds·GetWindowRect와 같은 단위)을 덮어요.
    /// 이미 덮고 있으면 자리만 다시 맞춰요.
    /// </summary>
    public void Cover(System.Drawing.Rectangle bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        _bounds = bounds;
        if (!IsVisible) Show();
        Place();
    }

    /// <summary>덮고 있을 때만 자리를 옮겨요(화면 구성이 바뀌었을 때).</summary>
    public void Reposition(System.Drawing.Rectangle bounds)
    {
        if (!IsVisible || bounds.Width <= 0 || bounds.Height <= 0) return;
        _bounds = bounds;
        Place();
    }

    public void Uncover()
    {
        if (IsVisible) Hide();
    }

    private void Place()
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        NativeMethods.SetWindowPos(hwnd, HwndTopmost, _bounds.Left, _bounds.Top, _bounds.Width, _bounds.Height,
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
    }
}
