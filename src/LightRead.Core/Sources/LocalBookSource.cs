using LightRead.Core.Library;
using LightRead.Core.Legado;
using LightRead.Core.Rules;
using LightRead.Core.Text;

namespace LightRead.Core.Sources;

/// <summary>
/// 本地书书源：书库加解析。全程不碰网络——「本地书不需要服务端」在这里不是靠条件判断
/// 挡住的，而是结构上不可能发生：这个类没有任何发请求的东西可按。
///
/// 留在手里的是三件事：书库、规则设置的状态、以及两份解析缓存。搬文件进书库那段在
/// <see cref="LocalBookImporter"/>，字节怎么变成正文与章节表在 <see cref="LocalBookParser"/>，
/// 派生数据怎么落盘在 <see cref="TocCache"/>，而「该用哪条规则」那条取舍在
/// <see cref="TxtTocRulePicker"/>。
/// </summary>
public sealed class LocalBookSource : IBookSource
{
    /// <summary>没识别到章节时给用户的提示。兜底切分不是错误，但得让人知道目录为什么长那样。</summary>
    public const string FallbackNote = "没识别到章节，已按固定长度切分";

    private readonly BookLibrary _library;
    private readonly TocCache _cache;
    private readonly LocalBookImporter _importer;

    /// <summary>手动指定过规则的每本书。没在里面就是「交回自动挑选」。</summary>
    private readonly Dictionary<string, long> _ruleChoices = new(StringComparer.Ordinal);

    /// <summary>用户改过启停的那些内置规则。没在里面就用出厂状态。</summary>
    private readonly Dictionary<long, bool> _enableOverrides = [];

    /// <summary>按「书 + 生效的规则」缓存的章节表。书架与目录来回问都从这里答，不必重解析。</summary>
    private readonly Dictionary<(string Key, long? RuleId), ChapterTable> _tables = [];

    /// <summary>章节表缓存上限。只装元数据，留几十本足够书架与目录来回问。</summary>
    private const int TableCacheCapacity = 64;

    /// <summary>正文分析缓存上限。每份都含整本解码后的正文，只留最近读的一两本。</summary>
    private const int AnalysisCacheCapacity = 2;

    /// <summary>epub 封面缓存上限。封面只是小图，留几十本不影响内存。</summary>
    private const int CoverCacheCapacity = 64;

    private readonly LinkedList<(string Key, long? RuleId)> _tableOrder = new();
    private readonly LinkedList<(string Key, long? RuleId)> _analysisOrder = new();
    private readonly Dictionary<string, byte[]?> _covers = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _coverOrder = new();

    /// <summary>
    /// 读过正文的那些（只有真要读正文时才填）。正文比章节表大得多，所以两份分开存：
    /// 只为拿一个章节标题的调用不该把整本书留在内存里；更要紧的是，它一旦留在里面，
    /// 取正文那条路就会以为「缓存命中」而把空正文当正文交出去。
    /// </summary>
    private readonly Dictionary<(string Key, long? RuleId), TocAnalysis> _analyses = [];

    /// <summary>上面几份可变缓存共用的一把锁。它护的是那几份，不只是 _tables。</summary>
    private readonly object _gate = new();

    /// <summary>兜底切分每节多少字符。规则一条都没匹配上时用它；设置页能改。</summary>
    private int _fallbackChunkChars;

    public LocalBookSource(
        string libraryRoot,
        IReadOnlyDictionary<string, long>? ruleChoices = null,
        IReadOnlyDictionary<long, bool>? ruleEnableOverrides = null,
        int fallbackChunkChars = TxtChapterSplitter.DefaultMaxChars)
    {
        _library = new BookLibrary(libraryRoot);
        _cache = new TocCache(libraryRoot);
        _fallbackChunkChars = TxtChapterSplitter.ClampChunkChars(fallbackChunkChars);
        _importer = new LocalBookImporter(_library, SplitTxt);

        if (ruleChoices is not null)
        {
            foreach (var (key, ruleId) in ruleChoices)
            {
                _ruleChoices[key] = ruleId;
            }
        }

        if (ruleEnableOverrides is not null)
        {
            foreach (var (ruleId, enabled) in ruleEnableOverrides)
            {
                _enableOverrides[ruleId] = enabled;
            }
        }

        if (_library.IndexCorrupt)
        {
            RecoverLibrary();
        }
    }

    /// <summary>书库目录。界面只知道这个，不知道书库内部怎么放文件。</summary>
    public string Root => _library.Root;

    /// <summary>
    /// 书库层面的一句话告知（目前只有「索引坏了、已经按文件重建」）。空串表示没什么要说的。
    /// 界面得把它显示出来——那是用户的书忽然全不见之后唯一能看到的解释。
    /// </summary>
    public string LibraryNote { get; private set; } = string.Empty;

    /// <summary>这个标识是不是书库里的书。组装根靠它判断手里这本书该走哪个书源。</summary>
    public bool Contains(string key) => _library.Find(key) is not null;

    /// <summary>
    /// 本地书没有回传进度的能力：它的进度只落在本机配置的 Positions 里。
    /// 这里给 null 不是「不实现」，而是「没有这个能力」——调用方拿不到东西可调。
    /// </summary>
    public IProgressSink? ProgressSink => null;

    /// <summary>这本书能不能换目录规则。只有 txt 有——epub 的目录来自它自己的 nav。</summary>
    public bool SupportsTocRules(string key) => FormatOf(key) == LocalBookParser.TxtFormat;

    /// <summary>这本书的格式（小写扩展名）；不在书库里就是空串。</summary>
    public string FormatOf(string key) => _library.Find(key)?.Extension ?? string.Empty;

    /// <summary>这本书当前生效的目录规则名；空串表示退回了固定长度切分。</summary>
    public string TocRuleName(string key) =>
        _library.Find(key) is { } book ? TableOf(book).RuleName : string.Empty;

    /// <summary>兜底切分每节多少字符。</summary>
    public int FallbackChunkChars
    {
        get
        {
            lock (_gate)
            {
                return _fallbackChunkChars;
            }
        }
    }

    /// <summary>
    /// 换兜底切分长度。返回是否真的变了。
    ///
    /// 会作废所有解析结果：兜底切出来的边界随长度变，而手挑规则的那些也可能当初就是切不出
    /// 东西才退回兜底的，一样会变。与其逐本判断哪些受影响，不如全丢——它们都算得回来。
    /// </summary>
    public bool SetFallbackChunkChars(int chars)
    {
        var clamped = TxtChapterSplitter.ClampChunkChars(chars);

        lock (_gate)
        {
            if (clamped == _fallbackChunkChars)
            {
                return false;
            }

            _fallbackChunkChars = clamped;
        }

        DropAllParsed();
        return true;
    }

    /// <summary>手动指定的规则号；null 表示交回自动挑选。</summary>
    public long? TocRuleChoice(string key)
    {
        lock (_gate)
        {
            return _ruleChoices.TryGetValue(key, out var ruleId) ? ruleId : null;
        }
    }

    /// <summary>当前的规则指定，组装根拿它存回配置。</summary>
    public IReadOnlyDictionary<string, long> TocRuleChoices
    {
        get
        {
            lock (_gate)
            {
                return new Dictionary<string, long>(_ruleChoices, StringComparer.Ordinal);
            }
        }
    }

    /// <summary>
    /// 这本书当前的章节表。不必读正文，也不会因为「只是想看一眼目录」而把整本解一遍。
    /// 界面拿它算换规则时的位置迁移。
    /// </summary>
    public IReadOnlyList<LocalChapter> Chapters(string key) =>
        _library.Find(key) is { } book ? TableOf(book).Chapters : [];

    /// <summary>
    /// 手动指定这本书用哪条目录规则；传 null 表示交回自动挑选。
    /// 每个规则组合的结果各自缓存，所以来回切换不会重复解析。
    /// </summary>
    public void SetTocRule(string key, long? ruleId)
    {
        lock (_gate)
        {
            if (ruleId is { } id)
            {
                _ruleChoices[key] = id;
            }
            else
            {
                _ruleChoices.Remove(key);
            }
        }
    }

    /// <summary>
    /// 启用/停用一条内置目录规则。返回是否有实际变化。
    ///
    /// 会作废所有解析结果：「自动挑选」挑的是候选池里最优的那条，池子变了，之前挑中的可能
    /// 已经不是最优。内存与磁盘两份都要丢——只丢内存的话，旧结果下次启动又会从缓存里冒出来。
    /// </summary>
    public bool SetTocRuleEnable(long ruleId, bool enable)
    {
        lock (_gate)
        {
            if (_enableOverrides.TryGetValue(ruleId, out var current) && current == enable)
            {
                return false;
            }

            _enableOverrides[ruleId] = enable;
        }

        DropAllParsed();
        return true;
    }

    /// <summary>这条规则当前启用没有（出厂状态叠上用户的覆盖）。</summary>
    public bool IsTocRuleEnabled(long ruleId)
    {
        if (TxtTocRuleSet.BuiltInRules.FirstOrDefault(r => r.Id == ruleId) is not { } rule)
        {
            return false;
        }

        lock (_gate)
        {
            return _enableOverrides.TryGetValue(ruleId, out var enabled) ? enabled : rule.Enable;
        }
    }

    /// <summary>当前的启停覆盖，组装根拿它存回配置。</summary>
    public IReadOnlyDictionary<long, bool> TocRuleEnableOverrides
    {
        get
        {
            lock (_gate)
            {
                return new Dictionary<long, bool>(_enableOverrides);
            }
        }
    }

    /// <summary>
    /// 把外部文件拷进书库。逐个文件给结果，因为用户一次可能选好几个，
    /// 而其中一个失败不该让其余的也白做。
    /// </summary>
    public async Task<ImportOutcome> ImportAsync(
        IReadOnlyList<string> sourcePaths,
        CancellationToken cancellationToken = default)
    {
        // 这一次导入里用同一个兜底长度：中途改了设置，这批书也不该被切成两种样子。
        int chunkChars;
        lock (_gate)
        {
            chunkChars = _fallbackChunkChars;
        }

        var imported = await _importer.ImportAsync(sourcePaths, chunkChars, cancellationToken);

        foreach (var one in imported)
        {
            // 刚解析出来的章节表直接收下：它已经算出来了，扔掉就得在用户点开这本书时再算一遍。
            // 正文不留——一次可能导入几十本，全都留着内存就下不来。
            if (one.Book is { } book && one.Table is { } table)
            {
                CacheTable(book.Key, _library.PathOf(book), null, chunkChars, table);
            }
        }

        return new ImportOutcome(imported.Select(one => one.Result).ToList());
    }

    /// <summary>从书库里移除一本书，连同它的拷贝与派生数据。</summary>
    public bool Remove(string key)
    {
        // 文件删不掉就别把记录也抹了（那是 BookLibrary 的判断）：记录还在，下次还能再试。
        if (!_library.Remove(key))
        {
            return false;
        }

        lock (_gate)
        {
            _ruleChoices.Remove(key);

            foreach (var cacheKey in _tables.Keys.Where(k => k.Key == key).ToList())
            {
                _tables.Remove(cacheKey);
            }

            for (var node = _tableOrder.First; node is not null;)
            {
                var next = node.Next;
                if (node.Value.Key == key)
                {
                    _tableOrder.Remove(node);
                }

                node = next;
            }

            _covers.Remove(key);
            _coverOrder.Remove(key);

            foreach (var cacheKey in _analyses.Keys.Where(k => k.Key == key).ToList())
            {
                _analyses.Remove(cacheKey);
            }

            for (var node = _analysisOrder.First; node is not null;)
            {
                var next = node.Next;
                if (node.Value.Key == key)
                {
                    _analysisOrder.Remove(node);
                }

                node = next;
            }
        }

        _cache.Drop(key);
        return true;
    }

    public Task<LegadoResult<IReadOnlyList<Book>>> GetBookshelfAsync(CancellationToken cancellationToken = default)
    {
        var books = _library.Books
            .OrderBy(b => b.Title, StringComparer.CurrentCulture)
            .Select(b => new Book(
                Name: b.Title,
                Author: b.Author ?? string.Empty,
                BookUrl: b.Key,
                TocUrl: string.Empty,
                // 有封面就把书籍标识当封面地址用：取封面时原样传回来即可。
                CoverUrl: b.HasCover ? b.Key : string.Empty,
                LatestChapterTitle: b.LatestChapterTitle,
                DurChapterTitle: string.Empty,
                DurChapterIndex: 0,
                DurChapterPos: 0,
                TotalChapterNum: b.ChapterCount))
            .ToList();

        return Task.FromResult(LegadoResult<IReadOnlyList<Book>>.Ok(books));
    }

    public Task<LegadoResult<IReadOnlyList<Chapter>>> GetChapterListAsync(
        string bookUrl,
        CancellationToken cancellationToken = default)
    {
        if (_library.Find(bookUrl) is not { } book)
        {
            return Task.FromResult(LegadoResult<IReadOnlyList<Chapter>>.Fail("书库里没有这本书"));
        }

        var chapters = TableOf(book).Chapters
            .Select(c => new Chapter(c.Index, c.Title, string.Empty, c.End - c.Start))
            .ToList();

        return Task.FromResult(LegadoResult<IReadOnlyList<Chapter>>.Ok(chapters));
    }

    public Task<LegadoResult<string>> GetBookContentAsync(
        string bookUrl,
        int chapterIndex,
        CancellationToken cancellationToken = default)
    {
        if (_library.Find(bookUrl) is not { } book)
        {
            return Task.FromResult(LegadoResult<string>.Fail("书库里没有这本书"));
        }

        var analysis = AnalysisOf(book);
        if (chapterIndex < 0 || chapterIndex >= analysis.Table.Chapters.Count)
        {
            return Task.FromResult(LegadoResult<string>.Fail("章节号超出范围"));
        }

        var chapter = analysis.Table.Chapters[chapterIndex];
        return Task.FromResult(LegadoResult<string>.Ok(analysis.Text[chapter.Start..chapter.End]));
    }

    public Task<LegadoResult<byte[]>> GetCoverAsync(string coverUrl, CancellationToken cancellationToken = default)
    {
        // 本地书的「封面地址」就是书籍标识本身。
        if (_library.Find(coverUrl) is not { } book || CoverOf(book) is not { } cover)
        {
            // 没有封面是常态（txt 一律没有），书架会退回首字占位，所以这里不算出错。
            return Task.FromResult(LegadoResult<byte[]>.Fail("这本书没有封面"));
        }

        return Task.FromResult(LegadoResult<byte[]>.Ok(cover));
    }

    /// <summary>
    /// 这本书的章节表：内存 → 落盘 → 真的解析一遍。正文一概不碰。
    ///
    /// 书架那行的「读到第几章」只要一个标题，而为了那个标题把一本几十万字的书解一遍，
    /// 正是这个缓存要消掉的事。
    /// </summary>
    private ChapterTable TableOf(LocalBook book)
    {
        var choice = ChoiceOf(book.Key);
        int chunkChars;

        lock (_gate)
        {
            chunkChars = _fallbackChunkChars;

            if (_tables.TryGetValue((book.Key, choice), out var cached))
            {
                Touch(_tableOrder, (book.Key, choice));
                return cached;
            }

            // 正文都解出来了，章节表必然也有——先看这一份，省掉一次读文件。
            if (_analyses.TryGetValue((book.Key, choice), out var full))
            {
                Touch(_analysisOrder, (book.Key, choice));
                return full.Table;
            }
        }

        var path = _library.PathOf(book);
        if (_cache.TryGet(book.Key, path, choice, chunkChars) is { } hit)
        {
            RememberTable(book.Key, choice, hit);
            return hit;
        }

        // 缓存里真没有：解析一遍。走 Parse 而不是另起一条路，顺带把正文也留下——
        // 「为了目录解析一次、为了正文再解析一次」是这条路上最不该发生的浪费。
        return Parse(book, choice, chunkChars).Table;
    }

    /// <summary>
    /// 要读正文才走这条。txt 的正文与章节表可以分开取（表很可能已经在缓存里，那就不必为了
    /// 读它再跑一遍正则）；epub 没有这个余地——它的正文与目录出自同一次解析。
    /// </summary>
    private TocAnalysis AnalysisOf(LocalBook book)
    {
        var choice = ChoiceOf(book.Key);
        int chunkChars;

        lock (_gate)
        {
            chunkChars = _fallbackChunkChars;

            if (_analyses.TryGetValue((book.Key, choice), out var cached))
            {
                Touch(_analysisOrder, (book.Key, choice));
                return cached;
            }
        }

        if (book.Extension != LocalBookParser.TxtFormat)
        {
            return Parse(book, choice, chunkChars);
        }

        var table = TableOf(book);

        // TableOf 可能刚刚真的解析了一遍，那正文已经在内存里，别再解码一次。
        lock (_gate)
        {
            if (_analyses.TryGetValue((book.Key, choice), out var parsed))
            {
                Touch(_analysisOrder, (book.Key, choice));
                return parsed;
            }
        }

        // 解码放在锁外面：它要读整本书，几 MB 的活不该按着锁不放——
        // 那会把正在问书架与目录的线程一起堵住。
        var analysis = new TocAnalysis(book.Title, null, null, table, DecodeText(book));

        lock (_gate)
        {
            // 两个线程同时走到这里就都解了一遍，后到的以先到的为准：重复解析只是白算，不算错。
            if (_analyses.TryGetValue((book.Key, choice), out var stored))
            {
                Touch(_analysisOrder, (book.Key, choice));
                return stored;
            }

            StoreAnalysis((book.Key, choice), analysis);
            return analysis;
        }
    }

    /// <summary>
    /// 真的解析一遍：读文件，解码（txt）或解压（epub），切章。要正文的与只要章节表这两条路
    /// 都从这里走——两条路各写一份解析，迟早会在某本书上给出不一样的目录。
    /// </summary>
    private TocAnalysis Parse(LocalBook book, long? choice, int chunkChars)
    {
        var bytes = File.ReadAllBytes(_library.PathOf(book));
        return Remember(book, choice, chunkChars, ParseBytes(bytes, book.Title, book.Extension, choice, chunkChars));
    }

    /// <summary>
    /// 把一份字节解成正文与章节表。恢复索引时文件还没进书单，那条路按路径与格式直接调它。
    /// </summary>
    private TocAnalysis ParseBytes(
        byte[] bytes,
        string title,
        string extension,
        long? choice,
        int chunkChars)
    {
        var parsed = extension == LocalBookParser.EpubFormat
            ? LocalBookParser.Epub(bytes, title)
            : LocalBookParser.Txt(bytes, title, choice, chunkChars, SplitTxt);

        return new TocAnalysis(parsed.Title, parsed.Author, parsed.Cover, parsed.Table, parsed.Text);
    }

    /// <summary>只解码正文，不切章。</summary>
    private string DecodeText(LocalBook book) =>
        LineEndings.ToLf(TextEncodingDetector.Decode(File.ReadAllBytes(_library.PathOf(book))));

    /// <summary>
    /// txt 怎么切：把用户的启停覆盖叠上出厂规则表，再交给规则取舍那一层
    /// （<see cref="TxtTocRulePicker"/>）。导入器拿的就是这一条——它自己不该懂规则。
    /// </summary>
    private ChapterTable SplitTxt(string text, long? choice, int chunkChars) =>
        TxtTocRulePicker.Split(text, choice, TxtTocRuleSet.Resolve(LockedOverrides()), chunkChars);

    private IReadOnlyDictionary<long, bool> LockedOverrides()
    {
        lock (_gate)
        {
            return new Dictionary<long, bool>(_enableOverrides);
        }
    }

    private long? ChoiceOf(string key)
    {
        lock (_gate)
        {
            return _ruleChoices.TryGetValue(key, out var forced) ? forced : null;
        }
    }

    /// <summary>把整份分析收进内存、把章节表落盘，并把它交回去（省得调用方再取一次）。</summary>
    private TocAnalysis Remember(LocalBook book, long? choice, int chunkChars, TocAnalysis analysis)
    {
        lock (_gate)
        {
            StoreAnalysis((book.Key, choice), analysis);
        }

        CacheTable(book.Key, _library.PathOf(book), choice, chunkChars, analysis.Table);
        return analysis;
    }

    /// <summary>只收下章节表，不碰正文。</summary>
    private void RememberTable(string key, long? choice, ChapterTable table)
    {
        lock (_gate)
        {
            StoreTable((key, choice), table);
        }
    }

    /// <summary>命中时把键挪到队尾，淘汰的才是真正最久没碰过的那份（调用方必须持有 _gate）。</summary>
    private static void Touch<T>(LinkedList<T> order, T key)
    {
        order.Remove(key);
        order.AddLast(key);
    }

    /// <summary>收一份 epub 封面，超过上限就淘汰最旧的一份（调用方必须持有 _gate）。</summary>
    private byte[]? StoreCover(string key, byte[]? cover)
    {
        if (_covers.ContainsKey(key))
        {
            _coverOrder.Remove(key);
        }

        _covers[key] = cover;
        _coverOrder.AddLast(key);

        while (_coverOrder.Count > CoverCacheCapacity)
        {
            var oldest = _coverOrder.First!.Value;
            _coverOrder.RemoveFirst();
            _covers.Remove(oldest);
        }

        return cover;
    }

    /// <summary>收一份正文分析，超过上限就淘汰最旧的一份（调用方必须持有 _gate）。</summary>
    private void StoreAnalysis((string Key, long? RuleId) cacheKey, TocAnalysis analysis)
    {
        if (_analyses.ContainsKey(cacheKey))
        {
            _analysisOrder.Remove(cacheKey);
        }

        _analyses[cacheKey] = analysis;
        _analysisOrder.AddLast(cacheKey);

        while (_analysisOrder.Count > AnalysisCacheCapacity)
        {
            var oldest = _analysisOrder.First!.Value;
            _analysisOrder.RemoveFirst();
            _analyses.Remove(oldest);
        }
    }

    /// <summary>收一份章节表，超过上限就淘汰最旧的一份（调用方必须持有 _gate）。</summary>
    private void StoreTable((string Key, long? RuleId) cacheKey, ChapterTable table)
    {
        if (_tables.ContainsKey(cacheKey))
        {
            _tableOrder.Remove(cacheKey);
        }

        _tables[cacheKey] = table;
        _tableOrder.AddLast(cacheKey);

        while (_tableOrder.Count > TableCacheCapacity)
        {
            var oldest = _tableOrder.First!.Value;
            _tableOrder.RemoveFirst();
            _tables.Remove(oldest);
        }
    }

    /// <summary>章节表收进内存并落盘。落不了盘（书库只读）不影响结果，只是下次要重算。</summary>
    private void CacheTable(string key, string path, long? choice, int chunkChars, ChapterTable table)
    {
        RememberTable(key, choice, table);
        _cache.Put(key, path, choice, chunkChars, table);
    }

    /// <summary>
    /// 把内存与磁盘上的解析结果全都作废。规则启停、兜底长度这类全局设置一变，之前算出来的
    /// 章节表就都不作数了（连偏移都会变）；逐本去判断哪些受影响不值得，它们都算得回来。
    /// </summary>
    private void DropAllParsed()
    {
        lock (_gate)
        {
            _analyses.Clear();
            _tables.Clear();
            _analysisOrder.Clear();
            _tableOrder.Clear();
        }

        _cache.DropAll();
    }

    /// <summary>封面只有 epub 有；txt 不必为了一句「没有封面」把整本解一遍。</summary>
    private byte[]? CoverOf(LocalBook book)
    {
        if (book.Extension != LocalBookParser.EpubFormat)
        {
            return null;
        }

        var choice = ChoiceOf(book.Key);
        lock (_gate)
        {
            if (_covers.TryGetValue(book.Key, out var cached))
            {
                Touch(_coverOrder, book.Key);
                return cached;
            }

            if (_analyses.TryGetValue((book.Key, choice), out var full))
            {
                return StoreCover(book.Key, full.Cover);
            }
        }

        // 封面单独解析一次：不把整本分析塞进正文缓存（会挤掉正在读的那本），也不重写目录缓存。
        var parsed = LocalBookParser.Epub(File.ReadAllBytes(_library.PathOf(book)), book.Title);
        lock (_gate)
        {
            return StoreCover(book.Key, parsed.Cover);
        }
    }

    /// <summary>
    /// 索引坏掉时把书单从书库目录里的文件重建回来。
    ///
    /// 这里把每本书都完整解析一遍（只为拿到书名、章数、封面这些书架要显示的字段），是启动
    /// 路径上一笔实打实的开销。换来的是书还在：原来的做法是静默当成空书库，那一排书就再也
    /// 列不出来、只能重新导入。这条慢路只走一次——重建完索引就重写好了。
    /// </summary>
    private void RecoverLibrary()
    {
        int chunkChars;
        List<LocalBook> rebuilt = [];

        lock (_gate)
        {
            chunkChars = _fallbackChunkChars;
        }

        var unreadable = 0;
        var root = _library.Root;

        // 文件名一次列完，不用惰性枚举：列不动就别重建——那会写出一份空索引，而空索引是
        // 「有效」的，下次启动不会再来救，用户的书就真的一本也列不出来了。
        string[] files;
        try
        {
            files = Directory.Exists(root) ? Directory.GetFiles(root) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LibraryNote = "书库索引坏了，而书库目录这次也读不动，暂时列不出书来";
            return;
        }

        if (files.Length > 0)
        {
            foreach (var path in files)
            {
                var extension = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
                if (!LocalBookParser.Supports(extension))
                {
                    continue;
                }

                try
                {
                    var bytes = File.ReadAllBytes(path);
                    var fileName = Path.GetFileName(path);

                    // 书名从文件名里反解回来——书库里那份拷贝的名字带着它，而 txt 的书名
                    // 本来就没有别的地方可寻（epub 的书名在文件里头，这条只是兜底）。
                    var analysis = ParseBytes(bytes, BookLibrary.TitleOf(fileName), extension, null, chunkChars);
                    var key = "local:" + BookLibrary.ContentKey(bytes);

                    // 内容一样的两个文件是同一本书，只收第一个。
                    if (rebuilt.Any(b => b.Key == key))
                    {
                        continue;
                    }

                    if (analysis.Table.Chapters.Count == 0)
                    {
                        unreadable++;
                    }

                    rebuilt.Add(new LocalBook(
                        Key: key,
                        Title: analysis.Title,
                        Author: analysis.Author,
                        // 用文件自己的名字，不按命名规则重算：重建不是整理，一个字都不改。
                        FileName: fileName,
                        Extension: extension,
                        ChapterCount: analysis.Table.Chapters.Count,
                        LatestChapterTitle: analysis.Table.Chapters.Count > 0
                            ? analysis.Table.Chapters[^1].Title
                            : string.Empty,
                        HasCover: analysis.Cover is not null));

                    CacheTable(key, path, null, chunkChars, analysis.Table);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    unreadable++;
                }
            }
        }

        var written = _library.Rebuild(rebuilt);

        LibraryNote = unreadable == 0
            ? $"书库索引坏了，已按书库里的文件重建（{rebuilt.Count} 本）"
            : $"书库索引坏了，已按书库里的文件重建（{rebuilt.Count} 本，其中 {unreadable} 本读不出内容）";

        if (!written)
        {
            LibraryNote += "；索引这次写不回去（可能被别的程序占着），下次启动还要再来一遍";
        }
    }

    /// <summary>一本书解析出来的全部东西：书的元数据，加上章节表与正文本身。</summary>
    private readonly record struct TocAnalysis(
        string Title,
        string? Author,
        byte[]? Cover,
        ChapterTable Table,
        string Text);
}
