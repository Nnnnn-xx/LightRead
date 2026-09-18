namespace LightRead.Core.Legado;

/// <summary>
/// 章内位置在两种下标空间之间的换算：本项目正文的「原始下标」↔ 服务端 <c>durChapterPos</c>。
///
/// 服务端那个数不是「正文的第几个字符」，而是<b>手机端排版之后那段文本里的第几个字符</b>
/// （Legado 的 <c>TextChapterLayout.calcTextLinePosition</c>：<c>chapterPosition</c> 就是它那个
/// <c>stringBuilder</c> 里的下标；<c>ReadBook</c> 把它存进 <c>durChapterPos</c>）。
/// 那段排版文本与我们手上的正文有三处不同：
/// <list type="number">
/// <item>内联图片标签整段只占 <b>1</b> 个字符（text 样式是 <c>srcReplaceStr</c>、TEXT 样式是
/// <c>reviewChar</c>、整图样式是一个空格），而标签本身可能有上千字符——实测有一章 66 张图、
/// 正文 133860 字符，那边只有 2700 个字符。</item>
/// <item>章标题排在正文之前，占「标题长度 + 它后面那个换行」个字符（<c>titleMode</c> 默认是显示标题）。</item>
/// <item>段与段之间只有一个换行，空段被服务端丢掉了（<c>ContentProcessor.getContent</c> 先按 "\n" 拆、
/// 再去掉空段，接口返回的是 <c>textList.joinToString("\n")</c>）。</item>
/// </list>
///
/// 为什么按手机那把尺子：服务端只存这一个整数，<b>不记录它是谁写的</b>，而浏览器端（web 阅读页）与手机端
/// 用的不是同一把尺子——浏览器把图片算 0 个字符、也不把标题算进去（<c>ChapterContent.vue</c> 的
/// <c>chapterPos</c> 是逐段累计可见长度）。2026-09-18 实测一台服务端上三本带进度的书：它们的
/// <c>durChapterPos</c> 全部落在段中间，而浏览器端只会写出「某段累计末端」，所以那些值是手机写的。
/// 代价是浏览器端会反着偏「图片数 + 标题长度」个可见字符——一个整数、两个不兼容的空间，只能选一边。
///
/// 两个方向在「那段排版文本」上互为反函数：<see cref="ToServer"/>(<see cref="ToRaw"/>(s)) 恒等于 s。
/// 图片整段只是一个位置，所以落在标签中间的下标会收敛到它的边界上（前面有字就是标签起点，
/// 章首就是图片则是标签之后）——为什么这样收，看 <see cref="ToRaw"/> 里那句判断。
///
/// 已知残余，都是有意的：
/// <list type="bullet">
/// <item>标题按单行算。displayTitle 里含换行时，手机那边每个标题行都多占一个换行，这里不跟。</item>
/// <item>手机隐藏了标题（<c>titleMode == 2</c>）时它的空间里没有标题，这里仍按有标题算，
/// 会偏一个标题的长度。</item>
/// <item>参考实现开「段落规则」时正文本身会被改写（还会套一层 bubble span），那种情况下两边没有确定的
/// 对应关系，不去猜。</item>
/// </list>
/// </summary>
public static class LegadoPosition
{
    /// <summary>原始正文下标 → 服务端要的那个下标。</summary>
    /// <param name="rawContent">服务端返回的本章正文（<c>/getBookContent</c>，不含标题）。</param>
    /// <param name="chapterTitle">本章标题。手机端把它排在正文之前，所以它占位置；没标题就是空串。</param>
    /// <param name="rawIndex">正文里的原始下标。</param>
    public static int ToServer(string? rawContent, string? chapterTitle, int rawIndex)
    {
        var server = TitleWidth(chapterTitle);
        if (string.IsNullOrEmpty(rawContent) || rawIndex <= 0)
        {
            return server;
        }

        var limit = Math.Min(rawIndex, rawContent.Length);
        var index = 0;

        while (index < limit)
        {
            if (IsImageTag(rawContent, index, out var tagEnd))
            {
                // 整段标签只占一个字符——这正是两边差出来的那部分。
                server++;
                index = tagEnd;
                continue;
            }

            if (rawContent[index] == '\n')
            {
                // 一串换行只算一个：那边一段就是一个换行。
                server++;
                index++;
                while (index < limit && rawContent[index] == '\n')
                {
                    index++;
                }

                continue;
            }

            server++;
            index++;
        }

        return server;
    }

    /// <summary>
    /// 服务端存的下标 → 原始正文下标：要的是「累计到这个数」的那个原始下标，
    /// 所以它正好是 <see cref="ToServer"/> 的反函数。图片整段只是一个位置，
    /// 落在它中间的下标会收敛到标签的边界上。
    /// </summary>
    /// <param name="rawContent">服务端返回的本章正文（<c>/getBookContent</c>，不含标题）。</param>
    /// <param name="chapterTitle">
    /// 写这个位置的客户端当时用的标题。手机把它排在正文之前，所以解它也要用同一个标题长度；
    /// 写这个数的那台设备把它一并存进了 <c>durChapterTitle</c>。
    /// </param>
    /// <param name="serverOffset">服务端存的 <c>durChapterPos</c>。</param>
    public static int ToRaw(string? rawContent, string? chapterTitle, int serverOffset)
    {
        var server = TitleWidth(chapterTitle);
        if (string.IsNullOrEmpty(rawContent) || serverOffset <= server)
        {
            // 落在标题里（或更靠前）就是正文开头——标题不在我们手上。
            return 0;
        }

        var index = 0;

        while (index < rawContent.Length)
        {
            if (server >= serverOffset)
            {
                return index;
            }

            if (IsImageTag(rawContent, index, out var tagEnd))
            {
                server++;
                index = tagEnd;
                continue;
            }

            if (rawContent[index] == '\n')
            {
                server++;
                index++;
                while (index < rawContent.Length && rawContent[index] == '\n')
                {
                    index++;
                }

                continue;
            }

            server++;
            index++;
        }

        return rawContent.Length;
    }

    /// <summary>
    /// 章标题在那段排版文本里占多宽：标题本身，加上它后面那个换行。
    /// 标题为空时手机那边根本不会排标题行（<c>displayTitle.splitNotBlank("\n")</c> 出来是空的），所以是 0。
    /// </summary>
    private static int TitleWidth(string? chapterTitle) =>
        string.IsNullOrEmpty(chapterTitle) ? 0 : chapterTitle.Length + 1;

    /// <summary>
    /// 认出一整段图片标签。跟参考实现的对齐：那边 <c>AppPattern.imgPattern</c> 要求 <c>src="…"</c>，
    /// 这里宽松一点（只认 <c>&lt;img</c> 加边界），跟清洗正文那边一个口径。
    /// 没收尾的尖括号不当标签——别把普通正文里的尖括号吃掉。
    /// </summary>
    private static bool IsImageTag(string rawContent, int start, out int end)
    {
        end = 0;

        // 放不下 "<img" 加一个边界字符的话，后面那几处下标都不用看了。
        if (start + 4 >= rawContent.Length)
        {
            return false;
        }

        if (rawContent[start] != '<' ||
            !rawContent.AsSpan(start + 1, 3).Equals("img", StringComparison.OrdinalIgnoreCase) ||
            IsWordCharacter(rawContent[start + 4]))
        {
            return false;
        }

        var closing = rawContent.IndexOf('>', start + 4);
        if (closing < 0)
        {
            return false;
        }

        end = closing + 1;
        return true;
    }

    /// <summary><c>\b</c> 的那一半含义：字母、数字、下划线都算连着词。</summary>
    private static bool IsWordCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';
}
