namespace LightRead.Core.Text;

/// <summary>
/// 行尾归一。CRLF 与孤立的 CR 一起归一成 LF。
/// </summary>
public static class LineEndings
{
    /// <summary>
    /// 把 CRLF 与孤立的 CR 一起归一成 LF。
    ///
    /// 必须在「目录规则匹配」与「正文清洗」的共同上游跑一次：.NET 的 Multiline
    /// 只把 \n 当行终止符，而内置目录规则几乎全部以 $ 结尾。不归一的话，被 . 吃掉的
    /// \r 会进到匹配结果里，而章的起始偏移是按匹配长度累加的——一个 \r 就让后面每一章
    /// 都偏一格。
    /// </summary>
    public static string ToLf(string text)
    {
        // 没有 \r 就原样返回：绝大多数文件走这条，不必为它们分配新字符串。
        if (text.IndexOf('\r') < 0)
        {
            return text;
        }

        return text.Replace("\r\n", "\n").Replace('\r', '\n');
    }
}
