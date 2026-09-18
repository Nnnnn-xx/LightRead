using System.Text;
using LightRead.Core.Progress;
using LightRead.Core.Reading;
using LightRead.Core.Sources;
using LightRead.Core.Text;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>
/// 端到端：把一本 txt 导入书库，再用真正的阅读会话打开它。
///
/// 这是本票那句「点开本地书能读完」在接缝上的验证——书源端口与阅读会话的接头处。
/// 不碰界面，所以不必起窗口：阅读会话本来就在 Core 里，它的第一个参数就是书源端口。
/// </summary>
public sealed class ReaderOpensLocalBookTests : IDisposable
{
    private readonly string _sandbox = Path.Combine(
        Path.GetTempPath(),
        "lightread-open-" + Guid.NewGuid().ToString("N"));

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
    public async Task 导入一本txt之后阅读会话能打开它并分出页()
    {
        const string text = "第一章 开始\n正文内容在这里\n第二章 继续\n更多正文\n";
        var source = new LocalBookSource(LibraryRoot);
        await source.ImportAsync([WriteInbox("夜的命名术.txt", text)]);
        var book = Assert.Single((await source.GetBookshelfAsync()).Value!);

        var session = new ReaderSession(source, new FakeMeasurer());
        var outcome = await session.OpenAsync(book, ReadingAnchor.Start, new PageBox(10, 3), new SanitizerOptions());

        Assert.True(outcome.IsSuccess, outcome.ErrorMessage);
        Assert.True(session.PageCount > 0);
        Assert.Equal("夜的命名术", session.BookName);
        Assert.Contains("第一章 开始", session.PageText(0));
    }

    [Fact]
    public async Task 兜底切出多节时能翻到下一节()
    {
        // 两万字且没有换行：兜底切分应当切出不止一节。
        var text = new string('字', 20000);
        var source = new LocalBookSource(LibraryRoot);
        await source.ImportAsync([WriteInbox("长篇.txt", text)]);
        var book = Assert.Single((await source.GetBookshelfAsync()).Value!);

        var session = new ReaderSession(source, new FakeMeasurer());
        await session.OpenAsync(book, ReadingAnchor.Start, new PageBox(10, 3), new SanitizerOptions());
        Assert.True(session.Catalog!.Count > 1, "两万字的兜底切分应该不止一节");

        var outcome = await session.NextChapterAsync();

        Assert.True(outcome.IsSuccess, outcome.ErrorMessage);
        Assert.Equal(1, session.ChapterIndex);
        Assert.Equal("第 2 节", session.ChapterTitle);
    }

    [Fact]
    public async Task 还没打开书时不算能翻页()
    {
        const string text = "第一章 开始\n正文内容在这里\n";
        var source = new LocalBookSource(LibraryRoot);
        await source.ImportAsync([WriteInbox("夜的命名术.txt", text)]);
        var book = Assert.Single((await source.GetBookshelfAsync()).Value!);

        var session = new ReaderSession(source, new FakeMeasurer());

        // 窗口先于书出现，那几毫秒里用户已经点得了。界面层就是拿这个判据把
        // 「还没到时候」和真正的失败分开的，所以它必须与两个翻页入口的前提一致。
        Assert.False(session.CanNavigate);
        Assert.False(session.HasBook);

        // 前提不成立时，翻页给出的是同一句失败——这是 Core 的契约。
        var outcome = await session.NextPageAsync();
        Assert.False(outcome.IsSuccess);
        Assert.Equal("还没有打开书", outcome.ErrorMessage);

        await session.OpenAsync(book, ReadingAnchor.Start, new PageBox(10, 3), new SanitizerOptions());

        Assert.True(session.CanNavigate);
        Assert.True(session.HasBook);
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
