namespace Slick.Models;

public enum TargetMode
{
    PowerPoint,
    WebSlide,
    /// <summary>발표 모니터에 띄운 다른 프로그램 창(PDF, 브라우저 발표 화면 등)에 키를 보내요.</summary>
    OtherApp
}

/// <summary>다른 프로그램에 키를 보내는 방식.</summary>
public enum OtherAppSendMethod
{
    /// <summary>포커스를 옮기지 않고 창에 키 메시지를 보내요.</summary>
    Quiet,
    /// <summary>잠깐 그 창을 앞으로 가져와 진짜 키 입력을 보내고 원래 창으로 돌아와요.</summary>
    Sure
}

public enum SlideAction
{
    None,
    Next,
    Prev,
    BlackScreen,
    FirstSlide,
    LastSlide,
    ToggleActive
}

public sealed record InputLogEntry(DateTime Timestamp, string Source, string Detail, bool Executed);
