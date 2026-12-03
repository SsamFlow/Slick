namespace Slick.Models;

public enum TargetMode
{
    PowerPoint,
    WebSlide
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
