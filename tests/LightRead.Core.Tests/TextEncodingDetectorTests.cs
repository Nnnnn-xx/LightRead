using System.Text;
using LightRead.Core.Text;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>
/// 接缝外的纯函数：本地 txt 的编码探测。中文 txt 大量是 GB18030，
/// 按 UTF-8 直接读会满屏乱码，所以这一步是「本地书能不能用」的生死线。
/// </summary>
public class TextEncodingDetectorTests
{
    // 「第一章 开始」的 GB18030 字节。写死而不用 Encoding 现算：
    // 预期值要来自独立的事实，不能按被测代码同样的方式推出来。
    private static readonly byte[] Gb18030FirstChapter =
    [
        0xB5, 0xDA, 0xD2, 0xBB, 0xD5, 0xC2, 0x20, 0xBF, 0xAA, 0xCA, 0xBC,
    ];

    [Fact]
    public void 带BOM的UTF8解出来不带BOM也不乱码()
    {
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }
            .Concat(Encoding.UTF8.GetBytes("第一章 开始"))
            .ToArray();

        Assert.Equal("第一章 开始", TextEncodingDetector.Decode(bytes));
    }

    [Fact]
    public void 不带BOM的UTF8中文能正确解出来()
    {
        var bytes = Encoding.UTF8.GetBytes("第一章 开始");

        Assert.Equal("第一章 开始", TextEncodingDetector.Decode(bytes));
    }

    [Fact]
    public void 没有BOM的GB18030中文按GB18030解而不是乱码()
    {
        Assert.Equal("第一章 开始", TextEncodingDetector.Decode(Gb18030FirstChapter));
    }

    [Fact]
    public void 带UTF16小端BOM的文本按UTF16解而不是当成GB18030乱码()
    {
        var bytes = new byte[] { 0xFF, 0xFE }.Concat(Encoding.Unicode.GetBytes("第一章 开始")).ToArray();

        Assert.Equal("第一章 开始", TextEncodingDetector.Decode(bytes));
    }

    [Fact]
    public void 带UTF16大端BOM的文本按UTF16解()
    {
        var bytes = new byte[] { 0xFE, 0xFF }.Concat(Encoding.BigEndianUnicode.GetBytes("第一章 开始")).ToArray();

        Assert.Equal("第一章 开始", TextEncodingDetector.Decode(bytes));
    }

    [Fact]
    public void 纯ASCII内容照常解出来()
    {
        var bytes = Encoding.ASCII.GetBytes("Chapter 1");

        Assert.Equal("Chapter 1", TextEncodingDetector.Decode(bytes));
    }

    [Fact]
    public void 空文件解成空串而不是抛异常()
    {
        Assert.Equal(string.Empty, TextEncodingDetector.Decode([]));
    }
    [Fact]
    public void 没有BOM的UTF16也认得出来()
    {
        // 中文 Windows 上的一些老工具会不带 BOM 就写 UTF-16。不认的话它会漏到严格 UTF-8
        // （UTF-16 的字节常有前半段还算合法的，于是解出一串夹着 NUL 的垃圾）再落到 GB18030，
        // 而 GB18030 什么字节都收——就再也纠不回来了。
        // 用 ASCII 内容：那种 UTF-16 里的 NUL 全落在同一侧，判据最清楚。
        var text = "Chapter One, and so it begins";

        Assert.Equal(text, TextEncodingDetector.Decode(Encoding.Unicode.GetBytes(text)));
        Assert.Equal(text, TextEncodingDetector.Decode(Encoding.BigEndianUnicode.GetBytes(text)));
    }

    [Fact]
    public void 汉字的UTF16两侧都有NUL时宁可不猜也不猜错()
    {
        // 汉字里「一」(U+4E00) 这类字在小端下会把 NUL 放在偶数位，单看 NUL 的分布跟大端分不开。
        // 这时不猜：猜错等于把一本好书读成乱码，而不猜至少还留着原来那条路。
        var decoded = TextEncodingDetector.Decode(Encoding.Unicode.GetBytes("一 一 一 一"));

        Assert.NotEqual("一 一 一 一", decoded);
        // 落回严格 UTF-8 的结果：NUL 是合法 UTF-8，所以它「解得动」，只是内容没意义。
        Assert.Contains('\0', decoded);
    }
}
