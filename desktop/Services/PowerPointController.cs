using System.Runtime.InteropServices;
using Slick.Models;
using Slick.Native;

namespace Slick.Services;

public sealed record PowerPointStatus(bool HasSlideShow, int CurrentSlide, int TotalSlides, bool IsBlackScreen);

/// <summary>쇼 창을 옮기는 데 필요한 정보. PresenterWindow는 발표자 보기 창(없으면 0)이에요.</summary>
public sealed record SlideShowWindowInfo(IntPtr Handle, bool FullScreen, IntPtr PresenterWindow);

public sealed class PowerPointController
{
    private const int PpSlideShowRunning = 1;
    private const int PpSlideShowBlackScreen = 3;
    private const int MsoTrue = -1;

    /// <summary>진행 중인 슬라이드 쇼 창의 HWND. COM HWND를 못 읽으면 "screenClass" 창을 찾아요.</summary>
    public SlideShowWindowInfo? GetSlideShowWindow()
    {
        try
        {
            dynamic? app = NativeMethods.TryGetActiveObject("PowerPoint.Application");
            if (app is null) return null;
            dynamic windows = app.SlideShowWindows;
            if ((int)windows.Count < 1) return null;
            dynamic showWindow = windows[1];

            IntPtr handle = IntPtr.Zero;
            try { handle = new IntPtr(Convert.ToInt64((object)showWindow.HWND)); } catch { }
            if (handle == IntPtr.Zero || !NativeMethods.IsWindow(handle))
                handle = NativeMethods.FindWindow("screenClass", null);
            if (handle == IntPtr.Zero) return null;

            bool fullScreen = true;
            try { fullScreen = Convert.ToInt32((object)showWindow.IsFullScreen) == MsoTrue; } catch { }
            bool presenterView = false;
            try { presenterView = Convert.ToInt32((object)showWindow.Presentation.SlideShowSettings.ShowPresenterView) == MsoTrue; } catch { }
            // 발표자 보기 창(PowerPoint 2013+ 클래스 "PodiumParent"). 모니터가 하나면 없어요.
            IntPtr presenter = presenterView ? NativeMethods.FindWindow("PodiumParent", null) : IntPtr.Zero;
            return new SlideShowWindowInfo(handle, fullScreen, presenter);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 쇼 창을 모니터 전체 영역으로 옮겨요. 포커스는 가져가지 않아요(SWP_NOACTIVATE).
    /// 이미 그 자리면 아무것도 하지 않고 true를 돌려줘요.
    /// </summary>
    public static (bool Moved, string Detail) MoveSlideShow(SlideShowWindowInfo show, string deviceName)
    {
        IntPtr handle = show.Handle;
        return MonitorService.WithPhysicalPixels<(bool, string)>(() =>
        {
            System.Drawing.Rectangle? target = MonitorService.GetMonitorRect(deviceName);
            if (target is not { } bounds)
                return (false, "발표 모니터를 찾지 못함");

            // 발표자 보기가 이미 그 모니터에 있으면 겹치지 않게 PowerPoint 설정을 따라요.
            if (show.PresenterWindow != IntPtr.Zero &&
                string.Equals(MonitorService.GetWindowMonitorName(show.PresenterWindow), deviceName, StringComparison.OrdinalIgnoreCase))
            {
                return (false, "발표자 보기가 그 모니터에 있어 PowerPoint 설정을 따름");
            }

            if (NativeMethods.GetWindowRect(handle, out NativeMethods.RECT current) &&
                current.Left == bounds.Left && current.Top == bounds.Top &&
                current.Right == bounds.Right && current.Bottom == bounds.Bottom)
            {
                return (true, "이미 발표 모니터에 있음");
            }

            bool ok = NativeMethods.SetWindowPos(handle, IntPtr.Zero, bounds.Left, bounds.Top, bounds.Width, bounds.Height,
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOOWNERZORDER |
                NativeMethods.SWP_ASYNCWINDOWPOS);
            return ok ? (true, "옮김") : (false, $"창을 옮기지 못함 (오류 {Marshal.GetLastWin32Error()})");
        });
    }

    public PowerPointStatus GetStatus()
    {
        bool hasSlideShow = false;
        try
        {
            dynamic? app = NativeMethods.TryGetActiveObject("PowerPoint.Application");
            if (app is null)
                return new PowerPointStatus(false, 0, 0, false);

            dynamic windows = app.SlideShowWindows;
            if ((int)windows.Count < 1)
                return new PowerPointStatus(false, 0, 0, false);

            hasSlideShow = true;
            dynamic showWindow = windows[1];
            dynamic view = showWindow.View;
            int current = (int)view.CurrentShowPosition;
            int total = (int)showWindow.Presentation.Slides.Count;
            int state = (int)view.State;
            return new PowerPointStatus(true, current, total, state == PpSlideShowBlackScreen);
        }
        catch
        {
            return new PowerPointStatus(hasSlideShow, 0, 0, false);
        }
    }

    public (bool Success, string Detail) Execute(SlideAction action)
    {
        try
        {
            dynamic? app = NativeMethods.TryGetActiveObject("PowerPoint.Application");
            if (app is null)
                return (false, "PowerPoint 미실행");

            dynamic windows = app.SlideShowWindows;
            if ((int)windows.Count < 1)
                return (false, "진행 중인 슬라이드 쇼 없음");

            dynamic view = windows[1].View;
            switch (action)
            {
                case SlideAction.Next:
                    view.Next();
                    return (true, "다음 슬라이드");
                case SlideAction.Prev:
                    view.Previous();
                    return (true, "이전 슬라이드");
                case SlideAction.FirstSlide:
                    view.First();
                    return (true, "첫 슬라이드");
                case SlideAction.LastSlide:
                    view.Last();
                    return (true, "마지막 슬라이드");
                case SlideAction.BlackScreen:
                    int state = (int)view.State;
                    view.State = state == PpSlideShowBlackScreen
                        ? PpSlideShowRunning
                        : PpSlideShowBlackScreen;
                    return (true, state == PpSlideShowBlackScreen ? "블랙스크린 해제" : "블랙스크린");
                default:
                    return (false, "지원하지 않는 동작");
            }
        }
        catch (Exception ex)
        {
            return (false, $"PowerPoint 제어 실패: {ex.Message}");
        }
    }
}
