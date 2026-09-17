using System.Net;
using System.Text.RegularExpressions;

namespace LightRead.Core.Library;

/// <summary>按锚点切出来的一段：<see cref="Fragment"/> 为 null 表示它是第一个锚点之前那一段。</summary>
public sealed record EpubFragment(string? Fragment, string Text);
/// <summary>一个 XHTML 文档抽出来的东西：它建议的标题，以及纯文本正文。</summary>
public sealed record EpubPage(string Title, string Text);

/// <summary>
/// 把 epub 里的 XHTML 压成纯文本。
///
/// 阅读管线是围绕纯文本建的（清洗、分页、按字符偏移定位），没有富文本与图片排版能力，
/// 所以样式、字体、脚注排版和正文插图在这里就丢掉，只留正文与封面。
/// 代价是明确的：靠图片承载内容的 epub 在这个版本里读不了。
///
/// 抽标题时<b>先看标题标签再看 &lt;title&gt;</b>：epub 里每个 XHTML 的 &lt;title&gt; 常常是
/// 书名而不是章名，拿它当章名会让整本书的目录变成同一个词。
/// </summary>
public static class EpubHtml
{
    private static readonly Regex TitleTag = new(
        @"<title\b[^>]*>(.*?)</title>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase);

    private static readonly Regex HeadingTag = new(
        @"<h[1-6]\b[^>]*>(.*?)</h[1-6]>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase);

    private static readonly Regex HeadBlock = new(
        @"<head\b[^>]*>.*?</head>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase);

    private static readonly Regex ScriptOrStyle = new(
        @"<(script|style|svg)\b[^>]*>.*?</\1>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase);

    /// <summary>块级标签一律降级成一个换行——这是「段落」在纯文本里的唯一表示。</summary>
    private static readonly Regex BlockBreak = new(
        @"</?(?:p|div|br|hr|li|tr|td|th|h[1-6]|section|article|blockquote|pre|table|ul|ol|dl|dt|dd|figcaption|header|footer|aside|nav)\b[^>]*/?>",
        RegexOptions.IgnoreCase);

    private static readonly Regex AnyTag = new(@"<[^>]*>", RegexOptions.Singleline);

    /// <summary>空白折成一个空格——但不碰换行，那是段落边界。</summary>
    private static readonly Regex InlineWhitespace = new(@"[^\S\n]+");

    public static EpubPage Extract(string xhtml)
    {
        // 标题标签与 script/style 先从正文里拿掉，免得它们的内容混进段落。
        var body = HeadBlock.Replace(ScriptOrStyle.Replace(xhtml, " "), " ");

        // 先看正文里那个标题：epub 里每个 XHTML 的 <title> 常常是书名而不是章名，
        // 拿它当章名会让整本书的目录变成同一个词。没有标题才退回 <title>。
        var title = Read(HeadingTag, body);
        if (title.Length == 0)
        {
            title = Read(TitleTag, xhtml);
        }

        var withBreaks = BlockBreak.Replace(body, "\n");
        var decoded = WebUtility.HtmlDecode(AnyTag.Replace(withBreaks, string.Empty));

        var lines = decoded
            .Split('\n')
            .Select(line => InlineWhitespace.Replace(line, " ").Trim())
            .Where(line => line.Length > 0)
            .ToList();

        // 正文第一行往往就是章名本身（它来自 h1）。阅读器会把章名当页眉单独画一遍，
        // 留着就会在屏幕上看到同一个标题两次——去掉。
        if (title.Length > 0 && lines.Count > 0 && lines[0] == title)
        {
            lines.RemoveAt(0);
        }

        return new EpubPage(title, string.Join("\n", lines));
    }

    /// <summary>
    /// 把一份 XHTML 按若干锚点切成几段。
    ///
    /// 做法是先往正文里埋记号、再剥标签：锚点声明在标签属性里（id="x"），
    /// 剥完标签那个位置就找不到了，所以要在剥之前把它变成一个只属于我们的字符。
    ///
    /// 返回的段落按<b>文档顺序</b>给，第一段的 <see cref="EpubFragment.Fragment"/> 是 null
    /// （第一个锚点之前那一段），调用方据此决定它算谁的。
    /// </summary>
    public static IReadOnlyList<EpubFragment> SplitByFragments(string xhtml, IReadOnlyList<string> fragments)
    {
        if (fragments.Count == 0)
        {
            return [new EpubFragment(null, Extract(xhtml).Text)];
        }

        const char mark = '\u0001';
        var marked = xhtml;

        for (var i = 0; i < fragments.Count; i++)
        {
            var pattern = $@"<[^>]*\bid\s*=\s*[""']{Regex.Escape(fragments[i])}[""'][^>]*>";
            marked = Regex.Replace(marked, pattern, m => $"{mark}{i}{mark}{m.Value}", RegexOptions.IgnoreCase);
        }

        var parts = Regex.Split(Extract(marked).Text, $"{mark}(\\d+){mark}");
        var pieces = new List<EpubFragment>();

        // parts[0] 是第一个记号之前；此后每两个一组：(序号, 正文)。
        if (parts[0].Trim().Length > 0)
        {
            pieces.Add(new EpubFragment(null, parts[0].Trim()));
        }

        for (var i = 1; i + 1 < parts.Length; i += 2)
        {
            pieces.Add(new EpubFragment(fragments[int.Parse(parts[i])], parts[i + 1].Trim()));
        }

        return pieces;
    }
    /// <summary>取第一个匹配里那一组，剥掉内层标签、解开实体、压平空白。</summary>
    private static string Read(Regex pattern, string html)
    {
        if (pattern.Match(html) is not { Success: true } match)
        {
            return string.Empty;
        }

        var inner = WebUtility.HtmlDecode(AnyTag.Replace(match.Groups[1].Value, string.Empty));

        return InlineWhitespace.Replace(inner, " ").Trim();
    }
}
