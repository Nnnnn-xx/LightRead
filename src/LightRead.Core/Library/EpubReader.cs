using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using LightRead.Core.Text;

namespace LightRead.Core.Library;

/// <summary>一个 epub 读出来的东西：元数据、封面，以及排好序的章节正文。</summary>
public sealed record EpubBook(
    string Title,
    string Author,
    byte[]? Cover,
    IReadOnlyList<EpubChapter> Chapters);

public sealed record EpubChapter(string Title, string Text);

/// <summary>
/// 目录里的一条。<see cref="Href"/> 为 null 表示它只是个分组标题（没有正文），
/// 这种条目不该变成一章空章节。
/// </summary>
internal sealed record EpubTocEntry(string Title, string? Href, string? Fragment);

/// <summary>
/// 手写的 epub 读取器：元数据、封面、以及一份对得上账的章节表。
///
/// 目录以 nav 文档为准、ncx 次之；两者都没有提到的 spine 页也补成章节（否则那部分内容
/// 就白丢了）；同一个 XHTML 里含多章时按锚点切开。目录顺序不决定阅读顺序——
/// 阅读顺序永远按 spine 排，目录只负责给出「这一页叫什么、从哪儿切成两章」。
///
/// 不引第三方包：需要的东西全在共享框架里（<see cref="ZipArchive"/> 与 <see cref="XDocument"/>）。
/// </summary>
/// <summary>
/// 读一个 epub 的结果：要么一本解析好的书，要么一句为什么读不了。
///
/// 不用 <c>LegadoResult</c>：那是 web 书源的词汇，书库这一层不该借用它——
/// 本地书的解析跟「服务端怎么说话」没有半点关系。
/// </summary>
public sealed record EpubReadResult(EpubBook? Book, string Error)
{
    public bool IsSuccess => Book is not null;

    public static EpubReadResult Ok(EpubBook book) => new(book, string.Empty);

    public static EpubReadResult Fail(string error) => new(null, error);
}

public static class EpubReader
{
    private static readonly XNamespace ContainerNs = "urn:oasis:names:tc:opendocument:xmlns:container";
    private static readonly XNamespace OpfNs = "http://www.idpf.org/2007/opf";
    private static readonly XNamespace DcNs = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace EncryptionNs = "http://www.w3.org/2001/04/xmlenc#";
    private static readonly XNamespace OpsNs = "http://www.idpf.org/2007/ops";

    private const string ContainerPath = "META-INF/container.xml";
    private const string EncryptionPath = "META-INF/encryption.xml";

    public static EpubReadResult Read(byte[] bytes)
    {
        ZipArchive zip;
        try
        {
            zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        }
        catch (InvalidDataException)
        {
            return EpubReadResult.Fail("这不是一个 epub：连 zip 都打不开");
        }

        using (zip)
        {
            try
            {
                return ReadPackage(zip);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                // 条目坏了（zip 里某一段解不开，最典型是封面）不该从这个方法里抛出去：它已经
                // 承诺给一个结果，而调用方拿它当结果用——导入那条路没人接，索引重建那条**启动**
                // 路径更没人接。理由照原样带回去。
                return EpubReadResult.Fail($"这个 epub 里有读不出来的内容：{ex.Message}");
            }
        }
    }
    /// <summary>
    /// 把一章章的正文接成一整篇，并给出每一章在这篇里占哪一段。
    ///
    /// epub 的每一章本来各自是一个文档，而阅读管线只认「一篇正文 + 章节偏移」。
    /// 接起来之后，取正文、按偏移迁移位置这些事对 txt 与 epub 就是同一套代码。
    /// </summary>
    public static (string Text, IReadOnlyList<LocalChapter> Chapters) Flatten(EpubBook book)
    {
        var builder = new StringBuilder();
        var chapters = new List<LocalChapter>(book.Chapters.Count);

        foreach (var chapter in book.Chapters)
        {
            if (builder.Length > 0)
            {
                // 分隔符落在所有章节区间之外，所以末章的 End 仍然等于全文长度。
                builder.Append('\n');
            }

            var start = builder.Length;
            builder.Append(chapter.Text);
            chapters.Add(new LocalChapter(chapters.Count, chapter.Title, start, builder.Length));
        }

        return (builder.ToString(), chapters);
    }

    private static EpubReadResult ReadPackage(ZipArchive zip)
    {
        if (FindEncryptedContent(zip) is { } encrypted)
        {
            return EpubReadResult.Fail($"这个 epub 带了 DRM（加密的是 {encrypted}），读不了");
        }

        var opfPath = ReadXml(zip, ContainerPath)?
            .Descendants(ContainerNs + "rootfile")
            .Select(rootfile => (string?)rootfile.Attribute("full-path"))
            .FirstOrDefault(path => !string.IsNullOrWhiteSpace(path));

        if (opfPath is null)
        {
            return EpubReadResult.Fail("这个 epub 里找不到 OPF：META-INF/container.xml 没指向任何东西");
        }

        var opf = ReadXml(zip, opfPath);
        if (opf is null)
        {
            return EpubReadResult.Fail($"这个 epub 里的 OPF 读不出来：{opfPath}");
        }

        var basePath = DirectoryOf(opfPath);
        var manifest = BuildManifest(opf, basePath);

        var navHref = manifest.Values.FirstOrDefault(i => HasProperty(i.Properties, "nav")).Href;
        // ncx 的标准声明是清单里那个 dtbncx 的 media-type，但有的书只靠 spine 上的 toc="…"
        // 指过来（media-type 写成别的，甚至不写）。只认 media-type 就会漏掉它。
        var ncxHref = manifest.Values
            .FirstOrDefault(i => i.MediaType.Contains("dtbncx", StringComparison.OrdinalIgnoreCase)).Href
            ?? SpineTocHref(opf, manifest);

        // 目录：nav 优先，没有就退回 ncx；两者都没有就只剩 spine。
        var toc = ReadNav(zip, navHref) ?? ReadNcx(zip, ncxHref) ?? [];

        // 可读的正文页：spine 顺序，且得是 XHTML；目录本身与 ncx 不算正文。
        var spine = opf.Descendants(OpfNs + "itemref")
            .Select(itemref => (string?)itemref.Attribute("idref"))
            .Where(idref => idref is not null && manifest.ContainsKey(idref))
            .Select(idref => manifest[idref!])
            .Where(item => item.MediaType.Contains("html", StringComparison.OrdinalIgnoreCase))
            .Select(item => item.Href)
            .Where(href => href != navHref && href != ncxHref)
            .ToList();

        var chapters = BuildChapters(zip, spine, toc);
        if (chapters.Count == 0)
        {
            return EpubReadResult.Fail("这个 epub 的 spine 里没有可读的正文");
        }

        return EpubReadResult.Ok(new EpubBook(
            Title: Metadata(opf, "title"),
            Author: Metadata(opf, "creator"),
            Cover: ReadCover(zip, opf, manifest),
            Chapters: chapters));
    }
    /// <summary>spine 上的 toc 属性指的是清单里哪个条目的 id——有的书只用这个声明 ncx。</summary>
    private static string? SpineTocHref(
        XDocument opf,
        Dictionary<string, (string Href, string Properties, string MediaType)> manifest)
    {
        var idref = (string?)opf.Descendants(OpfNs + "spine").FirstOrDefault()?.Attribute("toc");
        return idref is not null && manifest.TryGetValue(idref, out var item) ? item.Href : null;
    }

    private static Dictionary<string, (string Href, string Properties, string MediaType)> BuildManifest(
        XDocument opf,
        string basePath) =>
        opf.Descendants(OpfNs + "item")
            .Where(item => item.Attribute("id") is not null && item.Attribute("href") is not null)
            .ToDictionary(
                item => (string)item.Attribute("id")!,
                item => (
                    Href: Resolve(basePath, (string)item.Attribute("href")!),
                    Properties: (string?)item.Attribute("properties") ?? string.Empty,
                    MediaType: (string?)item.Attribute("media-type") ?? string.Empty),
                StringComparer.Ordinal);

    /// <summary>
    /// 把目录、spine 与正文对账成章节表。
    ///
    /// 阅读顺序由 spine 决定，目录只提供两件事：每一页叫什么，以及一页里从哪儿切成两章。
    /// 目录提到但不在 spine 里的条目直接丢掉；spine 里目录没提到的补成章节。
    /// </summary>
    private static List<EpubChapter> BuildChapters(
        ZipArchive zip,
        IReadOnlyList<string> spine,
        IReadOnlyList<EpubTocEntry> toc)
    {
        var inSpine = spine.ToHashSet(StringComparer.Ordinal);

        // 目录项按「指向哪个 spine 页」归拢。纯分组项（没有 href）在这里就被丢掉了——
        // 它本来就没有正文，收进来只会多出一章空的。
        var byHref = new Dictionary<string, List<EpubTocEntry>>(StringComparer.Ordinal);
        foreach (var entry in toc)
        {
            if (entry.Href is null || !inSpine.Contains(entry.Href))
            {
                continue;
            }

            if (!byHref.TryGetValue(entry.Href, out var list))
            {
                byHref[entry.Href] = list = [];
            }

            list.Add(entry);
        }

        var chapters = new List<EpubChapter>();

        foreach (var href in spine)
        {
            if (ReadText(zip, href) is not { } xhtml)
            {
                continue;
            }

            if (!byHref.TryGetValue(href, out var entries))
            {
                // 目录没提到这一页：整页算一章，标题取它自己的。
                var page = EpubHtml.Extract(xhtml);
                Add(chapters, page.Title, page.Text);
                continue;
            }

            var fragments = entries
                .Where(entry => entry.Fragment is not null)
                .Select(entry => entry.Fragment!)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (fragments.Count == 0)
            {
                // 目录只给了文件名、没给锚点：整页就是这一章。
                var page = EpubHtml.Extract(xhtml);
                Add(chapters, entries[0].Title.Length > 0 ? entries[0].Title : page.Title, page.Text);
                continue;
            }

            foreach (var piece in EpubHtml.SplitByFragments(xhtml, fragments))
            {
                if (piece.Fragment is null)
                {
                    // 第一个锚点之前那一段：多半是上一章续到这一页的尾巴，接上去。
                    Append(chapters, piece.Text);
                    continue;
                }

                var title = entries.First(entry => entry.Fragment == piece.Fragment).Title;
                Add(chapters, title, piece.Text);
            }
        }

        return chapters;
    }

    /// <summary>空正文不成章——封面页、纯分组项、只剩图片的页都会落到这里。</summary>
    private static void Add(List<EpubChapter> chapters, string title, string text)
    {
        var body = WithoutLeadingTitle(text, title);
        if (body.Trim().Length == 0)
        {
            return;
        }

        chapters.Add(new EpubChapter(title.Length > 0 ? title : $"第 {chapters.Count + 1} 节", body));
    }

    /// <summary>
    /// 正文第一行常常就是章名本身（它来自页内的 h1），而阅读器会把章名单独画一遍。
    /// 按锚点切出来的段尤其明显：锚点就落在标题上，那个标题必然落在段首。
    /// </summary>
    private static string WithoutLeadingTitle(string text, string title)
    {
        if (title.Length == 0)
        {
            return text;
        }

        var lines = text.Split('\n');
        return lines[0].Trim() == title ? string.Join('\n', lines.Skip(1)).Trim() : text;
    }

    /// <summary>把一段没有自己的章节的正文接到上一章尾巴上；前面没有章就自成一章。</summary>
    private static void Append(List<EpubChapter> chapters, string text)
    {
        if (text.Trim().Length == 0)
        {
            return;
        }

        if (chapters.Count == 0)
        {
            chapters.Add(new EpubChapter("前言", text));
            return;
        }

        var last = chapters[^1];
        chapters[^1] = last with { Text = $"{last.Text}\n{text}" };
    }

    /// <summary>EPUB3 的 nav 文档：找 <c>nav[epub:type=toc]</c>（没有就用第一个 nav）里的嵌套列表。</summary>
    private static IReadOnlyList<EpubTocEntry>? ReadNav(ZipArchive zip, string? navHref)
    {
        if (navHref is null || ReadXml(zip, navHref) is not { } document)
        {
            return null;
        }

        var navs = document.Descendants().Where(element => element.Name.LocalName == "nav").ToList();
        var toc = navs.FirstOrDefault(element =>
                ((string?)element.Attribute(OpsNs + "type"))?.Contains("toc", StringComparison.OrdinalIgnoreCase) == true)
            ?? navs.FirstOrDefault();

        var list = toc?.Descendants().FirstOrDefault(element => element.Name.LocalName == "ol");
        if (list is null)
        {
            return null;
        }

        var entries = new List<EpubTocEntry>();
        CollectNav(list, DirectoryOf(navHref), entries);

        return entries.Count > 0 ? entries : null;
    }

    private static void CollectNav(XElement list, string basePath, List<EpubTocEntry> entries)
    {
        foreach (var item in list.Elements().Where(element => element.Name.LocalName == "li"))
        {
            var anchor = item.Elements().FirstOrDefault(element => element.Name.LocalName is "a" or "span");
            entries.Add(ToEntry(
                anchor?.Value.Trim() ?? string.Empty,
                anchor?.Attribute("href")?.Value,
                basePath));

            var nested = item.Elements().FirstOrDefault(element => element.Name.LocalName == "ol");
            if (nested is not null)
            {
                CollectNav(nested, basePath, entries);
            }
        }
    }

    /// <summary>EPUB2 的 ncx：<c>navMap</c> 里嵌套的 <c>navPoint</c>。</summary>
    private static IReadOnlyList<EpubTocEntry>? ReadNcx(ZipArchive zip, string? ncxHref)
    {
        if (ncxHref is null || ReadXml(zip, ncxHref) is not { } document)
        {
            return null;
        }

        var navMap = document.Descendants().FirstOrDefault(element => element.Name.LocalName == "navMap");
        if (navMap is null)
        {
            return null;
        }

        var entries = new List<EpubTocEntry>();
        CollectNavPoints(navMap, DirectoryOf(ncxHref), entries);

        return entries.Count > 0 ? entries : null;
    }

    private static void CollectNavPoints(XElement parent, string basePath, List<EpubTocEntry> entries)
    {
        foreach (var point in parent.Elements().Where(element => element.Name.LocalName == "navPoint"))
        {
            var title = point.Elements().FirstOrDefault(element => element.Name.LocalName == "navLabel")
                ?.Elements().FirstOrDefault(element => element.Name.LocalName == "text")
                ?.Value.Trim() ?? string.Empty;

            entries.Add(ToEntry(
                title,
                point.Elements().FirstOrDefault(element => element.Name.LocalName == "content")
                    ?.Attribute("src")?.Value,
                basePath));

            CollectNavPoints(point, basePath, entries);
        }
    }

    /// <summary>一个目录锚点：地址按目录文件所在目录解析，锚点单独留下来。</summary>
    private static EpubTocEntry ToEntry(string title, string? href, string basePath)
    {
        if (string.IsNullOrWhiteSpace(href))
        {
            return new EpubTocEntry(title, null, null);
        }

        var hash = href.IndexOf('#');
        var path = hash < 0 ? href : href[..hash];
        var fragment = hash < 0 ? null : href[(hash + 1)..];

        return new EpubTocEntry(
            title,
            Resolve(basePath, path),
            string.IsNullOrWhiteSpace(fragment) ? null : Uri.UnescapeDataString(fragment));
    }

    /// <summary>
    /// 只有「非字体」被加密才算 DRM。字体内嵌混淆是合法 epub 的常规做法，
    /// 正文照样能读——拿 encryption.xml 的存在与否一刀切会把它们全误拒。
    /// </summary>
    private static string? FindEncryptedContent(ZipArchive zip)
    {
        var encryption = ReadXml(zip, EncryptionPath);
        if (encryption is null)
        {
            return null;
        }

        foreach (var reference in encryption.Descendants(EncryptionNs + "CipherReference"))
        {
            var uri = (string?)reference.Attribute("URI");
            if (string.IsNullOrWhiteSpace(uri) || IsFont(uri))
            {
                continue;
            }

            return uri;
        }

        return null;
    }

    private static bool IsFont(string uri) =>
        uri.EndsWith(".otf", StringComparison.OrdinalIgnoreCase) ||
        uri.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) ||
        uri.EndsWith(".woff", StringComparison.OrdinalIgnoreCase) ||
        uri.EndsWith(".woff2", StringComparison.OrdinalIgnoreCase);

    /// <summary>properties 是一串空格分隔的记号，要按记号比而不是按子串比。</summary>
    private static bool HasProperty(string properties, string name) =>
        properties
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Contains(name, StringComparer.OrdinalIgnoreCase);

    private static byte[]? ReadCover(
        ZipArchive zip,
        XDocument opf,
        IReadOnlyDictionary<string, (string Href, string Properties, string MediaType)> manifest)
    {
        var href = manifest.Values
            .FirstOrDefault(item => HasProperty(item.Properties, "cover-image"))
            .Href;

        if (href is null)
        {
            // 老写法：<meta name="cover" content="清单里的 id"/>。
            var coverId = opf.Descendants(OpfNs + "meta")
                .FirstOrDefault(meta => (string?)meta.Attribute("name") == "cover")
                ?.Attribute("content")?.Value;

            href = coverId is not null && manifest.TryGetValue(coverId, out var item) ? item.Href : null;
        }

        if (href is null)
        {
            return null;
        }

        return ReadBytes(zip, href);
    }

    private static string Metadata(XDocument opf, string name) =>
        opf.Descendants(DcNs + name).FirstOrDefault()?.Value.Trim() ?? string.Empty;

    /// <summary>
    /// 读一个 XML 条目。三条路（OPF、nav、ncx）都从这里走：先按编码探测解成字符串，再解析。
    /// 不用 XDocument.Load(流)：那会把 XML 声明里的 encoding 当真，而那份声明常常是错的，
    /// 探测过的字符串反而更靠得住。
    /// </summary>
    private static XDocument? ReadXml(ZipArchive zip, string path)
    {
        try
        {
            return ReadText(zip, path) is { } xml ? TryParse(xml) : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            // 条目坏了（zip 里那一段解不开）就当它不存在：调用方照「读不出来」处理。
            return null;
        }
    }

    private static XDocument? TryParse(string xml)
    {
        try
        {
            return XDocument.Parse(xml);
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    private static string? ReadText(ZipArchive zip, string path) =>
        ReadBytes(zip, path) is { } bytes ? TextEncodingDetector.Decode(bytes) : null;

    private static byte[]? ReadBytes(ZipArchive zip, string path)
    {
        if (zip.GetEntry(path) is not { } entry)
        {
            return null;
        }

        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static string DirectoryOf(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash < 0 ? string.Empty : path[..slash];
    }

    /// <summary>把清单里的相对地址接到目录文件所在目录上，并把 ../ 与 ./ 化掉。</summary>
    private static string Resolve(string basePath, string href)
    {
        var decoded = Uri.UnescapeDataString(href);
        var combined = basePath.Length == 0 ? decoded : $"{basePath}/{decoded}";

        var parts = new List<string>();
        foreach (var segment in combined.Split('/'))
        {
            switch (segment)
            {
                case "" or ".":
                    continue;
                case "..":
                    if (parts.Count > 0)
                    {
                        parts.RemoveAt(parts.Count - 1);
                    }

                    continue;
                default:
                    parts.Add(segment);
                    continue;
            }
        }

        return string.Join('/', parts);
    }
}
