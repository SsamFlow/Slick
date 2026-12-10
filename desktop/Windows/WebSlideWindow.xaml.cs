using System.Text.Json;
using System.Text.Json.Nodes;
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
    private BlackCoverWindow? _blackCover;

    public bool IsBlackScreen => _blackCover?.IsCovering == true;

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

    public void PositionOnMonitor(System.Drawing.Rectangle bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;

        IntPtr hwnd = new WindowInteropHelper(this).EnsureHandle();
        NativeMethods.SetWindowPos(
            hwnd,
            IntPtr.Zero,
            bounds.Left,
            bounds.Top,
            bounds.Width,
            bounds.Height,
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        if (IsBlackScreen && ViewerBounds() is { } viewer) _blackCover!.Reposition(viewer);
    }

    private void SetBlackCover(bool show)
    {
        if (!show)
        {
            _blackCover?.Uncover();
            return;
        }
        if (ViewerBounds() is not { } viewer) return;
        _blackCover ??= new BlackCoverWindow();
        _blackCover.Cover(viewer);
    }

    /// <summary>웹 슬라이드 창이 실제로 차지한 영역(덮개를 같은 자리에 맞추려고).</summary>
    private System.Drawing.Rectangle? ViewerBounds()
    {
        IntPtr viewer = new WindowInteropHelper(this).Handle;
        if (viewer == IntPtr.Zero || !NativeMethods.GetWindowRect(viewer, out var rect)) return null;
        return new System.Drawing.Rectangle(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
    }

    protected override void OnClosed(EventArgs e)
    {
        _blackCover?.Close();
        base.OnClosed(e);
    }

    /// <summary>구글 슬라이드 편집·발표 주소를 로그인 없이 보는 «임베드» 보기로 바꿔요.</summary>
    internal static string NormalizeSlideUrl(string url)
    {
        var match = System.Text.RegularExpressions.Regex.Match(url,
            @"^https?://docs\.google\.com/presentation/d/(e/)?([A-Za-z0-9_-]+)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!match.Success) return url;
        string kind = match.Groups[1].Success ? "e/" : "";
        return $"https://docs.google.com/presentation/d/{kind}{match.Groups[2].Value}/embed?start=false&loop=false&rm=minimal";
    }

    /// <summary>열어도 되는 발표 주소인지 봐요. 비었거나, 특정 발표가 아닌 구글 슬라이드 첫 화면(로그인 필요)이면 열지 않아요.</summary>
    public static bool IsUsableSlideUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        string trimmed = url.Trim();
        string withScheme = trimmed.Contains("://") ? trimmed : "https://" + trimmed;
        if (!Uri.TryCreate(withScheme, UriKind.Absolute, out var parsed) ||
            parsed.Scheme is not ("http" or "https") || string.IsNullOrEmpty(parsed.Host))
            return false;
        if (parsed.Host.Equals("docs.google.com", StringComparison.OrdinalIgnoreCase) &&
            parsed.AbsolutePath.StartsWith("/presentation", StringComparison.OrdinalIgnoreCase) &&
            !parsed.AbsolutePath.Contains("/d/", StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    private static bool IsGoogleSignIn(string? uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out var parsed) &&
        (parsed.Host.Equals("accounts.google.com", StringComparison.OrdinalIgnoreCase) ||
         parsed.AbsolutePath.StartsWith("/ServiceLogin", StringComparison.OrdinalIgnoreCase));

    /// <summary>로그인이 필요한 주소라 막았을 때 알려요.</summary>
    public event Action? SignInBlocked;

    public async Task NavigateAsync(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        string normalized = url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                            url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? url
            : "https://" + url;
        normalized = NormalizeSlideUrl(normalized);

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
            // 로그인 정보가 exe 위치·업데이트와 상관없이 남도록 사용자 폴더(포터블이면 Slick-data)에 웹 데이터를 둬요.
            // 폴더를 못 정하면 null(WebView2 기본값 «exe이름.WebView2»)이 아니라 실패로 봐요.
            string dataFolder = Slick.Services.InstallPaths.WebView2Directory
                ?? throw new InvalidOperationException("웹 데이터 폴더를 정하지 못했어요.");
            var environment = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null, dataFolder);
            await WebView.EnsureCoreWebView2Async(environment);
            // 웹 페이지가 여는 새 창(로그인 팝업 등)이 발표 화면이나 작업 화면을 가리지 않게 해요.
            // 로그인용 직접 클릭을 허용했을 때만 같은 창에서 열어요.
            WebView.CoreWebView2.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                if (_allowInteraction && !string.IsNullOrEmpty(args.Uri))
                    WebView.CoreWebView2.Navigate(args.Uri);
            };
            // 로그인 화면으로 넘어가지 않게 해요. 로그인용 직접 클릭을 허용했을 때만 열어요.
            WebView.CoreWebView2.NavigationStarting += (_, args) =>
            {
                if (_allowInteraction || !IsGoogleSignIn(args.Uri)) return;
                args.Cancel = true;
                SignInBlocked?.Invoke();
            };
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
            bool nextBlack = !IsBlackScreen;
            // WebView2는 자체 창(HWND)이라 WPF 덮개가 그 위에 그려지지 않아요.
            // 웹 페이지는 건드리지 않고(포커스·표시 상태가 바뀌면 구글이 로그인 창을 띄울 수 있어요) 위에 검은 창을 따로 띄워요.
            SetBlackCover(nextBlack);
            return (true, nextBlack ? "웹 슬라이드 블랙스크린" : "웹 슬라이드 복귀");
        }

        if (!_isReady || WebView.CoreWebView2 is null)
            return (false, "웹 슬라이드 준비 중");

        (string cmd, string key, int vk) = action switch
        {
            SlideAction.Next => ("next", "PageDown", 0x22),
            SlideAction.Prev => ("prev", "PageUp", 0x21),
            SlideAction.FirstSlide => ("first", "Home", 0x24),
            SlideAction.LastSlide => ("last", "End", 0x23),
            _ => ("", "", 0)
        };
        if (string.IsNullOrEmpty(cmd))
            return (false, "지원하지 않는 동작");

        string label = action switch
        {
            SlideAction.Next => "웹 슬라이드 다음",
            SlideAction.Prev => "웹 슬라이드 이전",
            SlideAction.FirstSlide => "웹 슬라이드 처음",
            SlideAction.LastSlide => "웹 슬라이드 마지막",
            _ => "웹 슬라이드"
        };

        // 1) Reveal.js 발표는 지금처럼 API로 넘겨요.
        try
        {
            string reveal = await WebView.CoreWebView2.ExecuteScriptAsync(RevealScript(cmd));
            if (reveal == "\"reveal\"")
                return (true, label);
        }
        catch
        {
            // 확인하지 못하면 진짜 키 입력으로 넘어가요.
        }

        // 2) 그 밖의 발표(Canva, 구글 슬라이드 등)는 DevTools 프로토콜로 진짜 키 입력(isTrusted)을 보내요.
        //    OS 포커스가 필요 없어서 작업하던 창의 포커스를 건드리지 않아요. 키는 하나만 보내 두 번 넘어가지 않게 해요.
        bool keyDownSent = false;
        try
        {
            await DispatchCdpKeyAsync("rawKeyDown", key, vk);
            keyDownSent = true;
            await DispatchCdpKeyAsync("keyUp", key, vk);
            return (true, label);
        }
        catch when (keyDownSent)
        {
            // 누름은 이미 갔으니 대체 방식을 또 보내면 두 번 넘어가요.
            return (true, label);
        }
        catch
        {
            // DevTools 프로토콜을 못 쓰면 예전 방식(스크립트 키 이벤트)으로 대신해요.
        }

        string script = $$"""
            (() => {
              const cmd = {{JsonSerializer.Serialize(cmd)}};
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
            return (true, $"{label} (대체 방식)");
        }
        catch (Exception ex)
        {
            return (false, $"웹 슬라이드 제어 실패: {ex.Message}");
        }
    }

    /// <summary>Reveal.js가 있으면 API로 넘기고 "reveal", 없으면 "none"을 돌려줘요.</summary>
    private static string RevealScript(string cmd) => $$"""
        (() => {
          const R = window.Reveal;
          if (!R || typeof R.next !== 'function' || typeof R.slide !== 'function') return 'none';
          const cmd = {{JsonSerializer.Serialize(cmd)}};
          if (cmd === 'next') R.next();
          else if (cmd === 'prev') R.prev();
          else if (cmd === 'first') R.slide(0);
          else if (cmd === 'last') {
            if (typeof R.getHorizontalSlides !== 'function') return 'none';
            R.slide(Math.max(0, R.getHorizontalSlides().length - 1));
          }
          else return 'none';
          return 'reveal';
        })();
        """;

    /// <summary>CDP Input.dispatchKeyEvent로 키 하나를 보내요(rawKeyDown 또는 keyUp).</summary>
    private Task<string> DispatchCdpKeyAsync(string type, string key, int vk)
    {
        var parameters = new JsonObject
        {
            ["type"] = type,
            ["key"] = key,
            ["code"] = key,
            ["windowsVirtualKeyCode"] = vk,
            ["nativeVirtualKeyCode"] = vk
        };
        return WebView.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", parameters.ToJsonString());
    }
}
