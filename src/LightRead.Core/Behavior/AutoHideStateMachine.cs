namespace LightRead.Core.Behavior;

/// <summary>阅读窗当前应有的显示状态。</summary>
public enum ReadingVisibility
{
    Hidden,
    /// <summary>可见，但还没等到鼠标第一次进入，所以鼠标离开不会触发隐藏。</summary>
    VisibleUnarmed,
    /// <summary>可见且已武装：鼠标一离开就隐藏。</summary>
    VisibleArmed,
}

/// <summary>会暂停自动隐藏的交互。全部解除之前自动隐藏不生效。</summary>
public enum HideSuspendReason
{
    ManageWindowOpen,
    DraggingOrResizing,

    /// <summary>常显：阅读页不随鼠标移开而隐藏。开着就一直挂着。</summary>
    KeepVisible,

}

/// <summary>
/// 阅读窗显隐的唯一裁决者。不接触任何窗口对象，因此整张转移表都可以直接验证。
/// 调用方每次操作之后读 <see cref="Visibility"/> 并把窗口同步过去。
/// </summary>
public sealed class AutoHideStateMachine
{
    private readonly HashSet<HideSuspendReason> _suspensions = new();

    public AutoHideStateMachine(bool masterSwitchOn = true)
    {
        MasterSwitchOn = masterSwitchOn;
    }

    public bool MasterSwitchOn { get; private set; }

    public ReadingVisibility Visibility { get; private set; } = ReadingVisibility.Hidden;

    public bool IsSuspended => _suspensions.Count > 0;

    /// <summary>程序启动：可见，但未武装，等鼠标第一次进入。</summary>
    public void Started() => Visibility = ReadingVisibility.VisibleUnarmed;

    public void MouseEntered()
    {
        if (Visibility != ReadingVisibility.Hidden)
        {
            Visibility = ReadingVisibility.VisibleArmed;
        }
    }

    public void MouseLeft()
    {
        if (Visibility == ReadingVisibility.VisibleArmed && !IsSuspended)
        {
            Visibility = ReadingVisibility.Hidden;
        }
    }

    /// <summary>在唤起区内三击。总开关关闭时完全无效。</summary>
    public void Summoned()
    {
        if (!MasterSwitchOn)
        {
            return;
        }

        Visibility = ReadingVisibility.VisibleArmed;
    }

    /// <summary>切换总开关。关闭时立刻隐藏；重新打开时窗口不会自己出现，要等三击。</summary>
    public void SetMasterSwitch(bool on)
    {
        MasterSwitchOn = on;
        if (!on)
        {
            Visibility = ReadingVisibility.Hidden;
        }
    }

    /// <summary>取色模式等场景下的强制隐藏，与总开关状态无关。</summary>
    public void ForceHide() => Visibility = ReadingVisibility.Hidden;

    public void Suspend(HideSuspendReason reason) => _suspensions.Add(reason);

    /// <summary>
    /// 解除一个暂停原因。全部解除时按鼠标的实际位置判定，而不重放之前的离开事件——
    /// 这样既不会出现"鼠标早已走远、窗口却永久驻留"，也不会在关掉设置的瞬间无故消失。
    ///
    /// 它本来就没被挂起时什么都不做。这一条不是防手滑："解除一个不存在的挂起"顺手把已武装的
    /// 窗口改成隐藏，而这里并不负责同步窗口——于是窗口留在屏幕上、状态却是隐藏，
    /// 而鼠标事件全部都先看状态（<c>OnMouseMoved</c> 第一件事就是这个），从此再也不被理会。
    /// 启动时那一次就是这样：阅读页刚自动打开（已武装），紧接着的 SyncKeepVisible 把
    /// 本来就关着的常显又"解除"了一遍。
    /// </summary>
    public void Resume(HideSuspendReason reason, bool cursorInsideReadingWindow)
    {
        if (!_suspensions.Remove(reason))
        {
            return;
        }

        if (IsSuspended || !MasterSwitchOn || Visibility != ReadingVisibility.VisibleArmed)
        {
            return;
        }

        if (!cursorInsideReadingWindow)
        {
            Visibility = ReadingVisibility.Hidden;
        }
    }
}
