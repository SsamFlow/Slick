using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Documents;
using System.Windows.Threading;
using Microsoft.Win32;
using Slick.Models;
using Slick.Native;
using Slick.Services;

namespace Slick.Windows;

public partial class SettingsWindow : Window
{
    private sealed record ActionChoice(SlideAction Action, string ActionLabel);
    private sealed record KeyRow(int Vk, SlideAction Action)
    {
        public string KeyName => NativeMethods.FormatVirtualKey(Vk);
        public string ActionLabel => FormatActionLabel(Action);
        public string RemoveLabel => $"{KeyName} 키 삭제";
    }

    private readonly SlideCoordinator? _coordinator;
    private readonly AppSettings? _previewSettings;
    private readonly DispatcherTimer _inputTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromMilliseconds(1800) };
    private readonly HashSet<TextBox> _pendingText = new();
    private readonly List<(RadioButton Button, TextBlock Status, MonitorInfo Monitor)> _monitorButtons = new();
    private IReadOnlyList<MonitorInfo> _monitors = [];
    private bool _ready;
    private bool _listening;
    private bool _uninstalling;
    private int? _pendingKey;
    private string? _pendingDevice;
    private int _captureVersion;

    private AppSettings Settings => _coordinator?.Settings ?? _previewSettings!;

    public SettingsWindow(SlideCoordinator coordinator) : this(coordinator, null) { }

    internal SettingsWindow(AppSettings previewSettings) : this(null, previewSettings) { }

    private SettingsWindow(SlideCoordinator? coordinator, AppSettings? previewSettings)
    {
        _coordinator = coordinator;
        _previewSettings = previewSettings;
        InitializeComponent();

        CurrentVersionText.Text = $"현재 버전 · {UpdateService.CurrentVersion}";
        // 렌더 모드(_coordinator 없음)는 설치본 화면을 그려요.
        if (coordinator is not null && InstallPaths.IsPortable)
            ShowPortableLayout();
        ActionChoices.ItemsSource = Enum.GetValues<SlideAction>()
            .Where(action => action != SlideAction.None)
            .Select(action => new ActionChoice(action, FormatActionLabel(action)));

        WebUrlBox.Text = Settings.WebSlideUrl;
        DebounceBox.Text = Settings.DebounceMs.ToString();
        RelayUrlBox.Text = Settings.RelayUrl;
        RemoteWebUrlBox.Text = Settings.RemoteWebBaseUrl;
        _inputTimer.Tick += (_, _) => CommitTextEdits();
        _noticeTimer.Tick += (_, _) =>
        {
            _noticeTimer.Stop();
            SaveNotice.Visibility = Visibility.Collapsed;
        };

        PopulateMonitors();
        RefreshStatus();
        RefreshUpdateStatus();
        RefreshKeyRows();
        _ready = true;
        DisplayNav.IsChecked = true;

        if (_coordinator is not null)
        {
            _coordinator.StateUpdated += RefreshStatus;
            _coordinator.RelayStateUpdated += RefreshStatus;
            _coordinator.Updates.Changed += RefreshUpdateStatus;
            _coordinator.Updates.DownloadProgress += OnDownloadProgress;
            _coordinator.InputService.CaptureCompleted += OnKeyCaptured;
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            PreviewKeyDown += OnPreviewKeyDown;
            // 지우는 중에는 고치던 글을 저장하지 않고 바로 닫아요(지운 설정 폴더를 다시 만들지 않게).
            Closing += (_, e) => e.Cancel = !_uninstalling && !CommitTextEdits();
            Closed += (_, _) =>
            {
                _ready = false;
                CancelKeyEntry();
                _inputTimer.Stop();
                _noticeTimer.Stop();
                _coordinator.StateUpdated -= RefreshStatus;
                _coordinator.RelayStateUpdated -= RefreshStatus;
                _coordinator.Updates.Changed -= RefreshUpdateStatus;
                _coordinator.Updates.DownloadProgress -= OnDownloadProgress;
                _coordinator.InputService.CaptureCompleted -= OnKeyCaptured;
                SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            };
        }
    }

    /// <summary>
    /// 포터블: «포터블로 실행 중» 표시, «Windows 시작 시 실행» 숨김(레지스트리를 쓰지 않아요),
    /// «Slick 지우기» 대신 폴더 지우기 안내와 [폴더 열기].
    /// </summary>
    private void ShowPortableLayout()
    {
        PortableText.Text = InstallPaths.PortableDataFallback
            ? "포터블로 실행 중 · 이 폴더에 쓸 수 없어 설정을 임시 폴더에 저장해요"
            : "포터블로 실행 중 · 설정은 이 폴더의 Slick-data에 저장돼요";
        PortableText.Visibility = Visibility.Visible;
        StartupCard.Visibility = Visibility.Collapsed;
        UninstallHint.Text = "Slick을 끝낸 뒤 이 폴더를 지우면 깨끗이 지워져요";
        UninstallButton.Content = "폴더 열기";
        UninstallButton.ClearValue(ForegroundProperty);
        System.Windows.Automation.AutomationProperties.SetName(UninstallButton, "폴더 열기");
    }

    internal void SetPreviewPage(int page, bool listening, bool saved, Version? updateVersion)
    {
        RadioButton[] pages = [DisplayNav, KeysNav, RemoteNav, GeneralNav];
        pages[page].IsChecked = true;
        if (listening)
            ListeningPanel.Visibility = Visibility.Visible;
        if (saved)
            ShowNotice("✓ 자동 저장됨", success: true);
        if (updateVersion is not null)
            RenderUpdateStatus(UpdateState.Available, updateVersion, new DateTimeOffset(2026, 12, 4, 14, 30, 0, TimeSpan.FromHours(9)),
                null, null, canCheck: true, canInstall: true);
    }

    internal void ShowUpdates()
    {
        GeneralNav.IsChecked = true;
        PageScroll.ScrollToTop();
    }

    private void OnDownloadProgress(int? percent) => RefreshUpdateStatus();

    private void RefreshUpdateStatus()
    {
        var updates = _coordinator?.Updates;
        RenderUpdateStatus(updates?.State ?? UpdateState.Idle, updates?.AvailableVersion, updates?.LastChecked,
            updates?.DownloadPercent, updates?.ErrorDetail, updates?.CanCheck == true, updates?.CanInstall == true);
    }

    private void RenderUpdateStatus(UpdateState state, Version? available, DateTimeOffset? lastChecked, int? percent,
        string? detail, bool canCheck, bool canInstall)
    {
        UpdateStatusText.Text = state switch
        {
            UpdateState.Checking => "확인하는 중이에요",
            UpdateState.Current => "최신 버전이에요",
            UpdateState.Available => $"{available} 새 버전이 있어요",
            UpdateState.Downloading => percent is int value ? $"받는 중 {value}%" : "받는 중이에요",
            UpdateState.WaitingForPresentation => "발표가 끝나면 바꿀게요",
            UpdateState.Applying => "새 버전으로 바꾸는 중이에요",
            UpdateState.ManualInstall => $"{available} 버전을 받았어요",
            UpdateState.Error => "확인하지 못했어요",
            _ => "아직 확인하지 않았어요"
        };
        UpdateStatusText.SetResourceReference(TextBlock.ForegroundProperty, state == UpdateState.Error ? "Danger" : "Ink");
        LastUpdateCheckText.Text = lastChecked is { } time ? $"마지막 확인 · {time:yyyy.MM.dd HH:mm}" : "마지막 확인 · —";
        UpdateDetailText.Text = detail ?? (state != UpdateState.ManualInstall ? ""
            : _coordinator is not null && InstallPaths.IsPortable
                ? "이 폴더에 쓸 수 없어요. 내려받은 압축 파일을 풀어 Slick 폴더를 직접 바꿀 수 있어요."
                : "설치 폴더에 쓸 수 없어요. 내려받은 파일의 위치를 열어 직접 바꿀 수 있어요.");
        UpdateDetailText.Visibility = UpdateDetailText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        string suffix = available is not null ? " · 새 버전 있음" : state == UpdateState.Current ? " · 최신 버전" : "";
        VersionText.Text = $"v{UpdateService.CurrentVersion}{suffix}";
        CheckUpdateButton.IsEnabled = canCheck;
        InstallUpdateButton.Visibility = available is not null && state != UpdateState.ManualInstall
            ? Visibility.Visible : Visibility.Collapsed;
        InstallUpdateButton.IsEnabled = canInstall;
        OpenDownloadButton.Visibility = state == UpdateState.ManualInstall ? Visibility.Visible : Visibility.Collapsed;
        ReleaseNotesButton.Visibility = available is not null ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnCheckUpdate(object sender, RoutedEventArgs e)
    {
        if (_coordinator is not null)
            await _coordinator.Updates.CheckAsync(manual: true);
    }

    private async void OnInstallUpdate(object sender, RoutedEventArgs e)
    {
        if (_coordinator is not null)
            await _coordinator.Updates.InstallAsync();
    }

    private void OnOpenDownload(object sender, RoutedEventArgs e) => _coordinator?.Updates.ShowDownloadedFile();
    private void OnReleaseNotes(object sender, RoutedEventArgs e) => _coordinator?.Updates.OpenReleaseNotes();

    private void OnPageChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        if (sender != KeysNav)
            CancelKeyEntry();
        DisplayPage.Visibility = sender == DisplayNav ? Visibility.Visible : Visibility.Collapsed;
        KeysPage.Visibility = sender == KeysNav ? Visibility.Visible : Visibility.Collapsed;
        RemotePage.Visibility = sender == RemoteNav ? Visibility.Visible : Visibility.Collapsed;
        GeneralPage.Visibility = sender == GeneralNav ? Visibility.Visible : Visibility.Collapsed;
        PageScroll.ScrollToTop();
    }

    /// <summary>
    /// 모니터 실제 배치(Screen.Bounds)를 줄여 그려요. 번호는 MonitorService와 같아(AllScreens 순서 + 1)
    /// 트레이 메뉴·«화면 번호 보기»와 일치해요. 렌더 모드에서는 3대 예시를 그려요.
    /// </summary>
    private void PopulateMonitors()
    {
        _monitors = _coordinator is null ? MonitorService.Sample : MonitorService.GetMonitors();
        _monitorButtons.Clear();

        var map = new MonitorMapPanel();
        foreach (MonitorInfo monitor in _monitors)
        {
            var number = new TextBlock
            {
                Text = monitor.Number.ToString(), FontSize = 20, FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var name = new TextBlock
            {
                Text = monitor.Name, FontSize = 12.5, MaxWidth = 150, TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var resolution = new TextBlock { Text = monitor.Resolution, FontSize = 11, FontWeight = FontWeights.Normal,
                HorizontalAlignment = HorizontalAlignment.Center };
            resolution.SetResourceReference(TextBlock.ForegroundProperty, "Ink3");
            var status = new TextBlock { FontSize = 11.5, HorizontalAlignment = HorizontalAlignment.Center };
            var face = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            face.Children.Add(number);
            face.Children.Add(name);
            face.Children.Add(resolution);
            face.Children.Add(status);

            string detail = $"모니터 {monitor.Number} · {monitor.Name} · {monitor.Resolution}";
            if (monitor.Primary) detail += " · 주 모니터";
            var choice = new RadioButton
            {
                GroupName = "Monitors",
                // 작은 그림에서는 글자를 줄여 넣고, 전체 정보는 도움말과 화면 읽기 이름으로 알려요.
                Content = new Viewbox
                {
                    Child = face,
                    Stretch = System.Windows.Media.Stretch.Uniform,
                    StretchDirection = StretchDirection.DownOnly
                },
                ToolTip = detail,
                MinHeight = 0,
                Padding = new Thickness(6, 4, 6, 4),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            choice.SetResourceReference(StyleProperty, "SelectedChoice");
            System.Windows.Automation.AutomationProperties.SetName(choice, detail);
            choice.Click += (_, _) =>
            {
                var target = MonitorService.Resolve(Settings, _monitors);
                if (target.Missing || target.Monitor?.DeviceName != monitor.DeviceName || Settings.TargetMonitor is null)
                    RunChange(() => _coordinator?.SetTargetMonitor(monitor));
                else
                    RefreshStatus();
            };
            map.Add(choice, monitor.Bounds);
            _monitorButtons.Add((choice, status, monitor));
        }
        MonitorMapHost.Child = map;
    }

    private void OnIdentifyMonitors(object sender, RoutedEventArgs e) => _coordinator?.IdentifyMonitors();

    /// <summary>
    /// 모니터 실제 배치를 가용 너비에 맞춰 줄여 놓는 패널. 모니터끼리는 겹치지 않으니(가상 화면 좌표)
    /// 같은 비율로 줄이고 사이를 조금 띄우면 3·4대, 위아래 배치도 겹치지 않아요.
    /// </summary>
    private sealed class MonitorMapPanel : Panel
    {
        private const double MaxMapHeight = 140;
        private const double MinCardHeight = 48;
        private const double Gap = 6;
        private const double FallbackWidth = 500;
        private readonly List<System.Drawing.Rectangle> _bounds = new();
        private double _scale;
        private double _left, _top, _width, _height;

        public void Add(UIElement child, System.Drawing.Rectangle bounds)
        {
            Children.Add(child);
            _bounds.Add(bounds);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            if (_bounds.Count == 0) return new Size(0, 0);
            _left = _bounds.Min(b => b.Left);
            _top = _bounds.Min(b => b.Top);
            _width = Math.Max(1, _bounds.Max(b => b.Right) - _left);
            _height = Math.Max(1, _bounds.Max(b => b.Bottom) - _top);

            double available = double.IsInfinity(availableSize.Width) || availableSize.Width <= 0
                ? FallbackWidth : availableSize.Width;
            double fit = available / _width;
            double scale = Math.Min(fit, MaxMapHeight / _height);
            double smallest = Math.Max(1, _bounds.Min(b => b.Height));
            if (smallest * scale < MinCardHeight)
                scale = Math.Min(fit, MinCardHeight / smallest); // 너비를 넘지 않는 선에서만 키워요.
            _scale = scale;

            for (int i = 0; i < InternalChildren.Count && i < _bounds.Count; i++)
                InternalChildren[i].Measure(CardSize(_bounds[i]));
            return new Size(_width * _scale, _height * _scale);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double offset = Math.Max(0, (finalSize.Width - _width * _scale) / 2);
            for (int i = 0; i < InternalChildren.Count && i < _bounds.Count; i++)
            {
                var b = _bounds[i];
                var size = CardSize(b);
                InternalChildren[i].Arrange(new Rect(
                    offset + (b.Left - _left) * _scale + Gap / 2,
                    (b.Top - _top) * _scale + Gap / 2,
                    size.Width, size.Height));
            }
            return finalSize;
        }

        private Size CardSize(System.Drawing.Rectangle b) =>
            new(Math.Max(0, b.Width * _scale - Gap), Math.Max(0, b.Height * _scale - Gap));
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (!_ready) return;
            PopulateMonitors();
            RefreshStatus();
        });
    }

    private void RefreshStatus()
    {
        AppSettings settings = Settings;
        var relay = _coordinator?.RelayService;
        RelayConnectionState relayState = relay?.State ?? RelayConnectionState.Connected;
        int count = relay?.ConnectedRemotesCount ?? 1;
        TargetMode mode = settings.TargetMode;
        bool webMode = settings.UsesWebViewer;
        bool otherMode = mode == TargetMode.OtherApp;
        MonitorTarget target = MonitorService.Resolve(settings, _monitors);
        MonitorInfo? current = target.Monitor;
        string monitorText = current is null ? "모니터를 찾지 못했어요"
            : target.Missing ? $"발표 모니터 연결 안 됨 · 지금은 모니터 {current.Number}"
            : $"모니터 {current.Number}";

        ActiveSwitch.IsChecked = settings.IsActive;
        ActiveText.Text = settings.IsActive ? "켜져 있어요" : "일시정지했어요";
        ActiveHalo.Visibility = settings.IsActive ? Visibility.Visible : Visibility.Collapsed;
        ActiveDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, settings.IsActive ? "StatusDot" : "Ink3");
        // 다른 프로그램 모드에서 잡힌 창. 렌더 모드에서는 창을 찾지 않고 예시 이름을 써요.
        string? otherTarget = _coordinator is null ? "Edge · 수업 자료.pdf" : _coordinator.OtherAppTargetLabel;
        string otherMissing = _coordinator?.OtherAppMissingText
            ?? (current is null ? "발표 모니터를 찾지 못했어요" : $"모니터 {current.Number}에 띄운 창이 없어요");
        string modeSummary = otherMode && otherTarget is not null
            ? $"{TrayIconService.OtherAppLabel}({otherTarget})"
            : TrayIconService.ModeLabel(mode);
        SummaryText.Text = $"{modeSummary} · {monitorText} · 휴대폰 {count}대 연결";
        PowerPointMode.IsChecked = mode == TargetMode.PowerPoint;
        OtherAppMode.IsChecked = otherMode;
        OpenByAddressSwitch.IsChecked = settings.OpenOtherAppByAddress;
        ExternalAppOptions.Visibility = webMode ? Visibility.Collapsed : Visibility.Visible;
        WebPanel.Visibility = webMode ? Visibility.Visible : Visibility.Collapsed;
        PowerPointPanel.Visibility = mode == TargetMode.PowerPoint ? Visibility.Visible : Visibility.Collapsed;
        OtherAppPanel.Visibility = otherMode ? Visibility.Visible : Visibility.Collapsed;
        OtherAppTargetText.Text = otherTarget ?? otherMissing;
        OtherAppTargetText.SetResourceReference(TextBlock.ForegroundProperty, otherTarget is null ? "Warn" : "Ink");
        OtherAppTargetHint.Text = otherTarget is null
            ? "발표 모니터에 PDF나 발표 화면을 띄우면 자동으로 잡아요"
            : "발표 모니터에서 맨 위에 있는 창에 PageDown·PageUp 키를 보내요";
        QuietSendMode.IsChecked = settings.OtherAppKeyMethod == OtherAppSendMethod.Quiet;
        SureSendMode.IsChecked = settings.OtherAppKeyMethod == OtherAppSendMethod.Sure;
        MovePowerPointSwitch.IsChecked = settings.MovePowerPointShow;
        CloseWebButton.IsEnabled = _coordinator?.IsWebWindowOpen == true;
        OpenWebButton.Content = CloseWebButton.IsEnabled ? "창에 적용" : "창 열기";
        foreach (var entry in _monitorButtons)
        {
            bool inUse = current is not null && entry.Monitor.DeviceName == current.DeviceName;
            bool selected = inUse && !target.Missing;
            entry.Button.IsChecked = selected;
            var parts = new List<string>();
            if (selected) parts.Add("발표 화면 ✓");
            else if (inUse) parts.Add("임시 발표 화면");
            if (entry.Monitor.Primary) parts.Add("주 모니터");
            entry.Status.Text = string.Join(" · ", parts);
            entry.Status.Visibility = parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (selected)
                entry.Status.ClearValue(TextBlock.ForegroundProperty); // 고른 카드의 브랜드 색을 그대로 써요.
            else
                entry.Status.SetResourceReference(TextBlock.ForegroundProperty, inUse ? "Warn" : "Ink3");
            entry.Status.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        }

        MissingMonitorCard.Visibility = target.Missing ? Visibility.Visible : Visibility.Collapsed;
        if (target.Missing)
        {
            MissingMonitorTitle.Text = $"{target.SavedName} · 연결 안 됨";
            MissingMonitorText.Text = current is null
                ? "다시 연결하면 이 모니터로 돌아가요."
                : $"다시 연결하면 이 모니터로 돌아가요. 그동안은 모니터 {current.Number}({current.Name})에 띄워요.";
        }

        FocusGuardSwitch.IsChecked = settings.FocusGuard;
        OsdSwitch.IsChecked = settings.ShowOsd;
        StartupSwitch.IsChecked = settings.StartWithWindows;
        AutoUpdateSwitch.IsChecked = settings.AutoUpdate;
        RelaySwitch.IsChecked = settings.RelayEnabled;
        CopyRemoteLinkButton.IsEnabled = settings.RelayEnabled;
        WebInteractionSwitch.IsChecked = settings.WebInteractionAllowed;
        QrRemoteWindow.SetConnectionStatus(RelayPill, RelayDetailText, relayState, count,
            settings.RelayEnabled, settings.RemotePaired);
        RelayPill.ToolTip = relay?.LastError;
        RoomCodeText.Text = $"방 코드 · {settings.RoomCode}";
    }

    private void OnToggleActive(object sender, RoutedEventArgs e)
    {
        if (_coordinator is not null)
            RunChange(_coordinator.ToggleActive);
    }

    private void OnModeChanged(object sender, RoutedEventArgs e)
    {
        TargetMode mode = sender == PowerPointMode ? TargetMode.PowerPoint
            : TargetMode.OtherApp;
        if (Settings.TargetMode != mode)
            SaveChange(settings => settings.TargetMode = mode);
    }

    private void OnSendMethodChanged(object sender, RoutedEventArgs e)
    {
        OtherAppSendMethod method = sender == SureSendMode ? OtherAppSendMethod.Sure : OtherAppSendMethod.Quiet;
        if (Settings.OtherAppKeyMethod != method)
            SaveChange(settings => settings.OtherAppKeyMethod = method);
    }

    private void OnToggleSetting(object sender, RoutedEventArgs e)
    {
        var toggle = (CheckBox)sender;
        bool enabled = toggle.IsChecked == true;

        SaveChange(settings =>
        {
            if (toggle == FocusGuardSwitch) settings.FocusGuard = enabled;
            else if (toggle == OsdSwitch) settings.ShowOsd = enabled;
            else if (toggle == StartupSwitch) settings.StartWithWindows = enabled;
            else if (toggle == AutoUpdateSwitch) settings.AutoUpdate = enabled;
            else if (toggle == RelaySwitch) settings.RelayEnabled = enabled;
            else if (toggle == OpenByAddressSwitch) settings.OpenOtherAppByAddress = enabled;
            else if (toggle == WebInteractionSwitch) settings.WebInteractionAllowed = enabled;
            else if (toggle == MovePowerPointSwitch) settings.MovePowerPointShow = enabled;
        });
    }

    private void OnOpenWeb(object sender, RoutedEventArgs e)
    {
        if (CommitTextEdits() && !HasInputError(WebUrlBox))
            _coordinator?.OpenOrUpdateWebSlideWindow();
    }

    private void OnCloseWeb(object sender, RoutedEventArgs e)
    {
        if (_coordinator?.IsWebWindowOpen == true)
            _coordinator.ToggleWebSlideWindow();
    }

    private void OnOpenQr(object sender, RoutedEventArgs e) => _coordinator?.ShowQrWindow();

    private void OnCopyRemoteLink(object sender, RoutedEventArgs e)
    {
        if (_coordinator is null || !Settings.RelayEnabled) return;
        if (!Settings.RemotePaired && !RunChange(_coordinator.PairRemote)) return;

        try
        {
            Clipboard.SetText(_coordinator.GetMobileRemoteUrl());
            ShowNotice("링크를 복사했어요.", success: true);
        }
        catch (ExternalException)
        {
            ShowNotice("링크를 복사하지 못했어요. 다시 시도해 주세요.", success: false);
        }
    }

    private void OnUninstall(object sender, RoutedEventArgs e)
    {
        if (_coordinator is null || System.Windows.Application.Current is not App app) return;
        if (InstallPaths.IsPortable)
        {
            if (!InstallService.OpenPortableFolder())
                ShowNotice("폴더를 열지 못했어요", success: false);
            return;
        }
        CancelKeyEntry();
        if (app.RequestUninstall(this))
        {
            _uninstalling = true;
            _inputTimer.Stop();
            _pendingText.Clear();
        }
    }

    private void OnRegenerateQr(object sender, RoutedEventArgs e)
    {
        if (_coordinator is not null)
            RunChange(_coordinator.RegenerateRoomCode);
    }

    private void OnOpenLog(object sender, RoutedEventArgs e)
    {
        if (_coordinator is null) return;
        var log = new ActivityLogWindow(_coordinator.Logs) { Owner = this };
        log.ShowDialog();
    }

    private void OnTextEdited(object sender, TextChangedEventArgs e)
    {
        if (!_ready || _coordinator is null) return;
        var box = (TextBox)sender;
        _pendingText.Add(box);
        SetInputError(box, null);
        _inputTimer.Stop();
        _inputTimer.Start();
    }

    private void OnTextCommitted(object sender, KeyboardFocusChangedEventArgs e) => CommitTextEdits();

    private void OnTextKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CommitTextEdits();
        e.Handled = true;
    }

    private bool CommitTextEdits()
    {
        _inputTimer.Stop();
        if (!_ready || _pendingText.Count == 0) return true;

        var changes = new List<Action<AppSettings>>();
        foreach (TextBox box in _pendingText)
        {
            string value = box.Text.Trim();
            if (box == DebounceBox)
            {
                if (!int.TryParse(value, out int delay) || delay is < 0 or > 3000)
                    SetInputError(box, "0~3000 사이의 숫자를 입력해 주세요.");
                else if (delay != Settings.DebounceMs)
                    changes.Add(settings => settings.DebounceMs = delay);
            }
            else if (box == WebUrlBox)
            {
                if (value.Length > 0 && !WebSlideWindow.IsUsableSlideUrl(value))
                    SetInputError(box, "발표 주소를 확인해 주세요.");
                else if (value != Settings.WebSlideUrl)
                    changes.Add(settings => settings.WebSlideUrl = value);
            }
            else if (!IsWebAddress(value))
            {
                SetInputError(box, "http:// 또는 https://로 시작하는 주소를 입력해 주세요.");
            }
            else if (box == RelayUrlBox && value != Settings.RelayUrl)
                changes.Add(settings => settings.RelayUrl = value);
            else if (box == RemoteWebUrlBox && value != Settings.RemoteWebBaseUrl)
                changes.Add(settings => settings.RemoteWebBaseUrl = value);
        }

        if (changes.Count > 0 && !SaveChange(settings =>
            {
                foreach (var change in changes) change(settings);
            }))
        {
            return false;
        }

        _pendingText.Clear();
        return true;
    }

    private static bool IsWebAddress(string text) => Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) &&
        (uri.Scheme is "http" or "https") && !string.IsNullOrEmpty(uri.Host);

    private static bool HasInputError(TextBox box) => box.ToolTip is not null;

    private void SetInputError(TextBox box, string? message)
    {
        string? previous = box.ToolTip as string;
        box.ToolTip = message;
        System.Windows.Automation.AutomationProperties.SetHelpText(box, message ?? "");
        if (message is null)
        {
            box.ClearValue(BorderBrushProperty);
            if (previous is not null && SaveNoticeText.Text == previous)
                SaveNotice.Visibility = Visibility.Collapsed;
        }
        else
        {
            box.SetResourceReference(BorderBrushProperty, "Danger");
            ShowNotice(message, success: false, temporary: false);
        }
    }

    private void RefreshKeyRows()
    {
        KeyRows.ItemsSource = Settings.KeyMappings.Select(pair => new KeyRow(pair.Key, pair.Value)).ToArray();
        var missing = AppSettings.CreateDefaultMappings()
            .Where(pair => !Settings.KeyMappings.ContainsKey(pair.Key))
            .Select(pair => new KeyRow(pair.Key, pair.Value)).ToArray();
        PresetChoices.ItemsSource = missing;
        PresetPanel.Visibility = missing.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnAddKey(object sender, RoutedEventArgs e)
    {
        if (_coordinator is null) return;
        CancelKeyEntry();
        _listening = true;
        ListeningPanel.Visibility = Visibility.Visible;
        _coordinator.InputService.BeginCapture();
    }

    private void OnKeyCaptured(string? device, int vk)
    {
        int version = _captureVersion;
        Dispatcher.InvokeAsync(() =>
        {
            if (!_listening || version != _captureVersion) return;
            CancelKeyEntry();
            if (vk is 0 or 0x1B) return;

            _pendingKey = vk;
            _pendingDevice = device;
            ActionPrompt.Text = $"{NativeMethods.FormatVirtualKey(vk)} 키의 동작을 골라 주세요.";
            ActionPicker.Visibility = Visibility.Visible;
            ActionChoices.UpdateLayout();
            if (ActionChoices.ItemContainerGenerator.ContainerFromIndex(0) is FrameworkElement item)
                item.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            ActionPicker.BringIntoView();
        });
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && (_listening || _pendingKey.HasValue))
        {
            CancelKeyEntry();
            AddKeyButton.Focus();
            e.Handled = true;
        }
        else if (_listening)
        {
            e.Handled = true;
        }
    }

    private void CancelKeyEntry()
    {
        _captureVersion++;
        if (_listening)
            _coordinator?.InputService.CancelCapture();
        _listening = false;
        _pendingKey = null;
        _pendingDevice = null;
        ListeningPanel.Visibility = Visibility.Collapsed;
        ActionPicker.Visibility = Visibility.Collapsed;
    }

    private void OnPickAction(object sender, RoutedEventArgs e)
    {
        if (_pendingKey is int vk && ((Button)sender).Tag is SlideAction action && UpdateKey(vk, action, _pendingDevice))
        {
            CancelKeyEntry();
            AddKeyButton.Focus();
        }
    }

    private void OnAddPreset(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is KeyRow row && UpdateKey(row.Vk, row.Action))
            AddKeyButton.Focus();
    }

    private void OnRemoveKey(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is int vk && UpdateKey(vk, null))
            AddKeyButton.Focus();
    }

    private bool UpdateKey(int vk, SlideAction? action, string? device = null)
    {
        if (!SaveChange(settings =>
            {
                var mappings = new Dictionary<int, SlideAction>(settings.KeyMappings);
                if (action.HasValue) mappings[vk] = action.Value;
                else mappings.Remove(vk);
                settings.KeyMappings = mappings;

                if (!string.IsNullOrWhiteSpace(device))
                {
                    settings.BoundDeviceName = device;
                    settings.BoundDeviceLabel = NativeMethods.FormatDeviceLabel(device);
                }
            }))
        {
            return false;
        }

        RefreshKeyRows();
        return true;
    }

    internal static string FormatActionLabel(SlideAction action) => action switch
    {
        SlideAction.Next => "다음 슬라이드",
        SlideAction.Prev => "이전 슬라이드",
        SlideAction.BlackScreen => "화면 가리기",
        SlideAction.FirstSlide => "처음 슬라이드",
        SlideAction.LastSlide => "마지막 슬라이드",
        SlideAction.ToggleActive => "켜기·일시정지",
        _ => "없음"
    };

    private bool SaveChange(Action<AppSettings> change) =>
        _coordinator is not null && RunChange(() => _coordinator.UpdateSettings(change));

    private bool RunChange(Action change)
    {
        try
        {
            change();
            ShowNotice("✓ 자동 저장됨", success: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            RefreshStatus();
            ShowNotice("설정을 저장하지 못했어요. 다시 시도해 주세요.", success: false, temporary: false);
            return false;
        }
    }

    private void ShowNotice(string text, bool success, bool temporary = true)
    {
        _noticeTimer.Stop();
        SaveNoticeText.Text = text;
        SaveNotice.SetResourceReference(TextElement.ForegroundProperty, success ? "Ok" : "Danger");
        SaveNotice.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, success ? "OkSoft" : "Surface2");
        SaveNotice.Visibility = Visibility.Visible;
        if (temporary) _noticeTimer.Start();
    }
}
