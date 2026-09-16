using LightRead.Core.Text;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>
/// 接缝二的一半：正文清洗。服务端返回的是纯文本，但句中会残留源站的 HTML 片段。
/// </summary>
public class TextSanitizerTests
{
    [Fact]
    public void 没有标签的正文原样保留()
    {
        const string raw = "　　第一段\n　　第二段";

        Assert.Equal(raw, TextSanitizer.Sanitize(raw).Display);
    }

    [Fact]
    public void 剥离句子中间残留的内联图片标签()
    {
        const string raw = "　　第一段<img src=\"data:image/svg+xml;base64,AAAA\" class='icon'>继续接上";

        Assert.Equal("　　第一段继续接上", TextSanitizer.Sanitize(raw).Display);
    }

    [Fact]
    public void 剥掉的内容留在调试记录里()
    {
        const string raw = "前<img src='x'>后";

        Assert.Contains("<img src='x'>", TextSanitizer.Sanitize(raw).RemovedFragments);
    }

    [Fact]
    public void 对照表把显示下标换算回原始下标()
    {
        const string raw = "　　甲<img src='xxxxx'>乙";
        var sanitized = TextSanitizer.Sanitize(raw);

        var displayIndexOfYi = sanitized.Display.IndexOf('乙');

        Assert.Equal(raw.IndexOf('乙'), sanitized.ToRaw(displayIndexOfYi));
        Assert.Equal(displayIndexOfYi, sanitized.ToDisplay(raw.IndexOf('乙')));
    }

    [Fact]
    public void 对照表在剥掉标签前后的普通字符上也对得上()
    {
        const string raw = "甲<img src='xxxxx'>乙";
        var sanitized = TextSanitizer.Sanitize(raw);

        Assert.Equal(raw.IndexOf('甲'), sanitized.ToRaw(0));
        Assert.Equal(0, sanitized.ToDisplay(0));
    }

    [Fact]
    public void 解码常见实体()
    {
        Assert.Equal("甲&乙'丙", TextSanitizer.Sanitize("甲&amp;乙&#39;丙").Display);
    }

    [Fact]
    public void 解码排版类命名字体实体()
    {
        Assert.Equal("“引号”…", TextSanitizer.Sanitize("&ldquo;引号&rdquo;&hellip;").Display);
    }

    [Fact]
    public void 解码命名实体与数字实体()
    {
        Assert.Equal("小于<大于>", TextSanitizer.Sanitize("小于&lt;大于&gt;").Display);
        Assert.Equal("换\n行", TextSanitizer.Sanitize("换&#10;行").Display);
    }

    [Fact]
    public void 段首全角空格可以按设置去掉而锚点仍然指得回原文()
    {
        const string raw = "　　第一段\n　　第二段";
        var sanitized = TextSanitizer.Sanitize(raw, new SanitizerOptions { StripParagraphIndent = true });

        Assert.Equal("第一段\n第二段", sanitized.Display);
        var secondParagraphDisplayIndex = sanitized.Display.IndexOf('第', 1);
        Assert.Equal(raw.LastIndexOf('第'), sanitized.ToRaw(secondParagraphDisplayIndex));
    }

    [Fact]
    public void 未闭合的尖括号不会把后面整段正文吃掉()
    {
        const string raw = "正常文字 < 一个孤立的尖括号 后面的正文";

        Assert.Equal(raw, TextSanitizer.Sanitize(raw).Display);
    }

    [Fact]
    public void 剥掉一个没闭合的标签时不会丢掉后续正文()
    {
        const string raw = "甲<img src='x' 乙丙丁";

        var sanitized = TextSanitizer.Sanitize(raw);

        Assert.StartsWith("甲", sanitized.Display);
        Assert.Contains("乙丙丁", sanitized.Display);
    }
}
