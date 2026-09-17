using LightRead.Core.Sources;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>
/// 接缝外的纯函数：没有封面的书在书架上拿书名当图标——显示哪几个字、怎么断行。
///
/// 这是一条实打实的取舍（最多几个字、超了怎么办、几行几个字），留在界面里就只能靠手点验证。
/// </summary>
public class CoverLabelTests
{
    [Fact]
    public void 五个字以内原样给出来()
    {
        Assert.Equal(["红楼梦"], CoverLabel.Lines("红楼梦"));
    }

    [Fact]
    public void 超过三个字就断行每行最多三个()
    {
        Assert.Equal(["一二三", "四五"], CoverLabel.Lines("一二三四五"));
    }

    [Fact]
    public void 超过五个字只留前五个再加省略号()
    {
        Assert.Equal(["盗墓笔", "记：…"], CoverLabel.Lines("盗墓笔记：沙海系列1-4"));
    }

    [Fact]
    public void 书名前后的空白不算()
    {
        Assert.Equal(["红楼梦"], CoverLabel.Lines("  红楼梦  "));
    }

    [Fact]
    public void 空书名给一个占位()
    {
        Assert.Equal([CoverLabel.Placeholder], CoverLabel.Lines(string.Empty));
        Assert.Equal([CoverLabel.Placeholder], CoverLabel.Lines("   "));
    }

    [Fact]
    public void 按文字元素取字不会把扩展区的字切一半()
    {
        // U+20000 在 UTF-16 里占两个 char：按 char 取前五个会把开头那个字切成半个。
        var lines = CoverLabel.Lines("\U00020000一二三四五六");

        Assert.Equal(["\U00020000一二", "三四…"], lines);

        // 切坏了会留下半个代理项，解码出来就是 U+FFFD。
        Assert.All(lines, line => Assert.DoesNotContain('\uFFFD', line));
    }
}
