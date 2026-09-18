using System.Net.Http;
using System.Text;
using System.Text.Json;
using LightRead.Core.Legado;
using LightRead.Core.Progress;
using LightRead.Core.Reading;
using LightRead.Core.Sources;
using LightRead.Core.Text;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>
/// 会话里的锚点在什么情况下才算数，以及一个越界的锚点会落到哪。
///
/// 两件事合起来是一条不变量：<b>没有真正读到正文之前，会话里的锚点不是「用户的位置」</b>。
/// 少了它，一次打开失败就会把 (0,0) 当成当前位置落盘并回传，把服务端上还读得到的进度
/// 抹成第一章——而「回传」正是唯一会把进度变坏的那一步。
/// </summary>
public sealed class ReaderSessionAnchorTests : IDisposable
{
    private static readonly string ThreeChapters =
        Chapter("第一章 开始") + Chapter("第二章 继续") + Chapter("第三章 结尾");

    /// <summary>
    /// 每章正文都比 TxtTocRuleSelector 的 ChapterGap（1000 字）长：隔得不够远，相邻两个
    /// 标题会被当成同一章，规则一条都选不上，最后走兜底切分——那测的就不是越界锚点了。
    /// 填充文字也刻意避开「正文」这类会被规则当成标题的词。
    /// </summary>
    private static string Chapter(string title) =>
        title + "\n" + string.Concat(Enumerable.Repeat("山里的风一夜没停，窗纸响到天亮。\n", 300));

    private const string ChapterListBody =
        """{"data":[{"index":0,"title":"第1章","url":"chapter-1","wordCount":"20字"}],"errorMsg":"","isSuccess":true}""";

    private const string FailingContentBody =
        """{"data":null,"errorMsg":"这本书暂时读不了","isSuccess":false}""";

    private static readonly Book WebBook =
        new("web 书", "作者甲", "book://1", "toc://1", string.Empty, string.Empty, string.Empty, 0, 0, 1);

    private readonly string _sandbox = Path.Combine(
        Path.GetTempPath(),
        "lightread-session-anchor-" + Guid.NewGuid().ToString("N"));

    private string LibraryRoot => Path.Combine(_sandbox, "library");

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_sandbox))
            {
                Directory.Delete(_sandbox, true);
            }
        }
        catch (IOException)
        {
            // 临时目录删不掉不该让测试变红。
        }
    }

    [Fact]
    public async Task 锚点章节号越界时夹到最后一章()
    {
        var session = await OpenLocalAsync(new ReadingAnchor(99, 0));

        Assert.True(
            session.Catalog!.Count > 1,
            "这本 txt 应该切成不止一章：" + string.Join(" | ", session.Catalog.Chapters.Select(c => c.Title)));
        Assert.Equal(session.Catalog.Count - 1, session.ChapterIndex);
        Assert.True(session.PageCount > 0);
        Assert.True(session.HasPosition);
    }

    [Fact]
    public async Task 锚点章节号为负时夹到第一章()
    {
        var session = await OpenLocalAsync(new ReadingAnchor(-5, 0));

        Assert.Equal(0, session.ChapterIndex);
        Assert.True(session.PageCount > 0);
    }

    [Fact]
    public async Task 放掉书之后锚点不再算数()
    {
        var session = await OpenLocalAsync(ReadingAnchor.Start);
        Assert.True(session.HasPosition);

        session.Close();

        Assert.False(session.HasPosition);
        Assert.False(session.HasBook);
    }

    [Fact]
    public async Task 打开成功之后锚点才算数()
    {
        using var server = new FakeLegadoServer();
        server.SetBody("/getChapterList", ChapterListBody);
        server.SetBody("/getBookContent", ContentBody("正文"));

        var session = NewWebSession(server);
        var outcome = await OpenWebAsync(session, WebBook);

        Assert.True(outcome.IsSuccess, outcome.ErrorMessage);
        Assert.True(session.HasPosition);
    }

    [Fact]
    public async Task 正文没取到时锚点不算数()
    {
        using var server = new FakeLegadoServer();
        server.SetBody("/getChapterList", ChapterListBody);
        server.SetBody("/getBookContent", FailingContentBody);

        var session = NewWebSession(server);
        var outcome = await OpenWebAsync(session, WebBook);

        // 目录取到了，所以书算打开了；但一个字都没读进来，锚点就不算「用户的位置」。
        Assert.False(outcome.IsSuccess);
        Assert.True(session.HasBook);
        Assert.Equal(0, session.PageCount);
        Assert.False(session.HasPosition);
    }

    [Fact]
    public async Task 换一本书要重新算锚点()
    {
        using var server = new FakeLegadoServer();
        server.SetBody("/getChapterList", ChapterListBody);
        server.SetBody("/getBookContent", ContentBody("正文"));

        var session = NewWebSession(server);
        Assert.True((await OpenWebAsync(session, WebBook)).IsSuccess);
        Assert.True(session.HasPosition);

        // 第二本取正文失败：会话不能把上一本那个「算数的锚点」留给它。
        server.SetBody("/getBookContent", FailingContentBody);

        Assert.False((await OpenWebAsync(session, WebBook with { BookUrl = "book://2" })).IsSuccess);
        Assert.False(session.HasPosition);
    }

    private static ReaderSession NewWebSession(FakeLegadoServer server)
    {
        var http = new HttpClient { BaseAddress = new Uri(server.BaseAddress) };
        // 正文失败在这里是**要断言**的结果，不该被退避重试拖成几秒。
        var client = new LegadoClient(http, new LegadoClientOptions { RetryDelays = [] });
        return new ReaderSession(new LegadoBookSource(client), new FakeMeasurer());
    }

    private static Task<OpenOutcome> OpenWebAsync(ReaderSession session, Book book) =>
        session.OpenAsync(book, ReadingAnchor.Start, new PageBox(10, 2), new SanitizerOptions());

    private static string ContentBody(string text) =>
        JsonSerializer.Serialize(new { data = text, errorMsg = string.Empty, isSuccess = true });

    private async Task<ReaderSession> OpenLocalAsync(ReadingAnchor anchor)
    {
        var source = new LocalBookSource(LibraryRoot);
        await source.ImportAsync([WriteInbox("锚点测试.txt", ThreeChapters)]);
        var book = Assert.Single((await source.GetBookshelfAsync()).Value!);

        var session = new ReaderSession(source, new FakeMeasurer());
        var outcome = await session.OpenAsync(book, anchor, new PageBox(10, 3), new SanitizerOptions());

        Assert.True(outcome.IsSuccess, outcome.ErrorMessage);
        return session;
    }

    private string WriteInbox(string fileName, string content)
    {
        var inbox = Path.Combine(_sandbox, "inbox");
        Directory.CreateDirectory(inbox);
        var path = Path.Combine(inbox, fileName);
        File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }
}
