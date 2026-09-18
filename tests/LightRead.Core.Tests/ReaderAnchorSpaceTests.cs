using System.Net.Http;
using System.Text.Json;
using LightRead.Core.Legado;
using LightRead.Core.Progress;
using LightRead.Core.Reading;
using LightRead.Core.Sources;
using LightRead.Core.Text;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>
/// 端到端：web 书源 + 服务端正文 + 服务端存的那个章内位置。
///
/// 这一章里有一张内联图片。服务端那边（手机端排版文本）它整段只占一个字符，
/// 我们这边一个字都不少——于是「同一句话」在两边是两个不同的数。这个测试把两条路都跑一遍：
/// 换算过的落在对了的那一页，不换算的落在图片前面。
/// </summary>
public sealed class ReaderAnchorSpaceTests
{
    /// <summary>够长的一张图：换算与不换算差出一个整页还要多。</summary>
    private static readonly string HiddenImage =
        "<img src='data:image/png;base64," + new string('A', 160) + "'>";

    private const int JiaCount = 30;
    private const int YiCount = 50;

    /// <summary>写完这个位置的那台设备用的标题——它把标题排在正文之前，所以占「标题长 + 1」。</summary>
    private const string ChapterTitle = "第1章";

    private static readonly int TitleWidth = ChapterTitle.Length + 1;

    /// <summary>前 30 个字是甲，然后一张图，然后 50 个乙。正文总长随图片长度走。</summary>
    private static string ChapterContent => new string('甲', JiaCount) + HiddenImage + new string('乙', YiCount);

    /// <summary>第 25 个「乙」——它在服务端那边隔着整张图只有一个占位字符，在我们这边隔着整段标签。</summary>
    private static int RawIndexOfTarget => JiaCount + HiddenImage.Length + 24;

    /// <summary>同一个位置在服务端那边的数：标题前缀 + 30 个甲 + 图片那一个字符 + 24 个乙。</summary>
    private static int ServerIndexOfTarget => TitleWidth + JiaCount + 1 + 24;

    private static async Task<ReaderSession> OpenAtServerPositionAsync(Func<string, int, int>? mapper)
    {
        using var server = new FakeLegadoServer();
        server.SetBody(
            "/getChapterList",
            """{"data":[{"index":0,"title":"第1章","url":"chapter-1","wordCount":"80字"}],"errorMsg":"","isSuccess":true}""");
        server.SetBody(
            "/getBookContent",
            JsonSerializer.Serialize(new { data = ChapterContent, errorMsg = "", isSuccess = true }));

        var http = new HttpClient { BaseAddress = new Uri(server.BaseAddress) };
        var session = new ReaderSession(new LegadoBookSource(new LegadoClient(http)), new FakeMeasurer());

        var outcome = await session.OpenAsync(
            new Book("书", "作者", "book://1", "toc://1", string.Empty, string.Empty, string.Empty, 0, 0, 1),
            new ReadingAnchor(0, ServerIndexOfTarget),
            new PageBox(10, 2),
            new SanitizerOptions(),
            mapper);

        Assert.True(outcome.IsSuccess, outcome.ErrorMessage);
        return session;
    }

    [Fact]
    public async Task 服务端存的位置按它自己的下标空间换回原始下标()
    {
        var session = await OpenAtServerPositionAsync((raw, pos) => LegadoPosition.ToRaw(raw, ChapterTitle, pos));

        // 80 个可见字、每页 20 个，共 4 页；目标是第 25 个「乙」，落在第三页（显示下标 54）。
        Assert.Equal(4, session.PageCount);
        Assert.Equal(2, session.PageIndex);

        // 锚点落在页首（显示下标 40，也就是第 11 个「乙」），而不是换算进来的那个数。
        Assert.Equal(JiaCount + HiddenImage.Length + 10, session.Anchor.ChapterPos);
    }

    [Fact]
    public async Task 不换算就会落在图片前面()
    {
        var session = await OpenAtServerPositionAsync(mapper: null);

        // 那个数在我们这边的正文里落在图片中间，换出来的显示位置是「甲刚读完」那儿——差了一页。
        Assert.Equal(1, session.PageIndex);
        Assert.NotEqual(RawIndexOfTarget, session.Anchor.ChapterPos);
    }
}
