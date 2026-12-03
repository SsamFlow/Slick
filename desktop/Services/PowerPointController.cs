using Slick.Models;
using Slick.Native;

namespace Slick.Services;

public sealed record PowerPointStatus(bool HasSlideShow, int CurrentSlide, int TotalSlides, bool IsBlackScreen);

public sealed class PowerPointController
{
    private const int PpSlideShowRunning = 1;
    private const int PpSlideShowBlackScreen = 3;

    public PowerPointStatus GetStatus()
    {
        try
        {
            dynamic? app = NativeMethods.TryGetActiveObject("PowerPoint.Application");
            if (app is null)
                return new PowerPointStatus(false, 0, 0, false);

            dynamic windows = app.SlideShowWindows;
            if ((int)windows.Count < 1)
                return new PowerPointStatus(false, 0, 0, false);

            dynamic showWindow = windows[1];
            dynamic view = showWindow.View;
            int current = (int)view.CurrentShowPosition;
            int total = (int)showWindow.Presentation.Slides.Count;
            int state = (int)view.State;
            return new PowerPointStatus(true, current, total, state == PpSlideShowBlackScreen);
        }
        catch
        {
            return new PowerPointStatus(false, 0, 0, false);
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
