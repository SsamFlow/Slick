using Microsoft.Win32;
using System.IO;
using System.Threading;
using System.Windows;
using Slick.Native;
using Slick.Services;
using Slick.Windows;

namespace Slick;

public partial class App : Application
{
    private const string UninstallArgument = "--uninstall";
    private const string QuietArgument = "--quiet";

    private Mutex? _singleInstanceMutex;
    private SlideCoordinator? _coordinator;
    private EventWaitHandle? _showSignal;
    private EventWaitHandle? _quitSignal;
    private RegisteredWaitHandle? _showWait;
    private RegisteredWaitHandle? _quitWait;
    private bool _uninstalling;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        string[] args = e.Args;

        if (args.Length > 0 && args[0].Equals("--render-screens", StringComparison.OrdinalIgnoreCase))
        {
            if (args.Length != 2 || string.IsNullOrWhiteSpace(args[1]))
            {
                Console.Error.WriteLine("사용법: Slick.exe --render-screens <출력폴더>");
                Shutdown(2);
                return;
            }

            try
            {
                ScreenRenderer.Render(args[1]);
                Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                Shutdown(1);
            }
            return;
        }

        // 시작 메뉴 바로가기와 같은 ID라 작업 표시줄에서 한 묶음으로 보여요. 창을 만들기 전에 정해야 해요.
        ShellLink.SetProcessAppUserModelId(InstallPaths.AppUserModelId);

        if (InstallService.HasArgument(args, UninstallArgument))
        {
            // 설정 → 앱에서 «제거»를 누르면 이 경로로 와요. 설정 창의 «Slick 지우기»와 같은 코드를 써요.
            Theme.FollowWindows();
            if (InstallPaths.IsPortable)
            {
                // 포터블은 지울 등록이 없어요. 설치본 위치(%APPDATA% 등)를 건드리지 않고 폴더 안내만 해요.
                if (!InstallService.HasArgument(args, QuietArgument))
                    PortableRemovalPrompt(null).ShowDialog();
                Shutdown();
                return;
            }
            bool quiet = InstallService.HasArgument(args, QuietArgument);
            if (!quiet && !PromptWindow.ConfirmUninstall(null))
            {
                Shutdown();
                return;
            }
            _ = UninstallAsync(showResult: !quiet);
            return;
        }

        // 내려받은 곳에서 실행했으면 사용자 폴더에 설치하고 설치본을 실행한 뒤 끝나요.
        if (InstallService.TryHandOff(args))
        {
            Shutdown();
            return;
        }

        bool quietLaunch = InstallService.IsQuietLaunch(args);
        var mutex = new Mutex(true, SingleInstance.MutexName, out bool createdNew);
        if (!createdNew)
        {
            mutex.Dispose();
            // 실행 중인 Slick이 설정 창을 열어요. 신호를 못 받는 예전 버전이면 안내만 해요.
            if (!quietLaunch && !SingleInstance.Signal(SingleInstance.ShowEventName))
            {
                MessageBox.Show("Slick이 이미 실행 중이에요. 작업 표시줄 트레이 아이콘을 확인해 주세요.",
                    "Slick", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            Shutdown();
            return;
        }

        _singleInstanceMutex = mutex;
        ListenForSignals();
        Theme.FollowWindows();
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        string? installedFrom = InstallService.ArgumentValue(args, InstallService.InstalledFromArgument);
        bool installed = !InstallPaths.IsPortable && InstallService.IsInstalledCopy(Environment.ProcessPath);
        if (installed)
        {
            // 처음 설치·업데이트 뒤 버전이 바뀌었으면 제거 등록(버전·크기)을 고쳐요.
            InstallService.RefreshRegistration(freshInstall: installedFrom is not null);
            InstallService.RememberSource(installedFrom);
        }

        _coordinator = new SlideCoordinator();

        if (!quietLaunch)
        {
            if (_coordinator.Settings.UsesWebViewer && WebSlideWindow.IsUsableSlideUrl(_coordinator.Settings.WebSlideUrl))
                _coordinator.OpenOrUpdateWebSlideWindow();
            _coordinator.ShowSettingsWindow();
            _coordinator.NotifyStarted();
        }
        if (installed && !quietLaunch && InstallService.PendingNoticeSource() is { } source)
        {
            InstallService.MarkNoticeShown();
            ShowInstalledNotice(source);
        }
    }

    /// <summary>설치본 첫 실행: «설치했어요» + 내려받은 파일 지우기.</summary>
    private static void ShowInstalledNotice(string source)
    {
        string name = Path.GetFileName(source);
        var notice = new PromptWindow("설치했어요", $"내려받은 {name}는 지워도 돼요.", "그 파일 지우기", "닫기", danger: false);
        notice.PrimaryAction = async window =>
        {
            window.SetBusy(true);
            bool deleted = await InstallService.DeleteOriginalAsync(source);
            if (deleted)
                window.SetMessage("내려받은 파일을 지웠어요");
            else
                window.SetMessage("지우지 못했어요", $"파일 탐색기에서 {name}를 직접 지워 주세요.");
            window.Finish("닫기");
        };
        notice.Show();
    }

    /// <summary>
    /// 포터블 «지우기» 안내. 포터블 파일(exe·네이티브 DLL·portable.txt·Slick-data)은 이 폴더에만 있어서
    /// Slick을 끝낸 뒤 폴더를 지우면 돼요. 사용자가 넣은 다른 파일을 잘못 지우지 않게 자동으로 지우지 않아요.
    /// </summary>
    internal static PromptWindow PortableRemovalPrompt(Window? owner)
    {
        var prompt = new PromptWindow("포터블로 실행 중이에요",
            "Slick을 끝낸 뒤 이 폴더를 지우면 깨끗이 지워져요.", "폴더 열기", "닫기", danger: false);
        prompt.PrimaryAction = window =>
        {
            if (InstallService.OpenPortableFolder())
                window.Close();
            else
            {
                window.SetMessage("폴더를 열지 못했어요", InstallPaths.ExeDirectory);
                window.Finish("닫기");
            }
            return Task.CompletedTask;
        };
        if (owner is { IsVisible: true })
        {
            prompt.Owner = owner;
            prompt.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        return prompt;
    }

    /// <summary>다른 Slick(설치 과정·지우기)이 보내는 «설정 열기»·«끝내기» 신호를 받아요.</summary>
    private void ListenForSignals()
    {
        try
        {
            _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, SingleInstance.ShowEventName);
            _quitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, SingleInstance.QuitEventName);
            _showWait = ThreadPool.RegisterWaitForSingleObject(_showSignal,
                (_, _) => Dispatcher.InvokeAsync(() => _coordinator?.ShowSettingsWindow()),
                null, Timeout.Infinite, executeOnlyOnce: false);
            _quitWait = ThreadPool.RegisterWaitForSingleObject(_quitSignal,
                (_, _) => Dispatcher.InvokeAsync(() =>
                {
                    if (!_uninstalling) Shutdown();
                }),
                null, Timeout.Infinite, executeOnlyOnce: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            // 신호를 못 받아도 앱은 그대로 써요(다른 Slick이 기다렸다가 강제로 끝내요).
        }
    }

    private void StopListening()
    {
        _showWait?.Unregister(null);
        _quitWait?.Unregister(null);
        _showWait = null;
        _quitWait = null;
        _showSignal?.Dispose();
        _quitSignal?.Dispose();
        _showSignal = null;
        _quitSignal = null;
    }

    /// <summary>설정 창 «Slick 지우기». 확인한 뒤 지금 하던 클릭 처리가 끝나면 지우기를 시작해요.</summary>
    internal bool RequestUninstall(Window? owner)
    {
        if (InstallPaths.IsPortable)
        {
            PortableRemovalPrompt(owner).ShowDialog();
            return false;
        }
        if (_uninstalling || !PromptWindow.ConfirmUninstall(owner)) return false;
        _uninstalling = true;
        _ = Dispatcher.InvokeAsync(() => UninstallAsync(showResult: true));
        return true;
    }

    /// <summary>
    /// 지우기: 트레이·창·WebView2를 닫고 잠금을 푼 뒤(설정 파일을 다시 쓰지 않게) 목록대로 지우고,
    /// 잠깐 «Slick을 지웠어요»를 보여 주고 끝나요. 남은 파일은 숨은 스크립트가 이 프로세스가 끝난 뒤 지워요.
    /// </summary>
    private async Task UninstallAsync(bool showResult)
    {
        _uninstalling = true;
        StopListening();
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _coordinator?.Dispose();
        _coordinator = null;
        ReleaseSingleInstance(); // 잠금을 얻은 UI 스레드에서, 첫 await 전에 풀어요.

        bool cleaned;
        try
        {
            cleaned = await UninstallService.ExecuteAsync();
        }
        catch (Exception)
        {
            cleaned = false;
        }

        if (showResult)
        {
            var osd = new OsdWindow();
            osd.ShowToast(cleaned ? "Slick을 지웠어요" : "일부 파일을 지우지 못했어요", cleaned ? "✓" : "!");
            await Task.Delay(1600);
            osd.Close();
        }
        Shutdown();
    }

    private void ReleaseSingleInstance()
    {
        if (_singleInstanceMutex is null) return;
        try
        {
            _singleInstanceMutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // 이 스레드가 가진 잠금이 아니면 닫기만 해요.
        }
        _singleInstanceMutex.Dispose();
        _singleInstanceMutex = null;
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e) =>
        Dispatcher.InvokeAsync(Theme.FollowWindows);

    protected override void OnExit(ExitEventArgs e)
    {
        StopListening();
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _coordinator?.Dispose();
        _coordinator = null;
        ReleaseSingleInstance();
        base.OnExit(e);
    }
}
