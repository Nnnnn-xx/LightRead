using System.Text.RegularExpressions;
using LightRead.Core.Library;

namespace LightRead.Core.Rules;

/// <summary>
/// 按一条目录规则把 txt 切成章节。
///
/// 与参考实现的块式扫描等价，但更简单：我们本来就把整本书读成了字符串（兜底切分与取正文
/// 都要它），所以直接全文匹配，不必分块——顺带没有了「块边界把一行劈开」这类问题。
///
/// 与兜底切分不同，这里章与章之间<b>不是</b>首尾相接：中间空过的那一段是下一章的标题行。
/// 标题由阅读器单独当页眉画出来，所以不并进任何一章的正文。
/// </summary>
public static class TxtTocRuleSplitter
{
    /// <summary>第一个标题之前那段独立正文的标题。</summary>
    public const string PrefaceTitle = "前言";

    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(5);

    public static IReadOnlyList<LocalChapter> Split(string text, TxtTocRule rule)
    {
        if (!rule.HasPattern)
        {
            return [];
        }

        var regex = new Regex(rule.Rule, RegexOptions.Multiline, MatchTimeout);
        var hits = new List<(string Title, int Start, int Length)>();

        foreach (Match match in regex.Matches(text))
        {
            // 空匹配不是标题（参考实现里那条 JS 钩子返回空串时也是这个效果）。
            if (match.Length > 0)
            {
                hits.Add((match.Value, match.Index, match.Length));
            }
        }

        if (hits.Count == 0)
        {
            return [];
        }

        var chapters = new List<LocalChapter>();

        // 第一个标题之前若还有正文，它是前言——丢掉就等于丢内容。
        if (hits[0].Start > 0 && text[..hits[0].Start].Trim().Length > 0)
        {
            Add(chapters, PrefaceTitle, 0, hits[0].Start);
        }

        // 每章的正文从自己标题之后开始，到下一个标题之前结束；末章一直铺到全文末尾。
        for (var i = 0; i < hits.Count; i++)
        {
            var bodyStart = hits[i].Start + hits[i].Length;
            var bodyEnd = i + 1 < hits.Count ? hits[i + 1].Start : text.Length;
            Add(chapters, hits[i].Title, bodyStart, bodyEnd);
        }

        return chapters;
    }

    private static void Add(List<LocalChapter> chapters, string title, int start, int end) =>
        chapters.Add(new LocalChapter(chapters.Count, title, start, end));
}
