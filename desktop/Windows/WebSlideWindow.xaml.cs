using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using Slick.Models;
using Slick.Native;

namespace Slick.Windows;

public partial class WebSlideWindow : Window
{
    private bool _isReady;
    private string? _pendingUrl;
    private bool _allowInteraction;

    public bool IsBlackScreen => BlackOverlay.Visibility == Visibility.Visible;

    public WebSlideWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyNoActivateStyle(!_allowInteraction);
    }

    public void SetInteractionAllowed(bool allow)
    {
        _allowInteraction = allow;
        ApplyNoActivateStyle(!allow);
    }

    private void ApplyNoActivateStyle(bool noActivate)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        exStyle |= NativeMethods.WS_EX_TOOLWINDOW;
        if (noActivate)
            exStyle |= NativeMethods.WS_EX_NOACTIVATE;
        else
            exStyle &= ~NativeMethods.WS_EX_NOACTIVATE;

        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));
    }

    public void PositionOnMonitor(int monitorIndex)
    {
        var screens = System.Windows.Forms.Screen.AllScreens;
        if (screens.Length == 0) return;

        int safeIdx = Math.Clamp(monitorIndex, 0, screens.Length - 1);
        var bounds = screens[safeIdx].Bounds;

        IntPtr hwnd = new WindowInteropHelper(this).EnsureHandle();
        NativeMethods.SetWindowPos(
            hwnd,
            IntPtr.Zero,
            bounds.Left,
            bounds.Top,
            bounds.Width,
            bounds.Height,
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
    }

    public async Task NavigateAsync(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        string normalized = url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                            url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? url
            : "https://" + url;

        if (!_isReady)
        {
            _pendingUrl = normalized;
            return;
        }

        WebView.CoreWebView2.Navigate(normalized);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await WebView.EnsureCoreWebView2Async();
            _isReady = true;
            if (!string.IsNullOrWhiteSpace(_pendingUrl))
            {
                string url = _pendingUrl;
                _pendingUrl = null;
                WebView.CoreWebView2.Navigate(url);
            }
        }
        catch
        {
            // WebView2 runtime might be unavailable; handled silently so app stays alive.
        }
    }

    public async Task<(bool Success, string Detail)> ExecuteActionAsync(SlideAction action)
    {
        if (action == SlideAction.BlackScreen)
        {
            bool nextBlack = BlackOverlay.Visibility != Visibility.Visible;
            BlackOverlay.Visibility = nextBlack ? Visibility.Visible : Visibility.Collapsed;
            return (true, nextBlack ? "웹 슬라이드 블랙스크린" : "웹 슬라이드 복귀");
        }

        if (!_isReady || WebView.CoreWebView2 is null)
            return (false, "웹 슬라이드 준비 중");

        string cmd = action switch
        {
            SlideAction.Next => "next",
            SlideAction.Prev => "prev",
            SlideAction.FirstSlide => "first",
            SlideAction.LastSlide => "last",
            _ => ""
        };
        if (string.IsNullOrEmpty(cmd))
            return (false, "지원하지 않는 동작");

        string script = $$"""
            (() => {
              const cmd = {{JsonSerializer.Serialize(cmd)}};
              if (window.Reveal && typeof window.Reveal[cmd === 'next' ? 'next' : cmd === 'prev' ? 'prev' : 'slide'] === 'function') {
                if (cmd === 'next') window.Reveal.next();
                else if (cmd === 'prev') window.Reveal.prev();
                else if (cmd === 'first') window.Reveal.slide(0);
                return 'reveal';
              }
              const keyMap = {
                next: { key: 'ArrowRight', code: 'ArrowRight', keyCode: 39 },
                prev: { key: 'ArrowLeft', code: 'ArrowLeft', keyCode: 37 },
                first: { key: 'Home', code: 'Home', keyCode: 36 },
                last: { key: 'End', code: 'End', keyCode: 35 }
              };
              const k = keyMap[cmd];
              if (!k) return 'noop';
              const target = document.querySelector('.punch-viewer-content') || document.activeElement || document.body || document.documentElement;
              const init = { key: k.key, code: k.code, keyCode: k.keyCode, which: k.keyCode, bubbles: true, cancelable: true };
              target.dispatchEvent(new KeyboardEvent('keydown', init));
              document.dispatchEvent(new KeyboardEvent('keydown', init));
              window.dispatchEvent(new KeyboardEvent('keydown', init));
              target.dispatchEvent(new KeyboardEvent('keyup', init));
              return 'key:' + k.key;
            })();
            """;

        try
        {
            await WebView.CoreWebView2.ExecuteScriptAsync(script);
            string label = action switch
            {
                SlideAction.Next => "웹 슬라이드 다음",
                SlideAction.Prev => "웹 슬라이드 이전",
                SlideAction.FirstSlide => "웹 슬라이드 처음",
                SlideAction.LastSlide => "웹 슬라이드 마지막",
                _ => "웹 슬라이드"
            };
            return (true, label);
        }
        catch (Exception ex)
        {
            return (false, $"웹 슬라이드 제어 실패: {ex.Message}");
        }
    }
}
