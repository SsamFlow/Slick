using System.Windows;
using System.Windows.Controls;
using Slick.Models;
using Slick.Services;

namespace Slick.Windows;

public partial class TrayMenuPreview : UserControl
{
    public TrayMenuPreview() : this(TargetMode.PowerPoint) { }

    internal TrayMenuPreview(TargetMode mode)
    {
        InitializeComponent();
        TitleText.Text = TrayIconService.StatusTitle(TrayVisualState.Active);
        SummaryText.Text = TrayIconService.StatusSummary(mode, 1);
        PauseText.Text = TrayIconService.PauseLabel;
        HotkeyText.Text = TrayIconService.HotkeyLabel;
        PowerPointText.Text = TrayIconService.PowerPointLabel;
        PowerPointCheck.Visibility = mode == TargetMode.PowerPoint ? Visibility.Visible : Visibility.Hidden;
        OtherAppCheck.Visibility = mode == TargetMode.OtherApp ? Visibility.Visible : Visibility.Hidden;
        OtherAppText.Text = TrayIconService.OtherAppLabel;
        MonitorMenuText.Text = TrayIconService.MonitorMenuLabel;
        MonitorSummaryText.Text = "모니터 2";
        RemoteText.Text = TrayIconService.RemoteLabel;
        RemoteStatusText.Text = SsamFlowRelayService.ConnectionLabel(enabled: true, paired: true,
            state: RelayConnectionState.Connected, count: 1);
        SettingsText.Text = TrayIconService.SettingsLabel;
        CheckUpdateText.Text = TrayIconService.CheckUpdateLabel;
        InstallUpdateText.Text = TrayIconService.InstallUpdateLabel(new Version(1, 2, 0));
        ExitText.Text = TrayIconService.ExitLabel;
    }
}
