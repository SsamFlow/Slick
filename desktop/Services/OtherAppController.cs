using System.Diagnostics;
using System.Runtime.InteropServices;
using Slick.Models;
using Slick.Native;

namespace Slick.Services;

/// <summary>발표 모니터에서 찾은 다른 프로그램 창.</summary>
public sealed record OtherAppWindow(IntPtr Handle, uint ProcessId, uint ThreadId, string AppName, string Title, string ClassName)
{
    /// <summary>상태·작동 기록에 보여 줄 이름(예: «Edge · 문서.pdf»).</summary>
    public string Label => string.IsNullOrWhiteSpace(Title) || Title == AppName ? AppName : $"{AppName} · {Title}";
}

/// <summary>
/// «다른 프로그램» 모드: 발표 모니터에서 맨 위에 있는 보통 창을 찾아 PageDown/PageUp/Home/End 키를 보내요.
/// 프리젠터 리모컨과 같은 키라 PowerPoint·PDF 뷰어·Canva·구글 슬라이드 발표 화면이 모두 받아요.
/// </summary>
public sealed class OtherAppController
{
    private const int ErrorAccessDenied = 5;

    private static readonly HashSet<string> ShellClasses = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd"
    };

    /// <summary>프로세스 이름 → 보여 줄 이름. 없으면 프로세스 이름을 그대로 써요.</summary>
    private static readonly Dictionary<string, string> AppNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["msedge"] = "Edge",
        ["chrome"] = "Chrome",
        ["firefox"] = "Firefox",
        ["whale"] = "Whale",
        ["opera"] = "Opera",
        ["brave"] = "Brave",
        ["AcroRd32"] = "Acrobat",
        ["Acrobat"] = "Acrobat",
        ["SumatraPDF"] = "SumatraPDF",
        ["POWERPNT"] = "PowerPoint",
        ["Hwp"] = "한글",
        ["Canva"] = "Canva",
    };

    /// <summary>창 제목 끝의 «- Microsoft Edge» 같은 브라우저 이름을 지울 때 보는 낱말.</summary>
    private static readonly string[] TitleSuffixWords =
        ["Edge", "Chrome", "Firefox", "Whale", "Opera", "Brave", "Acrobat", "SumatraPDF"];

    private readonly Dictionary<uint, string> _processNames = new();
    private readonly SemaphoreSlim _sureGate = new(1, 1);
    private readonly uint _ownProcessId = (uint)Environment.ProcessId;

    /// <summary>
    /// 발표 모니터(\\.\DISPLAYn) 위에서 Z-순서상 가장 위에 있는 보통 창을 찾아요.
    /// 보이고, 최소화 아니고, DWM이 숨기지 않았고, 도구 창이 아니고, 소유자 없는 최상위 창이고, Slick 창이 아닌 것.
    /// 모니터 판정은 MonitorFromWindow(가장 많이 겹친 모니터)로 해서 배율(DPI)과 상관없어요.
    /// </summary>
    public OtherAppWindow? FindTarget(string monitorDeviceName)
    {
        if (string.IsNullOrEmpty(monitorDeviceName)) return null;
        IntPtr found = IntPtr.Zero;
        NativeMethods.EnumWindowsProc callback = (hwnd, _) =>
        {
            if (!IsCandidate(hwnd, monitorDeviceName)) return true;
            found = hwnd;
            return false;
        };
        NativeMethods.EnumWindows(callback, IntPtr.Zero);
        GC.KeepAlive(callback);
        return found == IntPtr.Zero ? null : Describe(found);
    }

    private bool IsCandidate(IntPtr hwnd, string monitorDeviceName)
    {
        if (!NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd)) return false;
        if (NativeMethods.GetWindow(hwnd, NativeMethods.GW_OWNER) != IntPtr.Zero) return false;

        long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        if ((exStyle & (NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE)) != 0) return false;

        NativeMethods.GetWindowThreadProcessId(hwnd, out uint processId);
        if (processId == 0 || processId == _ownProcessId) return false;

        if (ShellClasses.Contains(NativeMethods.GetWindowClass(hwnd))) return false;
        if (NativeMethods.GetWindowTextLength(hwnd) <= 0) return false;
        if (!NativeMethods.GetWindowRect(hwnd, out var rect) || rect.Right <= rect.Left || rect.Bottom <= rect.Top) return false;
        if (NativeMethods.IsCloaked(hwnd)) return false;

        IntPtr monitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONULL);
        if (monitor == IntPtr.Zero) return false;
        var info = new NativeMethods.MONITORINFOEX { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFOEX>(), szDevice = "" };
        return NativeMethods.GetMonitorInfo(monitor, ref info) &&
            string.Equals(info.szDevice, monitorDeviceName, StringComparison.OrdinalIgnoreCase);
    }

    private OtherAppWindow Describe(IntPtr hwnd)
    {
        uint threadId = NativeMethods.GetWindowThreadProcessId(hwnd, out uint processId);
        string processName = GetProcessName(processId);
        string appName = AppNames.TryGetValue(processName, out string? known) ? known
            : processName.Length > 0 ? processName : "프로그램";
        return new OtherAppWindow(hwnd, processId, threadId, appName,
            CleanTitle(NativeMethods.GetWindowTitle(hwnd)), NativeMethods.GetWindowClass(hwnd));
    }

    private string GetProcessName(uint processId)
    {
        if (_processNames.TryGetValue(processId, out string? cached)) return cached;
        string name = "";
        try
        {
            // MainModule은 관리자 권한 프로세스에서 실패하니 쓰지 않아요.
            using var process = Process.GetProcessById((int)processId);
            name = process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // 그새 끝난 프로세스예요.
        }
        if (_processNames.Count > 64) _processNames.Clear();
        _processNames[processId] = name;
        return name;
    }

    /// <summary>폭 없는 공백을 지우고 끝의 브라우저 이름(« - Microsoft Edge»)을 떼요.</summary>
    internal static string CleanTitle(string title)
    {
        string text = NativeMethods.SummarizeForDisplay(title, 400).Trim();
        int cut = text.LastIndexOf(" - ", StringComparison.Ordinal);
        if (cut > 0)
        {
            string tail = text[(cut + 3)..];
            if (TitleSuffixWords.Any(word => tail.Contains(word, StringComparison.OrdinalIgnoreCase)))
                text = text[..cut].TrimEnd();
        }
        return NativeMethods.SummarizeForDisplay(text, 40);
    }

    /// <summary>동작에 맞는 키(가상 키, 스캔 코드). 모두 확장키예요.</summary>
    private static (ushort Vk, ushort Scan)? KeyFor(SlideAction action) => action switch
    {
        SlideAction.Next => (0x22, 0x51),       // PageDown
        SlideAction.Prev => (0x21, 0x49),       // PageUp
        SlideAction.FirstSlide => (0x24, 0x47), // Home
        SlideAction.LastSlide => (0x23, 0x4F),  // End
        _ => null
    };

    public static string KeyName(SlideAction action) => action switch
    {
        SlideAction.Next => "PageDown",
        SlideAction.Prev => "PageUp",
        SlideAction.FirstSlide => "Home",
        SlideAction.LastSlide => "End",
        _ => ""
    };

    /// <summary>대상 창에 키를 보내요. 실패하면 이유를 돌려줘요.</summary>
    public async Task<(bool Success, string? Error)> SendAsync(OtherAppWindow target, SlideAction action, OtherAppSendMethod method)
    {
        if (KeyFor(action) is not { } key) return (false, "지원하지 않는 동작");
        if (!NativeMethods.IsWindow(target.Handle)) return (false, "창이 닫혔어요");
        return method == OtherAppSendMethod.Sure
            ? await SendSureAsync(target, key.Vk, key.Scan)
            : SendQuiet(target, key.Vk, key.Scan);
    }

    // ── 방식 A «조용히»: 포커스를 옮기지 않고 키 메시지를 넣어요 ──────────

    private static (bool, string?) SendQuiet(OtherAppWindow target, ushort vk, ushort scan)
    {
        IntPtr destination = ResolveKeyWindow(target);
        // lParam: 반복 1(0–15), 스캔 코드(16–23), 확장키(24). 뗄 때는 이전 상태(30)·전이(31) 비트를 켜요.
        uint down = 1u | ((uint)scan << 16) | (1u << 24);
        uint up = down | (1u << 30) | (1u << 31);
        bool ok = NativeMethods.PostMessage(destination, NativeMethods.WM_KEYDOWN, new IntPtr(vk), new IntPtr(unchecked((int)down)));
        int error = ok ? 0 : Marshal.GetLastWin32Error();
        if (ok)
        {
            ok = NativeMethods.PostMessage(destination, NativeMethods.WM_KEYUP, new IntPtr(vk), new IntPtr(unchecked((int)up)));
            if (!ok) error = Marshal.GetLastWin32Error();
        }
        if (ok) return (true, null);
        return (false, error == ErrorAccessDenied
            ? "관리자 권한으로 실행한 프로그램이라 보낼 수 없어요"
            : $"키를 보내지 못했어요 (오류 {error})");
    }

    /// <summary>
    /// 키를 받을 창: 대상 스레드의 포커스 창 → (Chromium 계열) 웹 내용 창 → 최상위 창 순서로 골라요.
    /// </summary>
    private static IntPtr ResolveKeyWindow(OtherAppWindow target)
    {
        var info = new NativeMethods.GUITHREADINFO { cbSize = Marshal.SizeOf<NativeMethods.GUITHREADINFO>() };
        if (info.cbSize == NativeMethods.ExpectedGuiThreadInfoSize &&
            NativeMethods.GetGUIThreadInfo(target.ThreadId, ref info) &&
            info.hwndFocus != IntPtr.Zero &&
            NativeMethods.GetAncestor(info.hwndFocus, NativeMethods.GA_ROOT) == target.Handle)
        {
            return info.hwndFocus;
        }

        if (target.ClassName.StartsWith("Chrome_WidgetWin", StringComparison.Ordinal) &&
            FindVisibleChild(target.Handle, "Chrome_RenderWidgetHostHWND") is { } content)
        {
            return content;
        }
        return target.Handle;
    }

    private static IntPtr? FindVisibleChild(IntPtr parent, string className)
    {
        IntPtr found = IntPtr.Zero;
        NativeMethods.EnumWindowsProc callback = (hwnd, _) =>
        {
            if (!NativeMethods.IsWindowVisible(hwnd) ||
                !string.Equals(NativeMethods.GetWindowClass(hwnd), className, StringComparison.Ordinal))
            {
                return true;
            }
            found = hwnd;
            return false;
        };
        NativeMethods.EnumChildWindows(parent, callback, IntPtr.Zero);
        GC.KeepAlive(callback);
        return found == IntPtr.Zero ? null : found;
    }

    // ── 방식 B «확실하게»: 잠깐 앞으로 가져와 진짜 키 입력을 보내고 돌아와요 ──────────

    private async Task<(bool, string?)> SendSureAsync(OtherAppWindow target, ushort vk, ushort scan)
    {
        if (Marshal.SizeOf<NativeMethods.INPUT>() != NativeMethods.ExpectedInputSize)
            return (false, "키 입력 구조체 크기가 맞지 않아요");

        // 휴대폰 명령은 연타 방지가 없어서, 겹치면 엉뚱한 창으로 돌아갈 수 있어요. 한 번에 하나씩 해요.
        await _sureGate.WaitAsync();
        IntPtr previous = NativeMethods.GetForegroundWindow();
        try
        {
            if (previous == target.Handle)
                return SendInputKey(vk, scan) ? (true, null) : (false, "키 입력을 보내지 못했어요");

            SetForeground(target.Handle);
            if (!await WaitForegroundAsync(target.Handle, TimeSpan.FromMilliseconds(150)))
                return (false, "창을 앞으로 가져오지 못했어요");

            if (!SendInputKey(vk, scan))
                return (false, "키 입력을 보내지 못했어요");

            // SendInput은 비동기로 전달돼요. 바로 돌아가면 키가 작업 창에 들어갈 수 있어 잠깐 기다려요.
            await Task.Delay(80);
            return (true, null);
        }
        finally
        {
            try
            {
                if (previous != IntPtr.Zero && NativeMethods.IsWindow(previous) &&
                    NativeMethods.GetForegroundWindow() != previous)
                {
                    SetForeground(previous);
                }
            }
            finally
            {
                _sureGate.Release();
            }
        }
    }

    /// <summary>지금 앞에 있는 창의 스레드에 잠깐 붙어서 SetForegroundWindow 제한을 넘겨요. 떼는 것은 늘 해요.</summary>
    private static void SetForeground(IntPtr hwnd)
    {
        uint self = NativeMethods.GetCurrentThreadId();
        IntPtr foreground = NativeMethods.GetForegroundWindow();
        uint other = foreground == IntPtr.Zero ? 0 : NativeMethods.GetWindowThreadProcessId(foreground, out _);
        bool attached = other != 0 && other != self && NativeMethods.AttachThreadInput(self, other, true);
        try
        {
            NativeMethods.SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached) NativeMethods.AttachThreadInput(self, other, false);
        }
    }

    private static async Task<bool> WaitForegroundAsync(IntPtr hwnd, TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        while (NativeMethods.GetForegroundWindow() != hwnd)
        {
            if (watch.Elapsed >= timeout) return false;
            await Task.Delay(15);
        }
        return true;
    }

    private static bool SendInputKey(ushort vk, ushort scan)
    {
        var inputs = new NativeMethods.INPUT[2];
        inputs[0].type = NativeMethods.INPUT_KEYBOARD;
        inputs[0].u.ki = new NativeMethods.KEYBDINPUT
        {
            wVk = vk, wScan = scan, dwFlags = NativeMethods.KEYEVENTF_EXTENDEDKEY
        };
        inputs[1].type = NativeMethods.INPUT_KEYBOARD;
        inputs[1].u.ki = new NativeMethods.KEYBDINPUT
        {
            wVk = vk, wScan = scan, dwFlags = NativeMethods.KEYEVENTF_EXTENDEDKEY | NativeMethods.KEYEVENTF_KEYUP
        };
        // 관리자 권한 창이면 UIPI가 막아도 SendInput은 실패를 알려 주지 않아요(실기기 확인 항목).
        return NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.INPUT>()) == inputs.Length;
    }
}
