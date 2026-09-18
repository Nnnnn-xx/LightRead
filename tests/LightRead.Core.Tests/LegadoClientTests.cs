using System.Diagnostics;
using LightRead.Core.Legado;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>把退避延时记下来但不真的等待，让重试策略变成可断言的行为而不是等待时间。</summary>
internal sealed class RecordingDelayScheduler : IDelayScheduler
{
    public List<TimeSpan> Recorded { get; } = [];

    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        Recorded.Add(delay);
        return Task.CompletedTask;
    }
}

/// <summary>
/// 接缝一：Legado 客户端对着一个真的假 Legado 服务。协议里所有反直觉的地方都在这里被钉住。
/// </summary>
public class LegadoClientTests
{
    private const string BookshelfJson = """
        {"data":[{"name":"夜的命名术","author":"会说话的肘子","bookUrl":"data:;base64,AAA,{\"type\":\"qingtian\"}","tocUrl":"data:;base64,BBB,{\"type\":\"qingtian\"}","coverUrl":"http://x/c.png","latestChapterTitle":"第1692章 终","durChapterTime":1789552990708,"durChapterIndex":738,"durChapterPos":2196,"durChapterTitle":"第739章 将残暴","totalChapterNum":1692}],"errorMsg":"","isSuccess":true}
        """;

    private const string ChapterListJson = """
        {"data":[{"index":0,"title":"第1章 等了二十年的金手指","url":"data:;base64,CCC,{\"type\":\"qingtian3\"}","wordCount":"2384字"},{"index":1,"title":"第2章 名字","url":"data:;base64,DDD,{\"type\":\"qingtian3\"}","wordCount":"2011字"}],"errorMsg":"","isSuccess":true}
        """;

    private const string ContentJson = """
        {"data":"　　正文第一段<img src='x'>继续\n　　正文第二段","errorMsg":"","isSuccess":true}
        """;

    private const string LocalBookUrl = "data:;base64,eyJib29rX2lkIjoiTnpReSJ9,{\"type\":\"qingtian\"}";

    private static LegadoClient NewClient(FakeLegadoServer server, IDelayScheduler? delays = null) =>
        new(
            new HttpClient { BaseAddress = new Uri(server.BaseAddress) },
            new LegadoClientOptions(),
            delays ?? new RecordingDelayScheduler());

    // ---- 不存在与内容类型 ----

    [Fact]
    public async Task 服务端用回显路径表示不存在时判为失败而不是空数据()
    {
        using var server = new FakeLegadoServer();

        var result = await NewClient(server).GetBookshelfAsync();

        Assert.False(result.IsSuccess);
        Assert.Null(result.Value);
    }

    [Fact]
    public async Task 不存在时不会把回显正文当成书籍数据()
    {
        using var server = new FakeLegadoServer();

        var result = await NewClient(server).GetChapterListAsync(LocalBookUrl);

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task JSON被标成text_html时仍然能解析()
    {
        using var server = new FakeLegadoServer();
        server.SetBody("/getBookshelf", BookshelfJson);

        var result = await NewClient(server).GetBookshelfAsync();

        Assert.True(result.IsSuccess);
        Assert.Single(result.Value!);
    }

    // ---- 地址编码 ----

    [Fact]
    public async Task 地址参数总是百分号编码的()
    {
        using var server = new FakeLegadoServer();
        server.SetBody("/getChapterList", ChapterListJson);

        await NewClient(server).GetChapterListAsync(LocalBookUrl);

        var query = Assert.Single(server.RequestedQueries);
        Assert.Contains(Uri.EscapeDataString(LocalBookUrl), query);
        Assert.DoesNotContain(":", query);
        Assert.DoesNotContain("{", query);
    }

    [Fact]
    public async Task 取正文用的是书籍地址加章序号而不是章节地址()
    {
        using var server = new FakeLegadoServer();
        server.SetBody("/getBookContent", ContentJson);

        await NewClient(server).GetBookContentAsync(LocalBookUrl, 7);

        Assert.Equal("/getBookContent", Assert.Single(server.RequestedPaths));
        var query = Assert.Single(server.RequestedQueries);
        Assert.Contains("index=7", query);
        Assert.Contains(Uri.EscapeDataString(LocalBookUrl), query);
    }

    // ---- 重试与退避 ----

    [Fact]
    public async Task 冷启动时的假未找到会被重试消化掉()
    {
        using var server = new FakeLegadoServer();
        server.EnqueueBody("/getBookContent", """{"errorMsg":"未找到","isSuccess":false}""");
        server.SetBody("/getBookContent", ContentJson);

        var result = await NewClient(server).GetBookContentAsync(LocalBookUrl, 0);

        Assert.True(result.IsSuccess);
        Assert.Contains("正文第一段", result.Value);
        Assert.Equal(2, server.RequestedPaths.Count);
    }

    [Fact]
    public async Task 连续失败时按退避重试之后返回可识别的失败()
    {
        using var server = new FakeLegadoServer();
        server.FailPath("/getBookshelf");
        var delays = new RecordingDelayScheduler();

        var result = await NewClient(server, delays).GetBookshelfAsync();

        Assert.False(result.IsSuccess);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        Assert.Equal(4, server.RequestedPaths.Count);
        Assert.Equal([0.5, 1.5, 4.0], delays.Recorded.Select(d => d.TotalSeconds));
    }

    [Fact]
    public async Task 服务端说失败时也会重试()
    {
        using var server = new FakeLegadoServer();
        server.SetBody("/getBookshelf", """{"errorMsg":"服务器开小差","isSuccess":false}""");

        var result = await NewClient(server).GetBookshelfAsync();

        Assert.False(result.IsSuccess);
        Assert.Equal(4, server.RequestedPaths.Count);
    }

    [Fact]
    public async Task 进度写回失败时只尝试一次不重试()
    {
        using var server = new FakeLegadoServer();
        server.FailPath("/saveBookProgress");
        var delays = new RecordingDelayScheduler();
        var progress = new BookProgress("夜的命名术", "会说话的肘子", 738, 2196, 1789552990708, "第739章");

        var result = await NewClient(server, delays).SaveProgressAsync(progress);

        Assert.False(result.IsSuccess);
        Assert.Single(server.RequestedPaths);
        Assert.Empty(delays.Recorded);
    }

    [Fact]
    public async Task 没配地址时不进退避而是立刻返回()
    {
        // 「没配地址」是配置错，不是网络抖动：重试一万次也是同一个结果。
        // 这条曾经让每次启动白等 0.5+1.5+4 = 6 秒（书架与恢复上次那本书都被它挡住）。
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var delays = new RecordingDelayScheduler();
        var client = new LegadoClient(http, new LegadoClientOptions(), delays);

        var sw = Stopwatch.StartNew();
        var result = await client.GetBookshelfAsync();
        sw.Stop();

        Assert.False(result.IsSuccess);
        Assert.Equal(LegadoClient.MissingAddress, result.ErrorMessage);
        Assert.Empty(delays.Recorded);
        Assert.True(
            sw.Elapsed < TimeSpan.FromSeconds(1),
            $"不该等待退避，实际用了 {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task 客户端已释放时也不进退避()
    {
        // 同一类：对象都没了，重试注定重复同一个异常。
        // 换地址或退出时 AppHost 会释放 HttpClient，而书架刷新是 fire-and-forget 的，
        // 没人 await 的 6 秒会把退出路径拖住。
        using var server = new FakeLegadoServer();
        server.SetBody("/getBookshelf", BookshelfJson);

        using var http = new HttpClient { BaseAddress = new Uri(server.BaseAddress) };
        var delays = new RecordingDelayScheduler();
        var client = new LegadoClient(http, new LegadoClientOptions(), delays);
        http.Dispose();

        var result = await client.GetBookshelfAsync();

        Assert.False(result.IsSuccess);
        Assert.Contains("连接已中断", result.ErrorMessage);
        Assert.Empty(delays.Recorded);
    }

    // ---- 白名单 ----

    [Fact]
    public async Task 白名单之外的端点在任何情况下都不会被请求()
    {
        using var server = new FakeLegadoServer();
        server.SetBody("/getBookshelf", BookshelfJson);
        server.SetBody("/getChapterList", ChapterListJson);
        server.SetBody("/getBookContent", ContentJson);
        server.SetBody("/saveBookProgress", """{"data":"","errorMsg":"","isSuccess":true}""");
        var client = NewClient(server);

        await client.GetBookshelfAsync();
        await client.GetChapterListAsync(LocalBookUrl);
        await client.GetBookContentAsync(LocalBookUrl, 0);
        await client.SaveProgressAsync(new BookProgress("a", "b", 1, 2, 3, null));

        string[] allowed = ["/getBookshelf", "/getChapterList", "/getBookContent", "/saveBookProgress", "/cover"];
        Assert.NotEmpty(server.RequestedPaths);
        Assert.All(server.RequestedPaths, path => Assert.Contains(path, allowed));
        Assert.DoesNotContain("/getBookSources", server.RequestedPaths);
        Assert.DoesNotContain("/refreshToc", server.RequestedPaths);
    }

    [Fact]
    public async Task 封面按二进制取回而不是当成信封解析()
    {
        using var server = new FakeLegadoServer();
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];
        server.SetBinaryBody("/cover", png);

        var result = await NewClient(server).GetCoverAsync("http://x/c.png");

        Assert.True(result.IsSuccess);
        Assert.Equal(png, result.Value);
        Assert.Contains("path=", Assert.Single(server.RequestedQueries));
        Assert.Contains(Uri.EscapeDataString("http://x/c.png"), Assert.Single(server.RequestedQueries));
    }

    // ---- 解析 ----

    [Fact]
    public async Task 书架项解析出阅读进度相关字段()
    {
        using var server = new FakeLegadoServer();
        server.SetBody("/getBookshelf", BookshelfJson);

        var book = Assert.Single((await NewClient(server).GetBookshelfAsync()).Value!);

        Assert.Equal("夜的命名术", book.Name);
        Assert.Equal("会说话的肘子", book.Author);
        Assert.Equal(738, book.DurChapterIndex);
        Assert.Equal(2196, book.DurChapterPos);
        Assert.Equal("第739章 将残暴", book.DurChapterTitle);
        Assert.Equal(1789552990708L, book.DurChapterTime);
        Assert.Equal(1692, book.TotalChapterNum);
        Assert.Equal("第1692章 终", book.LatestChapterTitle);
        Assert.Equal("http://x/c.png", book.CoverUrl);
        Assert.Contains("data:;base64,AAA", book.BookUrl);
    }

    [Fact]
    public async Task 章节列表解析出序号标题与字数()
    {
        using var server = new FakeLegadoServer();
        server.SetBody("/getChapterList", ChapterListJson);

        var chapters = (await NewClient(server).GetChapterListAsync(LocalBookUrl)).Value!;

        Assert.Equal(2, chapters.Count);
        Assert.Equal(0, chapters[0].Index);
        Assert.Equal("第1章 等了二十年的金手指", chapters[0].Title);
        Assert.Equal(2384, chapters[0].WordCount);
        Assert.Equal(2011, chapters[1].WordCount);
    }

    [Fact]
    public async Task 字数缺失时按零处理而不是解析失败()
    {
        using var server = new FakeLegadoServer();
        server.SetBody("/getChapterList", """{"data":[{"index":0,"title":"第1章"}],"errorMsg":"","isSuccess":true}""");

        var chapters = (await NewClient(server).GetChapterListAsync(LocalBookUrl)).Value!;

        Assert.Equal(0, Assert.Single(chapters).WordCount);
    }

    [Fact]
    public async Task 正文原样返回不做清洗()
    {
        using var server = new FakeLegadoServer();
        server.SetBody("/getBookContent", ContentJson);

        var content = (await NewClient(server).GetBookContentAsync(LocalBookUrl, 0)).Value;

        Assert.Contains("<img src='x'>", content);
    }

    [Fact]
    public async Task 进度写回的请求体带书名与作者()
    {
        using var server = new FakeLegadoServer();
        server.SetBody("/saveBookProgress", """{"data":"","errorMsg":"","isSuccess":true}""");

        await NewClient(server).SaveProgressAsync(
            new BookProgress("夜的命名术", "会说话的肘子", 738, 2196, 1789552990708, "第739章 将残暴"));

        var body = Assert.Single(server.RequestedBodies);
        Assert.Contains("\"name\":\"夜的命名术\"", body);
        Assert.Contains("\"author\":\"会说话的肘子\"", body);
        Assert.Contains("\"durChapterIndex\":738", body);
        Assert.Contains("\"durChapterPos\":2196", body);
        Assert.Contains("\"durChapterTime\":1789552990708", body);
    }

    [Fact]
    public async Task 字数文字里的数字能被解析成整数()
    {
        using var server = new FakeLegadoServer();
        server.SetBody("/getChapterList", """{"data":[{"index":0,"title":"第1章","wordCount":"1.2万字"}],"errorMsg":"","isSuccess":true}""");

        var chapters = (await NewClient(server).GetChapterListAsync(LocalBookUrl)).Value!;

        Assert.Equal(12000, Assert.Single(chapters).WordCount);
    }
    // ---- 连接生命周期 ----

    [Fact]
    public async Task 连接已被释放时返回失败而不是让异常逃出去()
    {
        using var server = new FakeLegadoServer();
        server.SetBody("/getBookshelf", BookshelfJson);

        using var http = new HttpClient { BaseAddress = new Uri(server.BaseAddress) };
        var client = new LegadoClient(http, new LegadoClientOptions(), new RecordingDelayScheduler());

        // 换服务地址或程序退出时 AppHost 会释放 HttpClient，而书架刷新是 fire-and-forget 的：
        // 没人 await，异常就一路挂到 GC，最后在终结器线程上炸响并写进 crash.log。
        http.Dispose();

        var shelf = await client.GetBookshelfAsync();
        var cover = await client.GetCoverAsync("http://x/c.png");

        Assert.False(shelf.IsSuccess);
        Assert.Contains("连接已中断", shelf.ErrorMessage);
        Assert.False(cover.IsSuccess);
        Assert.Contains("连接已中断", cover.ErrorMessage);
    }

    [Theory]
    [InlineData(LegadoClient.MissingAddress)]
    [InlineData("无法连接到服务端：由于目标计算机积极拒绝，无法连接。")]
    [InlineData("服务端未在 4 秒内响应")]
    public void 够不着的失败被判为连通性问题(string message)
    {
        Assert.True(LegadoClient.IsConnectivityFailure(message));
    }

    [Theory]
    [InlineData("服务端不支持该接口")]
    [InlineData("服务端返回了无法解析的内容（HTTP 500）")]
    [InlineData("服务器开小差")]
    [InlineData("连接已中断，请重试")]
    [InlineData("")]
    [InlineData(null)]
    public void 其余失败不算连通性问题(string? message)
    {
        // 尤其"连接已中断"：那是换地址时我们自己释放了旧客户端，
        // 把它算成故障，会让"改地址"这个主动动作把徽章画成红的。
        Assert.False(LegadoClient.IsConnectivityFailure(message));
    }
}
