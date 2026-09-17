using System.IO;
using System.Windows;
using LightRead.App.Services;

namespace LightRead.App;

public partial class App : Application
{
    private const string MutexName = "LightRead.SingleInstance.v1";
    private const string ActivateEventName = "LightRead.SingleInstance.Activate.v1";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _activateSignal;
    private RegisteredWaitHandle? _activateWait;
    private AppHost? _host;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 这个程序不进任务栏、不进托盘，崩了不会有任何提示——所以必须留下痕迹。
        DispatcherUnhandledException += (_, args) => LogCrash(args.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, args) => LogCrash(args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) => LogCrash(args.Exception);

        _instanceMutex = new Mutex(initiallyOwned: true, MutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            // 已经有实例在跑：叫它一声，然后自己退场。
            if (EventWaitHandle.TryOpenExisting(ActivateEventName, out var existing))
            {
                existing.Set();
                existing.Dispose();
            }

            Shutdown();
            return;
        }

        _activateSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        _activateWait = ThreadPool.RegisterWaitForSingleObject(
            _activateSignal,
            (_, _) => Dispatcher.Invoke(() => _host?.Summon()),
            state: null,
            millisecondsTimeOutInterval: -1,
            executeOnlyOnce: false);

        _host = new AppHost();
        _host.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // 临走把最后一次进度发出去，并且等它落地（最多一秒，见 AppHost.ProgressFlushWait）。
        // 它若要失败，也绝不能让后面的 Dispose 被跳过——
        // 那里面摘的是全局鼠标钩子，漏摘的后果是全机器的鼠标都卡在它的超时上。
        try
        {
            _host?.FlushProgressAndWait();
        }
        catch (Exception ex)
        {
            LogCrash(ex);
        }

        _host?.Dispose();
        _activateWait?.Unregister(null);
        _activateSignal?.Dispose();
        _instanceMutex?.ReleaseMutex();
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }

    /// <summary>把崩溃写到 exe 同目录的 crash.log。这个程序平时看不见，出事时必须留证据。</summary>
    private static void LogCrash(Exception? exception)
    {
        if (exception is null)
        {
            return;
        }

        try
        {
            var path = Path.Combine(
                Path.GetDirectoryName(Environment.ProcessPath) ?? ".",
                "crash.log");
            File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (Exception)
        {
            // 记日志本身失败就算了。
        }
    }
}

