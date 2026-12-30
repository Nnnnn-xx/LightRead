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

    /// <summary>单实例互斥体是不是真的属于本进程。第二个实例拿到的是「已存在」的那个，它不拥有。</summary>
    private bool _ownsInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 这个程序不进任务栏、不进托盘，崩了不会有任何提示——所以必须留下痕迹。
        DispatcherUnhandledException += (_, args) => LogCrash(args.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, args) => LogCrash(args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) => LogCrash(args.Exception);

        // 提权重启出来的那个自己：先等旧进程把手里的单实例让出来，否则会把自己认成
        // 「第二个实例」——发个信号然后退出，两个都没了。
        if (Elevation.RestartParentId(e.Args) is { } parentId)
        {
            Elevation.WaitForExit(parentId, TimeSpan.FromSeconds(10));
        }

        _instanceMutex = new Mutex(initiallyOwned: true, MutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            // 已经有实例在跑：叫它一声，然后自己退场。
            SignalRunningInstance(canRetryElevated: Elevation.RestartParentId(e.Args) is null);
            Shutdown();
            return;
        }

        _ownsInstance = true;

        _activateSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        _activateWait = ThreadPool.RegisterWaitForSingleObject(
            _activateSignal,
            (_, _) => Dispatcher.Invoke(() => _host?.Summon()),
            state: null,
            millisecondsTimeOutInterval: -1,
            executeOnlyOnce: false);

        _host = new AppHost();

        // 设置里要管理员、而这一次不是：以管理员身份重启一次自己。
        // 清单里刻意不写 requireAdministrator——那是每次启动都弹 UAC，而平时并不需要管理员。
        // 提权被取消就不再纠缠：这一次按普通权限跑，并在设置页里说清楚，
        // 免得「勾了却没生效」和「程序坏了」分不出来。
        if (_host.Behavior.RunAsAdministrator && !Elevation.IsElevated)
        {
            if (TryRestartElevated())
            {
                return;
            }

            _host.ElevationDeclined = true;
        }

        _host.Start();
    }

    /// <summary>
    /// 叫醒已经在跑的那个实例（让它把管理窗还回来）。
    ///
    /// 主实例提权时，普通权限打不开它创建的那个事件对象（跨完整性级别会被拒）——那就用一次
    /// 提权重启把这次信号送过去。提权被取消就算了：这不是错误，只是这一次叫不动它。
    /// </summary>
    private static void SignalRunningInstance(bool canRetryElevated)
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(ActivateEventName, out var existing))
            {
                existing.Set();
                existing.Dispose();
            }
        }
        catch (UnauthorizedAccessException)
        {
            // 主实例是提权的：普通权限打不开它创建的事件对象（跨完整性级别会被拒）。
            // 用一次提权重启把这次信号送过去——不然「再启动一次 exe 找回管理窗」在开了提权之后
            // 就成了死路。提权被取消也就算了：这不是错误，只是这一次叫不动它。
            if (canRetryElevated)
            {
                Elevation.TryRelaunchElevated(Environment.ProcessId);
            }
        }
    }

    /// <summary>以管理员身份重启本程序（会弹一次 UAC）。返回 false 表示用户在 UAC 里点了「否」。</summary>
    internal static bool TryRestartElevated() => Current is App app && app.RestartElevated();

    private bool RestartElevated()
    {
        if (!Elevation.TryRelaunchElevated(Environment.ProcessId))
        {
            return false;
        }

        // 提权那个自己会等本进程退场（见 OnStartup 开头），所以这里必须真的退。
        Shutdown();
        return true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // 临走把最后一次进度发出去，并且等它落地（最多十秒，见 AppHost.ProgressFlushWait）。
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

        try
        {
            // 配置与阅读记录平时在后台落盘；退出前把最后排队的那一版同步写完。
            _host?.FlushPendingWrites();
        }
        catch (Exception ex)
        {
            LogCrash(ex);
        }

        _host?.Dispose();
        _activateWait?.Unregister(null);
        _activateSignal?.Dispose();
        if (_ownsInstance)
        {
            // 只有抢到单实例的那个进程拥有它。第二个实例拿到的是 createdNew == false，
            // 对它调用 ReleaseMutex 会抛 ApplicationException——「再启动一次 exe 找回管理窗」
            // 这条路每次退出都会留下一条 crash.log，就是这个原因。
            _instanceMutex?.ReleaseMutex();
        }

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

