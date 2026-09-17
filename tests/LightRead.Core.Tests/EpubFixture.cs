using System.IO.Compression;
using System.Text;

namespace LightRead.Core.Tests;

/// <summary>
/// 拼一个最小可用的 epub。测试里不往仓库塞二进制样本——样本一旦进了仓库，
/// 想造一个「缺 container」或「带 DRM」的变体就得再加一个文件。
/// </summary>
internal static class EpubFixture
{
    public const string ContainerXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
          <rootfiles>
            <rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/>
          </rootfiles>
        </container>
        """;

    /// <summary>两章、书名与作者齐备；给了 cover 就带上封面。</summary>
    public static byte[] TwoChapters(
        byte[]? cover = null,
        string title = "夜的命名术",
        CompressionLevel level = CompressionLevel.Optimal)
    {
        var items = new StringBuilder()
            .Append("""<item id="a" href="a.xhtml" media-type="application/xhtml+xml"/>""")
            .Append("""<item id="b" href="b.xhtml" media-type="application/xhtml+xml"/>""");

        if (cover is not null)
        {
            items.Append("""<item id="cover" href="cover.jpg" media-type="image/jpeg" properties="cover-image"/>""");
        }

        var opf = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <package xmlns="http://www.idpf.org/2007/opf" version="3.0">
              <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                <dc:title>{title}</dc:title>
                <dc:creator>会说话的肘子</dc:creator>
              </metadata>
              <manifest>{items}</manifest>
              <spine><itemref idref="a"/><itemref idref="b"/></spine>
            </package>
            """;

        var entries = new List<(string Name, byte[] Content)>
        {
            ("META-INF/container.xml", Bytes(ContainerXml)),
            ("OEBPS/content.opf", Bytes(opf)),
            ("OEBPS/a.xhtml", Bytes(Page("第一章 开始", "甲的内容"))),
            ("OEBPS/b.xhtml", Bytes(Page("第二章 继续", "乙的内容"))),
        };

        if (cover is not null)
        {
            entries.Add(("OEBPS/cover.jpg", cover));
        }

        return Zip(level, [.. entries]);
    }

    public static byte[] Bytes(string content) => new UTF8Encoding(false).GetBytes(content);

    public static byte[] Zip(params (string Name, byte[] Content)[] entries) =>
        Zip(CompressionLevel.Optimal, entries);

    /// <summary>
    /// 不压缩地拼一个 zip。要造「某一段数据坏掉」的样本时用它：原样存的条目，内容在 zip 里
    /// 一个字节不改地躺着，于是能按内容找到它、把那个字节改坏（CRC 就对不上了）。
    /// </summary>
    public static byte[] Zip(CompressionLevel level, params (string Name, byte[] Content)[] entries)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = zip.CreateEntry(name, level);
                using var target = entry.Open();
                target.Write(content);
            }
        }

        return stream.ToArray();
    }

    // 每个文档的 <title> 都写书名，章名只出现在正文的 h1 里——真实 epub 常是这样。
    private static string Page(string heading, string body) => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <html xmlns="http://www.w3.org/1999/xhtml">
          <head><title>夜的命名术</title></head>
          <body><h1>{heading}</h1><p>{body}</p></body>
        </html>
        """;
}
