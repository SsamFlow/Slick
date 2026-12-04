using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.InteropServices;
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
    private readonly OtherAppController _otherAppController = new();
    private readonly SsamFlowRelayService _relayService;
    private readonly TrayIconService _trayService;
    private readonly OsdWindow _osdWindow;
    private readonly DispatcherTimer _statusPollTimer;
    private readonly Dispatcher _dispatcher;

    private readonly DispatcherTimer _displayChangeTimer;

    private WebSlideWindow? _webSlideWindow;
    private SettingsWindow? _settingsWindow;
    private QrRemoteWindow? _qrWindow;
    // 다른 프로그램 모드에서 발표 모니터를 덮는 검은 창.
    private BlackCoverWindow? _otherAppCover;
    // 다른 프로그램 모드에서 마지막으로 찾은 대상 창(2초마다 다시 찾아요).
    private OtherAppWindow? _otherAppTarget;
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
        try
        {
            StartupService.SetEnabled(Settings.StartWithWindows);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AddLog("Windows 시작 시 실행", "시작 프로그램 설정을 적용하지 못했어요", false);
        }

        _inputService.ActionTriggered += OnInputActionTriggered;
        _inputService.EmergencyTogglePressed += () => _dispatcher.InvokeAsync(ToggleActive);

        _relayService.CommandReceived += OnRemoteCommandReceived;
        _relayService.StateChanged += (state, _, _) =>
        {
            _dispatcher.InvokeAsync(() =>
            {
                RefreshTrayAndRelayStatus(publishRelay: state == RelayConnectionState.Connected);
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

        if (previous.RelayEnabled != next.RelayEnabled || previous.RemotePaired != next.RemotePaired ||
            previous.RelayUrl != next.RelayUrl ||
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

        if (previous.TargetMode != next.TargetMode || previous.UsesWebViewer != next.UsesWebViewer)
        {
            _otherAppCover?.Uncover();
            _otherAppTarget = null;
        }
        else if (monitorChanged && _otherAppCover is { IsCovering: true } cover)
        {
            var target = CurrentMonitorTarget();
            if (!target.Missing && target.Monitor is { } covered)
                cover.Reposition(covered.Bounds);
            else
                cover.Uncover();
        }

        if (!next.UsesWebViewer)
        {
            _webSlideWindow?.Close();
        }
        else if (!previous.UsesWebViewer || previous.WebSlideUrl != next.WebSlideUrl)
        {
            if (WebSlideWindow.IsUsableSlideUrl(next.WebSlideUrl))
                OpenOrUpdateWebSlideWindow();
            else
                _webSlideWindow?.Close();
        }
        else if (_webSlideWindow is { } viewer)
        {
            if (previous.WebInteractionAllowed != next.WebInteractionAllowed)
                viewer.SetInteractionAllowed(next.WebInteractionAllowed);
            if (monitorChanged && CurrentMonitorTarget().Monitor is { } monitor)
                viewer.PositionOnMonitor(monitor.Bounds);
        }

        RefreshTrayAndRelayStatus(publishRelay: true);
        StateUpdated?.Invoke();
        if (previous.AutoUpdate != next.AutoUpdate)
            Updates.AutoUpdateChanged();
    }

    private void ConfigureRelay() => _relayService.ConfigureAndStart(
        Settings.RelayEnabled && Settings.RemotePaired,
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

        if (Settings.UsesWebViewer && !IsWebWindowOpen && WebSlideWindow.IsUsableSlideUrl(Settings.WebSlideUrl))
            OpenOrUpdateWebSlideWindow();

        if (Settings.ShowOsd)
        {
            _osdWindow.ShowToast(mode switch
            {
                TargetMode.PowerPoint => "PowerPoint로 제어해요",
                _ => "다른 프로그램을 제어해요"
            }, "●");
        }
    }

    public bool IsWebWindowOpen => _webSlideWindow is { IsVisible: true };

    /// <summary>발표 중이면 자동 업데이트를 미뤄요. 다른 프로그램 모드는 대상 창이 있거나 화면을 가리고 있으면 발표 중이에요.</summary>
    public bool IsPresenting => IsWebWindowOpen ||
        (Settings.TargetMode == TargetMode.OtherApp && (_otherAppTarget is not null || _otherAppCover?.IsCovering == true)) ||
        _pptController.GetStatus().HasSlideShow;

    /// <summary>다른 프로그램 모드에서 지금 잡힌 창 이름(없으면 null).</summary>
    public string? OtherAppTargetLabel => _otherAppTarget?.Label;

    /// <summary>대상 창이 없을 때 보여 줄 문구.</summary>
    public string OtherAppMissingText => CurrentMonitorTarget() is { Missing: false, Monitor: { } monitor }
        ? $"모니터 {monitor.Number}에 띄운 창이 없어요"
        : "발표 모니터가 연결돼 있지 않아요";

    /// <summary>
    /// 발표 모니터에서 대상 창을 다시 찾아 기억해요. 이름이 바뀌었으면 true.
    /// 저장한 발표 모니터가 빠져 있으면 찾지 않아요. 대신 쓰는 모니터는 작업 모니터일 수 있어서
    /// 그 창에 키를 보내면 안 돼요(맥 앱과 같은 규칙).
    /// </summary>
    private bool RefreshOtherAppTarget(MonitorTarget monitors)
    {
        OtherAppWindow? found = null;
        if (Settings.TargetMode == TargetMode.OtherApp && !Settings.UsesWebViewer && !monitors.Missing && monitors.Monitor is { } monitor)
        {
            try
            {
                found = _otherAppController.FindTarget(monitor.DeviceName);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
            {
                found = null;
            }
        }
        bool changed = _otherAppTarget?.Handle != found?.Handle || _otherAppTarget?.Label != found?.Label;
        _otherAppTarget = found;
        return changed;
    }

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
        if (!Settings.UsesWebViewer) return;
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
                if (_settingsWindow is not null)
                    _settingsWindow.Topmost = false;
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
        if (_settingsWindow is { IsActive: true } settingsWindow)
            settingsWindow.Topmost = true;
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
        MonitorTarget target = CurrentMonitorTarget();
        MonitorInfo? monitor = target.Monitor;
        if (IsWebWindowOpen && monitor is not null)
            _webSlideWindow!.PositionOnMonitor(monitor.Bounds);
        if (_otherAppCover is { IsCovering: true } cover)
        {
            // 발표 모니터가 빠지면 대신 쓰는 모니터(작업 모니터일 수 있음)를 가리지 않게 걷어요.
            if (target.Missing || monitor is null)
                cover.Uncover();
            else
                cover.Reposition(monitor.Bounds);
        }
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
            var window = new SettingsWindow(this);
            _settingsWindow = window;
            // 같은 모니터에 웹 발표 창이 있을 때 활성 설정 창을 그 위에 보여 줘요.
            window.Activated += (_, _) => window.Topmost = IsWebWindowOpen;
            window.Deactivated += (_, _) => window.Topmost = false;
            window.Closed += (_, _) => _settingsWindow = null;
            window.Show();
        }
        if (showUpdates)
            _settingsWindow.ShowUpdates();
        if (_settingsWindow.WindowState == WindowState.Minimized)
            _settingsWindow.WindowState = WindowState.Normal;
        if (!_settingsWindow.Activate())
        {
            _settingsWindow.Topmost = true;
            if (!IsWebWindowOpen)
                _settingsWindow.Topmost = false;
        }
    }

    internal void PairRemote()
    {
        if (!Settings.RemotePaired)
            UpdateSettings(settings => settings.RemotePaired = true);
    }

    public void ShowQrWindow()
    {
        try
        {
            PairRemote();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            const string message = "리모컨 설정을 저장하지 못했어요. 다시 시도해 주세요.";
            AddLog("휴대폰 리모컨", message, false);
            _osdWindow.ShowToast(message, "!");
            return;
        }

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
        TargetMode mode = Settings.TargetMode;
        // 다른 프로그램 모드는 «조용히»면 포커스를 옮기지 않고, «확실하게»면 컨트롤러가 직접 되돌려요.
        // 여기서도 되돌리면 빠르게 두 번 누를 때 두 번째 호출이 대상 창을 «원래 창»으로 기억해 그쪽으로 돌아갈 수 있어요.
        bool useWebViewer = Settings.UsesWebViewer;
        bool guardFocus = Settings.FocusGuard && (mode == TargetMode.PowerPoint || useWebViewer);
        IntPtr prevForeground = guardFocus ? NativeMethods.GetForegroundWindow() : IntPtr.Zero;
        (bool ok, string detail) result;

        bool isPowerPoint = mode == TargetMode.PowerPoint;
        if (isPowerPoint)
        {
            result = _pptController.Execute(action);
        }
        else if (!useWebViewer)
        {
            result = await ExecuteOtherAppActionAsync(action);
        }
        else
        {
            if (_webSlideWindow is null || !_webSlideWindow.IsVisible)
            {
                result = (false, "웹 발표 창을 열어 주세요");
            }
            else
            {
                result = await _webSlideWindow.ExecuteActionAsync(action);
            }
        }

        if (guardFocus && prevForeground != IntPtr.Zero)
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

    /// <summary>
    /// 다른 프로그램 모드: 화면 가리기는 대상과 상관없이 발표 모니터 전체를 검은 창으로 덮고,
    /// 넘기기는 발표 모니터 맨 위 창에 PageDown/PageUp/Home/End를 보내요.
    /// </summary>
    private async Task<(bool ok, string detail)> ExecuteOtherAppActionAsync(SlideAction action)
    {
        MonitorTarget monitors = CurrentMonitorTarget();
        if (action == SlideAction.BlackScreen)
        {
            _otherAppCover ??= new BlackCoverWindow();
            if (_otherAppCover.IsCovering)
            {
                _otherAppCover.Uncover();
                return (true, "다른 프로그램 화면 복귀");
            }
            // 대신 쓰는 모니터(작업 모니터일 수 있음)는 가리지 않아요.
            if (monitors.Missing || monitors.Monitor is not { } monitor)
                return (false, "발표 모니터가 연결돼 있지 않아요");
            _otherAppCover.Cover(monitor.Bounds);
            return (true, $"모니터 {monitor.Number} 블랙스크린");
        }

        // 2초 사이에 창이 바뀌었을 수 있어 누를 때마다 다시 찾아요.
        if (RefreshOtherAppTarget(monitors))
            _dispatcher.InvokeAsync(() => StateUpdated?.Invoke());
        if (_otherAppTarget is not { } target)
            return (false, OtherAppMissingText);

        string actionLabel = action switch
        {
            SlideAction.Next => "다음",
            SlideAction.Prev => "이전",
            SlideAction.FirstSlide => "처음",
            SlideAction.LastSlide => "마지막",
            _ => SettingsWindow.FormatActionLabel(action)
        };
        OtherAppSendMethod method = Settings.OtherAppKeyMethod;
        var (sent, error) = await _otherAppController.SendAsync(target, action, method);
        string how = method == OtherAppSendMethod.Sure ? "확실하게" : "조용히";
        return sent
            ? (true, $"{actionLabel}({OtherAppController.KeyName(action)}) → {target.Label} · {how}")
            : (false, $"{target.Label}: {error}");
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
        MonitorTarget monitors = CurrentMonitorTarget();
        TargetMode mode = Settings.TargetMode;
        if (RefreshOtherAppTarget(monitors))
        {
            // 잡힌 창이 바뀌면 설정 창 문구를 새로 고쳐요(이 함수 안에서 바로 부르지 않게 미뤄요).
            _dispatcher.InvokeAsync(() => StateUpdated?.Invoke());
        }

        bool targetReady = mode switch
        {
            TargetMode.PowerPoint => ppt.HasSlideShow,
            _ when Settings.UsesWebViewer => IsWebWindowOpen,
            _ => _otherAppTarget is not null
        };

        TrayVisualState visual = !Settings.IsActive
            ? TrayVisualState.Paused
            : targetReady ? TrayVisualState.Active : TrayVisualState.Warning;

        PlacePowerPointShow(ppt, monitors);
        _trayService.UpdateState(visual, mode, monitors.Monitor?.Index ?? 0, IsWebWindowOpen, Settings.UsesWebViewer, monitors.Missing);
        _trayService.UpdateRemoteStatus(SsamFlowRelayService.ConnectionLabel(Settings.RelayEnabled,
            Settings.RemotePaired, _relayService.State, _relayService.ConnectedRemotesCount));

        if (publishRelay && Settings.RelayEnabled && Settings.RemotePaired &&
            _relayService.State == RelayConnectionState.Connected)
        {
            string slideLabel = mode switch
            {
                TargetMode.PowerPoint => ppt.HasSlideShow ? $"{ppt.CurrentSlide} / {ppt.TotalSlides}" : "대기 중",
                _ when Settings.UsesWebViewer => IsWebWindowOpen ? "웹 발표 창이 열려 있어요" : "웹 발표 창을 열어 주세요",
                _ => _otherAppTarget?.Label ?? OtherAppMissingText
            };

            bool isBlack = mode switch
            {
                TargetMode.PowerPoint => ppt.IsBlackScreen,
                _ when Settings.UsesWebViewer => _webSlideWindow?.IsBlackScreen ?? false,
                _ => _otherAppCover?.IsCovering ?? false
            };

            var status = new JsonObject
            {
                ["active"] = Settings.IsActive,
                ["mode"] = mode == TargetMode.PowerPoint ? "powerpoint" : "other",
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
        _otherAppCover?.Close();
        _settingsWindow?.Close();
        _qrWindow?.Close();
        _osdWindow.Close();
        _relayService.Dispose();
        _inputService.Dispose();
        _trayService.Dispose();
    }
}
