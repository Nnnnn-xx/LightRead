using LightRead.Core.Legado;
using LightRead.Core.Progress;
using LightRead.Core.Sources;
using LightRead.Core.Text;

namespace LightRead.Core.Reading;

public sealed record OpenOutcome(bool IsSuccess, string ErrorMessage)
{
    public static readonly OpenOutcome Ok = new(true, string.Empty);

    public static OpenOutcome Fail(string message) => new(false, message);
}

/// <summary>
/// 阅读会话：当前书、当前章、当前阅读锚点、当前页。翻页与翻章会推进锚点，
/// 重排之后由锚点反查页码，所以窗口怎么拖都不会读丢位置。
/// </summary>
public sealed class ReaderSession
{
    private const int ContentCacheCapacity = 5;

    private IBookSource _source;
    private ITextMeasurer _measurer;
    private readonly Dictionary<int, string> _contentCache = new();
    private readonly LinkedList<int> _recentlyUsed = new();
    private readonly object _gate = new();

    private SanitizedText _sanitized = TextSanitizer.Sanitize(string.Empty);
    private PageBox _box = new(400, 260);
    private SanitizerOptions _sanitizerOptions = new();
    private int _chapterRawLength;
    private IReadOnlyList<TextPage> _lines = [];

    /// <summary>
    /// 上一次「清洗 + 断行」的结果。
    ///
    /// 那两步只取决于原始文本、清洗选项、宽度和字体度量，跟高度 / 页眉行数 / 段间距无关
    /// —— 竖向缩放时只有高度在变，所以每次重排都能命中，重排就只剩下线性的切页。
    ///
    /// 命中条件是把四个输入逐项比一遍（文本与度量用引用比），所以<b>不需要任何失效回调</b>：
    /// 换字号会换掉度量实例、换章会换掉文本实例、切"去掉段首全角空格"会改选项，
    /// 任何一项不同都会自动 miss。这也是当初没写失效逻辑的原因——写失效点迟早会漏一个。
    /// </summary>
    private BreakCache? _breakCache;

    private sealed record BreakCache(
        string Raw,
        SanitizerOptions Options,
        double Width,
        ITextMeasurer Measurer,
        SanitizedText Sanitized,
        IReadOnlyList<TextPage> Lines);

    /// <summary>
    /// 换一个书源接着读。本地书与 web 书各由一个书源提供，打开前先切过去——
    /// 这比按地址前缀路由直白，也不会让「这本书是哪来的」变成一个字符串约定。
    /// </summary>
    public void UseSource(IBookSource source)
    {
        _source = source;
    }

    /// <summary>
    /// 把当前这本书放掉。书被移出书库时用它——别让会话继续指着一本已经不存在的书。
    /// </summary>
    public void Close()
    {
        CurrentBook = null;
        Catalog = null;
        Pages = [];
        _lines = [];
        _chapterRawLength = 0;
        ChapterIndex = 0;
        ChapterRawOffset = 0;
        PageIndex = 0;
        HasPosition = false;
        _sanitized = TextSanitizer.Sanitize(string.Empty);
        _breakCache = null;
        ClearCache();
    }

    public ReaderSession(IBookSource source, ITextMeasurer measurer)
    {
        _source = source;
        _measurer = measurer;
    }

    public Book? CurrentBook { get; private set; }

    public ChapterCatalog? Catalog { get; private set; }

    public int ChapterIndex { get; private set; }

    private int ChapterRawOffset { get; set; }

    private IReadOnlyList<TextPage> Pages { get; set; } = [];

    /// <summary>
    /// 给定章节标题，返回它在章节首页占几行正文。由界面层赋值——只有它能真正
    /// 测量文字（用最终要渲染的那个控件去量，两者必然一致）。没赋值就按 0 行。
    /// </summary>
    public Func<string, int>? MeasureHeadingLines { get; set; }

    /// <summary>段间距（与字号同单位）。同样由界面层提供——它属于外观配置。</summary>
    public Func<double>? ParagraphSpacingSource { get; set; }

    public int PageIndex { get; private set; }

    public ReadingAnchor Anchor => new(ChapterIndex, ChapterRawOffset);

    /// <summary>
    /// 会话里的锚点是不是一个「真的读到过的位置」。
    ///
    /// 打开时目录取到了、正文没取到，CurrentBook 与 Catalog 都已经有值，而锚点还停在 (0,0)
    /// 这个默认值上——那不是用户的位置。把它落盘或回传等于把进度重置到第一章，
    /// 所以那两件事之前都要先问这里。
    /// </summary>
    public bool HasPosition { get; private set; }

    /// <summary>
    /// 当前这一章的原始正文。回传进度要用它——服务端存的位置在它自己的下标空间里
    /// （见 <see cref="LegadoPosition"/>），只有正文在手时才能换算过去。还没读进来就是 null。
    /// </summary>
    public string? RawChapterText
    {
        get
        {
            lock (_gate)
            {
                return _contentCache.TryGetValue(ChapterIndex, out var raw) ? raw : null;
            }
        }
    }

    public bool HasBook => CurrentBook is not null;

    /// <summary>
    /// 现在能不能翻页。翻页那两个入口（StepChapterAsync / LoadChapterAsync）都以
    /// 「有书且有目录」为前提，所以这就是它们那句「还没有打开书」的准确判据。
    ///
    /// 单独暴露出来，是为了让界面层能问「到没到时候」，而不是把「还没到时候」
    /// 当成一次失败弹给用户——窗口是先于书出现的，那几毫秒里的翻页请求不是错误。
    /// </summary>
    public bool CanNavigate => CurrentBook is not null && Catalog is not null;

    public int PageCount => Pages.Count;

    public string ChapterTitle => Catalog?.At(ChapterIndex)?.Title ?? string.Empty;

    public string BookName => CurrentBook?.Name ?? string.Empty;

    public double ChapterFraction =>
        _chapterRawLength <= 0 ? 0 : Math.Clamp((double)ChapterRawOffset / _chapterRawLength, 0, 1);

    public double BookFraction =>
        Catalog is null ? 0 : Catalog.BookProgressAt(ChapterIndex, ChapterFraction);

    /// <summary>
    /// 打开一本书：拿章节表，然后落到指定的阅读锚点上。
    /// </summary>
    /// <param name="anchorPosMapper">
    /// 把调用方给的章内位置换成本章正文里的原始下标。锚点有时候是从别处拿来的
    /// （比如服务端存的 durChapterPos，那边的下标空间和这里不一样），而正文要读进来才有，
    /// 所以这一步只能等正文到手再做。为 null 表示锚点本来就是原始下标。
    /// </param>
    public async Task<OpenOutcome> OpenAsync(
        Book book,
        ReadingAnchor anchor,
        PageBox box,
        SanitizerOptions sanitizerOptions,
        Func<string, int, int>? anchorPosMapper = null,
        CancellationToken cancellationToken = default)
    {
        var chapters = await _source.GetChapterListAsync(book.BookUrl, cancellationToken);
        if (!chapters.IsSuccess)
        {
            return OpenOutcome.Fail(chapters.ErrorMessage);
        }

        if (chapters.Value is null || chapters.Value.Count == 0)
        {
            return OpenOutcome.Fail("这本书没有章节");
        }

        CurrentBook = book;
        Catalog = new ChapterCatalog(chapters.Value);
        // 换了一本书，这个会话还没有任何「读到过的位置」——要等下面那次加载成功才算数。
        HasPosition = false;
        ClearCache();

        return await LoadChapterAsync(
            anchor.ChapterIndex,
            anchor.ChapterPos,
            box,
            sanitizerOptions,
            anchorPosMapper,
            cancellationToken);
    }

    /// <param name="anchorPosMapper">
    /// 章内位置来自服务端那个下标空间时，用它换成本项目正文里的原始下标（见 <see cref="LegadoPosition"/>）；
    /// 为 null 表示本来就是原始下标。与 <see cref="OpenAsync"/> 里那个同名参数是一个意思。
    /// </param>
    public Task<OpenOutcome> GoToChapterAsync(
        int chapterIndex,
        int chapterPos,
        Func<string, int, int>? anchorPosMapper = null,
        CancellationToken cancellationToken = default) =>
        LoadChapterAsync(chapterIndex, chapterPos, _box, _sanitizerOptions, anchorPosMapper, cancellationToken);

    /// <summary>换一套字体度量之后重排。换配色不该把正在读的书关掉。</summary>
    public void UpdateMeasurer(ITextMeasurer measurer)
    {
        _measurer = measurer;
        Relayout(_box, _sanitizerOptions);
    }

    /// <summary>页面盒或清洗选项变了：重排，然后由阅读锚点反查出页码。</summary>
    public void Relayout(PageBox box, SanitizerOptions sanitizerOptions)
    {
        _box = box;
        _sanitizerOptions = sanitizerOptions;

        string? raw;
        lock (_gate)
        {
            raw = _contentCache.TryGetValue(ChapterIndex, out var cached) ? cached : null;
        }

        if (raw is null)
        {
            return;
        }

        Repaginate(raw);
    }

    public async Task<OpenOutcome> NextPageAsync(CancellationToken cancellationToken = default)
    {
        if (PageIndex + 1 < Pages.Count)
        {
            PageIndex++;
            SyncAnchorFromPage();
            return OpenOutcome.Ok;
        }

        return await StepChapterAsync(1, cancellationToken);
    }

    public async Task<OpenOutcome> PreviousPageAsync(CancellationToken cancellationToken = default)
    {
        if (PageIndex > 0)
        {
            PageIndex--;
            SyncAnchorFromPage();
            return OpenOutcome.Ok;
        }

        // 本章第一页：回到上一章的末尾。
        return await StepChapterAsync(-1, cancellationToken);
    }

    public Task<OpenOutcome> NextChapterAsync(CancellationToken cancellationToken = default) =>
        StepChapterAsync(1, cancellationToken);

    public Task<OpenOutcome> PreviousChapterAsync(CancellationToken cancellationToken = default) =>
        StepChapterAsync(-1, cancellationToken);

    public string PageText(int pageIndex)
    {
        if (pageIndex < 0 || pageIndex >= Pages.Count)
        {
            return string.Empty;
        }

        var page = Pages[pageIndex];
        var text = _sanitized.Display;
        var start = Math.Clamp(page.Start, 0, text.Length);
        var end = Math.Clamp(page.End, start, text.Length);
        return text[start..end];
    }

    /// <summary>当前页的每一行。渲染层照这个断行画，才能和分页算出来的完全一致。</summary>
    public IReadOnlyList<RenderedLine> LinesForPage(int pageIndex)
    {
        if (pageIndex < 0 || pageIndex >= Pages.Count)
        {
            return [];
        }

        var page = Pages[pageIndex];
        var text = _sanitized.Display;
        var lines = new List<RenderedLine>();

        foreach (var line in _lines)
        {
            if (line.End <= page.Start || line.Start >= page.End)
            {
                continue;
            }

            var start = Math.Clamp(line.Start, page.Start, text.Length);
            var end = Math.Clamp(line.End, start, text.Length);
            lines.Add(new RenderedLine(
                  text[start..end].TrimEnd('\r', '\n'),
                  Paginator.EndOfParagraph(text, line)));
        }

        return lines;
    }

    /// <summary>把当前位置对应的正文喂进缓存，省掉一次重新请求。</summary>
    public void RememberChapterContent(string rawContent)
    {
        if (CurrentBook is null)
        {
            return;
        }

        lock (_gate)
        {
            _contentCache[ChapterIndex] = rawContent;
            Touch(ChapterIndex);
        }
    }

    private async Task<OpenOutcome> StepChapterAsync(int delta, CancellationToken cancellationToken)
    {
        if (Catalog is null || CurrentBook is null)
        {
            return OpenOutcome.Fail("还没有打开书");
        }

        var target = ChapterIndex + delta;
        if (target < 0 || target >= Catalog.Count)
        {
            return OpenOutcome.Ok;
        }

        // 往回走落到上一章末尾；往前走落到下一章开头。
        var targetPos = delta < 0 ? int.MaxValue : 0;
        return await LoadChapterAsync(target, targetPos, _box, _sanitizerOptions, null, cancellationToken);
    }

    private async Task<OpenOutcome> LoadChapterAsync(
        int chapterIndex,
        int chapterPos,
        PageBox box,
        SanitizerOptions sanitizerOptions,
        Func<string, int, int>? anchorPosMapper,
        CancellationToken cancellationToken)
    {
        if (CurrentBook is null || Catalog is null)
        {
            return OpenOutcome.Fail("还没有打开书");
        }

        // 锚点可能来自别处——服务端存的 durChapterIndex、本机配置里那条旧位置——它指的章节
        // 未必还在目录里（服务端目录变了、书被重新切过）。夹到最近的有效章节上，而不是什么都不做
        // 地报「成功」：那样会话会停在一个没有正文的空状态，而那个状态接着会被当成「当前位置」
        // 落盘并回传，把服务端上本来还读得到的进度也抹掉。
        // 上界跟着 BookProgressAt 的写法走：目录理论上不会空（OpenAsync 挡在门外），
        // 但空目录下 Math.Clamp(0, -1) 是抛异常，比什么都不做还糟。
        var index = Math.Clamp(chapterIndex, 0, Math.Max(0, Catalog.Count - 1));

        var raw = await FetchContentAsync(index, cancellationToken);
        if (!raw.IsSuccess)
        {
            return OpenOutcome.Fail(raw.ErrorMessage);
        }

        _box = box;
        _sanitizerOptions = sanitizerOptions;
        ChapterIndex = index;
        // 锚点是从别处拿来的（比如服务端存的位置）就先换算成本章正文里的原始下标。
        // 正文刚到手，所以这一步只能在这里做。
        var rawOffset = anchorPosMapper is null ? chapterPos : anchorPosMapper(raw.Value, chapterPos);
        ChapterRawOffset = Math.Max(0, rawOffset);
        Repaginate(raw.Value);
        // 正文到手、也分好页了，从这里开始锚点才是「用户的位置」。
        HasPosition = true;
        return OpenOutcome.Ok;
    }

    private void Repaginate(string raw)
    {
        // 清洗 + 断行是这一步的全部成本，而它们只跟「原始文本 / 清洗选项 / 宽度 / 度量」有关，
        // 跟高度、页眉行数、段间距都无关——竖向缩放时只有高度在变，所以这里直接命中。
        if (_breakCache is not { } cache ||
            !ReferenceEquals(cache.Raw, raw) ||
            cache.Options != _sanitizerOptions ||
            cache.Width != _box.Width ||
            !ReferenceEquals(cache.Measurer, _measurer))
        {
            var sanitized = TextSanitizer.Sanitize(raw, _sanitizerOptions);
            var broken = new Paginator(_measurer).BreakIntoLines(sanitized.Display, _box.Width);
            cache = new BreakCache(raw, _sanitizerOptions, _box.Width, _measurer, sanitized, broken);
            _breakCache = cache;
        }

        _sanitized = cache.Sanitized;
        _lines = cache.Lines;
        _chapterRawLength = raw.Length;

        if (ChapterRawOffset > raw.Length)
        {
            ChapterRawOffset = raw.Length;
        }

        var paginator = new Paginator(_measurer);
        // 章节第一页顶部要显示章节名，占掉若干行正文的高度。标题长到两行、
        // 三行都正常，所以这个行数是量出来的，不是常数。
        var headingLines = string.IsNullOrEmpty(ChapterTitle) ? 0 : (MeasureHeadingLines?.Invoke(ChapterTitle) ?? 0);
        // 配置里是"倍行高"，分页内部按高度算，所以在这里换算一次。
        // 只有这一处换算——渲染那边用同一个式子，两边不会各算各的。
        var paragraphSpacing = (ParagraphSpacingSource?.Invoke() ?? 0) * _measurer.LineHeight;
        // 切页只用已经断好的行，不再自己断一次（以前同一份文本、同一个宽度断了两遍）。
        Pages = paginator.Paginate(cache.Lines, cache.Sanitized.Display, _box, headingLines, paragraphSpacing);
        var displayOffset = _sanitized.ToDisplay(ChapterRawOffset);
        PageIndex = Paginator.PageIndexForOffset(Pages, displayOffset);
        SyncAnchorFromPage();
    }

    private void SyncAnchorFromPage()
    {
        if (Pages.Count == 0)
        {
            ChapterRawOffset = 0;
            return;
        }

        var index = Math.Clamp(PageIndex, 0, Pages.Count - 1);
        PageIndex = index;
        ChapterRawOffset = _sanitized.ToRaw(Pages[index].Start);
    }

    private async Task<(bool IsSuccess, string Value, string ErrorMessage)> FetchContentAsync(
        int chapterIndex,
        CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_contentCache.TryGetValue(chapterIndex, out var cached))
            {
                Touch(chapterIndex);
                return (true, cached, string.Empty);
            }
        }

        var result = await _source.GetBookContentAsync(CurrentBook!.BookUrl, chapterIndex, cancellationToken);
        if (!result.IsSuccess)
        {
            return (false, string.Empty, result.ErrorMessage);
        }

        var content = result.Value ?? string.Empty;
        lock (_gate)
        {
            _contentCache[chapterIndex] = content;
            Touch(chapterIndex);
            while (_recentlyUsed.Count > ContentCacheCapacity)
            {
                var oldest = _recentlyUsed.First!.Value;
                _recentlyUsed.RemoveFirst();
                _contentCache.Remove(oldest);
            }
        }

        return (true, content, string.Empty);
    }

    private void Touch(int chapterIndex)
    {
        _recentlyUsed.Remove(chapterIndex);
        _recentlyUsed.AddLast(chapterIndex);
    }

    private void ClearCache()
    {
        lock (_gate)
        {
            _contentCache.Clear();
            _recentlyUsed.Clear();
        }
    }
}
