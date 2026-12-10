using System.Windows;
using System.Windows.Controls;

namespace Slick.Windows;

/// <summary>
/// 짧은 확인·알림 창(설치 알림, 지우기 확인). 다른 창과 같은 테두리·제목 줄·단추 모양을 써요.
/// </summary>
internal sealed class PromptWindow : Window
{
    private readonly TextBlock _message;
    private readonly TextBlock _detail;
    private readonly Button _primary;
    private readonly Button _secondary;

    /// <summary>주 단추를 눌렀을 때. 비어 있으면 DialogResult = true로 닫아요(ShowDialog일 때).</summary>
    public Func<PromptWindow, Task>? PrimaryAction { get; set; }

    public PromptWindow(string message, string? detail, string primaryText, string secondaryText, bool danger)
    {
        var app = System.Windows.Application.Current;
        Style = (Style)app.FindResource("FramedWindow");
        Title = "Slick";
        Width = 380;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;

        var titleBar = new WindowTitleBar { Caption = "Slick", ShowMinimize = false };
        DockPanel.SetDock(titleBar, Dock.Top);

        _message = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 15, FontWeight = FontWeights.SemiBold };
        _detail = new TextBlock { Text = detail ?? "", Style = (Style)app.FindResource("Hint") };
        _detail.SetResourceReference(MarginProperty, "GapAbove");
        _detail.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;

        _secondary = new Button { Content = secondaryText, MinWidth = 96, IsCancel = true };
        _secondary.Click += (_, _) => Close();
        _primary = new Button { Content = primaryText, MinWidth = 96, IsDefault = !danger };
        _primary.SetResourceReference(MarginProperty, "GapLeft");
        _primary.Style = (Style)app.FindResource("PrimaryButton");
        if (danger)
        {
            // 지우기는 위험한 동작이라 빨간 단추로 보여 주고 Enter로 바로 눌리지 않게 해요.
            _primary.SetResourceReference(BackgroundProperty, "Danger");
            _primary.SetResourceReference(BorderBrushProperty, "Danger");
            _primary.SetResourceReference(ForegroundProperty, "OnBrand");
        }
        _primary.Click += async (_, _) =>
        {
            if (PrimaryAction is null)
            {
                DialogResult = true;
                return;
            }
            await PrimaryAction(this);
        };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Margin = new Thickness(0, 18, 0, 0);
        buttons.Children.Add(_secondary);
        buttons.Children.Add(_primary);

        var body = new StackPanel();
        body.SetResourceReference(MarginProperty, "PanelPadding");
        body.Children.Add(_message);
        body.Children.Add(_detail);
        body.Children.Add(buttons);

        var layout = new DockPanel();
        layout.Children.Add(titleBar);
        layout.Children.Add(body);

        Content = new Border { Style = (Style)app.FindResource("WindowFrame"), Child = layout };
        Loaded += (_, _) => (danger ? _secondary : _primary).Focus();
    }

    public void SetMessage(string message, string? detail = null)
    {
        _message.Text = message;
        _detail.Text = detail ?? "";
        _detail.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;
    }

    public void SetBusy(bool busy)
    {
        _primary.IsEnabled = !busy;
        _secondary.IsEnabled = !busy;
    }

    /// <summary>할 일을 마쳤으면 주 단추를 감추고 닫기 단추만 남겨요.</summary>
    public void Finish(string closeText)
    {
        _primary.Visibility = Visibility.Collapsed;
        _secondary.Content = closeText;
        _secondary.IsEnabled = true;
        _secondary.Focus();
    }

    /// <summary>«Slick과 설정을 모두 지울까요?» 확인. 지우기를 누르면 true.</summary>
    public static bool ConfirmUninstall(Window? owner)
    {
        var prompt = new PromptWindow("Slick과 설정을 모두 지울까요?", "프로그램, 설정, 웹 슬라이드 로그인 정보까지 지워요.",
            "지우기", "취소", danger: true);
        if (owner is { IsVisible: true })
        {
            prompt.Owner = owner;
            prompt.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        return prompt.ShowDialog() == true;
    }
}
