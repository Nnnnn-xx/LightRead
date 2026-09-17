namespace LightRead.Core.Library;

/// <summary>
/// 一条目录规则都匹配不上时的兜底切分。
///
/// 量级 10K 来自参考实现（它按字节），这里按<b>字符</b>：按字节切会让同一本书因为编码
/// 不同而切出相差约 1.5 倍的块（UTF-8 中文 3 字节/字、GB18030 2 字节/字），
/// 而我们交给分页器的是字符串，字符才是自然的单位。
///
/// 断点也不学参考实现的「往后找下一个换行」：那会任意超出上限，一段没有换行的超长正文
/// 能切出巨长的一节。这里只在最后一小段窗口里往前找换行，找不到就硬切，
/// 保证每一节都落在 [上限的 80%, 上限] 之内。
///
/// 标题写成「第 N 节」而不是参考实现的「第 N 章」：这条路的含义恰恰是「没识别出章节」，
/// 一个和真章节名长得一样的标题会让人误以为识别成功了。
/// </summary>
public static class TxtChapterSplitter
{
    public const int DefaultMaxChars = 10240;

    /// <summary>
    /// 可调范围的下界。一节小于 100 字就不成节了——一行正文都有几十字，
    /// 再往下切只会切出满地碎片。
    /// </summary>
    public const int MinChunkChars = 100;

    /// <summary>可调范围的上界。再大兜底就等于不切了：一本几十万字的书切成两三节，目录没有意义。</summary>
    public const int MaxChunkChars = 100000;

    /// <summary>把设置页或 config.json 里来的数字夹到可用区间。</summary>
    public static int ClampChunkChars(int chars) => Math.Clamp(chars, MinChunkChars, MaxChunkChars);

    /// <summary>断点窗口 = 上限的最后 1/5。</summary>
    private const int WindowDivisor = 5;

    public static IReadOnlyList<LocalChapter> Split(string text, int maxChars = DefaultMaxChars)
    {
        if (text.Length == 0)
        {
            return [];
        }

        if (maxChars < 1)
        {
            maxChars = DefaultMaxChars;
        }

        var chapters = new List<LocalChapter>();
        var start = 0;
        while (start < text.Length)
        {
            var end = NextCut(text, start, maxChars);
            var index = chapters.Count;
            chapters.Add(new LocalChapter(index, $"第 {index + 1} 节", start, end));
            start = end;
        }

        return chapters;
    }

    private static int NextCut(string text, int start, int maxChars)
    {
        var limit = Math.Min(text.Length, start + maxChars);

        // 剩下的全装得下，就到头了——最后一节是余数，可以短于窗口下界。
        if (limit == text.Length)
        {
            return limit;
        }

        var window = Math.Max(1, maxChars / WindowDivisor);
        var cut = text.LastIndexOf('\n', limit - 1, window);
        return cut < 0 ? limit : cut + 1;
    }
}
