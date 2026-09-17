namespace LightRead.Core.Legado;

/// <summary>
/// 章内位置在两种下标空间之间的换算。
///
/// 服务端存在 <c>durChapterPos</c> 里的不是「正文的第几个字符」，而是<b>它自己排版之后的第几个字符</b>：
/// 内联图片标签（实测有 base64 的，一张就上万字符）在它那边不占位置，一串换行只算一个。
/// 参考实现两套阅读端都这么做——Android 端 <c>TextChapterLayout</c> 把图片摘成 0 个（小图留 1 个占位字符），
/// web 端 <c>ChapterContent.vue</c> 先 <c>removeHiddenContent</c> 再按段累计。
/// 我们这边正文一字不少地留在原始下标里（见 <see cref="Progress.ReadingAnchor"/>），
/// 所以回传之前要换算过去，拿服务端存的位置打开也要换算回来——否则一张图之后的位置就全错了。
///
/// 已知的残余误差，都是有意的：
/// <list type="bullet">
/// <item>Android 端小于 80px 的图会留 1 个占位字符，web 端一个都不留。这里按 web 端算，每张图最多差一个字。</item>
/// <item>参考实现开了「段落规则」时正文本身会被改写（还会套一层 bubble span），
/// 那种情况下两边本来就没有确定的对应关系，这里不去猜。</item>
/// </list>
/// </summary>
public static class LegadoPosition
{
    /// <summary>原始正文下标 → 服务端要的那个下标。越界与空正文都夹在有效范围内。</summary>
    public static int ToServer(string rawContent, int rawIndex)
    {
        if (string.IsNullOrEmpty(rawContent) || rawIndex <= 0)
        {
            return 0;
        }

        var limit = Math.Min(rawIndex, rawContent.Length);
        var server = 0;
        var index = 0;

        while (index < limit)
        {
            if (IsImageTag(rawContent, index, out var tagEnd))
            {
                // 图片整段不占位置——这正是两边差出来的那部分。
                index = tagEnd;
                continue;
            }

            if (rawContent[index] == '\n')
            {
                // 一串换行只算一个：web 端是 split(/\n+/)，Android 端每段末尾也只加一个。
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
    /// 服务端存的下标 → 原始正文下标。落在被摘掉的那段（图片、多余换行）里时往后靠，
    /// 靠到下一个真实字符上——跟 web 端按累计长度找段落的取法一致，也不会落到标签中间。
    /// </summary>
    public static int ToRaw(string rawContent, int serverOffset)
    {
        if (string.IsNullOrEmpty(rawContent) || serverOffset <= 0)
        {
            return 0;
        }

        var server = 0;
        var index = 0;

        while (index < rawContent.Length)
        {
            if (server >= serverOffset)
            {
                return index;
            }

            if (IsImageTag(rawContent, index, out var tagEnd))
            {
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
    /// 认出一整段图片标签。跟参考实现两边对齐：web 端是 <c>/&lt;img\b[^&gt;]*&gt;/gi</c>，
    /// Android 端 <c>AppPattern.imgPattern</c> 也认 <c>&lt;img …&gt;</c>（它多要求一个 src="…"，这里宽松一点）。
    /// 没收尾的尖括号不当标签——跟清洗正文那边一个态度，别把普通正文里的尖括号吃掉。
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
