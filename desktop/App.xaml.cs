using Microsoft.Win32;
using System.Threading;
using System.Windows;
using Slick.Services;

namespace Slick;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;
    private SlideCoordinator? _coordinator;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Length > 0 && e.Args[0].Equals("--render-screens", StringComparison.OrdinalIgnoreCase))
        {
            if (e.Args.Length != 2 || string.IsNullOrWhiteSpace(e.Args[1]))
            {
                Console.Error.WriteLine("사용법: Slick.exe --render-screens <출력폴더>");
                Shutdown(2);
                return;
            }

            try
            {
                ScreenRenderer.Render(e.Args[1]);
                Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                Shutdown(1);
            }
            return;
        }

        var mutex = new Mutex(true, "SsamFlow_Slick_SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            mutex.Dispose();
            MessageBox.Show("Slick이 이미 실행 중이에요. 작업 표시줄 트레이 아이콘을 확인해 주세요.",
                "Slick", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        _singleInstanceMutex = mutex;
        Theme.FollowWindows();
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        _coordinator = new SlideCoordinator();

        bool minimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        if (!minimized)
            _coordinator.NotifyStarted();
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e) =>
        Dispatcher.InvokeAsync(Theme.FollowWindows);

    protected override void OnExit(ExitEventArgs e)
    {
        if (_singleInstanceMutex is not null)
        {
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            _coordinator?.Dispose();
            _singleInstanceMutex.ReleaseMutex();
            _singleInstanceMutex.Dispose();
        }
        base.OnExit(e);
    }
}
