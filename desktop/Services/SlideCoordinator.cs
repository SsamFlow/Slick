using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Threading;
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

    private WebSlideWindow? _webSlideWindow;
    private SettingsWindow? _settingsWindow;
    private QrRemoteWindow? _qrWindow;

    public AppSettings Settings => _settingsService.Current;
    public PresenterInputService InputService => _inputService;
    public SsamFlowRelayService RelayService => _relayService;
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

        ApplySettingsToServices();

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
        _trayService.OpenSettingsRequested += ShowSettingsWindow;
        _trayService.ExitRequested += () => System.Windows.Application.Current.Shutdown();

        _statusPollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _statusPollTimer.Tick += (_, _) => RefreshTrayAndRelayStatus(publishRelay: true);
        _statusPollTimer.Start();

        RefreshTrayAndRelayStatus(publishRelay: true);
    }

    public void ApplySettingsAndSave()
    {
        _settingsService.Save();
        ApplySettingsToServices();
        RefreshTrayAndRelayStatus(publishRelay: true);
        StateUpdated?.Invoke();
    }

    private void ApplySettingsToServices()
    {
        _inputService.IsActive = Settings.IsActive;
        _inputService.DebounceMs = Settings.DebounceMs;
        _inputService.KeyMappings = new Dictionary<int, SlideAction>(Settings.KeyMappings);

        StartupService.SetEnabled(Settings.StartWithWindows);

        _relayService.ConfigureAndStart(
            Settings.RelayEnabled,
            Settings.RelayUrl,
            Settings.RemoteWebBaseUrl,
            Settings.RoomCode,
            Settings.ClientId,
            Settings.HostKey);
    }

    public void NotifyStarted()
    {
        if (Settings.ShowOsd)
        {
            _osdWindow.ShowToast(
                "Slick 실행됨 (트레이 클릭: 켜기/끄기)",
                System.Windows.Media.Color.FromRgb(56, 189, 248));
        }
    }

    public void ToggleActive()
    {
        Settings.IsActive = !Settings.IsActive;
        _settingsService.Save();
        _inputService.IsActive = Settings.IsActive;

        if (Settings.ShowOsd)
        {
            _osdWindow.ShowToast(
                Settings.IsActive ? "Slick 활성" : "Slick 일시정지",
                Settings.IsActive
                    ? System.Windows.Media.Color.FromRgb(34, 197, 94)
                    : System.Windows.Media.Color.FromRgb(148, 163, 184));
        }

        RefreshTrayAndRelayStatus(publishRelay: true);
        StateUpdated?.Invoke();
    }

    public void SetTargetMode(TargetMode mode)
    {
        Settings.TargetMode = mode;
        _settingsService.Save();

        if (mode == TargetMode.WebSlide && (_webSlideWindow is null || !_webSlideWindow.IsVisible))
            OpenOrUpdateWebSlideWindow();

        if (Settings.ShowOsd)
        {
            _osdWindow.ShowToast(
                mode == TargetMode.PowerPoint ? "대상: PowerPoint" : "대상: 웹 슬라이드",
                System.Windows.Media.Color.FromRgb(56, 189, 248));
        }

        RefreshTrayAndRelayStatus(publishRelay: true);
        StateUpdated?.Invoke();
    }

    public bool IsWebWindowOpen => _webSlideWindow is { IsVisible: true };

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

    public void OpenOrUpdateWebSlideWindow(bool allowInteraction = false)
    {
        if (_webSlideWindow is null)
        {
            _webSlideWindow = new WebSlideWindow();
            _webSlideWindow.Closed += (_, _) =>
            {
                _webSlideWindow = null;
                RefreshTrayAndRelayStatus(publishRelay: true);
                StateUpdated?.Invoke();
            };
        }

        _webSlideWindow.SetInteractionAllowed(allowInteraction);
        _webSlideWindow.PositionOnMonitor(Settings.TargetMonitorIndex);
        if (!_webSlideWindow.IsVisible)
            _webSlideWindow.Show();

        _ = _webSlideWindow.NavigateAsync(Settings.WebSlideUrl);
        RefreshTrayAndRelayStatus(publishRelay: true);
        StateUpdated?.Invoke();
    }

    public void SetWebInteractionAllowed(bool allow)
    {
        _webSlideWindow?.SetInteractionAllowed(allow);
    }

    public void ShowSettingsWindow()
    {
        if (_settingsWindow is null || !_settingsWindow.IsVisible)
        {
            _settingsWindow = new SettingsWindow(this);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
        }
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
        Settings.RoomCode = AppSettings.GenerateToken(16);
        Settings.HostKey = AppSettings.GenerateToken(32);
        ApplySettingsAndSave();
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

        if (Settings.TargetMode == TargetMode.PowerPoint)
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

        if (result.ok && action == SlideAction.BlackScreen && Settings.ShowOsd)
        {
            _osdWindow.ShowToast(result.detail, System.Windows.Media.Color.FromRgb(251, 191, 36));
        }

        AddLog(source, result.detail, result.ok);
        RefreshTrayAndRelayStatus(publishRelay: true);
    }

    private void AddLog(string source, string detail, bool ok)
    {
        Logs.Insert(0, new InputLogEntry(DateTime.Now, source, detail, ok));
        while (Logs.Count > 25)
            Logs.RemoveAt(Logs.Count - 1);
    }

    private void RefreshTrayAndRelayStatus(bool publishRelay)
    {
        PowerPointStatus ppt = _pptController.GetStatus();
        bool targetReady = Settings.TargetMode == TargetMode.PowerPoint
            ? ppt.HasSlideShow
            : IsWebWindowOpen;

        TrayVisualState visual = !Settings.IsActive
            ? TrayVisualState.Paused
            : targetReady ? TrayVisualState.Active : TrayVisualState.Warning;

        _trayService.UpdateState(visual, Settings.TargetMode, IsWebWindowOpen, _relayService.ConnectedRemotesCount);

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
    }

    public void Dispose()
    {
        _statusPollTimer.Stop();
        _webSlideWindow?.Close();
        _settingsWindow?.Close();
        _qrWindow?.Close();
        _osdWindow.Close();
        _relayService.Dispose();
        _inputService.Dispose();
        _trayService.Dispose();
    }
}
