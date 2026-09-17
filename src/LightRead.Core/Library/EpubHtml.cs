using System.Net;
using System.Text;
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
///
/// 标签边界一律<b>自己扫</b>，不用 &lt;[^&gt;]*&gt; 那种正则：属性值里可以合法地出现
/// &gt;（<c>alt="a &gt; b"</c> 是合法 XML），<c>[^&gt;]*</c> 会在那里提前收尾，于是半截属性
/// （<c> b"&gt;</c>）留进正文、带锚点的标签整个找不到；正文里出现没转义的 &lt; 时更重——
/// 它会一路吃到后面某个 &gt;，把中间整段正文吃掉。
/// </summary>
public static class EpubHtml
{
    /// <summary>段落与标题在纯文本里的唯一表示。</summary>
    private static readonly HashSet<string> BlockTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "div", "br", "hr", "li", "tr", "td", "th",
        "h1", "h2", "h3", "h4", "h5", "h6",
        "section", "article", "blockquote", "pre", "table", "ul", "ol", "dl", "dt", "dd",
        "figcaption", "header", "footer", "aside", "nav",
    };

    /// <summary>埋锚点记号用的字符。它不该出现在正文里。</summary>
    private const char Mark = '\u0001';

    /// <summary>标签里 id 属性的值。只用在一段已经定好边界的标签文字上，所以不会踩到属性里的 &gt;。</summary>
    private static readonly Regex IdAttribute = new(
        """(?<![-\w])id\s*=\s*["']([^"']*)["']""",
        RegexOptions.IgnoreCase);

    /// <summary>
    /// 这两种仍然用正则：它们只负责把<b>整块</b>内容删掉，而 `.*?</head>` / `.*?</script>`
    /// 无论如何都会一直找到真正的结束标签，即使开标签那段因为属性里的 &gt; 提前收尾，
    /// 被删掉的仍然是整块，不会剩下半截——与正文那两处不同。
    /// </summary>
    private static readonly Regex HeadBlock = new(
        @"<head\b[^>]*>.*?</head>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase);

    private static readonly Regex ScriptOrStyle = new(
        @"<(script|style|svg)\b[^>]*>.*?</\1>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase);

    /// <summary>空白折成一个空格——但不碰换行，那是段落边界。</summary>
    private static readonly Regex InlineWhitespace = new(@"[^\S\n]+");

    public static EpubPage Extract(string xhtml)
    {
        // 标题标签与 script/style 先从正文里拿掉，免得它们的内容混进段落。
        var body = HeadBlock.Replace(ScriptOrStyle.Replace(xhtml, " "), " ");

        // 先看正文里那个标题：epub 里每个 XHTML 的 <title> 常常是书名而不是章名，
        // 拿它当章名会让整本书的目录变成同一个词。没有标题才退回 <title>。
        var title = Read(body, "h1", "h2", "h3", "h4", "h5", "h6");
        if (title.Length == 0)
        {
            title = Read(xhtml, "title");
        }

        var decoded = WebUtility.HtmlDecode(StripTags(body, breaks: true));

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

        var wanted = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < fragments.Count; i++)
        {
            wanted[fragments[i]] = i;
        }

        var parts = Regex.Split(Extract(MarkFragments(xhtml, wanted)).Text, $"{Mark}(\\d+){Mark}");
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

    /// <summary>
    /// 在每个带 id="…" 的标签前面埋一个记号。记号必须在剥标签之前埋：锚点声明在属性里。
    ///
    /// 自己扫标签边界：正则会在属性值里那个合法的 &gt; 上提前收尾，于是带锚点的标签
    /// 整个匹配不上——明明在那儿的锚点被漏掉，一章就被劈错。
    /// </summary>
    private static string MarkFragments(string xhtml, IReadOnlyDictionary<string, int> wanted)
    {
        var marked = new StringBuilder(xhtml.Length);
        var i = 0;

        while (i < xhtml.Length)
        {
            if (!StartsTag(xhtml, i))
            {
                marked.Append(xhtml[i]);
                i++;
                continue;
            }

            var end = TagEnd(xhtml, i);
            if (end < 0)
            {
                marked.Append(xhtml, i, xhtml.Length - i);
                break;
            }

            var tag = xhtml[i..(end + 1)];
            if (IdAttribute.Match(tag) is { Success: true } match &&
                wanted.TryGetValue(match.Groups[1].Value, out var index))
            {
                marked.Append(Mark).Append(index).Append(Mark);
            }

            marked.Append(tag);
            i = end + 1;
        }

        return marked.ToString();
    }

    /// <summary>
    /// 剥掉所有标签。<paramref name="breaks"/> 为真时块级标签一律换成一个换行——那是「段落」
    /// 在纯文本里的唯一表示；为假时标签直接丢掉（标题只占一行，不该被换成换行）。
    /// </summary>
    private static string StripTags(string html, bool breaks)
    {
        var text = new StringBuilder(html.Length);
        var i = 0;

        while (i < html.Length)
        {
            if (!StartsTag(html, i))
            {
                text.Append(html[i]);
                i++;
                continue;
            }

            var end = TagEnd(html, i);
            if (end < 0)
            {
                // 标签根本没闭合（畸形到这种程度）：剩下的一律当正文——丢掉比留着更糟。
                text.Append(html, i, html.Length - i);
                break;
            }

            if (breaks && BlockTags.Contains(TagName(html, i)))
            {
                text.Append('\n');
            }

            i = end + 1;
        }

        return text.ToString();
    }

    /// <summary>取第一个匹配元素的内容：剥标签、解实体、压平空白。</summary>
    private static string Read(string html, params string[] names)
    {
        var inner = Inner(html, names);
        if (inner.Length == 0)
        {
            return string.Empty;
        }

        return InlineWhitespace.Replace(WebUtility.HtmlDecode(StripTags(inner, breaks: false)), " ").Trim();
    }

    /// <summary>某个（或某几个）元素第一次出现时里面的原始标记。找不到就是空串。</summary>
    private static string Inner(string html, params string[] names)
    {
        var i = 0;

        while (i < html.Length)
        {
            if (!StartsTag(html, i))
            {
                i++;
                continue;
            }

            var end = TagEnd(html, i);
            if (end < 0)
            {
                return string.Empty;
            }

            var name = TagName(html, i);
            if (html[i + 1] != '/' && names.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                return ContentFrom(html, end + 1, name);
            }

            i = end + 1;
        }

        return string.Empty;
    }

    /// <summary>从某个开始标签之后取到与它配平的那个结束标签之前。</summary>
    private static string ContentFrom(string html, int start, string name)
    {
        var depth = 1;

        for (var i = start; i < html.Length;)
        {
            if (!StartsTag(html, i))
            {
                i++;
                continue;
            }

            var end = TagEnd(html, i);
            if (end < 0)
            {
                break;
            }

            if (TagName(html, i).Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                if (html[i + 1] == '/')
                {
                    if (--depth == 0)
                    {
                        return html[start..i];
                    }
                }
                else if (end == i + 1 || html[end - 1] != '/')
                {
                    depth++;
                }
            }

            i = end + 1;
        }

        // 没找到结束标签（畸形）：内容就算到末尾——总比当它不存在强。
        return html[start..];
    }

    /// <summary>这个位置是不是标签的开头。后面跟字母、/、!、? 才算；否则是正文里的裸小于号。</summary>
    private static bool StartsTag(string html, int at)
    {
        var next = at + 1;
        return html[at] == '<' && next < html.Length &&
            (char.IsAsciiLetter(html[next]) || html[next] is '/' or '!' or '?');
    }

    /// <summary>
    /// 找到标签结束的那个 &gt;，找不到就是 -1。
    ///
    /// 引号里的 &gt; 不算结束——属性值里允许出现它。注释扫到 --&gt; 为止，理由相同。
    /// </summary>
    private static int TagEnd(string html, int at)
    {
        if (html.AsSpan(at).StartsWith("<!--"))
        {
            var close = html.IndexOf("-->", at + 4, StringComparison.Ordinal);
            return close < 0 ? -1 : close + 2;
        }

        var quote = '\0';

        for (var i = at + 1; i < html.Length; i++)
        {
            var c = html[i];

            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }

                continue;
            }

            if (c is '"' or '\'')
            {
                quote = c;
                continue;
            }

            if (c == '>')
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>标签名；&lt;/x&gt; 这类返回 x，&lt;!DOCTYPE&gt; 这类没有名字的返回空串。</summary>
    private static string TagName(string html, int at)
    {
        var start = at + 1;
        if (start < html.Length && html[start] == '/')
        {
            start++;
        }

        var end = start;
        while (end < html.Length && (char.IsAsciiLetterOrDigit(html[end]) || html[end] is '-' or ':'))
        {
            end++;
        }

        return html[start..end];
    }
}
