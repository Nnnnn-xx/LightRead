using System.Text;
using LightRead.Core.Library;
using LightRead.Core.Legado;
using LightRead.Core.Sources;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>
/// 接缝本体：书源端口。本地书实现的全部外部行为都从这里观察——
/// 给它一个真的书库目录和真的 txt 文件，然后取书架、取目录、取正文。
/// 不碰它内部怎么存、怎么切。
/// </summary>
public sealed class LocalBookSourceTests : IDisposable
{
    // 「第一章 开始」的 GB18030 字节。写死而不用 Encoding 现算——
    // 预期值要来自独立的事实。（GB18030 要注册 provider 才能 GetEncoding，
    // 测试里现算还会把「被测代码是否注册成功」和「解码是否正确」搅在一起。）
    private static readonly byte[] Gb18030FirstChapter =
    [
        0xB5, 0xDA, 0xD2, 0xBB, 0xD5, 0xC2, 0x20, 0xBF, 0xAA, 0xCA, 0xBC,
    ];

    private readonly string _sandbox = Path.Combine(
        Path.GetTempPath(),
        "lightread-test-" + Guid.NewGuid().ToString("N"));

    private string LibraryRoot => Path.Combine(_sandbox, "library");

    private string Inbox => Path.Combine(_sandbox, "inbox");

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
    public async Task 导入一个txt之后书架上出现这本书()
    {
        var source = new LocalBookSource(LibraryRoot);
        var path = WriteInbox("夜的命名术.txt", "第一章 开始\n正文内容\n");

        var outcome = await source.ImportAsync([path]);

        Assert.Equal(ImportStatus.Imported, Assert.Single(outcome.Results).Status);

        var shelf = await source.GetBookshelfAsync();
        Assert.True(shelf.IsSuccess, shelf.ErrorMessage);

        var book = Assert.Single(shelf.Value!);
        Assert.Equal("夜的命名术", book.Name);
        Assert.Equal(string.Empty, book.Author);
    }

    [Fact]
    public async Task 章节按兜底切分给出来且首节从零开始()
    {
        var source = new LocalBookSource(LibraryRoot);
        const string text = "第一章 开始\n正文内容\n";
        var path = WriteInbox("短篇.txt", text);
        await source.ImportAsync([path]);

        var shelf = await source.GetBookshelfAsync();
        var book = Assert.Single(shelf.Value!);

        var chapters = await source.GetChapterListAsync(book.BookUrl);

        Assert.True(chapters.IsSuccess, chapters.ErrorMessage);
        var only = Assert.Single(chapters.Value!);
        Assert.Equal(0, only.Index);
        Assert.Equal("第 1 节", only.Title);
        Assert.Equal(text.Length, only.WordCount);
    }

    [Fact]
    public async Task 取正文拿到这一节的文本()
    {
        var source = new LocalBookSource(LibraryRoot);
        const string text = "第一章 开始\n正文内容\n";
        var path = WriteInbox("短篇.txt", text);
        await source.ImportAsync([path]);

        var shelf = await source.GetBookshelfAsync();
        var book = Assert.Single(shelf.Value!);

        var content = await source.GetBookContentAsync(book.BookUrl, 0);

        Assert.True(content.IsSuccess, content.ErrorMessage);
        Assert.Equal(text, content.Value);
    }

    [Fact]
    public async Task 源文件删掉之后仍然读得到因为已经拷进书库()
    {
        var source = new LocalBookSource(LibraryRoot);
        const string text = "第一章 开始\n正文内容\n";
        var path = WriteInbox("短篇.txt", text);
        await source.ImportAsync([path]);

        var shelf = await source.GetBookshelfAsync();
        var book = Assert.Single(shelf.Value!);
        File.Delete(path);

        var content = await source.GetBookContentAsync(book.BookUrl, 0);

        Assert.True(content.IsSuccess, content.ErrorMessage);
        Assert.Equal(text, content.Value);
    }

    [Fact]
    public async Task 没有BOM的GB18030的txt导入后正文不乱码()
    {
        Directory.CreateDirectory(Inbox);
        var path = Path.Combine(Inbox, "gbk书.txt");
        File.WriteAllBytes(path, Gb18030FirstChapter);

        var source = new LocalBookSource(LibraryRoot);
        await source.ImportAsync([path]);

        var shelf = await source.GetBookshelfAsync();
        var book = Assert.Single(shelf.Value!);

        var content = await source.GetBookContentAsync(book.BookUrl, 0);

        Assert.Equal("第一章 开始", content.Value);
    }

    [Fact]
    public async Task CRLF的txt导入后正文里没有游离的CR()
    {
        var source = new LocalBookSource(LibraryRoot);
        var path = WriteInbox("回车.txt", "第一章 开始\r\n正文内容\r\n");
        await source.ImportAsync([path]);

        var shelf = await source.GetBookshelfAsync();
        var book = Assert.Single(shelf.Value!);

        var content = await source.GetBookContentAsync(book.BookUrl, 0);

        Assert.Equal("第一章 开始\n正文内容\n", content.Value);
    }

    [Fact]
    public async Task 换一个书源实例书架还在索引被存下来了()
    {
        var first = new LocalBookSource(LibraryRoot);
        var path = WriteInbox("短篇.txt", "第一章 开始\n");
        await first.ImportAsync([path]);

        var second = new LocalBookSource(LibraryRoot);
        var shelf = await second.GetBookshelfAsync();

        Assert.Equal("短篇", Assert.Single(shelf.Value!).Name);
    }

    [Fact]
    public async Task 一次导入多个文件逐个给结果()
    {
        var source = new LocalBookSource(LibraryRoot);
        var a = WriteInbox("甲.txt", "甲的内容\n");
        var b = WriteInbox("乙.txt", "乙的内容\n");

        var outcome = await source.ImportAsync([a, b]);

        Assert.Equal(2, outcome.Results.Count);
        Assert.All(outcome.Results, r => Assert.Equal(ImportStatus.Imported, r.Status));

        var shelf = await source.GetBookshelfAsync();
        Assert.Equal(2, shelf.Value!.Count);
    }

    [Fact]
    public void web书源有回传进度的能力而本地书源没有()
    {
        // 这条不变量是「有没有这个能力」，不是「实现里做不做」——
        // 所以它不是靠调用方记得加 if 保住的。
        Assert.Null(new LocalBookSource(LibraryRoot).ProgressSink);

        var web = new LegadoBookSource(new NoopClient());
        Assert.Same(web, web.ProgressSink);
    }

    /// <summary>只用来问一句「你有没有回传能力」的假客户端；被调到就说明问错了对象。</summary>
    private sealed class NoopClient : ILegadoClient
    {
        public Task<LegadoResult<IReadOnlyList<Book>>> GetBookshelfAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<LegadoResult<IReadOnlyList<Chapter>>> GetChapterListAsync(string bookUrl, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<LegadoResult<string>> GetBookContentAsync(string bookUrl, int chapterIndex, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<LegadoResult<bool>> SaveProgressAsync(BookProgress progress, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<LegadoResult<byte[]>> GetCoverAsync(string coverUrl, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    [Fact]
    public async Task 重复导入同一个文件报已存在而且书架不出现重复()
    {
        var source = new LocalBookSource(LibraryRoot);
        var path = WriteInbox("短篇.txt", "第一章 开始\n");
        var first = await source.ImportAsync([path]);
        Assert.Equal(ImportStatus.Imported, Assert.Single(first.Results).Status);

        var again = await source.ImportAsync([path]);

        Assert.Equal(ImportStatus.AlreadyPresent, Assert.Single(again.Results).Status);
        Assert.Single((await source.GetBookshelfAsync()).Value!);
    }

    [Fact]
    public async Task 内容相同但文件名不同也算重复()
    {
        var source = new LocalBookSource(LibraryRoot);
        var a = WriteInbox("甲.txt", "一样的内容\n");
        var b = WriteInbox("乙.txt", "一样的内容\n");

        await source.ImportAsync([a]);
        var second = await source.ImportAsync([b]);

        Assert.Equal(ImportStatus.AlreadyPresent, Assert.Single(second.Results).Status);
        Assert.Single((await source.GetBookshelfAsync()).Value!);
    }

    [Fact]
    public async Task 不认识的扩展名被明确拒绝而且不写进书库()
    {
        var source = new LocalBookSource(LibraryRoot);
        var path = WriteInbox("某本书.mobi", "这其实不是真的 mobi");

        var outcome = await source.ImportAsync([path]);

        var result = Assert.Single(outcome.Results);
        Assert.Equal(ImportStatus.Rejected, result.Status);
        Assert.Contains("不支持", result.Message);
        Assert.Empty((await source.GetBookshelfAsync()).Value!);
    }

    [Fact]
    public async Task 有章节标记的txt按目录规则切并把规则名记下来()
    {
        var source = new LocalBookSource(LibraryRoot);
        var path = WriteInbox("有目录.txt", BuildMarkedBook(4));

        var outcome = await source.ImportAsync([path]);

        Assert.Equal(string.Empty, Assert.Single(outcome.Results).Note);

        var book = Assert.Single((await source.GetBookshelfAsync()).Value!);
        Assert.Equal(4, book.TotalChapterNum);
        Assert.Equal("第4章 标题4", book.LatestChapterTitle);

        var chapters = await source.GetChapterListAsync(book.BookUrl);

        Assert.Equal(4, chapters.Value!.Count);
        Assert.Equal("第1章 标题1", chapters.Value[0].Title);
        Assert.Equal("目录(去空白)", source.TocRuleName(book.BookUrl));
    }

    [Fact]
    public async Task 没有章节标记的txt退回兜底切分并给出提示()
    {
        var source = new LocalBookSource(LibraryRoot);
        var path = WriteInbox("散文.txt", string.Concat(Enumerable.Repeat("这是一段散文，没有任何标记。", 100)));

        var outcome = await source.ImportAsync([path]);

        Assert.Contains("没识别到章节", Assert.Single(outcome.Results).Note);

        var book = Assert.Single((await source.GetBookshelfAsync()).Value!);

        var chapters = await source.GetChapterListAsync(book.BookUrl);

        Assert.Equal("第 1 节", chapters.Value![0].Title);
        Assert.Equal(string.Empty, source.TocRuleName(book.BookUrl));
    }

    // 章体要长过 1000 字，否则参考实现会把相邻匹配当成误判的卷标题；
    // 开头留一个换行，好让「目录(去空白)」那条的 lookbehind 接住第一个标题。
    private static string BuildMarkedBook(int count, int bodyChars = 1200) =>
        "\n" + string.Concat(Enumerable.Range(1, count).Select(i => $"第{i}章 标题{i}\n{new string('正', bodyChars)}\n"));

    [Fact]
    public async Task 手动指定目录规则之后章节按那条规则切()
    {
        // 这本书第一个标题就顶在第一行：自动挑中的「目录(去空白)」接不住它，
        // 「目录」那条（行首锚定）接得住。
        var source = new LocalBookSource(LibraryRoot);
        var path = WriteInbox("顶格.txt", BuildMarkedBookFromFirstLine(25));
        await source.ImportAsync([path]);
        var book = Assert.Single((await source.GetBookshelfAsync()).Value!);

        var auto = await source.GetChapterListAsync(book.BookUrl);
        Assert.Equal("前言", auto.Value![0].Title);

        var directory = LightRead.Core.Rules.TxtTocRuleSet.BuiltInRules.First(r => r.Id == -2);
        source.SetTocRule(book.BookUrl, directory.Id);

        var manual = await source.GetChapterListAsync(book.BookUrl);

        Assert.Equal(25, manual.Value!.Count);
        Assert.Equal("第1章 标题1", manual.Value[0].Title);
        Assert.Equal(directory.Name, source.TocRuleName(book.BookUrl));
        Assert.Equal(directory.Id, source.TocRuleChoice(book.BookUrl));
    }

    [Fact]
    public async Task 交回自动挑选会拿到原来那份解析结果()
    {
        var source = new LocalBookSource(LibraryRoot);
        var path = WriteInbox("顶格.txt", BuildMarkedBookFromFirstLine(25));
        await source.ImportAsync([path]);
        var book = Assert.Single((await source.GetBookshelfAsync()).Value!);

        var auto = source.Chapters(book.BookUrl);

        source.SetTocRule(book.BookUrl, -2);
        var manual = source.Chapters(book.BookUrl);
        Assert.NotSame(auto, manual);

        source.SetTocRule(book.BookUrl, null);
        var backToAuto = source.Chapters(book.BookUrl);

        // 每个规则组合各自缓存：切回来拿到的还是原来那一份，没有重新解析。
        Assert.Same(auto, backToAuto);
        Assert.Null(source.TocRuleChoice(book.BookUrl));
    }

    // 章体要长过 1000 字，否则参考实现会把相邻匹配当成误判的卷标题。
    private static string BuildMarkedBookFromFirstLine(int count, int bodyChars = 1200) =>
        string.Concat(Enumerable.Range(1, count).Select(i => $"第{i}章 标题{i}\n{new string('正', bodyChars)}\n"));
    [Fact]
    public async Task 停用自动挑中的那条之后自动改挑另一条()
    {
        var source = new LocalBookSource(LibraryRoot);
        await source.ImportAsync([WriteInbox("顶格.txt", BuildMarkedBookFromFirstLine(25))]);
        var book = Assert.Single((await source.GetBookshelfAsync()).Value!);

        // 出厂的自动选择落在「目录(去空白)」上，而它接不住第一行的标题。
        Assert.Equal("目录(去空白)", source.TocRuleName(book.BookUrl));
        Assert.Equal("前言", (await source.GetChapterListAsync(book.BookUrl)).Value![0].Title);

        // 把那条停用：自动应当改挑「目录」，第一个标题就被接住了。
        Assert.True(source.SetTocRuleEnable(-1, false));

        Assert.Equal("目录", source.TocRuleName(book.BookUrl));
        var chapters = await source.GetChapterListAsync(book.BookUrl);
        Assert.Equal(25, chapters.Value!.Count);
        Assert.Equal("第1章 标题1", chapters.Value[0].Title);
    }

    [Fact]
    public async Task 手动指定的规则即使被全局停用也照样生效()
    {
        var source = new LocalBookSource(LibraryRoot);
        await source.ImportAsync([WriteInbox("顶格.txt", BuildMarkedBookFromFirstLine(25))]);
        var book = Assert.Single((await source.GetBookshelfAsync()).Value!);

        source.SetTocRuleEnable(-2, false);
        source.SetTocRule(book.BookUrl, -2);

        // 全局停用只影响「自动挑谁」，不否决用户对这一本的明确指定。
        Assert.Equal("目录", source.TocRuleName(book.BookUrl));
        Assert.Equal("第1章 标题1", (await source.GetChapterListAsync(book.BookUrl)).Value![0].Title);
    }

    [Fact]
    public async Task 改启停之后自动那一档会重新解析()
    {
        var source = new LocalBookSource(LibraryRoot);
        await source.ImportAsync([WriteInbox("顶格.txt", BuildMarkedBookFromFirstLine(25))]);
        var book = Assert.Single((await source.GetBookshelfAsync()).Value!);

        var before = source.Chapters(book.BookUrl);

        source.SetTocRuleEnable(-1, false);

        var after = source.Chapters(book.BookUrl);

        Assert.NotSame(before, after);
        Assert.Equal("第1章 标题1", after[0].Title);
    }

    [Fact]
    public async Task 启停覆盖能从构造参数读回来()
    {
        var first = new LocalBookSource(LibraryRoot);
        await first.ImportAsync([WriteInbox("顶格.txt", BuildMarkedBookFromFirstLine(25))]);
        var book = Assert.Single((await first.GetBookshelfAsync()).Value!);
        first.SetTocRuleEnable(-1, false);

        var second = new LocalBookSource(LibraryRoot, null, first.TocRuleEnableOverrides);

        Assert.Equal("目录", second.TocRuleName(book.BookUrl));
    }

    [Fact]
    public async Task 重复设同一个启停状态不算变化()
    {
        var source = new LocalBookSource(LibraryRoot);
        await source.ImportAsync([WriteInbox("短篇.txt", "第一章 开始\n")]);

        Assert.True(source.SetTocRuleEnable(-3, true));
        Assert.False(source.SetTocRuleEnable(-3, true));
    }
    [Fact]
    public async Task 导入epub之后书架上有它并带着作者与封面()
    {
        var cover = new byte[] { 0xFF, 0xD8, 0xFF };
        var source = new LocalBookSource(LibraryRoot);
        await source.ImportAsync([WriteInboxBytes("夜.epub", EpubFixture.TwoChapters(cover))]);

        var book = Assert.Single((await source.GetBookshelfAsync()).Value!);

        Assert.Equal("夜的命名术", book.Name);
        Assert.Equal("会说话的肘子", book.Author);
        Assert.Equal(2, book.TotalChapterNum);
        Assert.Equal(book.BookUrl, book.CoverUrl);

        var fetched = await source.GetCoverAsync(book.CoverUrl);

        Assert.True(fetched.IsSuccess, fetched.ErrorMessage);
        Assert.Equal(cover, fetched.Value);
    }

    [Fact]
    public async Task epub的章节来自它自己的顺序而不是目录规则()
    {
        var source = new LocalBookSource(LibraryRoot);
        await source.ImportAsync([WriteInboxBytes("夜.epub", EpubFixture.TwoChapters())]);
        var book = Assert.Single((await source.GetBookshelfAsync()).Value!);

        var chapters = await source.GetChapterListAsync(book.BookUrl);

        Assert.Equal(["第一章 开始", "第二章 继续"], chapters.Value!.Select(c => c.Title));
        // 章名不该重复出现在正文里：阅读器会把它当页眉单独画一遍。
        Assert.Equal("甲的内容", (await source.GetBookContentAsync(book.BookUrl, 0)).Value);
        Assert.Equal("epub", source.FormatOf(book.BookUrl));
        Assert.Equal(string.Empty, source.TocRuleName(book.BookUrl));
    }

    [Fact]
    public async Task 坏掉的epub被明确拒绝而且不写进书库()
    {
        var source = new LocalBookSource(LibraryRoot);
        var path = WriteInboxBytes("坏的.epub", EpubFixture.Bytes("这不是 zip"));

        var outcome = await source.ImportAsync([path]);

        var result = Assert.Single(outcome.Results);
        Assert.Equal(ImportStatus.Rejected, result.Status);
        Assert.Contains("zip", result.Message);
        Assert.Empty((await source.GetBookshelfAsync()).Value!);
    }

    private string WriteInboxBytes(string fileName, byte[] content)
    {
        Directory.CreateDirectory(Inbox);
        var path = Path.Combine(Inbox, fileName);
        File.WriteAllBytes(path, content);
        return path;
    }
    [Fact]
    public async Task 源文件已经在书库里时拒绝导入()
    {
        var source = new LocalBookSource(LibraryRoot);
        await source.ImportAsync([WriteInbox("短篇.txt", "第一章 开始\n")]);

        // 书库里那一份：它的「拷贝」就是它自己，删了用户就真没了。
        var copy = Assert.Single(Directory.GetFiles(LibraryRoot, "*.txt"));

        var outcome = await source.ImportAsync([copy]);

        var result = Assert.Single(outcome.Results);
        Assert.Equal(ImportStatus.Rejected, result.Status);
        Assert.Contains("书库", result.Message);
        Assert.Single((await source.GetBookshelfAsync()).Value!);
        Assert.True(File.Exists(copy));
    }

    [Fact]
    public async Task 移除之后书架不再列出拷贝也没了但原始文件还在()
    {
        var source = new LocalBookSource(LibraryRoot);
        var original = WriteInbox("短篇.txt", "第一章 开始\n");
        await source.ImportAsync([original]);
        var book = Assert.Single((await source.GetBookshelfAsync()).Value!);
        var copy = Assert.Single(Directory.GetFiles(LibraryRoot, "*.txt"));

        Assert.True(source.Remove(book.BookUrl));

        Assert.Empty((await source.GetBookshelfAsync()).Value!);
        Assert.False(File.Exists(copy));

        // 程序从头到尾只读过那份原始文件，没写过它。
        Assert.True(File.Exists(original));
        Assert.Equal("第一章 开始\n", File.ReadAllText(original));
    }

    [Fact]
    public async Task 移除之后再取目录与正文都报找不到()
    {
        var source = new LocalBookSource(LibraryRoot);
        await source.ImportAsync([WriteInbox("短篇.txt", "第一章 开始\n")]);
        var book = Assert.Single((await source.GetBookshelfAsync()).Value!);

        source.Remove(book.BookUrl);

        Assert.False((await source.GetChapterListAsync(book.BookUrl)).IsSuccess);
        Assert.False((await source.GetBookContentAsync(book.BookUrl, 0)).IsSuccess);
    }

    [Fact]
    public async Task 移除一本不存在的书返回假而不是抛异常()
    {
        var source = new LocalBookSource(LibraryRoot);

        Assert.False(source.Remove("local:根本没有这本"));
    }
    [Fact]
    public async Task 兜底切分长度是全局设置而不是写死的()
    {
        // 450 字、一个换行都没有：默认 10240 切成一节，设成 100 就该切成五节。
        var text = string.Concat(Enumerable.Repeat("这是一段散文，没有任何标记。", 30));
        var source = new LocalBookSource(LibraryRoot, null, null, fallbackChunkChars: 100);
        await source.ImportAsync([WriteInbox("散文.txt", text)]);

        var book = Assert.Single((await source.GetBookshelfAsync()).Value!);

        Assert.Equal(5, book.TotalChapterNum);
        Assert.Equal("第 1 节", (await source.GetChapterListAsync(book.BookUrl)).Value![0].Title);
    }

    [Fact]
    public void 兜底切分长度会夹到可用区间()
    {
        // 0 与 int.MaxValue 都不是「一节多少字」的合法取值：前者连一行都装不下，后者等于不切。
        // 夹到区间里，config.json 被手改坏了也切不出荒唐的东西。
        Assert.Equal(
            TxtChapterSplitter.MinChunkChars,
            new LocalBookSource(LibraryRoot, null, null, fallbackChunkChars: 0).FallbackChunkChars);
        Assert.Equal(
            TxtChapterSplitter.MaxChunkChars,
            new LocalBookSource(LibraryRoot, null, null, fallbackChunkChars: int.MaxValue).FallbackChunkChars);
    }

    [Fact]
    public async Task 改了兜底切分长度之后章节数跟着变()
    {
        // 450 字、一个换行都没有：默认 10240 切成一节，改到 100 就该切成五节。
        var text = string.Concat(Enumerable.Repeat("这是一段散文，没有任何标记。", 30));
        var source = new LocalBookSource(LibraryRoot);
        await source.ImportAsync([WriteInbox("散文.txt", text)]);
        var book = Assert.Single((await source.GetBookshelfAsync()).Value!);

        Assert.Single((await source.GetChapterListAsync(book.BookUrl)).Value!);

        Assert.True(source.SetFallbackChunkChars(100));

        Assert.Equal(100, source.FallbackChunkChars);
        Assert.Equal(5, (await source.GetChapterListAsync(book.BookUrl)).Value!.Count);

        // 同一个值再来一次不算变化——设置页每次失焦都会调一次。
        Assert.False(source.SetFallbackChunkChars(100));
    }

    [Fact]
    public async Task 章节表落盘存的是派生数据并与原文件分开()
    {
        var first = new LocalBookSource(LibraryRoot);
        await first.ImportAsync([WriteInbox("长篇.txt", BuildMarkedBook(25))]);
        var book = Assert.Single((await first.GetBookshelfAsync()).Value!);

        Assert.Equal(25, (await first.GetChapterListAsync(book.BookUrl)).Value!.Count);

        // 书库根目录下只有两样东西：索引，和这本书的拷贝。派生数据住在 .cache 子目录里。
        Assert.Equal(2, Directory.GetFiles(LibraryRoot).Length);
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(LibraryRoot, ".cache"), "*.json"));

        // 把拷贝换成同样长度、同样修改时间、但一个标题都认不出来的内容：
        // 「第」「章」各换成一个同样占三字节的字，字节数因此一点没变。
        // 目录仍然答出 25 章，就说明它是从落盘的派生数据里读出来的，而不是又解析了一遍。
        var copy = Assert.Single(Directory.GetFiles(LibraryRoot, "*.txt"));
        var stamp = File.GetLastWriteTimeUtc(copy);
        var mangled = Encoding.UTF8.GetString(File.ReadAllBytes(copy)).Replace('第', '卍').Replace('章', '卍');
        File.WriteAllBytes(copy, Encoding.UTF8.GetBytes(mangled));
        File.SetLastWriteTimeUtc(copy, stamp);

        var second = new LocalBookSource(LibraryRoot);

        Assert.Equal(25, (await second.GetChapterListAsync(book.BookUrl)).Value!.Count);
    }

    [Fact]
    public async Task 书库里的文件被换过之后目录跟着新内容走()
    {
        var source = new LocalBookSource(LibraryRoot);
        await source.ImportAsync([WriteInbox("短篇.txt", "第一章 开始\n")]);
        var book = Assert.Single((await source.GetBookshelfAsync()).Value!);

        // 用户把书库里那份拷贝换成了另一本书。派生数据记着源文件的长度与修改时间，
        // 对不上账就该作废——不然书架列出来的是上一本书的目录。
        File.WriteAllText(
            Assert.Single(Directory.GetFiles(LibraryRoot, "*.txt")),
            BuildMarkedBookFromFirstLine(7));

        var reopened = new LocalBookSource(LibraryRoot);

        Assert.Equal(7, (await reopened.GetChapterListAsync(book.BookUrl)).Value!.Count);
    }

    [Fact]
    public async Task 索引坏了照书库里的文件重建而不是假装书库是空的()
    {
        var first = new LocalBookSource(LibraryRoot);
        await first.ImportAsync([WriteInbox("短篇.txt", "第一章 开始\n")]);

        File.WriteAllText(Path.Combine(LibraryRoot, "library.json"), "{ 这不是 JSON");

        var recovered = new LocalBookSource(LibraryRoot);
        var shelf = await recovered.GetBookshelfAsync();

        // 书还在，书名也从文件里读了回来。
        Assert.Equal("短篇", Assert.Single(shelf.Value!).Name);
        Assert.Contains("重建", recovered.LibraryNote);

        // 重建过的索引就是好的了：再开一个实例不该又重建一次，也不该再说什么。
        Assert.Empty(new LocalBookSource(LibraryRoot).LibraryNote);
    }

    [Fact]
    public async Task epub的书名里有路径非法字符也照样导入()
    {
        // 书名是 epub 自己写的，可以是任何字符串：带斜杠、冒号、问号。它现在是文件名的一部分，
        // 不清干净的话导入会在写文件那一步抛出去——那不是「导入失败」，是崩。
        // 清掉的只是文件名那一份，书架上显示的书名一个字不改。
        var source = new LocalBookSource(LibraryRoot);
        var outcome = await source.ImportAsync(
            [WriteInboxBytes("怪名.epub", EpubFixture.TwoChapters(title: "上/下：一本?书*"))]);

        Assert.Equal(ImportStatus.Imported, Assert.Single(outcome.Results).Status);
        Assert.Equal("上/下：一本?书*", Assert.Single((await source.GetBookshelfAsync()).Value!).Name);
    }
    [Fact]
    public async Task 索引读不动又写不回去时照样把书交出来而不是启动就崩()
    {
        var first = new LocalBookSource(LibraryRoot);
        await first.ImportAsync([WriteInbox("短篇.txt", "第一章 开始\n")]);

        // 把索引文件独占着：这一次既读不动它也写不回去它。原先的做法会在构造函数里一路抛
        // 出去——程序根本起不来；而书库里的文件一份都没少，书完全交得出来。
        var indexPath = Path.Combine(LibraryRoot, "library.json");
        using (new FileStream(indexPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var recovered = new LocalBookSource(LibraryRoot);

            Assert.Equal("短篇", Assert.Single((await recovered.GetBookshelfAsync()).Value!).Name);
            Assert.Contains("重建", recovered.LibraryNote);
            Assert.Contains("写不回去", recovered.LibraryNote);
        }
    }
    [Fact]
    public async Task 写索引不留临时文件而且残留的临时文件不会被当成书()
    {
        var source = new LocalBookSource(LibraryRoot);
        await source.ImportAsync([WriteInbox("短篇.txt", "第一章 开始\n")]);

        // 索引是「写临时文件再原子换过去」写出来的：换过去之后那份临时的就不该在了。
        Assert.False(File.Exists(Path.Combine(LibraryRoot, "library.json.tmp")));

        // 上次写到一半被杀掉会留下它。重建书单时扫的是这个目录，不能把 .tmp 当书读。
        File.WriteAllText(Path.Combine(LibraryRoot, "library.json.tmp"), "半截");
        File.WriteAllText(Path.Combine(LibraryRoot, "library.json"), "{ 坏的");

        var recovered = new LocalBookSource(LibraryRoot);

        Assert.Equal("短篇", Assert.Single((await recovered.GetBookshelfAsync()).Value!).Name);
        // 这一次重建顺手把它盖掉换过去了，所以它也不该剩下。
        Assert.False(File.Exists(Path.Combine(LibraryRoot, "library.json.tmp")));
    }
    private string WriteInbox(string fileName, string content)
    {
        Directory.CreateDirectory(Inbox);
        var path = Path.Combine(Inbox, fileName);
        File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }
}
