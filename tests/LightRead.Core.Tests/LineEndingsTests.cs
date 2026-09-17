using LightRead.Core.Text;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>
/// 接缝外的纯函数：行尾归一。
///
/// 必须发生在规则匹配与正文清洗的共同上游：.NET 的 Multiline 只把 \n 当行终止符，
/// 而内置目录规则几乎全部以 $ 结尾。不归一的话，被 . 吃掉的 \r 会进到标题里，
/// 章节的起始偏移就会一章一章地累积漂移。
/// </summary>
public class LineEndingsTests
{
    [Fact]
    public void CRLF归一成LF()
        => Assert.Equal("一\n二", LineEndings.ToLf("一\r\n二"));

    [Fact]
    public void 孤立的CR也归一成LF()
        => Assert.Equal("一\n二", LineEndings.ToLf("一\r二"));

    [Fact]
    public void 已经是LF的原样不动()
        => Assert.Equal("一\n二", LineEndings.ToLf("一\n二"));

    [Fact]
    public void 混合行尾一起归一()
        => Assert.Equal("一\n二\n三\n四", LineEndings.ToLf("一\r\n二\r三\n四"));

    [Fact]
    public void 连续空行不被合并()
        => Assert.Equal("一\n\n二", LineEndings.ToLf("一\r\n\r\n二"));

    [Fact]
    public void 没有行尾的文本原样返回()
        => Assert.Equal("一整段", LineEndings.ToLf("一整段"));

    [Fact]
    public void 再归一一次结果不变()
    {
        var once = LineEndings.ToLf("一\r\n二\r三");

        Assert.Equal(once, LineEndings.ToLf(once));
    }
}
