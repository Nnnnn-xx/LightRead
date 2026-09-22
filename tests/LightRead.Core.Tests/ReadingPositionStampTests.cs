using LightRead.Core.Progress;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>
/// 位置时间的规则：<b>时间属于进度本身，而不是落盘动作</b>。锚点没变就沿用达到它的时间；
/// 锚点变了——从服务端采纳来的带对方的时间，本机自己走到的取当前时间。
///
/// 这条规则决定「取较晚的一份」里谁赢：写错的代价是挂机的一方看起来比谁都新，
/// 于是赢过真正读得更晚的另一方，把对方的位置拽回来。
/// </summary>
public sealed class ReadingPositionStampTests
{
    private const long Now = 1_700_000_000_000;

    private const long Origin = 1_600_000_000_000;

    [Fact]
    public void 锚点未变化时沿用原时间()
    {
        var anchor = new ReadingAnchor(3, 120);

        Assert.Equal(
            1000,
            ReadingPositionStamp.Resolve(anchor, anchor, 1000, ReadingPositionStamp.NoOrigin, Now));
    }

    [Fact]
    public void 锚点未变化时来源时间不参与()
    {
        // 位置没变就是「还在读这一页」：哪怕这次是采纳来的位置、或别的时机触发的落盘，也还是原时间。
        var anchor = new ReadingAnchor(3, 120);

        Assert.Equal(1000, ReadingPositionStamp.Resolve(anchor, anchor, 1000, Origin, Now));
    }

    [Fact]
    public void 锚点变化且来源有时间时用来源时间()
    {
        // 采纳服务端那份：它在对方那儿是什么时候读到的，就记那个时间。
        Assert.Equal(
            Origin,
            ReadingPositionStamp.Resolve(new ReadingAnchor(4, 0), new ReadingAnchor(3, 120), 1000, Origin, Now));
    }

    [Fact]
    public void 锚点变化且来源没有时间时用当前时间()
    {
        // 本机自己走到的位置：翻页、跳章、换目录规则后迁移。
        Assert.Equal(
            Now,
            ReadingPositionStamp.Resolve(
                new ReadingAnchor(3, 200),
                new ReadingAnchor(3, 120),
                1000,
                ReadingPositionStamp.NoOrigin,
                Now));
    }

    [Fact]
    public void 首次写入时本机走到的用当前时间采纳来的用对方时间()
    {
        Assert.Equal(
            Now,
            ReadingPositionStamp.Resolve(
                new ReadingAnchor(3, 120),
                previous: null,
                previousTime: null,
                ReadingPositionStamp.NoOrigin,
                Now));

        Assert.Equal(
            Origin,
            ReadingPositionStamp.Resolve(
                new ReadingAnchor(3, 120),
                previous: null,
                previousTime: null,
                Origin,
                Now));
    }

    [Fact]
    public void 有锚点但缺时间时仍取当前时间()
    {
        // 位置与时间本该成对；缺一个就当作没有凭据，无从沿用。
        var anchor = new ReadingAnchor(3, 120);

        Assert.Equal(
            Now,
            ReadingPositionStamp.Resolve(anchor, anchor, previousTime: null, ReadingPositionStamp.NoOrigin, Now));
    }
}
