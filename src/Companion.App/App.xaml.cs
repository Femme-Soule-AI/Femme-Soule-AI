using System.Threading;
using System.Windows;

namespace Companion;

public partial class App : Application
{
    private Mutex? _single;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // второй экземпляр не нужен: два окна, два микрофона, две модели в памяти
        _single = new Mutex(true, @"Local\FemmeSouleAI.Desktop.Single", out var isFirst);

        if (!isFirst)
        {
            Shutdown();
            return;
        }

        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _single?.Dispose();
        base.OnExit(e);
    }
}
