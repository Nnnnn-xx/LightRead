using System.Text.RegularExpressions;
using LightRead.Core.Legado;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>
/// 接缝三：回传进度时的下标空间。服务端存的位置是「它自己排版之后的第几个字符」，
/// 我们这边是「原始正文的第几个字符」，差的就是被它摘掉的图片标签。
/// </summary>
public class LegadoPositionTests
{
    private const string Image = "<img src='data:image/png;base64,AAAA'>";

    [Fact]
    public void 正文里没有图片时两边下标完全一致()
    {
        const string raw = "　　第一段\n　　第二段\n　　第三段";

        for (var i = 0; i <= raw.Length; i++)
        {
            Assert.Equal(i, LegadoPosition.ToServer(raw, i));
            Assert.Equal(i, LegadoPosition.ToRaw(raw, i));
        }
    }

    [Fact]
    public void 图片整段不占位置()
    {
        var raw = "甲" + Image + "乙丙";

        // 「乙」在服务端那边是第 2 个字符（甲之后），在原文里是第 3 个。
        Assert.Equal(1, LegadoPosition.ToServer(raw, raw.IndexOf('乙')));
        Assert.Equal(3, LegadoPosition.ToServer(raw, raw.Length));
        // 换算回去落在标签起点：它跟「乙」是同一个显示位置，而锚点不该落到标签中间。
        Assert.Equal(1, LegadoPosition.ToRaw(raw, 1));
    }

    [Fact]
    public void 一串换行只算一个()
    {
        const string raw = "甲\n\n\n乙";

        Assert.Equal(2, LegadoPosition.ToServer(raw, raw.IndexOf('乙')));
        Assert.Equal(raw.IndexOf('乙'), LegadoPosition.ToRaw(raw, 2));
    }

    [Fact]
    public void 认标签的形状跟参考实现一致()
    {
        // 大小写不敏感、单双引号都认。
        Assert.Equal(1, LegadoPosition.ToServer("甲<IMG SRC=\"x\">乙", 1 + "<IMG SRC=\"x\">".Length));

        // 没有收尾的尖括号不是标签，是普通正文——跟清洗正文那边一个态度。
        const string unclosed = "甲<img 乙";
        Assert.Equal(unclosed.Length - 1, LegadoPosition.ToServer(unclosed, unclosed.IndexOf('乙')));

        // img 后面直接接字母不算标签（对应正则里的 \b）。
        const string notTag = "甲<imga x>乙";
        Assert.Equal(notTag.IndexOf('乙'), LegadoPosition.ToServer(notTag, notTag.IndexOf('乙')));

        // 正文里的「3 < 5」不会被当成标签。
        const string plain = "3 < 5";
        Assert.Equal(plain.Length, LegadoPosition.ToServer(plain, plain.Length));
    }

    [Fact]
    public void 越界与空正文都夹在有效范围内()
    {
        Assert.Equal(0, LegadoPosition.ToServer(string.Empty, 5));
        Assert.Equal(0, LegadoPosition.ToRaw(string.Empty, 5));
        Assert.Equal(0, LegadoPosition.ToServer("甲<img src='x'>乙", -1));
        Assert.Equal(0, LegadoPosition.ToRaw("甲<img src='x'>乙", -1));
        Assert.Equal(2, LegadoPosition.ToServer("甲<img src='x'>乙", int.MaxValue));
        Assert.Equal("甲<img src='x'>乙".Length, LegadoPosition.ToRaw("甲<img src='x'>乙", int.MaxValue));

        // 整章只有一张图：服务端那边这一章是空的，换算回去只能落到末尾。
        Assert.Equal(0, LegadoPosition.ToServer(Image, Image.Length));
        Assert.Equal(Image.Length, LegadoPosition.ToRaw(Image, 1));
    }

    [Fact]
    public void 换算之后再换回来总是回到同一个服务端下标()
    {
        var raw = string.Join(
            "\n",
            "　　甲甲甲",
            "　　乙" + Image + "乙乙",
            "\n",
            "　　丙<img src=\"data:image/svg+xml;base64,BBBB\">丙");

        for (var i = 0; i <= raw.Length; i++)
        {
            var server = LegadoPosition.ToServer(raw, i);
            Assert.Equal(server, LegadoPosition.ToServer(raw, LegadoPosition.ToRaw(raw, server)));
        }
    }

    [Fact]
    public void 参考实现web端算出来的位置能原样换回原文()
    {
        var raw = string.Join(
            "\n",
            "　　甲甲甲",
            "　　乙" + Image + "乙乙",
            "　　丙丙丙");

        var web = WebChapterPositions(raw);

        // 图片在第二段里，所以第二段那一行报出来的值已经比原文下标小了一整段标签。
        var paragraphStart = raw.IndexOf("　　乙", StringComparison.Ordinal);
        var separatorAfterIt = raw.IndexOf('\n', paragraphStart);
        var rawAtReported = LegadoPosition.ToRaw(raw, web[1]);

        Assert.Equal(separatorAfterIt, rawAtReported);
        Assert.Equal(web[1], LegadoPosition.ToServer(raw, rawAtReported));

        // 第一段在图片之前，两边还是同一个数——偏差是「过了第一张图才开始」的。
        Assert.Equal(web[0], LegadoPosition.ToServer(raw, raw.IndexOf('\n')));
    }

    /// <summary>
    /// 复刻参考实现 web 端 ChapterContent.vue 的算法：逐段去掉 &lt;img …&gt; 再累计长度，
    /// 段与段之间加一个换行；它记下来的是那一行报出去的值。
    /// </summary>
    private static int[] WebChapterPositions(string raw)
    {
        var hidden = new Regex("<img\\b[^>]*>", RegexOptions.IgnoreCase);
        var positions = new List<int>();
        var pos = -1;

        foreach (var paragraph in raw.Split('\n'))
        {
            pos += hidden.Replace(paragraph, string.Empty).Length + 1;
            positions.Add(pos);
        }

        return positions.ToArray();
    }
}
