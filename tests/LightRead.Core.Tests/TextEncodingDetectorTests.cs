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
}
