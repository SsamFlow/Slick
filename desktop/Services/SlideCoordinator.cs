using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Slick.Models;
using Slick.Native;
using Slick.Windows;

namespace Slick.Services;

public sealed class SlideCoordinator : IDisposable
{
    private readonly SettingsService _settingsService;
    private readonly PresenterInputService _inputService;
    private readonly PowerPointController _pptController;
    private readonly SsamFlowRelayService _relayService;
    private readonly TrayIconService _trayService;
    private readonly OsdWindow _osdWindow;
    private readonly DispatcherTimer _statusPollTimer;
    private readonly Dispatcher _dispatcher;

    private readonly DispatcherTimer _displayChangeTimer;

    private WebSlideWindow? _webSlideWindow;
    private SettingsWindow? _settingsWindow;
    private QrRemoteWindow? _qrWindow;
    // 지금 쇼를 옮겨 둔 모니터. 같은 쇼에서 PowerPoint와 창 위치를 두고 다투지 않도록 한 번만 옮겨요.
    private string? _showPlacedOn;

    public AppSettings Settings => _settingsService.Current;
    public PresenterInputService InputService => _inputService;
    public SsamFlowRelayService RelayService => _relayService;
    public UpdateService Updates { get; }
    public ObservableCollection<InputLogEntry> Logs { get; } = new();

    public event Action? StateUpdated;
    public event Action? RelayStateUpdated;

    public SlideCoordinator()
    {
        _dispatcher = System.Windows.Application.Current.Dispatcher;
        _settingsService = new SettingsService();
        _inputService = new PresenterInputService();
        _pptController = new PowerPointController();
        _relayService = new SsamFlowRelayService();
        _trayService = new TrayIconService();
        _osdWindow = new OsdWindow();
        Updates = new UpdateService(() => Settings.AutoUpdate, () => IsPresenting,
            message => _osdWindow.ShowToast(message, "↑"), () => System.Windows.Application.Current.Shutdown());
        Updates.Log += (message, success) => AddLog("업데이트", message, success);
        // In ManualInstall the tray item opens the downloaded file instead of installing.
        Updates.Changed += () => _trayService.UpdateRelease(Updates.AvailableVersion,
            Updates.CanInstall || Updates.State == UpdateState.ManualInstall);
        Updates.UpdateAvailable += _trayService.NotifyUpdateAvailable;

        _inputService.IsActive = Settings.IsActive;
        _inputService.DebounceMs = Settings.DebounceMs;
        _inputService.KeyMappings = new Dictionary<int, SlideAction>(Settings.KeyMappings);
        StartupService.SetEnabled(Settings.StartWithWindows);

        _inputService.ActionTriggered += OnInputActionTriggered;
        _inputService.EmergencyTogglePressed += () => _dispatcher.InvokeAsync(ToggleActive);

        _relayService.CommandReceived += OnRemoteCommandReceived;
        _relayService.StateChanged += (_, _, _) =>
        {
            _dispatcher.InvokeAsync(() =>
            {
                RefreshTrayAndRelayStatus(publishRelay: false);
                RelayStateUpdated?.Invoke();
            });
        };

        _trayService.ToggleActiveRequested += ToggleActive;
        _trayService.TargetModeRequested += SetTargetMode;
        _trayService.ToggleWebWindowRequested += ToggleWebSlideWindow;
        _trayService.OpenQrRequested += ShowQrWindow;
        _trayService.OpenSettingsRequested += () => ShowSettingsWindow();
        _trayService.CheckUpdateRequested += () =>
        {
            ShowSettingsWindow(showUpdates: true);
            _ = Updates.CheckAsync(manual: true);
        };
        _trayService.InstallUpdateRequested += () =>
        {
            ShowSettingsWindow(showUpdates: true);
            if (Updates.State == UpdateState.ManualInstall)
                Updates.ShowDownloadedFile();
            else
                _ = Updates.InstallAsync();
        };
        _trayService.ExitRequested += () => System.Windows.Application.Current.Shutdown();
        _trayService.MonitorProvider = CurrentMonitorTarget;
        _trayService.MonitorRequested += SetTargetMonitor;
        _trayService.IdentifyMonitorsRequested += IdentifyMonitors;

        _osdWindow.WorkAreaProvider = () => MonitorService.FindWorkMonitor(CurrentMonitorTarget())?.WorkingArea;
        MigrateMonitorSetting();

        // 모니터를 꽂거나 뺄 때 이벤트가 여러 번 오므로 잠깐 모아서 한 번만 처리해요.
        _displayChangeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _displayChangeTimer.Tick += (_, _) =>
        {
            _displayChangeTimer.Stop();
            OnDisplayChanged();
        };
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        _statusPollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _statusPollTimer.Tick += (_, _) =>
        {
            RefreshTrayAndRelayStatus(publishRelay: true);
            _ = Updates.ContinueAsync();
        };
        _statusPollTimer.Start();

        ConfigureRelay();
        RefreshTrayAndRelayStatus(publishRelay: true);
    }

    public void UpdateSettings(Action<AppSettings> update)
    {
        AppSettings previous = Settings;
        AppSettings next = previous.Copy();
        update(next);
        bool startupChanged = previous.StartWithWindows != next.StartWithWindows;
        if (startupChanged)
            StartupService.SetEnabled(next.StartWithWindows);

        try
        {
            _settingsService.Save(next);
        }
        catch
        {
            if (startupChanged)
                StartupService.SetEnabled(previous.StartWithWindows);
            throw;
        }

        _inputService.IsActive = next.IsActive;
        _inputService.DebounceMs = next.DebounceMs;
        if (!ReferenceEquals(previous.KeyMappings, next.KeyMappings))
            _inputService.KeyMappings = new Dictionary<int, SlideAction>(next.KeyMappings);

        if (previous.RelayEnabled != next.RelayEnabled || previous.RelayUrl != next.RelayUrl ||
            previous.RemoteWebBaseUrl != next.RemoteWebBaseUrl || previous.RoomCode != next.RoomCode ||
            previous.HostKey != next.HostKey)
        {
            ConfigureRelay();
        }

        bool monitorChanged = previous.TargetMonitorIndex != next.TargetMonitorIndex ||
            previous.TargetMonitor != next.TargetMonitor;
        if (monitorChanged || previous.MovePowerPointShow != next.MovePowerPointShow ||
            previous.TargetMode != next.TargetMode)
        {
            _showPlacedOn = null;
        }

        if (_webSlideWindow is { } viewer)
        {
            if (previous.WebInteractionAllowed != next.WebInteractionAllowed)
                viewer.SetInteractionAllowed(next.WebInteractionAllowed);
            if (monitorChanged && CurrentMonitorTarget().Monitor is { } monitor)
                viewer.PositionOnMonitor(monitor.Bounds);
            if (previous.WebSlideUrl != next.WebSlideUrl)
            {
                if (WebSlideWindow.IsUsableSlideUrl(next.WebSlideUrl))
                    _ = viewer.NavigateAsync(next.WebSlideUrl);
                else
                    viewer.Close();
            }
        }

        RefreshTrayAndRelayStatus(publishRelay: true);
        StateUpdated?.Invoke();
        if (previous.AutoUpdate != next.AutoUpdate)
            Updates.AutoUpdateChanged();
    }

    private void ConfigureRelay() => _relayService.ConfigureAndStart(
        Settings.RelayEnabled,
        Settings.RelayUrl,
        Settings.RemoteWebBaseUrl,
        Settings.RoomCode,
        Settings.ClientId,
        Settings.HostKey);

    public void NotifyStarted()
    {
        if (Settings.ShowOsd)
            _osdWindow.ShowToast("Slick을 시작했어요", "●");
    }

    public void ToggleActive()
    {
        UpdateSettings(settings => settings.IsActive = !settings.IsActive);
        if (Settings.ShowOsd)
            _osdWindow.ShowToast(Settings.IsActive ? "켜져 있어요" : "일시정지했어요", Settings.IsActive ? "▶" : "Ⅱ");
    }

    public void SetTargetMode(TargetMode mode)
    {
        if (Settings.TargetMode != mode)
            UpdateSettings(settings => settings.TargetMode = mode);

        if (mode == TargetMode.WebSlide && !IsWebWindowOpen)
            OpenOrUpdateWebSlideWindow();

        if (Settings.ShowOsd)
            _osdWindow.ShowToast(mode == TargetMode.PowerPoint ? "PowerPoint로 제어해요" : "웹 슬라이드를 제어해요", "●");
    }

    public bool IsWebWindowOpen => _webSlideWindow is { IsVisible: true };
    public bool IsPresenting => IsWebWindowOpen || _pptController.GetStatus().HasSlideShow;

    public void ToggleWebSlideWindow()
    {
        if (IsWebWindowOpen)
        {
            _webSlideWindow?.Close();
            _webSlideWindow = null;
        }
        else
        {
            OpenOrUpdateWebSlideWindow();
        }
        RefreshTrayAndRelayStatus(publishRelay: true);
        StateUpdated?.Invoke();
    }

    public void OpenOrUpdateWebSlideWindow()
    {
        if (!WebSlideWindow.IsUsableSlideUrl(Settings.WebSlideUrl))
        {
            _webSlideWindow?.Close();
            AddLog("웹 슬라이드", "발표 주소를 먼저 넣어 주세요(구글 슬라이드는 발표 파일의 링크)", false);
            if (Settings.ShowOsd)
                _osdWindow.ShowToast("웹 슬라이드 주소를 먼저 넣어 주세요", "!");
            RefreshTrayAndRelayStatus(publishRelay: true);
            StateUpdated?.Invoke();
            return;
        }
        if (_webSlideWindow is null)
        {
            _webSlideWindow = new WebSlideWindow();
            _webSlideWindow.SignInBlocked += () => _dispatcher.Invoke(() =>
                AddLog("웹 슬라이드", "로그인 화면은 막았어요. 링크 공유를 «링크가 있는 모든 사용자»로 바꾸거나, 로그인용 직접 클릭을 켜고 한 번 로그인해 주세요", false));
            _webSlideWindow.Closed += (_, _) =>
            {
                _webSlideWindow = null;
                RefreshTrayAndRelayStatus(publishRelay: true);
                StateUpdated?.Invoke();
                _ = Updates.ContinueAsync();
            };
        }

        _webSlideWindow.SetInteractionAllowed(Settings.WebInteractionAllowed);
        if (CurrentMonitorTarget().Monitor is { } monitor)
            _webSlideWindow.PositionOnMonitor(monitor.Bounds);
        if (!_webSlideWindow.IsVisible)
            _webSlideWindow.Show();

        _ = _webSlideWindow.NavigateAsync(Settings.WebSlideUrl);
        RefreshTrayAndRelayStatus(publishRelay: true);
        StateUpdated?.Invoke();
    }

    public MonitorTarget CurrentMonitorTarget() => MonitorService.Resolve(Settings);

    /// <summary>설정 그림과 트레이 메뉴가 함께 쓰는 발표 모니터 지정.</summary>
    public void SetTargetMonitor(MonitorInfo monitor)
    {
        MonitorIdentity identity = monitor.ToIdentity();
        if (Settings.TargetMonitor != identity || Settings.TargetMonitorIndex != monitor.Index)
        {
            UpdateSettings(settings =>
            {
                settings.TargetMonitorIndex = monitor.Index;
                settings.TargetMonitor = identity;
            });
        }
        if (Settings.ShowOsd)
            _osdWindow.ShowToast($"모니터 {monitor.Number}에 발표해요", "▣");
    }

    public void IdentifyMonitors() => MonitorIdentifyWindow.ShowAll(CurrentMonitorTarget());

    /// <summary>
    /// 이전 설정 파일(번호만 있음)을 처음 읽었을 때, 그 번호가 가리키는 모니터를 한 번 기록해 둬요.
    /// 모니터가 두 대 이상이고 번호가 범위 안일 때만 해요(대신 쓰는 모니터를 저장하지 않게).
    /// </summary>
    private void MigrateMonitorSetting()
    {
        if (Settings.TargetMonitor is not null) return;
        var monitors = MonitorService.GetMonitors();
        int index = Settings.TargetMonitorIndex;
        if (monitors.Count < 2 || index < 0 || index >= monitors.Count) return;

        AppSettings next = Settings.Copy();
        next.TargetMonitor = monitors[index].ToIdentity();
        try
        {
            _settingsService.Save(next);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            // 저장하지 못해도 번호로 계속 찾아요.
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => _dispatcher.InvokeAsync(() =>
    {
        _displayChangeTimer.Stop();
        _displayChangeTimer.Start();
    });

    private void OnDisplayChanged()
    {
        MonitorService.Invalidate();
        _showPlacedOn = null;
        if (IsWebWindowOpen && CurrentMonitorTarget().Monitor is { } monitor)
            _webSlideWindow!.PositionOnMonitor(monitor.Bounds);
        RefreshTrayAndRelayStatus(publishRelay: false);
        StateUpdated?.Invoke();
    }

    /// <summary>
    /// PowerPoint 쇼가 시작되면 쇼 창을 발표 모니터로 한 번 옮겨요. 저장한 모니터가 연결돼 있지 않으면
    /// 대신 쓰는 모니터로 옮기지 않고 PowerPoint 설정을 따라요.
    /// </summary>
    private void PlacePowerPointShow(PowerPointStatus ppt, MonitorTarget target)
    {
        if (!ppt.HasSlideShow)
        {
            _showPlacedOn = null;
            return;
        }
        if (Settings.TargetMode != TargetMode.PowerPoint || !Settings.MovePowerPointShow ||
            target.Missing || target.Monitor is not { } monitor || target.All.Count < 2 ||
            string.Equals(_showPlacedOn, monitor.DeviceName, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        SlideShowWindowInfo? show = _pptController.GetSlideShowWindow();
        if (show is null) return;
        _showPlacedOn = monitor.DeviceName;
        if (!show.FullScreen) return;

        var (moved, detail) = PowerPointController.MoveSlideShow(show, monitor.DeviceName);
        if (detail == "이미 발표 모니터에 있음") return;
        AddLog("PowerPoint", moved ? $"쇼를 모니터 {monitor.Number}({monitor.Name})로 옮김" : detail, moved);
    }

    public void ShowSettingsWindow(bool showUpdates = false)
    {
        if (_settingsWindow is null || !_settingsWindow.IsVisible)
        {
            _settingsWindow = new SettingsWindow(this);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
        }
        if (showUpdates)
            _settingsWindow.ShowUpdates();
        _settingsWindow.Activate();
    }

    public void ShowQrWindow()
    {
        if (_qrWindow is null || !_qrWindow.IsVisible)
        {
            _qrWindow = new QrRemoteWindow(this);
            _qrWindow.Closed += (_, _) => _qrWindow = null;
            _qrWindow.Show();
        }
        _qrWindow.Activate();
    }

    public string GetMobileRemoteUrl()
    {
        string baseUrl = Settings.RemoteWebBaseUrl.Trim().TrimEnd('/');
        return $"{baseUrl}/remote?r={Uri.EscapeDataString(Settings.RoomCode)}";
    }

    public void RegenerateRoomCode()
    {
        UpdateSettings(settings =>
        {
            settings.RoomCode = AppSettings.GenerateToken(16);
            settings.HostKey = AppSettings.GenerateToken(32);
        });
    }

    private void OnInputActionTriggered(SlideAction action, int vk, string? device)
    {
        string keyLabel = NativeMethods.FormatVirtualKey(vk);
        if (action == SlideAction.ToggleActive)
        {
            ToggleActive();
            AddLog("프리젠터", $"{keyLabel} → 활성 전환", true);
            return;
        }

        _ = ExecuteSlideActionAsync(action, $"프리젠터 ({keyLabel})");
    }

    private void OnRemoteCommandReceived(RemoteCommand cmd)
    {
        _dispatcher.InvokeAsync(() =>
        {
            SlideAction action = cmd.Action switch
            {
                "next" => SlideAction.Next,
                "prev" => SlideAction.Prev,
                "black" => SlideAction.BlackScreen,
                "first" => SlideAction.FirstSlide,
                "last" => SlideAction.LastSlide,
                "toggle" => SlideAction.ToggleActive,
                _ => SlideAction.None
            };

            if (action == SlideAction.None) return;
            if (action == SlideAction.ToggleActive)
            {
                ToggleActive();
                AddLog("모바일 QR", "활성 상태 전환", true);
                return;
            }

            if (!Settings.IsActive)
            {
                AddLog("모바일 QR", "일시정지 상태라 무시됨", false);
                return;
            }

            _ = ExecuteSlideActionAsync(action, "모바일 QR");
        });
    }

    private async Task ExecuteSlideActionAsync(SlideAction action, string source)
    {
        IntPtr prevForeground = Settings.FocusGuard ? NativeMethods.GetForegroundWindow() : IntPtr.Zero;
        (bool ok, string detail) result;

        bool isPowerPoint = Settings.TargetMode == TargetMode.PowerPoint;
        if (isPowerPoint)
        {
            result = _pptController.Execute(action);
        }
        else
        {
            if (_webSlideWindow is null || !_webSlideWindow.IsVisible)
            {
                result = (false, "웹 슬라이드 창이 열려 있지 않음");
            }
            else
            {
                result = await _webSlideWindow.ExecuteActionAsync(action);
            }
        }

        if (Settings.FocusGuard && prevForeground != IntPtr.Zero)
        {
            IntPtr afterForeground = NativeMethods.GetForegroundWindow();
            if (afterForeground != prevForeground)
                NativeMethods.SetForegroundWindow(prevForeground);
        }

        AddLog(source, result.detail, result.ok);
        PowerPointStatus powerPoint = RefreshTrayAndRelayStatus(publishRelay: true);
        if (result.ok && Settings.ShowOsd)
            _osdWindow.ShowAction(action, isPowerPoint ? powerPoint : null, result.detail);
    }

    private void AddLog(string source, string detail, bool ok)
    {
        Logs.Insert(0, new InputLogEntry(DateTime.Now, source, detail, ok));
        while (Logs.Count > 25)
            Logs.RemoveAt(Logs.Count - 1);
    }

    private PowerPointStatus RefreshTrayAndRelayStatus(bool publishRelay)
    {
        PowerPointStatus ppt = _pptController.GetStatus();
        bool targetReady = Settings.TargetMode == TargetMode.PowerPoint
            ? ppt.HasSlideShow
            : IsWebWindowOpen;

        TrayVisualState visual = !Settings.IsActive
            ? TrayVisualState.Paused
            : targetReady ? TrayVisualState.Active : TrayVisualState.Warning;

        MonitorTarget monitors = CurrentMonitorTarget();
        PlacePowerPointShow(ppt, monitors);
        _trayService.UpdateState(visual, Settings.TargetMode, monitors.Monitor?.Index ?? 0, IsWebWindowOpen, monitors.Missing);

        if (publishRelay && _relayService.State == RelayConnectionState.Connected)
        {
            string slideLabel = Settings.TargetMode == TargetMode.PowerPoint
                ? (ppt.HasSlideShow ? $"{ppt.CurrentSlide} / {ppt.TotalSlides}" : "대기 중")
                : (IsWebWindowOpen ? "웹 슬라이드 실행 중" : "창 닫힘");

            bool isBlack = Settings.TargetMode == TargetMode.PowerPoint
                ? ppt.IsBlackScreen
                : (_webSlideWindow?.IsBlackScreen ?? false);

            var status = new JsonObject
            {
                ["active"] = Settings.IsActive,
                ["mode"] = Settings.TargetMode == TargetMode.PowerPoint ? "powerpoint" : "webslide",
                ["targetReady"] = targetReady,
                ["slide"] = slideLabel,
                ["isBlack"] = isBlack
            };
            _relayService.PublishRoomStatus(status);
        }

        return ppt;
    }

    public void Dispose()
    {
        _statusPollTimer.Stop();
        _displayChangeTimer.Stop();
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        Updates.Dispose();
        _webSlideWindow?.Close();
        _settingsWindow?.Close();
        _qrWindow?.Close();
        _osdWindow.Close();
        _relayService.Dispose();
        _inputService.Dispose();
        _trayService.Dispose();
    }
}
