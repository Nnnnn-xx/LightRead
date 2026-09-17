using System.IO.Compression;
using System.Text;
using LightRead.Core.Legado;
using LightRead.Core.Library;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>
/// 接缝外的纯函数：epub 解析。夹具是<b>当场拼出来的 zip</b>——不必往仓库里塞二进制样本，
/// 而且每个用例想造多畸形的文件都能造。
/// </summary>
public class EpubReaderTests
{
    private const string ContainerXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
          <rootfiles>
            <rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/>
          </rootfiles>
        </container>
        """;

    private const string DrmEncryptionXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <encryption xmlns="urn:oasis:names:tc:opendocument:xmlns:container"
                    xmlns:enc="http://www.w3.org/2001/04/xmlenc#">
          <enc:EncryptedData>
            <enc:CipherData><enc:CipherReference URI="OEBPS/a.xhtml"/></enc:CipherData>
          </enc:EncryptedData>
        </encryption>
        """;

    private const string FontOnlyEncryptionXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <encryption xmlns="urn:oasis:names:tc:opendocument:xmlns:container"
                    xmlns:enc="http://www.w3.org/2001/04/xmlenc#">
          <enc:EncryptedData>
            <enc:CipherData><enc:CipherReference URI="OEBPS/fonts/book.otf"/></enc:CipherData>
          </enc:EncryptedData>
        </encryption>
        """;

    [Fact]
    public void 章节按spine顺序出来而不是清单顺序()
    {
        // 清单里 a 在前，spine 里 b 在前——出来的必须是 b、a。
        var book = ReadOk(BuildEpub(spine: ["b", "a"]));

        Assert.Equal(["第二章 继续", "第一章 开始"], book.Chapters.Select(c => c.Title));
        Assert.Equal(["乙的内容", "甲的内容"], book.Chapters.Select(c => c.Text));
    }

    [Fact]
    public void 书名与作者来自元数据()
    {
        var book = ReadOk(BuildEpub());

        Assert.Equal("夜的命名术", book.Title);
        Assert.Equal("会说话的肘子", book.Author);
    }

    [Fact]
    public void 章节标题取正文里的标题而不是每个文档都一样的书名()
    {
        // 每个 XHTML 的 <title> 都是书名；章名在正文的 h1 里。
        var book = ReadOk(BuildEpub());

        Assert.Equal("第一章 开始", book.Chapters[0].Title);
        Assert.DoesNotContain(book.Chapters, c => c.Title == "夜的命名术");
    }

    [Fact]
    public void 正文是纯文本不带标签也不带样式脚本()
    {
        var book = ReadOk(BuildEpub());

        var text = book.Chapters[0].Text;
        Assert.Contains("甲的内容", text);
        Assert.DoesNotContain("<", text);
        Assert.DoesNotContain("color", text);
    }

    [Fact]
    public void 封面按清单里的coverimage属性取()
    {
        var cover = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 };
        var book = ReadOk(BuildEpub(coverHref: "cover.jpg", extra: [("OEBPS/cover.jpg", cover)]));

        Assert.Equal(cover, book.Cover);
    }

    [Fact]
    public void 没有封面时封面是空的()
    {
        Assert.Null(ReadOk(BuildEpub()).Cover);
    }

    [Fact]
    public void 不是zip就明确拒绝()
    {
        var result = EpubReader.Read(Encoding.UTF8.GetBytes("这根本不是 zip"));

        Assert.False(result.IsSuccess);
        Assert.Contains("zip", result.ErrorMessage);
    }

    [Fact]
    public void 缺container就明确拒绝()
    {
        var bytes = Zip(("OEBPS/content.opf", Text("随便什么")));

        var result = EpubReader.Read(bytes);

        Assert.False(result.IsSuccess);
        Assert.Contains("OPF", result.ErrorMessage);
    }

    [Fact]
    public void 带DRM的epub被拒绝并说明原因()
    {
        var result = EpubReader.Read(BuildEpub(extra: [("META-INF/encryption.xml", Text(DrmEncryptionXml))]));

        Assert.False(result.IsSuccess);
        Assert.Contains("DRM", result.ErrorMessage);
        Assert.Contains("a.xhtml", result.ErrorMessage);
    }

    [Fact]
    public void 只有字体内嵌混淆的epub照常打开()
    {
        // 字体内嵌混淆不是 DRM：正文照样能读。拿 encryption.xml 存在与否一刀切会把它误拒。
        var book = ReadOk(BuildEpub(extra: [("META-INF/encryption.xml", Text(FontOnlyEncryptionXml))]));

        Assert.Equal(2, book.Chapters.Count);
    }

    [Fact]
    public void 抽正文时丢掉样式脚本与尖括号并解开实体()
    {
        var page = EpubHtml.Extract("""
            <html><head><title>书名</title><style>p{color:red}</style></head>
            <body><h1>第一章</h1><p>甲&nbsp;乙</p><script>var x = 1;</script><p>丙</p></body></html>
            """);

        Assert.Equal("第一章", page.Title);
        Assert.Equal("甲 乙\n丙", page.Text);
    }

    [Fact]
    public void 没有标题标签时退回文档的title()
    {
        var page = EpubHtml.Extract("""
            <html><head><title>卷首</title></head><body><p>只有正文</p></body></html>
            """);

        Assert.Equal("卷首", page.Title);
        Assert.Equal("只有正文", page.Text);
    }

    [Fact]
    public void 正文不再重复章名因为阅读器会单独把它画一遍()
    {
        var book = ReadOk(BuildEpub());

        Assert.Equal("第一章 开始", book.Chapters[0].Title);
        Assert.DoesNotContain("第一章 开始", book.Chapters[0].Text);
        Assert.Equal("甲的内容", book.Chapters[0].Text);
    }

    private static EpubBook ReadOk(byte[] bytes)
    {
        var result = EpubReader.Read(bytes);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        return result.Value!;
    }

    private static byte[] BuildEpub(
        string[]? spine = null,
        string? coverHref = null,
        (string Name, byte[] Content)[]? extra = null)
    {
        var items = new StringBuilder()
            .Append("""<item id="a" href="a.xhtml" media-type="application/xhtml+xml"/>""")
            .Append("""<item id="b" href="b.xhtml" media-type="application/xhtml+xml"/>""");

        if (coverHref is not null)
        {
            items.Append($"""<item id="cover" href="{coverHref}" media-type="image/jpeg" properties="cover-image"/>""");
        }

        var refs = string.Concat((spine ?? ["a", "b"]).Select(id => $"""<itemref idref="{id}"/>"""));

        var opf = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <package xmlns="http://www.idpf.org/2007/opf" version="3.0">
              <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                <dc:title>夜的命名术</dc:title>
                <dc:creator>会说话的肘子</dc:creator>
              </metadata>
              <manifest>{items}</manifest>
              <spine>{refs}</spine>
            </package>
            """;

        var entries = new List<(string Name, byte[] Content)>
        {
            ("META-INF/container.xml", Text(ContainerXml)),
            ("OEBPS/content.opf", Text(opf)),
            ("OEBPS/a.xhtml", Text(Xhtml("第一章 开始", "甲的内容"))),
            ("OEBPS/b.xhtml", Text(Xhtml("第二章 继续", "乙的内容"))),
        };

        if (extra is not null)
        {
            entries.AddRange(extra);
        }

        return Zip([.. entries]);
    }

    // 每个文档的 <title> 都写成书名，章名只出现在正文的 h1 里——真实 epub 常是这样。
    private static string Xhtml(string heading, string body) => $$"""
        <?xml version="1.0" encoding="utf-8"?>
        <html xmlns="http://www.w3.org/1999/xhtml">
          <head><title>夜的命名术</title><style>p { color: red; }</style></head>
          <body><h1>{{heading}}</h1><p>{{body}}</p></body>
        </html>
        """;

    private static byte[] Text(string content) => new UTF8Encoding(false).GetBytes(content);

    private static byte[] Zip(params (string Name, byte[] Content)[] entries)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = zip.CreateEntry(name);
                using var target = entry.Open();
                target.Write(content);
            }
        }

        return stream.ToArray();
    }
}
