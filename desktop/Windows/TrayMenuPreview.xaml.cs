using System.Windows.Controls;
using Slick.Models;
using Slick.Services;

namespace Slick.Windows;

public partial class TrayMenuPreview : UserControl
{
    public TrayMenuPreview()
    {
        InitializeComponent();
        TitleText.Text = TrayIconService.StatusTitle(TrayVisualState.Active);
        SummaryText.Text = TrayIconService.StatusSummary(TargetMode.PowerPoint, 1);
        PauseText.Text = TrayIconService.PauseLabel;
        HotkeyText.Text = TrayIconService.HotkeyLabel;
        PowerPointText.Text = TrayIconService.PowerPointLabel;
        WebText.Text = TrayIconService.WebLabel;
        OtherAppText.Text = TrayIconService.OtherAppLabel;
        MonitorMenuText.Text = TrayIconService.MonitorMenuLabel;
        MonitorSummaryText.Text = "모니터 2";
        RemoteText.Text = TrayIconService.RemoteLabel;
        SettingsText.Text = TrayIconService.SettingsLabel;
        CheckUpdateText.Text = TrayIconService.CheckUpdateLabel;
        InstallUpdateText.Text = TrayIconService.InstallUpdateLabel(new Version(1, 2, 0));
        ExitText.Text = TrayIconService.ExitLabel;
    }
}
