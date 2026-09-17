using System.Text;

namespace LightRead.Core.Text;

/// <summary>
/// 本地 txt 与 epub 里 XHTML 的编码探测。只有这几条规则，按优先级来：
/// BOM 优先 → 严格 UTF-8 试解 → 失败就按 GB18030。
///
/// 顺序不能换：GB18030 的中文几乎必然不是合法 UTF-8（字节对落在 UTF-8 的非法区间），
/// 所以「能不能严格解成 UTF-8」是个很干净的判据。反过来先试 GB18030 就没有判据了——
/// 任何字节序列都是合法的 GB18030，UTF-8 文件会被它照单全收。
/// </summary>
public static class TextEncodingDetector
{
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];
    private static readonly byte[] Utf16LeBom = [0xFF, 0xFE];
    private static readonly byte[] Utf16BeBom = [0xFE, 0xFF];

    // throwOnInvalidBytes: 解不动就抛，而不是塞一堆 U+FFFD 蒙混过关——那正是乱码的来源。
    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    private static readonly Encoding Gb18030;

    static TextEncodingDetector()
    {
        // GB18030 不在默认编码表里，得先把 code pages 提供程序装上。
        // 它随共享框架发布，不需要引包。
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Gb18030 = Encoding.GetEncoding("GB18030");
    }

    /// <summary>
    /// 把文件字节解成正文。BOM 不进入正文——它要是漏进去，章内偏移会整体差三个字符，
    /// 而阅读锚点是按字符算的。
    /// </summary>
    public static string Decode(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return string.Empty;
        }

        // UTF-16 的 BOM 不认的话，整篇会被当成 GB18030 读成乱码——先按 BOM 认下来。
        if (bytes.AsSpan().StartsWith(Utf16LeBom))
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.AsSpan().StartsWith(Utf16BeBom))
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.AsSpan().StartsWith(Utf8Bom))
        {
            return Encoding.UTF8.GetString(bytes, Utf8Bom.Length, bytes.Length - Utf8Bom.Length);
        }

        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Gb18030.GetString(bytes);
        }
    }
}
