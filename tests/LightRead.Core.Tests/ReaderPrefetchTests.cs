using LightRead.Core.Legado;
using LightRead.Core.Progress;
using LightRead.Core.Reading;
using LightRead.Core.Sources;
using LightRead.Core.Text;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>
/// 预取与「下一章还没出来就连点」这两件事的守卫。
///
/// 两条不变量：正文要提前到（预取），但位置只能由<b>最新一次</b>导航说了算（代次）。
/// 少了后者，慢的旧请求回来时会把读者已经翻到的地方拖回去；少了前者，
/// 同一次翻页会被点成好几个并发请求，而谁最后回来谁定位置。
/// </summary>
public class ReaderPrefetchTests
{
    private static readonly Book ProbeBook =
        new("探针", "作者", "book://1", "toc://1", string.Empty, string.Empty, string.Empty, 0, 0, 1);

    [Fact]
    public async Task 打开一章之后把后面两章取进来()
    {
        var source = new GatedBookSource(chapterCount: 6, gate: false);
        var session = NewSession(source);

        Assert.True((await OpenAtAsync(session, 0)).IsSuccess);

        // 书源是即时答复的，所以这两次预取在打开返回之前就跑完了。
        Assert.Equal(new[] { 0, 1, 2 }, source.Requests);

        // 预取只填缓存：位置一个字都没动。
        Assert.Equal(0, session.ChapterIndex);
        Assert.Equal(1, session.PageCount);
        Assert.True(session.HasPosition);
    }

    [Fact]
    public async Task 缓存里是往回两章往前两章()
    {
        var source = new GatedBookSource(chapterCount: 9, gate: false);
        var session = NewSession(source);

        Assert.True((await OpenAtAsync(session, 3)).IsSuccess);
        Assert.Equal(new[] { 3, 4, 5 }, source.Requests);

        await session.GoToChapterAsync(4, 0);   // 4 刚预取过；这次预取 6
        Assert.Equal(new[] { 3, 4, 5, 6 }, source.Requests);

        await session.GoToChapterAsync(5, 0);   // 预取 7
        Assert.Equal(new[] { 3, 4, 5, 6, 7 }, source.Requests);

        await session.GoToChapterAsync(6, 0);   // 预取 8：满 5 章，最久没碰的 3 被挤掉
        Assert.Equal(new[] { 3, 4, 5, 6, 7, 8 }, source.Requests);

        // 站在 6：往前是 7、8，往回是 5、4，都还在缓存里。
        await session.GoToChapterAsync(5, 0);
        await session.GoToChapterAsync(4, 0);
        Assert.Equal(6, source.Requests.Count);

        // 再往回一章就是那次被挤掉的 3——这一章得重新取，往回能白拿的正是两章。
        await session.GoToChapterAsync(3, 0);
        Assert.Equal(7, source.Requests.Count);
    }

    [Fact]
    public async Task 连点两下只发一次请求而且不会被拖回去()
    {
        var source = new GatedBookSource(chapterCount: 4, gate: true);
        var session = NewSession(source);

        Assert.True((await OpenAtAsync(session, 0)).IsSuccess);

        // 章 0 只有一页，所以这两下都是「翻下一章」。
        var click1 = session.NextPageAsync();
        var click2 = session.NextPageAsync();

        // 第 1 章的在途请求只有一趟：第二下（以及第一次预取）搭的是同一趟车。
        Assert.Equal(new[] { 0, 1 }, source.Requests);

        source.Release(1, which: 0);
        await click1;
        await click2;

        // 两下都落在第 1 章：既不会因为「提交了两次」而多前进一章，也不会被拖回去。
        Assert.Equal(1, session.ChapterIndex);
    }

    [Fact]
    public async Task 慢的旧导航回来时不会把位置拖回去()
    {
        var source = new GatedBookSource(chapterCount: 9, gate: true);
        var session = NewSession(source);

        Assert.True((await OpenAtAsync(session, 0)).IsSuccess);

        // 先要去第 2 章（慢），等不及又改主意去第 5 章。
        var toChapter2 = session.GoToChapterAsync(2, 0);
        var toChapter5 = session.GoToChapterAsync(5, 0);

        // 后发的那次先回来：位置落在第 5 章。
        source.Release(5, which: 0);
        await toChapter5;
        Assert.Equal(5, session.ChapterIndex);

        // 早发的那次现在才回来——它已经过期，只许进缓存，不许改位置。
        source.Release(2, which: 0);
        await toChapter2;
        Assert.Equal(5, session.ChapterIndex);
    }

    [Fact]
    public async Task 换书之后旧书的在途请求不会污染缓存()
    {
        var source = new GatedBookSource(chapterCount: 9, gate: true);
        var session = NewSession(source);

        Assert.True((await OpenAtAsync(session, 0)).IsSuccess);

        // 书 1 要去第 1 章（这一趟其实就是打开时那次预取），挂在闸上。
        var toChapter1OfBook1 = session.GoToChapterAsync(1, 0);

        // 等不及，换成书 2 的第 1 章。
        var book2 = ProbeBook with { BookUrl = "book://2" };
        var openBook2 = session.OpenAsync(book2, new ReadingAnchor(1, 0), new PageBox(10, 3), new SanitizerOptions());

        source.Release(1, which: 1);
        Assert.True((await openBook2).IsSuccess);
        Assert.Equal("book://2#1", session.RawChapterText);

        // 书 1 那一趟现在才回来。缓存是按章号索引的，键里没有书——它不许盖掉书 2 的正文。
        source.Release(1, which: 0);
        await toChapter1OfBook1;
        Assert.Equal("book://2#1", session.RawChapterText);
    }

    [Fact]
    public async Task 书源很快时连点仍然是连着前进()
    {
        var source = new GatedBookSource(chapterCount: 9, gate: false);
        var session = NewSession(source);

        Assert.True((await OpenAtAsync(session, 0)).IsSuccess);

        var click1 = session.NextPageAsync();
        var click2 = session.NextPageAsync();
        var click3 = session.NextPageAsync();
        await Task.WhenAll(click1, click2, click3);

        // 修竞态不该改动手势语义：快的时候点三下就是前进三章。
        Assert.Equal(3, session.ChapterIndex);
    }

    private static ReaderSession NewSession(GatedBookSource source) => new(source, new CountingMeasurer());

    private static Task<OpenOutcome> OpenAtAsync(ReaderSession session, int chapterIndex) =>
        session.OpenAsync(
            ProbeBook,
            new ReadingAnchor(chapterIndex, 0),
            new PageBox(10, 3),
            new SanitizerOptions());

    /// <summary>
    /// 章 0 立刻答（好让会话开起来），其余可以挂在一道闸上，由测试决定谁先回来。
    /// 闸是按「请求」而不是按「章」开的：同一章的两个请求能一先一后回来。
    /// 正文里带书址，这样「哪本书的正文」是可分辨的。
    /// </summary>
    internal sealed class GatedBookSource : IBookSource
    {
        private readonly int _chapterCount;
        private readonly bool _gate;
        private readonly List<int> _requests = [];
        private readonly List<(string BookUrl, int Chapter, TaskCompletionSource<string> Gate)> _gated = [];

        public GatedBookSource(int chapterCount, bool gate)
        {
            _chapterCount = chapterCount;
            _gate = gate;
        }

        public IReadOnlyList<int> Requests
        {
            get { lock (_requests) { return _requests.ToArray(); } }
        }

        /// <summary>放行该章第 which 个（从 0 起）在途请求。</summary>
        public void Release(int chapter, int which)
        {
            (string BookUrl, int Chapter, TaskCompletionSource<string> Gate) slot;
            lock (_gated) { slot = _gated.Where(p => p.Chapter == chapter).ElementAt(which); }
            slot.Gate.SetResult(TextOf(slot.BookUrl, chapter));
        }

        public Task<LegadoResult<string>> GetBookContentAsync(
            string bookUrl,
            int chapterIndex,
            CancellationToken cancellationToken = default)
        {
            lock (_requests) { _requests.Add(chapterIndex); }

            if (!_gate || chapterIndex == 0)
            {
                return Task.FromResult(LegadoResult<string>.Ok(TextOf(bookUrl, chapterIndex)));
            }

            var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gated) { _gated.Add((bookUrl, chapterIndex, gate)); }
            return Respond(gate.Task);
        }

        private static async Task<LegadoResult<string>> Respond(Task<string> gate) =>
            LegadoResult<string>.Ok(await gate);

        /// <summary>正文短到只占一页（页面盒是 10 字 × 3 行），所以每章正好一页。</summary>
        private static string TextOf(string bookUrl, int chapterIndex) => $"{bookUrl}#{chapterIndex}";

        public Task<LegadoResult<IReadOnlyList<Chapter>>> GetChapterListAsync(
            string bookUrl,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(LegadoResult<IReadOnlyList<Chapter>>.Ok(
                [.. Enumerable.Range(0, _chapterCount).Select(i => new Chapter(i, $"第{i + 1}章", $"c{i}", 10))]));

        public Task<LegadoResult<IReadOnlyList<Book>>> GetBookshelfAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<LegadoResult<byte[]>> GetCoverAsync(string coverUrl, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IProgressSink? ProgressSink => null;
    }
}
