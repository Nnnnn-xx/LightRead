using LightRead.Core.Behavior;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>
/// 接缝：唤起用的三击。判据（间隔、半径、串首锚点）全在这里，不碰鼠标也不碰窗口。
/// </summary>
public class ClickStreakTests
{
    private const int Interval = 500;
    private const int RadiusX = 4;
    private const int RadiusY = 4;

    private static int Click(ClickStreak streak, long ticks, int x = 100, int y = 100) =>
        streak.Record(ticks, x, y, Interval, RadiusX, RadiusY);

    [Fact]
    public void 三下挨着就是第三击()
    {
        var streak = new ClickStreak();

        Assert.Equal(1, Click(streak, 1000));
        Assert.Equal(2, Click(streak, 1200));
        Assert.Equal(3, Click(streak, 1400));
    }

    [Fact]
    public void 间隔超过双击间隔就重新数()
    {
        var streak = new ClickStreak();

        Click(streak, 1000);
        Click(streak, 1200);

        Assert.Equal(1, Click(streak, 1200 + Interval + 1));
    }

    [Fact]
    public void 间隔正好等于双击间隔仍算同一串()
    {
        var streak = new ClickStreak();

        Click(streak, 1000);

        Assert.Equal(2, Click(streak, 1000 + Interval));
    }

    [Fact]
    public void 挪出双击半径就重新数()
    {
        var streak = new ClickStreak();

        Click(streak, 1000, 100, 100);

        Assert.Equal(1, Click(streak, 1200, 100 + RadiusX + 1, 100));
        Assert.Equal(1, Click(streak, 1400, 100, 100 + RadiusY + 1));
    }

    [Fact]
    public void 横纵各差一像素在边界内仍算同一串()
    {
        var streak = new ClickStreak();

        Click(streak, 1000, 100, 100);

        Assert.Equal(2, Click(streak, 1200, 100 + RadiusX, 100 - RadiusY));
    }

    /// <summary>
    /// 半径对串首算，不是对上一击：一路小步挪过去，每一步都与上一击贴得很近，
    /// 但累计已经出了圈——Windows 也是这么判的。
    /// </summary>
    [Fact]
    public void 一路小步挪动累计出圈就重新数()
    {
        var streak = new ClickStreak();

        Click(streak, 1000, 100, 100);
        Assert.Equal(2, Click(streak, 1100, 104, 100));
        Assert.Equal(1, Click(streak, 1200, 108, 100));
    }

    [Fact]
    public void 数到三之后继续点就是第四击而不是新的第一击()
    {
        var streak = new ClickStreak();

        Click(streak, 1000);
        Click(streak, 1100);
        Click(streak, 1200);

        Assert.Equal(4, Click(streak, 1300));
    }

    [Fact]
    public void 清掉之后从一击重新开始()
    {
        var streak = new ClickStreak();

        Click(streak, 1000);
        Click(streak, 1100);
        streak.Reset();

        Assert.Equal(0, streak.Count);
        Assert.Equal(1, Click(streak, 1200));
    }

    [Fact]
    public void 还没记过账时不会自己算成一串()
    {
        Assert.Equal(0, new ClickStreak().Count);
    }
}
