using System.Globalization;

namespace LightRead.Core.Sources;

/// <summary>
/// 书架上那张「封面」上的字：没有封面的书（txt 一律没有，epub 也可能没有）拿书名当图标。
///
/// 取舍都在这儿：最多取前 5 个字，书名还有更多就带一个省略号；再按每行最多 3 个字断行，
/// 于是最多两行（5 个字加省略号正好 3+3）。断行没交给 TextBlock 自动换行——那要按可用宽度
/// 自己算，而这里要的是确定的两行，确定才测得动。
///
/// 按「文字元素」而不是 char 取字：书名可能以 emoji 或 CJK 扩展区的字开头，那在 UTF-16 里
/// 占两个 char，按 char 切会切出半个字。
/// </summary>
public static class CoverLabel
{
    /// <summary>最多取几个字。</summary>
    public const int MaxChars = 5;

    /// <summary>每行最多几个字。</summary>
    private const int PerLine = 3;

    /// <summary>书名为空时画什么。空书名只会来自「文件被改烂了」，但总得画点什么。</summary>
    public const string Placeholder = "?";

    /// <summary>封面上的字，按行给。至少一行——书名空着会给占位符。</summary>
    public static IReadOnlyList<string> Lines(string title)
    {
        var text = Shorten(title);
        if (text.Length == 0)
        {
            return [Placeholder];
        }

        var info = new StringInfo(text);
        var lines = new List<string>();

        for (var at = 0; at < info.LengthInTextElements; at += PerLine)
        {
            lines.Add(info.SubstringByTextElements(at, Math.Min(PerLine, info.LengthInTextElements - at)));
        }

        return lines;
    }

    /// <summary>取前几个字；书名比这更长就带一个省略号。</summary>
    private static string Shorten(string title)
    {
        var trimmed = title.Trim();
        var info = new StringInfo(trimmed);

        return info.LengthInTextElements <= MaxChars
            ? trimmed
            : info.SubstringByTextElements(0, MaxChars) + "…";
    }
}
