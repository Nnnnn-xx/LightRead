using System.Text.RegularExpressions;

namespace LightRead.Core.Rules;

/// <summary>
/// 从已启用的规则里挑出最合适的一条。
///
/// 打分方式照搬参考实现：只看开头一段，对每条规则数「被接受的匹配」（是首个匹配，或者与
/// 前一个匹配隔开 1000 字以上）和「疑似卷标题的误判」（与前一个匹配隔得不足 100 字），
/// 接受条件是匹配数不低于误判数的三倍、并且比当前最优高出一点余量（迟滞）。
/// 全局只有一条规则胜出——不存在把多条规则的匹配结果求并集这回事。
/// </summary>
public static class TxtTocRuleSelector
{
    /// <summary>迟滞：后来者要超出当前最优这么多，才顶得掉它。</summary>
    private const int OverRuleCount = 2;

    /// <summary>匹配数超过它就认为这条规则基本对路，后面的规则不再看。</summary>
    private const int ConfidentMatches = 70;

    /// <summary>只看开头这一段——几百万字的书不必整本数一遍。</summary>
    private const int WindowChars = 512 * 1024;

    /// <summary>相邻匹配隔开这么多字，才算新的一章。</summary>
    private const int ChapterGap = 1000;

    /// <summary>隔得不足这么多字，就疑心是把卷标题当成了章节。</summary>
    private const int VolumeGap = 100;

    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(5);

    public static TxtTocRule? Select(string text, IReadOnlyList<TxtTocRule> rules)
    {
        var window = text.Length > WindowChars ? text[..WindowChars] : text;

        var best = -1;
        TxtTocRule? chosen = null;

        foreach (var rule in rules.Where(r => r.Enable).OrderBy(r => r.SerialNumber))
        {
            if (!rule.HasPattern)
            {
                // 兜底占位那条：空正则，永远不参与。
                continue;
            }

            var (matches, volumes) = Score(window, rule);
            if (matches >= volumes * 3 && matches > best + OverRuleCount)
            {
                best = matches;
                chosen = rule;

                if (best > ConfidentMatches)
                {
                    break;
                }
            }
        }

        return chosen;
    }

    private static (int Matches, int Volumes) Score(string window, TxtTocRule rule)
    {
        Regex regex;
        try
        {
            regex = new Regex(rule.Rule, RegexOptions.Multiline, MatchTimeout);
        }
        catch (ArgumentException)
        {
            // 正则写错的一条规则不该让整本书读不了：跳过它，剩下的照常挑。
            return (0, 0);
        }

        var matches = 0;
        var volumes = 0;
        var previousEnd = 0;

        try
        {
            foreach (Match match in regex.Matches(window))
            {
                // previousEnd 从 0 起，于是「首个匹配」天然落进接受分支——
                // 这一条与参考实现里 `start == 0` 的判断等价。
                var gap = match.Index - previousEnd;
                if (previousEnd == 0 || gap > ChapterGap)
                {
                    if (match.Length > 0)
                    {
                        matches++;
                    }

                    previousEnd = match.Index + match.Length;
                }
                else if (gap < VolumeGap)
                {
                    volumes++;
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            // 灾难性回溯就当它一条也没匹配上，别把导入拖死。
            return (0, 0);
        }

        return (matches, volumes);
    }
}
