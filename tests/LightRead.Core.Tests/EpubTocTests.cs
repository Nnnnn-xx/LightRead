using System.Text;
using LightRead.Core.Library;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>
/// 接缝外的纯函数：epub 的目录对账。
///
/// 目录与 spine 是两份各自独立的数据，真实 epub 里它们经常对不上：目录少列了几页、
/// 一页里塞了好几章、分组标题没有正文。这里逐条钉住对账的规矩。
/// </summary>
public class EpubTocTests
{
    [Fact]
    public void 章节标题用目录给的而不是文档自己的标题()
    {
        var book = ReadOk(Build(nav: Nav(("a.xhtml", "目录里的甲章"), ("b.xhtml", "目录里的乙章"))));

        Assert.Equal(["目录里的甲章", "目录里的乙章"], book.Chapters.Select(c => c.Title));
    }

    [Fact]
    public void 没有nav时退回ncx()
    {
        var ncx = Ncx();

        var book = ReadOk(Build(ncx: ncx));

        Assert.Equal(["ncx 甲章", "ncx 乙章"], book.Chapters.Select(c => c.Title));
    }

    [Fact]
    public void 目录没提到的那一页也补成章节否则那部分内容就白丢了()
    {
        // 目录只列了 a；b 在 spine 里但目录不提。
        var book = ReadOk(Build(nav: Nav(("a.xhtml", "目录里的甲章"))));

        Assert.Equal(2, book.Chapters.Count);
        Assert.Equal("目录里的甲章", book.Chapters[0].Title);
        Assert.Equal("二号页内部标题", book.Chapters[1].Title);
    }

    [Fact]
    public void 同一个文档里按锚点切成两章()
    {
        var twoInOne = """
            <?xml version="1.0" encoding="utf-8"?>
            <html xmlns="http://www.w3.org/1999/xhtml">
              <head><title>书名</title></head>
              <body>
                <h1 id="s1">第一章</h1><p>甲的内容</p>
                <h1 id="s2">第二章</h1><p>乙的内容</p>
              </body>
            </html>
            """;

        var book = ReadOk(Build(
            nav: Nav(("a.xhtml#s1", "第一章"), ("a.xhtml#s2", "第二章")),
            spine: ["a"],
            pageA: twoInOne));

        Assert.Equal(["第一章", "第二章"], book.Chapters.Select(c => c.Title));
        // 锚点落在标题上，所以标题会出现在段首——但阅读器会单独画一遍章名，这里得去掉。
        Assert.Equal("甲的内容", book.Chapters[0].Text);
        Assert.Equal("乙的内容", book.Chapters[1].Text);
    }

    [Fact]
    public void 没有href的纯分组项不产生空章节()
    {
        var nav = """
            <?xml version="1.0" encoding="utf-8"?>
            <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops">
              <body><nav epub:type="toc"><ol>
                <li><span>第一卷 分组标题</span><ol>
                  <li><a href="a.xhtml">甲章</a></li>
                </ol></li>
                <li><a href="b.xhtml">乙章</a></li>
              </ol></nav></body>
            </html>
            """;

        var book = ReadOk(Build(nav: nav));

        Assert.Equal(["甲章", "乙章"], book.Chapters.Select(c => c.Title));
    }

    [Fact]
    public void 目录的顺序不影响阅读顺序()
    {
        // 目录里 b 在前，spine 里 a 在前——出来的必须跟 spine 走。
        var book = ReadOk(Build(nav: Nav(("b.xhtml", "乙章"), ("a.xhtml", "甲章"))));

        Assert.Equal(["甲章", "乙章"], book.Chapters.Select(c => c.Title));
    }

    [Fact]
    public void 目录提到但不在阅读顺序里的条目被丢掉()
    {
        // 目录指向一个不在 spine 里的页：它不该凭空多出一章。
        var book = ReadOk(Build(nav: Nav(("a.xhtml", "甲章"), ("b.xhtml", "乙章"), ("missing.xhtml", "幽灵章"))));

        Assert.Equal(["甲章", "乙章"], book.Chapters.Select(c => c.Title));
    }

    [Fact]
    public void 只有图没有字的页不算一章()
    {
        var coverOnly = """
            <?xml version="1.0" encoding="utf-8"?>
            <html xmlns="http://www.w3.org/1999/xhtml">
              <head><title>封面</title></head>
              <body><div><img src="cover.jpg" alt=""/></div></body>
            </html>
            """;

        var book = ReadOk(Build(
            nav: Nav(("a.xhtml", "甲章")),
            spine: ["cover", "a"],
            pageCover: coverOnly));

        Assert.Equal(["甲章"], book.Chapters.Select(c => c.Title));
    }

    [Fact]
    public void 锚点之前那段没有归属的正文接到上一章尾巴上()
    {
        var pageB = """
            <?xml version="1.0" encoding="utf-8"?>
            <html xmlns="http://www.w3.org/1999/xhtml">
              <head><title>书名</title></head>
              <body>
                <p>上一章续下来的尾巴</p>
                <h1 id="s">乙章</h1><p>乙的内容</p>
              </body>
            </html>
            """;

        var book = ReadOk(Build(
            nav: Nav(("a.xhtml", "甲章"), ("b.xhtml#s", "乙章")),
            pageB: pageB));

        Assert.Equal(["甲章", "乙章"], book.Chapters.Select(c => c.Title));
        Assert.Contains("上一章续下来的尾巴", book.Chapters[0].Text);
        Assert.Equal("乙的内容", book.Chapters[1].Text);
    }

    [Fact]
    public void ncx只由spine的toc属性声明时也找得到()
    {
        // 有的书把 ncx 的 media-type 写成别的（甚至不写），只靠 spine 上的 toc="…" 指过来。
        // 只认 media-type 就会漏掉它，整本书退回 spine 顺序——章名全变成文档自己的标题。
        var book = ReadOk(Build(
            ncx: Ncx(),
            ncxMediaType: "application/xml",
            spineDeclaresToc: true));

        Assert.Equal(["ncx 甲章", "ncx 乙章"], book.Chapters.Select(c => c.Title));
    }

    private static string Ncx() => """
        <?xml version="1.0" encoding="utf-8"?>
        <ncx xmlns="http://www.daisy.org/z3986/2005/ncx/">
          <navMap>
            <navPoint><navLabel><text>ncx 甲章</text></navLabel><content src="a.xhtml"/></navPoint>
            <navPoint><navLabel><text>ncx 乙章</text></navLabel><content src="b.xhtml"/></navPoint>
          </navMap>
        </ncx>
        """;
    private static EpubBook ReadOk(byte[] bytes)
    {
        var result = EpubReader.Read(bytes);

        Assert.True(result.IsSuccess, result.Error);
        return result.Book!;
    }

    /// <summary>生成一份 nav 文档：给几对 (地址, 标题) 就列几条。</summary>
    private static string Nav(params (string Href, string Title)[] items)
    {
        var list = string.Concat(items.Select(item => $"""<li><a href="{item.Href}">{item.Title}</a></li>"""));

        return $"""
            <?xml version="1.0" encoding="utf-8"?>
            <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops">
              <body><nav epub:type="toc"><ol>{list}</ol></nav></body>
            </html>
            """;
    }

    private static byte[] Build(
        string? nav = null,
        string? ncx = null,
        string ncxMediaType = "application/x-dtbncx+xml",
        bool spineDeclaresToc = false,
        string[]? spine = null,
        string? pageA = null,
        string? pageB = null,
        string? pageCover = null)
    {
        var items = new StringBuilder()
            .Append("""<item id="a" href="a.xhtml" media-type="application/xhtml+xml"/>""")
            .Append("""<item id="b" href="b.xhtml" media-type="application/xhtml+xml"/>""");

        if (pageCover is not null)
        {
            items.Append("""<item id="cover" href="cover.xhtml" media-type="application/xhtml+xml"/>""");
        }

        if (nav is not null)
        {
            items.Append("""<item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>""");
        }

        if (ncx is not null)
        {
            items.Append($"""<item id="ncx" href="toc.ncx" media-type="{ncxMediaType}"/>""");
        }

        var refs = string.Concat((spine ?? ["a", "b"]).Select(id => $"""<itemref idref="{id}"/>"""));
        var spineTag = spineDeclaresToc ? """<spine toc="ncx">""" : "<spine>";

        var opf = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <package xmlns="http://www.idpf.org/2007/opf" version="3.0">
              <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                <dc:title>夜的命名术</dc:title>
                <dc:creator>会说话的肘子</dc:creator>
              </metadata>
              <manifest>{items}</manifest>
              {spineTag}{refs}</spine>
            </package>
            """;

        var entries = new List<(string Name, byte[] Content)>
        {
            ("META-INF/container.xml", EpubFixture.Bytes(EpubFixture.ContainerXml)),
            ("OEBPS/content.opf", EpubFixture.Bytes(opf)),
            ("OEBPS/a.xhtml", EpubFixture.Bytes(pageA ?? Page("一号页内部标题", "甲的内容"))),
            ("OEBPS/b.xhtml", EpubFixture.Bytes(pageB ?? Page("二号页内部标题", "乙的内容"))),
        };

        if (pageCover is not null)
        {
            entries.Add(("OEBPS/cover.xhtml", EpubFixture.Bytes(pageCover)));
        }

        if (nav is not null)
        {
            entries.Add(("OEBPS/nav.xhtml", EpubFixture.Bytes(nav)));
        }

        if (ncx is not null)
        {
            entries.Add(("OEBPS/toc.ncx", EpubFixture.Bytes(ncx)));
        }

        return EpubFixture.Zip([.. entries]);
    }

    private static string Page(string heading, string body) => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <html xmlns="http://www.w3.org/1999/xhtml">
          <head><title>书名</title></head>
          <body><h1>{heading}</h1><p>{body}</p></body>
        </html>
        """;
}
