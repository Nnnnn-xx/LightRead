using LightRead.Core.Library;
using LightRead.Core.Rules;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>
/// 接缝外的纯函数：一本本地 txt 该用哪条规则切。
///
/// 这是本地书里最该被钉住的取舍之一——它出了偏差，用户看到的就是一整本书的目录全错。
/// 三份状态（手挑、启停、兜底长度）都由参数给，所以这里不建书库、不写文件、不 import：
/// 红了就直接指向取舍本身，而不是指向「导入」或「解析」那几层。
/// </summary>
public class TxtTocRulePickerTests
{
    /// <summary>25 章、每章 1200 字。章体要长过 1000 字，否则参考实现会把相邻匹配当成误判的卷标题。</summary>
    private static string Book() =>
        string.Concat(Enumerable.Range(1, 25).Select(i => $"第{i}章 标题{i}\n{new string('正', 1200)}\n"));

    /// <summary>15 字、没有章节标记的散文：任何规则都匹配不上。</summary>
    private const string Prose = "这是一段散文，没有任何标记。";

    /// <summary>出厂启用状态下的规则表。</summary>
    private static readonly IReadOnlyList<TxtTocRule> Factory = TxtTocRuleSet.Resolve(null);

    [Fact]
    public void 没手挑就自动从已启用的里挑一条()
    {
        var table = Decide(Book());

        Assert.Equal("目录(去空白)", table.RuleName);
        Assert.NotNull(table.RuleId);
    }

    [Fact]
    public void 手挑的规则切得出章节就用它()
    {
        var table = Decide(Book(), choice: -2);

        Assert.Equal("目录", table.RuleName);
        Assert.Equal(-2, table.RuleId);
        Assert.Equal(25, table.Chapters.Count);
        Assert.Equal("第1章 标题1", table.Chapters[0].Title);
    }

    [Fact]
    public void 手挑的规则即使被全局停用也照样生效()
    {
        // 启停只影响「自动挑谁」，不否决用户对这一本的明确指定。
        var table = Decide(Book(), choice: -2, off: new Dictionary<long, bool> { [-2] = false });

        Assert.Equal(-2, table.RuleId);
        Assert.Equal(25, table.Chapters.Count);
    }

    [Fact]
    public void 停用自动挑中的那条之后自动改挑另一条()
    {
        var table = Decide(Book(), off: new Dictionary<long, bool> { [-1] = false });

        Assert.Equal("目录", table.RuleName);
        Assert.Equal(25, table.Chapters.Count);
    }

    [Fact]
    public void 手挑的规则切不出章节就退回固定长度切分()
    {
        // 挑了「目录」这条（行首锚定第 N 章）去切一段散文：一章也切不出来。
        // 这时不能给用户一本空书。
        var table = Decide(Prose, choice: -2);

        Assert.Null(table.RuleId);
        Assert.Equal(string.Empty, table.RuleName);
        Assert.Equal("第 1 节", Assert.Single(table.Chapters).Title);
    }

    [Fact]
    public void 一条规则都挑不出来就退回固定长度切分()
    {
        var table = Decide(Prose);

        Assert.Null(table.RuleId);
        Assert.Equal("第 1 节", Assert.Single(table.Chapters).Title);
    }

    [Fact]
    public void 兜底长度是调用方给的那个而不是写死的()
    {
        // 450 字、一个换行都没有：默认 10240 切成一节，给 100 就该切成五节。
        var prose = string.Concat(Enumerable.Repeat(Prose, 30));

        Assert.Single(TxtTocRulePicker.Split(prose, null, Factory, TxtChapterSplitter.DefaultMaxChars).Chapters);
        Assert.Equal(5, TxtTocRulePicker.Split(prose, null, Factory, 100).Chapters.Count);
    }

    private static ChapterTable Decide(
        string text,
        long? choice = null,
        IReadOnlyDictionary<long, bool>? off = null) =>
        TxtTocRulePicker.Split(text, choice, TxtTocRuleSet.Resolve(off), TxtChapterSplitter.DefaultMaxChars);
}
