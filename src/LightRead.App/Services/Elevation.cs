using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;

namespace LightRead.App.Services;

/// <summary>
/// 「以管理员身份重新启动自己」这件事的全部机件。
///
/// exe 的清单刻意不写 <c>requireAdministrator</c>：那是每次启动都弹一次 UAC，而这个程序平时
/// 并不需要管理员——只有要盖住以管理员身份运行的程序（很多游戏）时才需要同级别。所以这件事
/// 做成设置页里的一个开关，由用户自己打钩；启动时由这里判断一次。
/// </summary>
internal static class Elevation
{
    /// <summary>带着它启动，说明「我是被提权重启出来的，先等旧进程退场」。</summary>
    public const string RestartArgument = "--elevated-restart";

    /// <summary>
    /// 当前进程是不是已经提权。管理员账户下"没提权"同样返回 false——令牌里的 Administrators
    /// 是 deny-only 的，这正好是我们要问的那个问题。
    /// </summary>
    public static bool IsElevated
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    /// <summary>
    /// 以管理员身份重新启动自己。返回 false 表示用户在 UAC 里点了「否」（或系统不允许提权）。
    /// 返回 true 之后调用方必须真的退出自己：两个实例会抢同一份配置与同一个单实例。
    /// </summary>
    public static bool TryRelaunchElevated(int waitForProcessId)
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
        {
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo(exe, $"{RestartArgument} {waitForProcessId}")
            {
                UseShellExecute = true,
                Verb = "runas",
            });
            return true;
        }
        catch (Win32Exception)
        {
            // UAC 里点了「否」（ERROR_CANCELLED），或这台机器根本不允许提权。
            // 两种都只是「这一次没提成」，不是错误。
            return false;
        }
    }

    /// <summary>取出 <c>--elevated-restart &lt;pid&gt;</c> 里的那个 pid；没有这个参数就返回 null。</summary>
    public static int? RestartParentId(IReadOnlyList<string> arguments)
    {
        for (var i = 0; i < arguments.Count - 1; i++)
        {
            if (arguments[i] == RestartArgument && int.TryParse(arguments[i + 1], out var processId))
            {
                return processId;
            }
        }

        return null;
    }

    /// <summary>
    /// 等旧进程退场。必须在抢单实例之前等：旧进程还握着那份互斥体，不等就会把自己
    /// 认成「第二个实例」——发个信号然后退出，于是两个都没了。
    /// </summary>
    public static void WaitForExit(int processId, TimeSpan timeout)
    {
        try
        {
            using var parent = Process.GetProcessById(processId);
            parent.WaitForExit((int)timeout.TotalMilliseconds);
        }
        catch (ArgumentException)
        {
            // 旧进程已经没了——正是这里要的结果。
        }
    }
}
