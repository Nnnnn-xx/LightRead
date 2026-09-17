using LightRead.Core.Library;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>
/// 接缝外的纯函数：把 XHTML 压成纯文本。
///
/// 这里钉的是「标签的边界怎么算」。属性值里可以合法地出现 &gt;（<c>alt="a &gt; b"</c> 是合法
/// XML），正文里也常常出现没转义的尖括号——按 &lt;[^&gt;]*&gt; 切会踩到这两处：前者的半截
/// 属性会留进正文、带锚点的标签整个找不到，后者会把中间整段正文吃掉。
/// </summary>
public class EpubHtmlTests
{
    [Fact]
    public void 属性值里的尖括号不会把半截属性留进正文()
    {
        var page = EpubHtml.Extract(Xhtml("""<p>甲的<img src="x.png" alt="a > b">内容</p>"""));

        Assert.Equal("甲的内容", page.Text);
    }

    [Fact]
    public void 正文里没转义的尖括号不会把中间那段吃掉()
    {
        var page = EpubHtml.Extract(Xhtml("""<p>3 < 5 且 7 > 2，这是正文。</p>"""));

        Assert.Equal("3 < 5 且 7 > 2，这是正文。", page.Text);
    }

    [Fact]
    public void 注释里的尖括号不会漏进正文()
    {
        var page = EpubHtml.Extract(Xhtml("""<!-- 注释里有 > 也有 <p> --><p>正文</p>"""));

        Assert.Equal("正文", page.Text);
    }

    [Fact]
    public void 块级标签换成换行而其余标签只丢掉()
    {
        var page = EpubHtml.Extract(Xhtml("""<p>第一段</p><div>第二段<em>还是第二段</em></div>"""));

        Assert.Equal("第一段\n第二段还是第二段", page.Text);
    }

    [Fact]
    public void 章名取正文里的标题而不是文档的标题()
    {
        var page = EpubHtml.Extract("""
            <html><head><title>书名</title></head>
            <body><h1>第一章 开始</h1><p>正文</p></body></html>
            """);

        Assert.Equal("第一章 开始", page.Title);
        // 章名会由阅读器单独画一遍，正文里不该再出现一次。
        Assert.Equal("正文", page.Text);
    }

    [Fact]
    public void 标题标签的属性里带尖括号也照样取到标题()
    {
        var page = EpubHtml.Extract(Xhtml("""<h1 title="a > b">第一章</h1><p>正文</p>"""));

        Assert.Equal("第一章", page.Title);
    }

    [Fact]
    public void 锚点标签的属性里带尖括号也照样切得开()
    {
        // 带 > 的那个属性排在 id 前面：按 <[^>]*\bid… 找锚点会整个漏掉 s1，
        // 于是第一章没有归属、被当成上一段的尾巴接走。
        var parts = EpubHtml.SplitByFragments(
            Xhtml("""<h1 data-x="a > b" id="s1">第一章</h1><p>甲的内容</p><h1 id="s2">第二章</h1><p>乙的内容</p>"""),
            ["s1", "s2"]);

        Assert.Equal(["s1", "s2"], parts.Select(part => part.Fragment));
    }

    private static string Xhtml(string body) =>
        $"""<html xmlns="http://www.w3.org/1999/xhtml"><head><title>书名</title></head><body>{body}</body></html>""";
}
