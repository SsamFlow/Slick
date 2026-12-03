using System.Threading;
using System.Windows;
using Slick.Services;

namespace Slick;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
    private SlideCoordinator? _coordinator;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, "SsamFlow_Slick_SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            System.Windows.MessageBox.Show(
                "Slick이 이미 실행 중입니다. 작업 표시줄 트레이 아이콘을 확인해 주세요.",
                "Slick",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown();
            return;
        }

        _coordinator = new SlideCoordinator();

        bool minimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        if (!minimized)
        {
            _coordinator.NotifyStarted();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _coordinator?.Dispose();
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
