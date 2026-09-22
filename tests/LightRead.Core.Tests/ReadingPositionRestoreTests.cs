using LightRead.Core.Legado;
using LightRead.Core.Progress;
using LightRead.Core.Sources;

namespace LightRead.Core.Tests;

/// <summary>
/// 打开一本书落在哪个锚点上：web 书听「写得晚」的那一份，本地书以本机为准。
///
/// 这条规则写错的后果不是「位置差一点」：固定听本机，紧接着那次回传就把旧位置写回
/// 服务端、覆盖掉在别处读过的进度；固定听服务端，本机刚读过的那几章又白读。
/// </summary>
public class ReadingPositionRestoreTests
{
    private const string WebUrl = "http://server/book/1";

    private static readonly Dictionary<string, ReadingAnchor> NoPositions = [];
    private static readonly Dictionary<string, long> NoTimes = [];

    private static ShelfEntry Web(int chapterIndex, int chapterPos, long time = 0) =>
        new(
            new Book(
                "web 书",
                "作者甲",
                WebUrl,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                chapterIndex,
                chapterPos,
                30,
                time),
            BookSourceKind.Web);

    private static ShelfEntry Local(string url = "local:1") =>
        new(
            new Book(
                "本地书",
                string.Empty,
                url,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                0,
                0,
                5),
            BookSourceKind.Local);

    [Fact]
    public void web书服务端那份写得晚时听服务端的()
    {
        // 本机读到第 800 章，但那是 1000 记下的；服务端这份是 2000 写的。
        // 按「谁最近动过谁说了算」，位置会退回服务端那份（第 767 章）——这是选定的语义。
        var positions = new Dictionary<string, ReadingAnchor> { [WebUrl] = new(800, 120) };
        var times = new Dictionary<string, long> { [WebUrl] = 1000 };

        var (anchor, posMapper, originTime) = ReadingPositionRestore.For(Web(766, 1479, 2000), positions, times);

        Assert.Equal(2000, originTime);   // 采纳服务端那份：达到时间一并带过来
        Assert.Equal(new ReadingAnchor(766, 1479), anchor);
        Assert.NotNull(posMapper);
    }

    [Fact]
    public void web书本机那份写得晚时听本机的()
    {
        var positions = new Dictionary<string, ReadingAnchor> { [WebUrl] = new(800, 120) };
        var times = new Dictionary<string, long> { [WebUrl] = 2000 };

        var (anchor, posMapper, originTime) = ReadingPositionRestore.For(Web(766, 1479, 1000), positions, times);

        Assert.Equal(0, originTime);      // 采用本机那份：时间本来就在本机记录里
        Assert.Equal(new ReadingAnchor(800, 120), anchor);
        Assert.Null(posMapper);   // 本机记的本来就是原始下标
    }

    [Fact]
    public void web书两边时间一样时听服务端的()
    {
        var positions = new Dictionary<string, ReadingAnchor> { [WebUrl] = new(800, 120) };
        var times = new Dictionary<string, long> { [WebUrl] = 1000 };

        var (anchor, _, _) = ReadingPositionRestore.For(Web(766, 1479, 1000), positions, times);

        Assert.Equal(new ReadingAnchor(766, 1479), anchor);
    }

    [Fact]
    public void web书本机那份没有时间时听服务端的()
    {
        // 旧 config.json 里留下的位置没有时间——「时间未知」一律让服务端赢。
        var positions = new Dictionary<string, ReadingAnchor> { [WebUrl] = new(800, 120) };

        var (anchor, _, _) = ReadingPositionRestore.For(Web(766, 1479, 5), positions, NoTimes);

        Assert.Equal(new ReadingAnchor(766, 1479), anchor);
    }

    [Fact]
    public void web书服务端那份没有时间时听本机的()
    {
        // 服务端记 0 表示它没有这份信息（老客户端没带这个字段、或字段缺失），本机那份是有时间戳的。
        var positions = new Dictionary<string, ReadingAnchor> { [WebUrl] = new(800, 120) };
        var times = new Dictionary<string, long> { [WebUrl] = 1000 };

        var (anchor, posMapper, originTime) = ReadingPositionRestore.For(Web(5, 0, 0), positions, times);

        Assert.Equal(0, originTime);      // 本机那份胜出，同样不需要来源时间
        Assert.Equal(new ReadingAnchor(800, 120), anchor);
        Assert.Null(posMapper);
    }

    [Fact]
    public void web书没存过本机位置时用服务端进度()
    {
        var (anchor, _, _) = ReadingPositionRestore.For(Web(5, 0, 1000), NoPositions, NoTimes);

        Assert.Equal(new ReadingAnchor(5, 0), anchor);
    }

    [Fact]
    public void web书的章内位置要换算回原始正文下标()
    {
        var (_, posMapper, _) = ReadingPositionRestore.For(Web(0, 4, 1000), NoPositions, NoTimes);

        Assert.NotNull(posMapper);
        // 服务端的数是「手机排版文本里的下标」：图片整段占一个字符。
        // 这本书的 durChapterTitle 是空串，所以没有标题前缀。
        const string raw = "第一段<img src=\"x\">第二段";

        // 3 是图片那一个字符自己的位置，取标签起点。
        Assert.Equal(3, posMapper!(raw, 3));

        // 4 是图片之后，也就是第二段的第一个字。
        Assert.Equal(16, posMapper!(raw, 4));
        Assert.Equal(17, posMapper!(raw, 5));
    }

    [Fact]
    public void 手动拉取用服务端那份即使本机更晚()
    {
        // FromServer 不比时间戳：本机这份晚得多，它照样给服务端的。
        var positions = new Dictionary<string, ReadingAnchor> { [WebUrl] = new(800, 120) };
        var times = new Dictionary<string, long> { [WebUrl] = 9000 };

        var (fromServer, serverMapper, originTime) = ReadingPositionRestore.FromServer(Web(766, 1479, 1000));
        Assert.Equal(1000, originTime);   // 显式拉取也把服务端的时间一并带过来
        var (compared, _, _) = ReadingPositionRestore.For(Web(766, 1479, 1000), positions, times);

        Assert.Equal(new ReadingAnchor(766, 1479), fromServer);   // 显式拉取：服务端停在哪就是哪
        Assert.Equal(new ReadingAnchor(800, 120), compared);       // 自动打开：本机更晚，听本机的
        Assert.NotNull(serverMapper);                              // 服务端那个数仍然要换算
    }

    [Fact]
    public void 本地书用本机存的进度且不换算()
    {
        var entry = Local();
        var positions = new Dictionary<string, ReadingAnchor> { [entry.Book.BookUrl] = new(7, 42) };
        var times = new Dictionary<string, long> { [entry.Book.BookUrl] = 2000 };

        var (anchor, posMapper, originTime) = ReadingPositionRestore.For(entry, positions, times);

        Assert.Equal(0, originTime);      // 本地书没有服务端那一份
        Assert.Equal(new ReadingAnchor(7, 42), anchor);
        Assert.Null(posMapper);
    }

    [Fact]
    public void 本地书没存过进度就从第一章开头开始()
    {
        var (anchor, posMapper, originTime) = ReadingPositionRestore.For(Local(), NoPositions, NoTimes);

        Assert.Equal(0, originTime);      // 本地书没有服务端那一份
        Assert.Equal(ReadingAnchor.Start, anchor);
        Assert.Null(posMapper);
    }
}
