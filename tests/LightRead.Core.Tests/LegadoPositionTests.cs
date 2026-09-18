using System.Text.RegularExpressions;
using LightRead.Core.Legado;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>
/// 接缝三：回传进度时的下标空间。服务端存的 <c>durChapterPos</c> 是「手机端排版之后那段文本的
/// 第几个字符」，不是「正文的第几个字符」——图片整段占一个字符、章标题排在正文之前。
/// 这里对着参考实现的两条规则验：<c>TextChapterLayout.calcTextLinePosition</c>（位置就是排版文本的下标）
/// 与 <c>ContentProcessor.getContent</c> + <c>BookContent.toString</c>（正文是若干个段落按 "\n" 拼起来的）。
/// </summary>
public class LegadoPositionTests
{
    private const string Image = "<img src='data:image/png;base64,AAAA'>";
    private const string Title = "第1章 起";

    [Fact]
    public void 没有图片也没有标题时两边下标完全一致()
    {
        const string raw = "　　第一段\n　　第二段\n　　第三段";

        for (var i = 0; i <= raw.Length; i++)
        {
            Assert.Equal(i, LegadoPosition.ToServer(raw, string.Empty, i));
            Assert.Equal(i, LegadoPosition.ToRaw(raw, string.Empty, i));
        }
    }

    [Fact]
    public void 标题占一个标题长加一个换行那么宽的前缀()
    {
        const string raw = "　　第一段\n　　第二段";
        var prefix = Title.Length + 1;

        // 正文第一个字的位置就是标题长度 + 1——标题本身不在我们手上的正文里。
        Assert.Equal(prefix, LegadoPosition.ToServer(raw, Title, 0));
        Assert.Equal(prefix + 1, LegadoPosition.ToServer(raw, Title, 1));

        // 解回来：正文开头是 0，标题里（或更靠前）的数也只能是 0。
        Assert.Equal(0, LegadoPosition.ToRaw(raw, Title, prefix));
        Assert.Equal(0, LegadoPosition.ToRaw(raw, Title, prefix - 1));
        Assert.Equal(0, LegadoPosition.ToRaw(raw, Title, 1));
        Assert.Equal(1, LegadoPosition.ToRaw(raw, Title, prefix + 1));

        // 没有标题就没有这个前缀。
        Assert.Equal(0, LegadoPosition.ToServer(raw, null, 0));
        Assert.Equal(0, LegadoPosition.ToServer(raw, string.Empty, 0));
        Assert.Equal(0, LegadoPosition.ToRaw(raw, null, 0));
        Assert.Equal(0, LegadoPosition.ToRaw(raw, string.Empty, 0));
        Assert.Equal(1, LegadoPosition.ToRaw(raw, string.Empty, 1));
    }

    [Fact]
    public void 图片整段只占一个字符()
    {
        var raw = "甲" + Image + "乙丙";

        // 服务端那边的编号：甲=1、图=2、乙=3、丙=4。
        Assert.Equal(1, LegadoPosition.ToServer(raw, string.Empty, 1));
        Assert.Equal(2, LegadoPosition.ToServer(raw, string.Empty, 1 + Image.Length));
        Assert.Equal(3, LegadoPosition.ToServer(raw, string.Empty, 2 + Image.Length));
        Assert.Equal(4, LegadoPosition.ToServer(raw, string.Empty, raw.Length));

        // 解回来：每个数都落在让累计到它的那个原始下标上，图片那一个字符两边都对得上。
        Assert.Equal(1, LegadoPosition.ToRaw(raw, string.Empty, 1));
        Assert.Equal(1 + Image.Length, LegadoPosition.ToRaw(raw, string.Empty, 2));
        Assert.Equal(2 + Image.Length, LegadoPosition.ToRaw(raw, string.Empty, 3));
        Assert.Equal(raw.Length, LegadoPosition.ToRaw(raw, string.Empty, 4));
    }

    [Fact]
    public void 一串换行只算一个()
    {
        const string raw = "甲\n\n\n乙";

        // 空段被服务端丢掉了，三个换行就是一道段分隔。
        Assert.Equal(1, LegadoPosition.ToServer(raw, string.Empty, 1));
        Assert.Equal(3, LegadoPosition.ToServer(raw, string.Empty, raw.Length));
        Assert.Equal(raw.IndexOf('乙'), LegadoPosition.ToRaw(raw, string.Empty, 2));
    }

    [Fact]
    public void 认标签的形状跟参考实现一致()
    {
        // 大小写不敏感、单双引号都认。
        Assert.Equal(1, LegadoPosition.ToServer("甲<IMG SRC=\"x\">乙", string.Empty, 1));

        // 没有收尾的尖括号不是标签，是普通正文——跟清洗正文那边一个态度。
        const string unclosed = "甲<img 乙";
        Assert.Equal(unclosed.Length - 1, LegadoPosition.ToServer(unclosed, string.Empty, unclosed.IndexOf('乙')));

        // img 后面直接接字母不算标签（对应参考实现正则里的 \b）。
        const string notTag = "甲<imga x>乙";
        Assert.Equal(notTag.IndexOf('乙'), LegadoPosition.ToServer(notTag, string.Empty, notTag.IndexOf('乙')));

        // 正文里的「3 < 5」不会被当成标签。
        const string plain = "3 < 5";
        Assert.Equal(plain.Length, LegadoPosition.ToServer(plain, string.Empty, plain.Length));
    }

    [Fact]
    public void 越界与空正文都夹在有效范围内()
    {
        Assert.Equal(0, LegadoPosition.ToServer(string.Empty, null, 5));
        Assert.Equal(0, LegadoPosition.ToRaw(string.Empty, null, 5));
        Assert.Equal(Title.Length + 1, LegadoPosition.ToServer(string.Empty, Title, 5));

        Assert.Equal(0, LegadoPosition.ToServer("甲<img src='x'>乙", string.Empty, -1));
        Assert.Equal(0, LegadoPosition.ToRaw("甲<img src='x'>乙", string.Empty, -1));

        // 一张图算一个字符：那三个单位都数得出来。
        Assert.Equal(3, LegadoPosition.ToServer("甲<img src='x'>乙", string.Empty, int.MaxValue));
        Assert.Equal("甲<img src='x'>乙".Length, LegadoPosition.ToRaw("甲<img src='x'>乙", string.Empty, int.MaxValue));

        // 整章只有一张图：这一章在那边就是一个字符，解到 1 只能落到末尾（它前面没有字）。
        Assert.Equal(1, LegadoPosition.ToServer(Image, string.Empty, Image.Length));
        Assert.Equal(Image.Length, LegadoPosition.ToRaw(Image, string.Empty, 1));
        Assert.Equal(Image.Length, LegadoPosition.ToRaw(Image, string.Empty, 2));
    }

    [Fact]
    public void 换算之后再换回来总是回到同一个服务端下标()
    {
        var raw = string.Join(
            "\n",
            "　　甲甲甲",
            "　　乙" + Image + "乙乙",
            string.Empty,
            "　　丙<img src=\"data:image/svg+xml;base64,BBBB\">丙");

        for (var i = 0; i <= raw.Length; i++)
        {
            var server = LegadoPosition.ToServer(raw, Title, i);
            Assert.Equal(server, LegadoPosition.ToServer(raw, Title, LegadoPosition.ToRaw(raw, Title, server)));
        }
    }

    [Fact]
    public void 参考实现算出来的段落位置能原样换回原文()
    {
        var raw = string.Join(
            "\n",
            "　　甲甲甲",
            "　　乙" + Image + "乙乙",
            "　　丙丙丙");

        var (rawStarts, rawEnds, serverStarts, serverEnds) = AndroidPositions(raw, Title);

        for (var i = 0; i < rawStarts.Length; i++)
        {
            // 段首与段末是手机落页用的那两个位置，两边必须一模一样。
            Assert.Equal(serverStarts[i], LegadoPosition.ToServer(raw, Title, rawStarts[i]));
            Assert.Equal(serverEnds[i], LegadoPosition.ToServer(raw, Title, rawEnds[i]));
            Assert.Equal(rawStarts[i], LegadoPosition.ToRaw(raw, Title, serverStarts[i]));
            Assert.Equal(rawEnds[i], LegadoPosition.ToRaw(raw, Title, serverEnds[i]));
        }

        // 图片在第二段里：那一段在原文里是 43 个字符，在服务端只占 6 个——差的就是那张图。
        var rawStart = raw.IndexOf("　　乙", StringComparison.Ordinal);
        var rawEnd = raw.IndexOf('\n', rawStart);
        Assert.Equal(43, rawEnd - rawStart);
        Assert.Equal(6, serverEnds[1] - serverStarts[1]);
        Assert.Equal(rawEnd - rawStart - Image.Length + 1, serverEnds[1] - serverStarts[1]);
    }

    /// <summary>
    /// 复刻参考实现（安卓端 <c>TextChapterLayout</c> + <c>ContentProcessor</c>）：
    /// 章标题排在正文之前、占「标题长度 + 一个换行」；正文按 "\n+" 分段；每段里的 &lt;img …&gt;
    /// 整段只占一个字符（text 样式是 srcReplaceStr、TEXT 样式是 reviewChar、整图样式是一个空格）；
    /// 每段末尾再加一个换行。
    /// </summary>
    /// <returns>每一段在原文里的起点/末端，以及它们在服务端下标空间里的对应值。</returns>
    private static (int[] RawStarts, int[] RawEnds, int[] ServerStarts, int[] ServerEnds) AndroidPositions(
        string raw,
        string title)
    {
        var image = new Regex("<img\\b[^>]*>", RegexOptions.IgnoreCase);
        var rawStarts = new List<int>();
        var rawEnds = new List<int>();
        var serverStarts = new List<int>();
        var serverEnds = new List<int>();

        var rawIndex = 0;
        var server = string.IsNullOrEmpty(title) ? 0 : title.Length + 1;

        foreach (var paragraph in Regex.Split(raw, "\n+"))
        {
            rawStarts.Add(rawIndex);
            rawEnds.Add(rawIndex + paragraph.Length);
            serverStarts.Add(server);
            server += image.Replace(paragraph, "图").Length;
            serverEnds.Add(server);

            rawIndex += paragraph.Length;
            while (rawIndex < raw.Length && raw[rawIndex] == '\n')
            {
                rawIndex++;
            }

            server++;
        }

        return (rawStarts.ToArray(), rawEnds.ToArray(), serverStarts.ToArray(), serverEnds.ToArray());
    }
}
