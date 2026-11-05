using LightRead.Core.Config;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>Ctrl+滚轮改字号的算术：一格一级、攒零碎增量、夹在 6–200。</summary>
public sealed class FontZoomTests
{
    [Fact]
    public void 一格滚轮走一级()
    {
        var accumulated = 0d;

        Assert.Equal(1, FontZoom.NotchStep(ref accumulated, FontZoom.NotchDelta));
        Assert.Equal(0, accumulated);

        Assert.Equal(-1, FontZoom.NotchStep(ref accumulated, -FontZoom.NotchDelta));
    }

    [Fact]
    public void 触控板的零碎增量攒够一格才走()
    {
        var accumulated = 0d;

        Assert.Equal(0, FontZoom.NotchStep(ref accumulated, 40));
        Assert.Equal(0, FontZoom.NotchStep(ref accumulated, 40));
        Assert.Equal(0, FontZoom.NotchStep(ref accumulated, 30));

        // 40 + 40 + 30 + 40 = 150：够一格，余 30 留给下一次。
        Assert.Equal(1, FontZoom.NotchStep(ref accumulated, 40));
        Assert.Equal(30, accumulated, 6);
    }

    [Fact]
    public void 猛滑一次可以连走几级()
    {
        var accumulated = 0d;

        Assert.Equal(3, FontZoom.NotchStep(ref accumulated, FontZoom.NotchDelta * 3));
        Assert.Equal(0, accumulated);
    }

    [Fact]
    public void 字号夹在设置页允许的范围里()
    {
        Assert.Equal(FontZoom.Min, FontZoom.Clamp(1));
        Assert.Equal(FontZoom.Max, FontZoom.Clamp(400));
    }

    [Fact]
    public void 非法增量只当没滚()
    {
        var accumulated = 100d;

        Assert.Equal(0, FontZoom.NotchStep(ref accumulated, double.NaN));
        Assert.Equal(0, FontZoom.NotchStep(ref accumulated, double.PositiveInfinity));
        Assert.Equal(100, accumulated);
    }

    [Fact]
    public void 开关默认关闭()
    {
        Assert.False(new BehaviorConfig().CtrlWheelAdjustsFontSize);
    }
}
