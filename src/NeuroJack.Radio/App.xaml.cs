using System.Windows;

namespace NeuroJack.Radio;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        int? exit = RadioHost.Start(e.Args, this);
        if (exit.HasValue)
            Shutdown(exit.Value);
    }
}
