using System.Text.RegularExpressions;
using LightRead.Core.Library;
using LightRead.Core.Rules;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>
/// 接缝外的纯函数：目录规则。三件事——内置的那一份是不是忠实抄来的（正则能不能直接用）、
/// 自动挑选挑得对不对、挑中之后切出来的章节对不对。
/// </summary>
public class TxtTocRuleTests
{
    [Fact]
    public void 内置规则一共二十六条且出厂启用十二条()
    {
        Assert.Equal(26, TxtTocRuleSet.BuiltInRules.Count);
        Assert.Equal(12, TxtTocRuleSet.BuiltInRules.Count(r => r.Enable));
    }

    [Fact]
    public void 内置规则保留了参考实现的名字与顺序()
    {
        var rules = TxtTocRuleSet.BuiltInRules;

        Assert.Equal(-1, rules[0].Id);
        Assert.Equal("目录(去空白)", rules[0].Name);
        Assert.Equal(0, rules[0].SerialNumber);
        Assert.True(rules[0].Enable);
        Assert.Contains(@"第\s{0,4}", rules[0].Rule);

        // 最后那条是空正则的兜底占位，出厂就是停用的——它永远通不过打分。
        Assert.Equal(-100, rules[^1].Id);
        Assert.Equal("默认分章规则", rules[^1].Name);
        Assert.Equal(99, rules[^1].SerialNumber);
        Assert.False(rules[^1].Enable);
        Assert.Equal(string.Empty, rules[^1].Rule);
    }

    [Fact]
    public void 每条内置正则都能直接编译不需要为方言改写()
    {
        foreach (var rule in TxtTocRuleSet.BuiltInRules.Where(r => r.Rule.Length > 0))
        {
            var failure = Record.Exception(() => new Regex(rule.Rule, RegexOptions.Multiline));

            Assert.True(failure is null, $"{rule.Name} 的正则编译不过：{failure?.Message}");
        }
    }

    [Fact]
    public void 第X章的书自动挑中目录去空白那条()
    {
        var text = BuildChapters(25);

        var rule = TxtTocRuleSelector.Select(text, TxtTocRuleSet.BuiltInRules);

        Assert.NotNull(rule);
        Assert.Equal("目录(去空白)", rule!.Name);
    }

    [Fact]
    public void ChapterN的书自动挑中英文序号那条()
    {
        var text = BuildEnglishChapters(25);

        var rule = TxtTocRuleSelector.Select(text, TxtTocRuleSet.BuiltInRules);

        Assert.NotNull(rule);
        Assert.Equal("Chapter/Section/Part/Episode 序号 标题", rule!.Name);
    }

    [Fact]
    public void 数字顿号标题的书自动挑中数字分隔符那条()
    {
        var text = BuildNumberedChapters(25);

        var rule = TxtTocRuleSelector.Select(text, TxtTocRuleSet.BuiltInRules);

        Assert.NotNull(rule);
        Assert.Equal("数字 分隔符 标题名称", rule!.Name);
    }

    [Fact]
    public void 没有任何章节标记的散文挑不出规则()
    {
        // 故意不含「章」「第」「序章」等任何规则关键词。
        var text = string.Concat(Enumerable.Repeat("这是一段散文，没有任何标记。", 200));

        Assert.Null(TxtTocRuleSelector.Select(text, TxtTocRuleSet.BuiltInRules));
    }

    [Fact]
    public void 短段落挨得太近会被当成卷而不是章于是那条规则落选()
    {
        // 参考实现的经验：相邻匹配挨得比 100 字还近，多半是把卷标题误认成了章节。
        // 章体都是一百来字，于是一条也认不出来。
        var text = string.Concat(Enumerable.Range(1, 25).Select(i => $"第{i}章 标题{i}\n{new string('正', 60)}\n"));

        Assert.Null(TxtTocRuleSelector.Select(text, TxtTocRuleSet.BuiltInRules));
    }

    [Fact]
    public void 按规则切出的章节不含标题行且末节到全文末尾()
    {
        var text = BuildChapters(3);
        var rule = TxtTocRuleSet.BuiltInRules.First(r => r.Id == -1);

        var chapters = TxtTocRuleSplitter.Split(text, rule);

        Assert.Equal(3, chapters.Count);
        Assert.Equal(["第1章 标题1", "第2章 标题2", "第3章 标题3"], chapters.Select(c => c.Title));
        Assert.Equal([0, 1, 2], chapters.Select(c => c.Index));

        // 正文紧跟在标题之后，不含标题那一行。
        Assert.Equal(
            text.IndexOf("第1章", StringComparison.Ordinal) + "第1章 标题1".Length,
            chapters[0].Start);
        Assert.DoesNotContain("第1章 标题1", ChapterText(text, chapters[0]));
        Assert.Contains(new string('正', 1200), ChapterText(text, chapters[0]));

        // 末节一直铺到全文末尾。
        Assert.Equal(text.Length, chapters[^1].End);
    }

    [Fact]
    public void 章与章之间跳过下一章的标题行所以不是首尾相接()
    {
        var text = BuildChapters(3);
        var rule = TxtTocRuleSet.BuiltInRules.First(r => r.Id == -1);

        var chapters = TxtTocRuleSplitter.Split(text, rule);

        Assert.Equal(text.IndexOf("第2章", StringComparison.Ordinal), chapters[0].End);
        Assert.Equal(text.IndexOf("第2章", StringComparison.Ordinal) + "第2章 标题2".Length, chapters[1].Start);
        Assert.True(chapters[1].Start > chapters[0].End);
    }

    [Fact]
    public void 第一个标题之前还有正文时补一节前言()
    {
        var text = "开篇的话，不属于任何一章。\n" + BuildChapters(2);
        var rule = TxtTocRuleSet.BuiltInRules.First(r => r.Id == -1);

        var chapters = TxtTocRuleSplitter.Split(text, rule);

        Assert.Equal(3, chapters.Count);
        Assert.Equal("前言", chapters[0].Title);
        Assert.Equal(0, chapters[0].Start);
        Assert.Equal(text.IndexOf("第1章", StringComparison.Ordinal), chapters[0].End);
        Assert.Contains("开篇的话", ChapterText(text, chapters[0]));
        Assert.Equal("第1章 标题1", chapters[1].Title);
    }

    [Fact]
    public void 规则匹配不上任何东西时切出空列表()
    {
        var rule = TxtTocRuleSet.BuiltInRules.First(r => r.Id == -1);

        Assert.Empty(TxtTocRuleSplitter.Split("一段没有章节标记的散文。", rule));
    }

    [Fact]
    public void 开头就是第一章的长篇那条去空白规则会漏掉第一个标题()
    {
        // 这是照搬参考实现的代价，记在这里免得以后被人当 bug「修」掉：
        // 「目录(去空白)」的 lookbehind 要求标题前面有一个空白字符，所以文件第一行就是
        // 「第1章 …」时它接不住那一个——第一章的标题于是落进「前言」里。
        // 而默认挑中的偏偏是它：它排在前面，迟滞又要求后来者多出三条才顶得掉
        //（25 章的书里它得 24 分，「目录」得 25 分，25 > 24 + 2 不成立）。
        // 想救这一本，到目录规则里手动改成「目录」那条即可。
        var text = BuildChaptersFromFirstLine(25);

        var rule = TxtTocRuleSelector.Select(text, TxtTocRuleSet.BuiltInRules);
        Assert.Equal("目录(去空白)", rule!.Name);

        var chapters = TxtTocRuleSplitter.Split(text, rule);

        Assert.Equal(25, chapters.Count);
        Assert.Equal("前言", chapters[0].Title);
        Assert.Contains("第1章 标题1", ChapterText(text, chapters[0]));
        Assert.Equal("第2章 标题2", chapters[1].Title);
    }

    private static string ChapterText(string text, LocalChapter chapter) =>
        text[chapter.Start..chapter.End];

    // 章体要长过 1000 字：参考实现把「相邻匹配挨得近」当作误判卷标题的证据，
    // 章体太短的话连正确的规则都会被它自己否掉。
    // 开头留一个换行：「目录(去空白)」那条规则的 lookbehind 要求标题前面有空白字符，
    // 文件第一行就是标题时它接不住——下面有一条测试专门记着这件事。
    private static string BuildChapters(int count, int bodyChars = 1200) =>
        "\n" + BuildChaptersFromFirstLine(count, bodyChars);

    private static string BuildChaptersFromFirstLine(int count, int bodyChars = 1200) =>
        string.Concat(Enumerable.Range(1, count).Select(i => $"第{i}章 标题{i}\n{new string('正', bodyChars)}\n"));

    private static string BuildEnglishChapters(int count, int bodyChars = 1200) =>
        string.Concat(Enumerable.Range(1, count).Select(i => $"Chapter {i}\n{new string('a', bodyChars)}\n"));

    private static string BuildNumberedChapters(int count, int bodyChars = 1200) =>
        string.Concat(Enumerable.Range(1, count).Select(i => $"{i}、标题{i}\n{new string('正', bodyChars)}\n"));
}
