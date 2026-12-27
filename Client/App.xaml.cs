using System.Threading;
using System.Windows;

namespace Dots;
public partial class App : Application
{
    EventWaitHandle? reopen;
    RegisteredWaitHandle? registration;

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args is ["--install", var parent] && int.TryParse(parent, out int oldPid))
        {
            Shutdown(Dots.MainWindow.InstallUpdate(oldPid));
            return;
        }
        if (e.Args is ["--tray", "--after-update", var id] && int.TryParse(id, out int pid))
        {
            try { using var previous = System.Diagnostics.Process.GetProcessById(pid); previous.WaitForExit(10000); }
            catch (System.ArgumentException) { }
        }
        reopen = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Dots.Reopen.v1", out bool first);
        if (!first)
        {
            if (e.Args is not ["--tray"]) reopen.Set();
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
