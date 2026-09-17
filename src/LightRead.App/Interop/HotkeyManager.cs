using System.Windows.Interop;
using LightRead.Core.Config;

namespace LightRead.App.Interop;

internal enum HotkeyAction
{
    MasterSwitch,

    /// <summary>
    /// 唤起管理窗。与总开关同级：阅读窗藏着的时候也得能按——管理窗不在任务栏，
    /// 没有全局热键就只能靠再启动一次 exe 把它找回来。
    /// 总开关关闭时由 AppHost 挡下来。
    /// </summary>
    ManageWindow,
    PreviousPage,
    NextPage,
    PreviousChapter,
    NextChapter,

    /// <summary>只在取色期间存在：按 Esc 取消取色。</summary>
    CancelPick,
}

/// <summary>
/// 六个全局快捷键。跑在一个隐藏的消息窗口上，所以跟两个可见窗口是不是显示着完全无关——
/// 总开关与管理窗两个是常驻的：一个能把被关掉的阅读窗放回来，
/// 一个能把不在任务栏的管理窗叫回来。
/// </summary>
internal sealed class HotkeyManager : IDisposable
{
    private static readonly HotkeyAction[] NavigationActions =
    [
        HotkeyAction.PreviousPage,
        HotkeyAction.NextPage,
        HotkeyAction.PreviousChapter,
        HotkeyAction.NextChapter,
    ];

    private readonly Dictionary<int, HotkeyAction> _byId = new();
    private readonly Dictionary<HotkeyAction, int> _ids = new();
    private readonly HashSet<HotkeyAction> _registered = [];
    private readonly HwndSource _sink;
    private int _nextId = 1;
    private BehaviorConfig? _applied;
    private bool _suspended;

    public HotkeyManager()
    {
        var parameters = new HwndSourceParameters("LightRead.HotkeySink")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0,
            ParentWindow = NativeMethods.HwndMessage,
        };

        _sink = new HwndSource(parameters);
        _sink.AddHook(OnMessage);
    }

    /// <summary>按动作名报告被按下的键。</summary>
    public Action<HotkeyAction>? Pressed { get; set; }

    public IReadOnlyList<string> Failures { get; private set; } = [];

    /// <summary>用一份行为配置重装所有快捷键。返回注册失败的键位描述。</summary>
    public IReadOnlyList<string> Apply(BehaviorConfig behavior)
    {
        UnregisterAll();

        var failures = new List<string>();
        Bind(HotkeyAction.MasterSwitch, behavior.MasterSwitchHotkey, failures);
        Bind(HotkeyAction.ManageWindow, behavior.ManageWindowHotkey, failures);
        Bind(HotkeyAction.PreviousPage, behavior.PreviousPageHotkey, failures);
        Bind(HotkeyAction.NextPage, behavior.NextPageHotkey, failures);
        Bind(HotkeyAction.PreviousChapter, behavior.PreviousChapterHotkey, failures);
        Bind(HotkeyAction.NextChapter, behavior.NextChapterHotkey, failures);

        _applied = behavior;
        Failures = failures;
        return failures;
    }

    /// <summary>
    /// 翻页翻章那几个只在阅读窗可见的时候拿在手上——否则它们会在你根本没阅读的时候
    /// 抢走系统里的按键。总开关与管理窗不在这里面：它们永远注册着。
    /// </summary>
    public void SetNavigationEnabled(bool enabled)
    {
        // 录入期间所有热键都被摘掉了，这时候不要按可见性把它们装回来。
        if (_suspended)
        {
            return;
        }

        foreach (var action in NavigationActions)
        {
            if (!_ids.TryGetValue(action, out var id))
            {
                continue;
            }

            if (enabled)
            {
                if (_registered.Add(action))
                {
                    // 之前被让出去过，这里要重新抢回来。
                    var behavior = _applied;
                    if (behavior is not null && TryRegister(id, action, behavior))
                    {
                        continue;
                    }
                }
            }
            else if (_registered.Remove(action))
            {
                NativeMethods.UnregisterHotKey(_sink.Handle, id);
            }
        }
    }

    public void Dispose()
    {
        UnregisterAll();
        _sink.RemoveHook(OnMessage);
        _sink.Dispose();
    }

    private void Bind(HotkeyAction action, string? gestureText, List<string> failures)
    {
        if (!_ids.TryGetValue(action, out var id))
        {
            id = _nextId++;
            _ids[action] = id;
            _byId[id] = action;
        }

        if (!HotkeyGesture.TryParse(gestureText, out var gesture))
        {
            failures.Add($"{Describe(action)}：{gestureText} 不是合法的键位");
            return;
        }

        _registered.Add(action);
        if (NativeMethods.RegisterHotKey(_sink.Handle, id, gesture.Modifiers, gesture.VirtualKey))
        {
            return;
        }

        _registered.Remove(action);
        failures.Add($"{Describe(action)}：{gestureText} 已经被别的程序占用了");
    }

    private bool TryRegister(int id, HotkeyAction action, BehaviorConfig behavior)
    {
        var text = action switch
        {
            HotkeyAction.ManageWindow => behavior.ManageWindowHotkey,
            HotkeyAction.PreviousPage => behavior.PreviousPageHotkey,
            HotkeyAction.NextPage => behavior.NextPageHotkey,
            HotkeyAction.PreviousChapter => behavior.PreviousChapterHotkey,
            HotkeyAction.NextChapter => behavior.NextChapterHotkey,
            _ => behavior.MasterSwitchHotkey,
        };

        return HotkeyGesture.TryParse(text, out var gesture) &&
               NativeMethods.RegisterHotKey(_sink.Handle, id, gesture.Modifiers, gesture.VirtualKey);
    }

    /// <summary>
    /// 取色时临时把 Esc 绑成"取消"。复用 Bind，所以走的是同一套 id 分配与解析。
    /// 用完必须调 <see cref="ReleaseCancelKey"/>：注册期间 Esc 会被全系统吞掉，
    /// 忘了释放就是系统级故障。
    /// </summary>
    public bool RegisterCancelKey()
    {
        var failures = new List<string>();
        Bind(HotkeyAction.CancelPick, "Escape", failures);
        return failures.Count == 0;
    }

    /// <summary>释放取色期间临时占用的 Esc。</summary>
    public void ReleaseCancelKey()
    {
        if (!_ids.TryGetValue(HotkeyAction.CancelPick, out var id))
        {
            return;
        }

        NativeMethods.UnregisterHotKey(_sink.Handle, id);
        _registered.Remove(HotkeyAction.CancelPick);
    }

    public void UnregisterAll()
    {
        foreach (var id in _ids.Values)
        {
            NativeMethods.UnregisterHotKey(_sink.Handle, id);
        }

        _registered.Clear();
    }

    /// <summary>
    /// 录入快捷键期间把所有全局热键摘掉。否则你在捕获框里按到已经设过的组合，
    /// 那个功能会真的被触发一次——最要命的是总开关，一按下去阅读窗就没了。
    /// </summary>
    public void Suspend()
    {
        _suspended = true;
        UnregisterAll();
    }

    public void Resume()
    {
        _suspended = false;
        if (_applied is not null)
        {
            Apply(_applied);
        }
    }

    private static string Describe(HotkeyAction action) => action switch
    {
        HotkeyAction.MasterSwitch => "总开关",
        HotkeyAction.ManageWindow => "管理窗",
        HotkeyAction.PreviousPage => "上一页",
        HotkeyAction.NextPage => "下一页",
        HotkeyAction.PreviousChapter => "上一章",
        _ => "下一章",
    };

    private IntPtr OnMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != NativeMethods.WmHotkey)
        {
            return IntPtr.Zero;
        }

        if (_byId.TryGetValue(wParam.ToInt32(), out var action))
        {
            handled = true;
            Pressed?.Invoke(action);
        }

        return IntPtr.Zero;
    }
}
