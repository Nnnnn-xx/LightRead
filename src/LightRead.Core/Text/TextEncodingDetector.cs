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

        // 没带 BOM 的 UTF-16：中文 Windows 上的一些老工具会这么输出。这一步不能省——漏下去
        // 先试严格 UTF-8（UTF-16 的字节往往前半段还算合法，于是解出一串夹着 NUL 的垃圾），
        // 再落到 GB18030，而它什么字节都收，就再也纠不回来了。
        if (GuessUtf16(bytes) is { } utf16)
        {
            return utf16.GetString(bytes);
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

    /// <summary>
    /// 没带 BOM 的 UTF-16 猜一把，猜不出就是 null（正常情况）。
    ///
    /// 判据是 NUL 的分布：UTF-16 里每个 ASCII 字符都带一个 NUL 字节，于是「NUL 很多、
    /// 而且几乎都落在同一侧（奇数位＝小端，偶数位＝大端）」基本只可能是它。汉字的 UTF-16
    /// 里 NUL 会落在两侧，那时**故意不猜**——猜错等于把一本好书读成乱码，而不猜至少还留着
    /// 原来那条路（严格 UTF-8 → GB18030），而 GB18030 的正文里本来就几乎不出现 NUL。
    /// </summary>
    private static Encoding? GuessUtf16(byte[] bytes)
    {
        // UTF-16 的字节数必然是偶数；奇数长度直接排除。
        if (bytes.Length < 4 || bytes.Length % 2 != 0)
        {
            return null;
        }

        var probe = Math.Min(64, bytes.Length);
        var even = 0;
        var odd = 0;

        for (var i = 0; i < probe; i++)
        {
            if (bytes[i] != 0)
            {
                continue;
            }

            if (i % 2 == 0)
            {
                even++;
            }
            else
            {
                odd++;
            }
        }

        var many = Math.Max(even, odd);
        var few = Math.Min(even, odd);

        // 三个条件都要：NUL 够多、占探测长度至少 1/8、而且明显偏向一侧。
        // 偏向这一条最关键——汉字里 U+XX00 这类字（如「一」）在**小端**下会把 NUL 放在
        // 偶数位，单看分布跟大端分不开；那时两侧都不占优，于是不猜。
        if (many < 4 || many < probe / 8 || many < few * 4)
        {
            return null;
        }

        // NUL 落在奇数位 = 低字节恒为 0 = 小端。
        return odd > even ? Encoding.Unicode : Encoding.BigEndianUnicode;
    }
}
