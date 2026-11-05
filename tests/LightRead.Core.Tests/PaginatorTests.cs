using LightRead.Core.Text;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>确定性的假文本度量器：一个字符固定占一份宽度。真实实现换成字体度量即可。</summary>
internal sealed class FakeMeasurer : ITextMeasurer
{
    private readonly double _charWidth;

    public FakeMeasurer(double charWidth = 1.0, double lineHeight = 1.0)
    {
        _charWidth = charWidth;
        LineHeight = lineHeight;
        TextHeight = lineHeight;
    }

    public double LineHeight { get; }

    /// <summary>假字体默认没有行距：字高就等于行高，分页只按整行算。</summary>
    public double TextHeight { get; init; }

    public double MeasureWidth(string text, int start, int length) => length * _charWidth;
}

/// <summary>
/// 接缝二的另一半：分页。算法里唯一的不可确定性来自文本度量，抽掉它之后全部可以纯逻辑验证。
/// </summary>
public class PaginatorTests
{
    private static Paginator Paging() => new(new FakeMeasurer());

    [Fact]
    public void 页序列完整覆盖文本且首尾相接()
    {
        var text = new string('字', 100);

        var pages = Paging().Paginate(text, new PageBox(10, 3));

        Assert.Equal(4, pages.Count);
        Assert.Equal(0, pages[0].Start);
        Assert.Equal(text.Length, pages[^1].End);
        for (var i = 1; i < pages.Count; i++)
        {
            Assert.Equal(pages[i - 1].End, pages[i].Start);
        }
    }

    [Fact]
    public void 每页的行数不超过盒子高度允许的行数()
    {
        var text = string.Join("\n", Enumerable.Repeat("一二三四五", 10));

        var pages = Paging().Paginate(text, new PageBox(10, 3));

        Assert.Equal(4, pages.Count);
        Assert.Equal(text.Length, pages[^1].End);
    }

    [Fact]
    public void 空章也至少有一页()
    {
        Assert.Single(Paging().Paginate(string.Empty, new PageBox(10, 3)));
    }

    [Fact]
    public void 只有一个短段的章就是一页()
    {
        Assert.Single(Paging().Paginate("　　这是很短的一小段正文", new PageBox(20, 5)));
    }

    [Fact]
    public void 换行是硬换行()
    {
        var pages = Paging().Paginate("甲\n乙", new PageBox(10, 3));

        Assert.Single(pages);
        Assert.Equal(new TextPage(0, 3), pages[0]);
    }

    [Fact]
    public void 同一个阅读锚点在两种页面盒下反查到不同页号()
    {
        var text = new string('字', 100);
        var paginator = Paging();

        var narrow = paginator.Paginate(text, new PageBox(10, 3));
        var wide = paginator.Paginate(text, new PageBox(50, 3));

        Assert.Equal(1, Paginator.PageIndexForOffset(narrow, 45));
        Assert.Equal(0, Paginator.PageIndexForOffset(wide, 45));
    }

    [Fact]
    public void 反查页号会把越界的位置钳到有效范围()
    {
        var pages = Paging().Paginate(new string('字', 30), new PageBox(10, 3));

        Assert.Equal(0, Paginator.PageIndexForOffset(pages, -5));
        Assert.Equal(pages.Count - 1, Paginator.PageIndexForOffset(pages, 9999));
    }

    [Fact]
    public void 极窄的页面盒不会卡死且每页至少放一个字符()
    {
        var pages = Paging().Paginate(new string('字', 5), new PageBox(0.5, 0.5));

        Assert.Equal(5, pages.Count);
        Assert.Equal(5, pages[^1].End);
    }

    [Fact]
    public void 零高度的页面盒也至少放一行()
    {
        var pages = Paging().Paginate("甲乙丙", new PageBox(10, 0));

        Assert.Single(pages);
        Assert.Equal(3, pages[0].End);
    }

    [Fact]
    public void 空行不会产生没有内容的页()
    {
        const string text = "\n甲\n\n乙\n";

        var pages = Paging().Paginate(text, new PageBox(10, 3));

        Assert.All(pages, page => Assert.True(text.Substring(page.Start, page.Length).Trim().Length > 0));
        Assert.Equal(text.Length, pages[^1].End);
        Assert.Equal(2, pages.Count);
    }

    [Fact]
    public void 整页只剩空行时不单独成页()
    {
        // 正文刚好占满最后一页时，源站尾巴上那几个 <br> 留下的空行会另起一页——
        // 那一页在窗口上一个像素都画不出来，用户看到的就是“最后一页是空白”。
        const string text = "甲\n乙\n丙\n\n\n\n";

        var pages = Paging().Paginate(text, new PageBox(10, 3));

        Assert.Single(pages);
        Assert.Equal(0, pages[0].Start);
        Assert.Equal(6, pages[0].End);
    }

    [Fact]
    public void 窄盒子里换行符本身也占掉一次推进_不会死循环()
    {
        var text = "甲\n乙\n丙\n丁";
        var pages = Paging().Paginate(text, new PageBox(1, 1));

        Assert.Equal(text.Length, pages[^1].End);
        for (var i = 1; i < pages.Count; i++)
        {
            Assert.True(pages[i].Start > pages[i - 1].Start);
        }
    }
    [Fact]
    public void 第一页可以少装几行()
    {
        // 100 字 ÷ 每行 10 字 = 10 行；每页 3 行，第一页留 1 行的高度给章节名，只装 2 行。
        var text = new string('字', 100);

        var pages = Paging().Paginate(text, new PageBox(10, 3), firstPageReservedHeight: 1.0);

        Assert.Equal(4, pages.Count);          // 2 + 3 + 3 + 2
        Assert.Equal(20, pages[0].Length);     // 第一页两行
        Assert.Equal(0, pages[0].Start);
        Assert.Equal(text.Length, pages[^1].End);
        for (var i = 1; i < pages.Count; i++)
        {
            Assert.Equal(pages[i - 1].End, pages[i].Start);
        }
    }

    [Fact]
    public void 留零行时与原来逐页一致()
    {
        var text = new string('字', 100);

        var defaulted = Paging().Paginate(text, new PageBox(10, 3));
        var explicitZero = Paging().Paginate(text, new PageBox(10, 3), firstPageReservedHeight: 0);

        Assert.Equal(defaulted.Count, explicitZero.Count);
        for (var i = 0; i < defaulted.Count; i++)
        {
            Assert.Equal(defaulted[i], explicitZero[i]);
        }
    }

    [Fact]
    public void 留的高度再多也让第一页至少装一行()
    {
        // 防的是"容量算成 0 就永远翻不到下一页"这类死循环。
        var pages = Paging().Paginate(new string('字', 100), new PageBox(10, 3), firstPageReservedHeight: 99);

        Assert.NotEmpty(pages);
        Assert.True(pages[0].Length > 0);
        Assert.Equal(100, pages[^1].End);
    }
    [Fact]
    public void 段间距按行高计入每页容量()
    {
        // 每段一行、每行 10 字，行高 1；每页 3 行，段间距 = 1 行。
        // 于是"一行 + 间距 + 一行"正好占满一页。
        var text = "AAAAAAAAAA\nBBBBBBBBBB\nCCCCCCCCCC\nDDDDDDDDDD";

        var pages = Paging().Paginate(text, new PageBox(10, 3), paragraphSpacing: 1.0);

        Assert.Equal(2, pages.Count);
        // 第一页：两段（第二段前有 1 行间距，放不下第三段）
        Assert.Equal(2, CountLines(text, pages[0]));
        Assert.Equal(2, CountLines(text, pages[1]));
    }

    [Fact]
    public void 段间距为零时与原来逐页一致()
    {
        var text = "AAAAAAAAAA\nBBBBBBBBBB\nCCCCCCCCCC\nDDDDDDDDDD";

        var spaced = Paging().Paginate(text, new PageBox(10, 3), paragraphSpacing: 0);
        var plain = Paging().Paginate(text, new PageBox(10, 3));

        Assert.Equal(plain.Count, spaced.Count);
        for (var i = 0; i < plain.Count; i++)
        {
            Assert.Equal(plain[i], spaced[i]);
        }
    }

    [Fact]
    public void 段间距不会在页首留空隙()
    {
        // 第二页的第一行是段落开头，它前面不该再补一段间距——
        // 否则页首会出现一段谁也没要的空白，而且每页都会少装一行。
        var text = "AAAAAAAAAA\nBBBBBBBBBB\nCCCCCCCCCC\nDDDDDDDDDD";

        var pages = Paging().Paginate(text, new PageBox(10, 3), paragraphSpacing: 1.0);

        // 第二页从第 3 段开始（页首不留间距），所以能装下第 3、4 段
        Assert.Equal("CCCCCCCCCC", text.Substring(pages[1].Start, 10));
    }

    [Fact]
    public void 一行字放不下整行时_按字的实际高度再塞一行()
    {
        // 真实字体里字高比行距矮（16 号 YaHei 的字高约 20.3，配 1.5 倍行距是 24）。
        // 按整行收钱的话，页底剩下的那点高度（这里 2）明明够再写一行字，却被判成"放不下"，
        // 于是每页底下空一条谁也解释不了的空白——用户看到的就是"窗口下面明明还能放字"。
        var measurer = new FakeMeasurer(charWidth: 1, lineHeight: 5) { TextHeight = 2 };
        var text = new string('字', 100);

        var pages = new Paginator(measurer).Paginate(text, new PageBox(10, 12));

        // 字高 2 + 两个行距 5 + 5 = 12，正好三行；按整行算只有 12/5 = 2 行。
        Assert.Equal(30, pages[0].Length);
    }

    [Fact]
    public void 盒子比一行字还矮时也至少装一行()
    {
        // 字高被夹到盒高，所以第一行无条件上页——否则容量算成 0 就永远翻不动。
        var measurer = new FakeMeasurer(charWidth: 1, lineHeight: 5) { TextHeight = 4 };

        var pages = new Paginator(measurer).Paginate(new string('字', 100), new PageBox(10, 1.5));

        Assert.Equal(10, pages[0].Length);
    }

    [Fact]
    public void 章名按像素预留_只在第一页生效()
    {
        // 章名是"一段文字"，不是"整数行"：量出来 2.5 就留 2.5，
        // 取整成 3 行会把半行白扔，章节首页就比别的页少装一行。
        var measurer = new FakeMeasurer(charWidth: 1, lineHeight: 5) { TextHeight = 2 };
        var text = new string('字', 100);

        var pages = new Paginator(measurer).Paginate(text, new PageBox(10, 12), firstPageReservedHeight: 2.5);

        // 2.5 + 2 + 5 = 9.5 还能再放一行（9.5 + 5 > 12 放不下）→ 两行。
        Assert.Equal(20, pages[0].Length);
        // 第二页不再预留，满三行。
        Assert.True(pages[1].Length >= 30);
    }

    private static int CountLines(string text, TextPage page)
    {
        var slice = text.Substring(page.Start, page.Length);
        return slice.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
    }
}