using LightRead.Core.Library;

namespace LightRead.Core.Rules;

/// <summary>
/// 一本本地 txt 该用哪条规则切：先认手挑的那条，没挑就让规则自己从<b>已启用</b>的里挑，
/// 两条路都切不出章节才退回固定长度切分。
///
/// 与 <see cref="TxtTocRuleSelector"/> 的分工：Selector 只管「从一张规则表里打分挑一条」，
/// 这里管的是「用户手挑了没有、手挑的那条切不切得出来、切不出来怎么办」。
///
/// 三份状态（手挑、启停、兜底长度）都由调用方给——它跟文件、书库、缓存都没有关系。
/// 不碰这些东西才测得住，而这条取舍是本地书里最该被钉住的几件事之一：它出了偏差，
/// 用户看到的就是一整本书的目录全错。
/// </summary>
public static class TxtTocRulePicker
{
    /// <summary>
    /// 切出这本书的章节表。<paramref name="enabledRules"/> 是叠上用户启停覆盖之后的规则表，
    /// 只有自动挑选看它。
    ///
    /// 手挑的那条<b>即使被全局停用也照样生效</b>：手挑是对这一本的明确指定，
    /// 不该被候选池的启停否决。
    /// </summary>
    public static ChapterTable Split(
        string text,
        long? choice,
        IReadOnlyList<TxtTocRule> enabledRules,
        int fallbackChunkChars)
    {
        if (choice is { } id)
        {
            // 手挑的从出厂那一份里找：启停只影响「自动挑谁」，不否决用户对这一本的指定。
            if (TxtTocRuleSet.BuiltInRules.FirstOrDefault(rule => rule.Id == id) is { } forced)
            {
                var forcedChapters = TxtTocRuleSplitter.Split(text, forced);
                if (forcedChapters.Count > 0)
                {
                    return new ChapterTable(forced.Name, forced.Id, forcedChapters);
                }
            }

            // 手挑的那条在这本书上切不出东西：退回兜底，而不是给用户一本空书。
            return Fallback(text, fallbackChunkChars);
        }

        var rule = TxtTocRuleSelector.Select(text, enabledRules);
        if (rule is not null)
        {
            var chapters = TxtTocRuleSplitter.Split(text, rule);
            if (chapters.Count > 0)
            {
                return new ChapterTable(rule.Name, rule.Id, chapters);
            }
        }

        return Fallback(text, fallbackChunkChars);
    }

    /// <summary>
    /// 兜底切分。「生效的规则号」为空是它与真规则唯一的对外区别——用户看得见的分歧只有一处：
    /// 兜底切分的标题是「第 N 节」。
    /// </summary>
    private static ChapterTable Fallback(string text, int fallbackChunkChars) =>
        new(string.Empty, null, TxtChapterSplitter.Split(text, fallbackChunkChars));
}
