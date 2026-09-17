using LightRead.Core.Library;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>
/// 接缝外的纯函数：一条目录规则都匹配不上时的兜底切分。
/// 10 KB 这个量级来自参考实现，单位换成了字符——按字节切会让同一本书
/// 因编码不同而切出相差约 1.5 倍的块（见 spec 的目录规则一节）。
/// </summary>
public class TxtChapterSplitterTests
{
    [Fact]
    public void 短文本整本切成一节()
    {
        const string text = "第一章 开始\n正文内容";

        var chapters = TxtChapterSplitter.Split(text);

        var only = Assert.Single(chapters);
        Assert.Equal("第 1 节", only.Title);
        Assert.Equal(0, only.Start);
        Assert.Equal(text.Length, only.End);
    }

    [Fact]
    public void 空文本切成空列表()
        => Assert.Empty(TxtChapterSplitter.Split(string.Empty));

    [Fact]
    public void 章节首尾相接并且覆盖全文()
    {
        var text = BuildParagraphs(300);

        var chapters = TxtChapterSplitter.Split(text);

        Assert.True(chapters.Count > 1, "三万字以上的文本应该被切成多节");
        Assert.Equal(0, chapters[0].Start);
        Assert.Equal(text.Length, chapters[^1].End);
        for (var i = 0; i < chapters.Count; i++)
        {
            Assert.Equal(i, chapters[i].Index);
            Assert.Equal($"第 {i + 1} 节", chapters[i].Title);
            if (i > 0)
            {
                Assert.Equal(chapters[i - 1].End, chapters[i].Start);
            }
        }
    }

    [Fact]
    public void 每节都不超过上限且不会短得离谱()
    {
        var text = BuildParagraphs(300);

        foreach (var chapter in TxtChapterSplitter.Split(text))
        {
            var length = chapter.End - chapter.Start;
            Assert.True(length <= 10240, $"第 {chapter.Index + 1} 节有 {length} 字，超过了上限");

            // 最后一节是余数；其余每节都在窗口内断开，所以不会低于窗口下界。
            if (chapter.Index < 2)
            {
                Assert.True(length >= 8192, $"第 {chapter.Index + 1} 节只有 {length} 字，断得太靠前");
            }
        }
    }

    [Fact]
    public void 在没有换行的超长文本里硬切在上限处()
    {
        var text = new string('字', 20000);

        var chapters = TxtChapterSplitter.Split(text);

        Assert.Equal(2, chapters.Count);
        Assert.Equal(0, chapters[0].Start);
        Assert.Equal(10240, chapters[0].End);
        Assert.Equal(10240, chapters[1].Start);
        Assert.Equal(20000, chapters[1].End);
    }

    [Fact]
    public void 切点落在换行之后()
    {
        var text = BuildParagraphs(300);

        var chapters = TxtChapterSplitter.Split(text);

        for (var i = 0; i < chapters.Count - 1; i++)
        {
            Assert.Equal('\n', text[chapters[i].End - 1]);
        }
    }

    // 每段 100 字、段间一个换行。段长固定，切点才是可预期的。
    private static string BuildParagraphs(int count) =>
        string.Join('\n', Enumerable.Range(0, count).Select(i => new string((char)('一' + (i % 20)), 100))) + "\n";
}
