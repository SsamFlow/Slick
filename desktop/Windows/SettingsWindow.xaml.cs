using System.Collections.Specialized;
using System.Windows;
using Slick.Models;
using Slick.Native;
using Slick.Services;

namespace Slick.Windows;

public partial class SettingsWindow : Window
{
    private sealed record MonitorOption(int Index, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record KeyMapRow(int Vk, string KeyName, SlideAction Action, string ActionLabel);

    private sealed record ActionOption(SlideAction Action, string Label)
    {
        public override string ToString() => Label;
    }

    private readonly SlideCoordinator _coordinator;
    private Dictionary<int, SlideAction> _workingMappings = new();
    private bool _loading;

    public SettingsWindow(SlideCoordinator coordinator)
    {
        InitializeComponent();
        _coordinator = coordinator;

        CaptureActionCombo.ItemsSource = new[]
        {
            new ActionOption(SlideAction.Next, "다음 슬라이드"),
            new ActionOption(SlideAction.Prev, "이전 슬라이드"),
            new ActionOption(SlideAction.BlackScreen, "블랙스크린"),
            new ActionOption(SlideAction.FirstSlide, "처음 슬라이드"),
            new ActionOption(SlideAction.LastSlide, "마지막 슬라이드"),
            new ActionOption(SlideAction.ToggleActive, "활성 토글")
        };
        CaptureActionCombo.SelectedIndex = 0;

        _coordinator.StateUpdated += OnCoordinatorUpdated;
        _coordinator.RelayStateUpdated += OnCoordinatorUpdated;
        _coordinator.Logs.CollectionChanged += OnLogsChanged;
        _coordinator.InputService.CaptureCompleted += OnKeyCaptured;

        Closed += (_, _) =>
        {
            _coordinator.InputService.CancelCapture();
            _coordinator.InputService.CaptureCompleted -= OnKeyCaptured;
            _coordinator.StateUpdated -= OnCoordinatorUpdated;
            _coordinator.RelayStateUpdated -= OnCoordinatorUpdated;
            _coordinator.Logs.CollectionChanged -= OnLogsChanged;
        };

        LoadFromSettings();
    }

    private void LoadFromSettings()
    {
        _loading = true;
        AppSettings s = _coordinator.Settings;

        ModePowerPointRadio.IsChecked = s.TargetMode == TargetMode.PowerPoint;
        ModeWebSlideRadio.IsChecked = s.TargetMode == TargetMode.WebSlide;

        PopulateMonitors();
        WebUrlBox.Text = s.WebSlideUrl;
        FocusGuardCheck.IsChecked = s.FocusGuard;
        OsdCheck.IsChecked = s.ShowOsd;
        StartupCheck.IsChecked = s.StartWithWindows;
        DebounceBox.Text = s.DebounceMs.ToString();

        _workingMappings = new Dictionary<int, SlideAction>(s.KeyMappings);
        SyncPresetCheckboxes();
        RefreshKeyGrid();

        RelayEnabledCheck.IsChecked = s.RelayEnabled;
        RelayUrlBox.Text = s.RelayUrl;
        RemoteWebUrlBox.Text = s.RemoteWebBaseUrl;

        _loading = false;
        RefreshStatusSummary();
        RefreshLogs();
    }

    private void PopulateMonitors()
    {
        var screens = System.Windows.Forms.Screen.AllScreens;
        var items = new List<MonitorOption>();
        for (int i = 0; i < screens.Length; i++)
        {
            var sc = screens[i];
            string primary = sc.Primary ? " [주 모니터]" : "";
            items.Add(new MonitorOption(i, $"모니터 {i + 1}: {sc.Bounds.Width}x{sc.Bounds.Height}{primary}"));
        }
        MonitorCombo.ItemsSource = items;
        int idx = Math.Clamp(_coordinator.Settings.TargetMonitorIndex, 0, Math.Max(0, items.Count - 1));
        if (items.Count > 0) MonitorCombo.SelectedIndex = idx;
    }

    private void SyncPresetCheckboxes()
    {
        PresetPageCheck.IsChecked = _workingMappings.ContainsKey(0x22) && _workingMappings.ContainsKey(0x21);
        PresetArrowCheck.IsChecked = _workingMappings.ContainsKey(0x27) && _workingMappings.ContainsKey(0x25);
        PresetBlackCheck.IsChecked = _workingMappings.ContainsKey(0x42) || _workingMappings.ContainsKey(0xBE);
        PresetF5Check.IsChecked = _workingMappings.ContainsKey(0x74);
    }

    private void ApplyPresetCheckboxesToMap()
    {
        TogglePresetKey(0x22, SlideAction.Next, PresetPageCheck.IsChecked == true);
        TogglePresetKey(0x21, SlideAction.Prev, PresetPageCheck.IsChecked == true);
        TogglePresetKey(0x27, SlideAction.Next, PresetArrowCheck.IsChecked == true);
        TogglePresetKey(0x25, SlideAction.Prev, PresetArrowCheck.IsChecked == true);
        TogglePresetKey(0x42, SlideAction.BlackScreen, PresetBlackCheck.IsChecked == true);
        TogglePresetKey(0xBE, SlideAction.BlackScreen, PresetBlackCheck.IsChecked == true);
        TogglePresetKey(0x74, SlideAction.FirstSlide, PresetF5Check.IsChecked == true);
    }

    private void TogglePresetKey(int vk, SlideAction action, bool enabled)
    {
        if (enabled) _workingMappings[vk] = action;
        else _workingMappings.Remove(vk);
    }

    private void RefreshKeyGrid()
    {
        KeyMapGrid.ItemsSource = _workingMappings
            .OrderBy(kv => kv.Key)
            .Select(kv => new KeyMapRow(
                kv.Key,
                NativeMethods.FormatVirtualKey(kv.Key),
                kv.Value,
                FormatActionLabel(kv.Value)))
            .ToList();
    }

    private static string FormatActionLabel(SlideAction action) => action switch
    {
        SlideAction.Next => "다음 슬라이드",
        SlideAction.Prev => "이전 슬라이드",
        SlideAction.BlackScreen => "블랙스크린",
        SlideAction.FirstSlide => "처음 슬라이드",
        SlideAction.LastSlide => "마지막 슬라이드",
        SlideAction.ToggleActive => "활성 토글",
        _ => "없음"
    };

    private void RefreshStatusSummary()
    {
        AppSettings s = _coordinator.Settings;
        string activeStr = s.IsActive ? "활성 중" : "일시정지";
        string modeStr = s.TargetMode == TargetMode.PowerPoint ? "PowerPoint" : "웹 슬라이드";
        SummaryText.Text = $"{activeStr} · {modeStr} · 모니터 {s.TargetMonitorIndex + 1}";
        ToggleActiveButton.Content = s.IsActive ? "일시정지" : "활성화";

        var relay = _coordinator.RelayService;
        RelayDetailText.Text = relay.State switch
        {
            RelayConnectionState.Connected => $"중계 서버 연결됨 · 모바일 {relay.ConnectedRemotesCount}대 접속",
            RelayConnectionState.Connecting => "중계 서버 연결 중...",
            RelayConnectionState.Reconnecting => $"재연결 시도 중 ({relay.LastError})",
            RelayConnectionState.FatalError => $"오류: {relay.LastError}",
            _ => "비활성화됨"
        };
        RoomCodeText.Text = $"방 코드: {s.RoomCode}";
    }

    private void RefreshLogs()
    {
        LogList.ItemsSource = _coordinator.Logs
            .Select(l => $"[{l.Timestamp:HH:mm:ss}] {l.Source} → {l.Detail}")
            .ToList();
    }

    private void OnCoordinatorUpdated() => Dispatcher.InvokeAsync(RefreshStatusSummary);
    private void OnLogsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Dispatcher.InvokeAsync(RefreshLogs);

    private void OnToggleActiveClick(object sender, RoutedEventArgs e) => _coordinator.ToggleActive();

    private void OnModeRadioChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _coordinator.Settings.TargetMode = ModeWebSlideRadio.IsChecked == true ? TargetMode.WebSlide : TargetMode.PowerPoint;
    }

    private void OnRefreshMonitorsClick(object sender, RoutedEventArgs e) => PopulateMonitors();

    private void OnOpenWebSlideClick(object sender, RoutedEventArgs e)
    {
        SaveFieldsToSettings();
        _coordinator.OpenOrUpdateWebSlideWindow(WebInteractionCheck.IsChecked == true);
    }

    private void OnCloseWebSlideClick(object sender, RoutedEventArgs e)
    {
        if (_coordinator.IsWebWindowOpen)
            _coordinator.ToggleWebSlideWindow();
    }

    private void OnWebInteractionChanged(object sender, RoutedEventArgs e)
    {
        _coordinator.SetWebInteractionAllowed(WebInteractionCheck.IsChecked == true);
    }

    private void OnCaptureKeyClick(object sender, RoutedEventArgs e)
    {
        CaptureKeyButton.Content = "아무 키나 누르세요...";
        _coordinator.InputService.BeginCapture();
    }

    private void OnKeyCaptured(string? deviceName, int vk)
    {
        Dispatcher.InvokeAsync(() =>
        {
            CaptureKeyButton.Content = "새 키 감지해서 추가";
            if (vk == 0) return;

            var chosen = CaptureActionCombo.SelectedItem as ActionOption;
            SlideAction action = chosen?.Action ?? SlideAction.Next;
            _workingMappings[vk] = action;
            if (!string.IsNullOrWhiteSpace(deviceName))
            {
                _coordinator.Settings.BoundDeviceName = deviceName;
                _coordinator.Settings.BoundDeviceLabel = NativeMethods.FormatDeviceLabel(deviceName);
            }
            SyncPresetCheckboxes();
            RefreshKeyGrid();
        });
    }

    private void OnDeleteKeyClick(object sender, RoutedEventArgs e)
    {
        if (KeyMapGrid.SelectedItem is KeyMapRow row)
        {
            _workingMappings.Remove(row.Vk);
            SyncPresetCheckboxes();
            RefreshKeyGrid();
        }
    }

    private void OnOpenQrClick(object sender, RoutedEventArgs e)
    {
        SaveFieldsToSettings();
        _coordinator.ApplySettingsAndSave();
        _coordinator.ShowQrWindow();
    }

    private void OnRegenerateRoomClick(object sender, RoutedEventArgs e)
    {
        _coordinator.RegenerateRoomCode();
        RefreshStatusSummary();
    }

    private void SaveFieldsToSettings()
    {
        AppSettings s = _coordinator.Settings;
        s.TargetMode = ModeWebSlideRadio.IsChecked == true ? TargetMode.WebSlide : TargetMode.PowerPoint;
        if (MonitorCombo.SelectedItem is MonitorOption opt)
            s.TargetMonitorIndex = opt.Index;

        s.WebSlideUrl = WebUrlBox.Text.Trim();
        s.FocusGuard = FocusGuardCheck.IsChecked == true;
        s.ShowOsd = OsdCheck.IsChecked == true;
        s.StartWithWindows = StartupCheck.IsChecked == true;
        if (int.TryParse(DebounceBox.Text.Trim(), out int ms) && ms >= 0 && ms <= 3000)
            s.DebounceMs = ms;

        ApplyPresetCheckboxesToMap();
        s.KeyMappings = new Dictionary<int, SlideAction>(_workingMappings);

        s.RelayEnabled = RelayEnabledCheck.IsChecked == true;
        s.RelayUrl = RelayUrlBox.Text.Trim();
        s.RemoteWebBaseUrl = RemoteWebUrlBox.Text.Trim();
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        SaveFieldsToSettings();
        _coordinator.ApplySettingsAndSave();
        RefreshKeyGrid();
        RefreshStatusSummary();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
