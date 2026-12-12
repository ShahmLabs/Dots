using System.Threading;
using System.Windows;

namespace Dots;
public partial class App : Application
{
    EventWaitHandle? reopen;
    RegisteredWaitHandle? registration;

    protected override void OnStartup(StartupEventArgs e)
    {
        reopen = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Dots.Reopen.v1", out bool first);
        if (!first)
        {
            reopen.Set();
            Shutdown();
            return;
        }
        base.OnStartup(e);
        registration = ThreadPool.RegisterWaitForSingleObject(reopen, (_, _) =>
            Dispatcher.InvokeAsync(() => (MainWindow as Dots.MainWindow)?.Open()), null, Timeout.Infinite, false);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        registration?.Unregister(null);
        reopen?.Dispose();
        base.OnExit(e);
    }
}
