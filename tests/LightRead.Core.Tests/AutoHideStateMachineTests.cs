using LightRead.Core.Behavior;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>
/// 接缝三：自动隐藏状态机。整张转移表的行为都可以不碰窗口对象直接验证。
/// </summary>
public class AutoHideStateMachineTests
{
    private static AutoHideStateMachine Started()
    {
        var machine = new AutoHideStateMachine();
        machine.Started();
        return machine;
    }

    [Fact]
    public void 启动后窗口可见但未武装()
    {
        Assert.Equal(ReadingVisibility.VisibleUnarmed, Started().Visibility);
    }

    [Fact]
    public void 未武装时鼠标离开不隐藏()
    {
        var machine = Started();

        machine.MouseLeft();

        Assert.Equal(ReadingVisibility.VisibleUnarmed, machine.Visibility);
    }

    [Fact]
    public void 鼠标进入后再离开就隐藏()
    {
        var machine = Started();

        machine.MouseEntered();
        Assert.Equal(ReadingVisibility.VisibleArmed, machine.Visibility);

        machine.MouseLeft();
        Assert.Equal(ReadingVisibility.Hidden, machine.Visibility);
    }

    [Fact]
    public void 隐藏时唤起会可见并重新武装()
    {
        var machine = Started();
        machine.MouseEntered();
        machine.MouseLeft();

        machine.Summoned();

        Assert.Equal(ReadingVisibility.VisibleArmed, machine.Visibility);
    }

    [Fact]
    public void 唤起之后鼠标移出立即隐藏_没有安全期()
    {
        var machine = Started();
        machine.MouseEntered();
        machine.MouseLeft();
        machine.Summoned();

        machine.MouseLeft();

        Assert.Equal(ReadingVisibility.Hidden, machine.Visibility);
    }

    [Fact]
    public void 总开关关闭时立刻隐藏并且无法唤起()
    {
        var machine = Started();

        machine.SetMasterSwitch(false);

        Assert.Equal(ReadingVisibility.Hidden, machine.Visibility);
        machine.Summoned();
        Assert.Equal(ReadingVisibility.Hidden, machine.Visibility);
    }

    [Fact]
    public void 总开关重新打开时仍然保持隐藏_需要三击才出现()
    {
        var machine = Started();
        machine.SetMasterSwitch(false);

        machine.SetMasterSwitch(true);

        Assert.Equal(ReadingVisibility.Hidden, machine.Visibility);
        machine.Summoned();
        Assert.Equal(ReadingVisibility.VisibleArmed, machine.Visibility);
    }

    [Fact]
    public void 隐藏状态下打开总开关不会让窗口出现()
    {
        var machine = Started();
        machine.MouseEntered();
        machine.MouseLeft();

        machine.SetMasterSwitch(false);
        machine.SetMasterSwitch(true);

        Assert.Equal(ReadingVisibility.Hidden, machine.Visibility);
    }

    [Fact]
    public void 强制隐藏与总开关无关()
    {
        var machine = Started();

        machine.ForceHide();

        Assert.Equal(ReadingVisibility.Hidden, machine.Visibility);
    }

    [Fact]
    public void 暂停期间鼠标离开不隐藏()
    {
        var machine = Started();
        machine.MouseEntered();
        machine.Suspend(HideSuspendReason.ManageWindowOpen);

        machine.MouseLeft();

        Assert.Equal(ReadingVisibility.VisibleArmed, machine.Visibility);
    }

    [Fact]
    public void 暂停解除时鼠标在窗口外就隐藏()
    {
        var machine = Started();
        machine.MouseEntered();
        machine.Suspend(HideSuspendReason.ManageWindowOpen);
        machine.MouseLeft();

        machine.Resume(HideSuspendReason.ManageWindowOpen, cursorInsideReadingWindow: false);

        Assert.Equal(ReadingVisibility.Hidden, machine.Visibility);
    }

    [Fact]
    public void 暂停解除时鼠标在窗口内就保持可见_不重放离开事件()
    {
        var machine = Started();
        machine.MouseEntered();
        machine.Suspend(HideSuspendReason.ManageWindowOpen);
        machine.MouseLeft();

        machine.Resume(HideSuspendReason.ManageWindowOpen, cursorInsideReadingWindow: true);

        Assert.Equal(ReadingVisibility.VisibleArmed, machine.Visibility);
    }

    [Fact]
    public void 多个暂停原因要全部解除才恢复自动隐藏()
    {
        var machine = Started();
        machine.MouseEntered();
        machine.Suspend(HideSuspendReason.ManageWindowOpen);
        machine.Suspend(HideSuspendReason.DraggingOrResizing);

        machine.Resume(HideSuspendReason.ManageWindowOpen, cursorInsideReadingWindow: false);
        machine.MouseLeft();
        Assert.Equal(ReadingVisibility.VisibleArmed, machine.Visibility);

        machine.Resume(HideSuspendReason.DraggingOrResizing, cursorInsideReadingWindow: false);
        Assert.Equal(ReadingVisibility.Hidden, machine.Visibility);
    }

    [Fact]
    public void 未武装的窗口即使暂停解除也不会隐藏()
    {
        var machine = Started();
        machine.Suspend(HideSuspendReason.ManageWindowOpen);

        machine.Resume(HideSuspendReason.ManageWindowOpen, cursorInsideReadingWindow: false);

        Assert.Equal(ReadingVisibility.VisibleUnarmed, machine.Visibility);
    }

    [Fact]
    public void 总开关关闭状态下暂停解除不会让窗口回来()
    {
        var machine = Started();
        machine.MouseEntered();
        machine.Suspend(HideSuspendReason.ManageWindowOpen);
        machine.SetMasterSwitch(false);

        machine.Resume(HideSuspendReason.ManageWindowOpen, cursorInsideReadingWindow: true);

        Assert.Equal(ReadingVisibility.Hidden, machine.Visibility);
    }
    [Fact]
    public void 解除一个没挂起过的原因不会把已武装的窗口藏起来()
    {
        // 启动时那一次就是这样：阅读页刚自动打开（已武装），紧接着 Start() 调 SyncKeepVisible，
        // 而常显本来就是关的、什么都没挂起——它却把状态改成了隐藏。窗口不跟着动，
        // 于是屏幕上留着一个「状态是隐藏」的窗口，鼠标怎么移都不再被理会。
        var machine = Started();
        machine.Summoned();

        machine.Resume(HideSuspendReason.KeepVisible, cursorInsideReadingWindow: false);

        Assert.Equal(ReadingVisibility.VisibleArmed, machine.Visibility);
    }

    [Fact]
    public void 真的挂起过再解除照旧按鼠标位置判定()
    {
        // 上一条不能把这条路挡住：真的挂起过、再解除，才是「鼠标在窗外就顺势隐藏」的时机。
        var machine = Started();
        machine.Summoned();
        machine.Suspend(HideSuspendReason.KeepVisible);

        machine.Resume(HideSuspendReason.KeepVisible, cursorInsideReadingWindow: false);

        Assert.Equal(ReadingVisibility.Hidden, machine.Visibility);
    }

}
