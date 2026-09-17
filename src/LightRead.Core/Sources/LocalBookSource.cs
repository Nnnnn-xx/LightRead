using System.Text;
using LightRead.Core.Legado;
using LightRead.Core.Library;
using LightRead.Core.Rules;
using LightRead.Core.Text;

namespace LightRead.Core.Sources;

/// <summary>
/// 本地书书源：书库加解析。全程不碰网络——「本地书不需要服务端」在这里不是靠条件判断
/// 挡住的，而是结构上不可能发生：这个类没有任何发请求的东西可按。
/// </summary>
public sealed class LocalBookSource : IBookSource
{
    /// <summary>没识别到章节时给用户的提示。兜底切分不是错误，但得让人知道目录为什么长那样。</summary>
    public const string FallbackNote = "没识别到章节，已按固定长度切分";

    /// <summary>认得的两种格式。别的扩展名一律明确拒绝。</summary>
    private static readonly string[] SupportedFormats = ["txt", "epub"];

    private readonly BookLibrary _library;

    /// <summary>手动指定过规则的每本书。没在里面就是「交回自动挑选」。</summary>
    private readonly Dictionary<string, long> _ruleChoices = new(StringComparer.Ordinal);

    /// <summary>用户改过启停的那些内置规则。没在里面就用出厂状态。</summary>
    private readonly Dictionary<long, bool> _enableOverrides = [];

    /// <summary>兜底切分每节多少字符。规则一条都没匹配上时用它。</summary>
    private readonly int _fallbackChunkChars;

    /// <summary>按「书 + 生效的规则」缓存解析结果：来回换规则不必重解析。</summary>
    private readonly Dictionary<(string Key, long? RuleId), TocAnalysis> _analyses = [];

    public LocalBookSource(
        string libraryRoot,
        IReadOnlyDictionary<string, long>? ruleChoices = null,
        IReadOnlyDictionary<long, bool>? ruleEnableOverrides = null,
        int fallbackChunkChars = TxtChapterSplitter.DefaultMaxChars)
    {
        _library = new BookLibrary(libraryRoot);

        if (ruleChoices is not null)
        {
            foreach (var (key, ruleId) in ruleChoices)
            {
                _ruleChoices[key] = ruleId;
            }
        }

        _fallbackChunkChars = fallbackChunkChars;

        if (ruleEnableOverrides is not null)
        {
            foreach (var (ruleId, enabled) in ruleEnableOverrides)
            {
                _enableOverrides[ruleId] = enabled;
            }
        }
    }

    /// <summary>书库目录。界面只知道这个，不知道书库内部怎么放文件。</summary>
    public string Root => _library.Root;

    /// <summary>这个标识是不是书库里的书。组装根靠它判断手里这本书该走哪个书源。</summary>
    public bool Contains(string key) => _library.Find(key) is not null;

    /// <summary>这本书的格式（小写扩展名）；不在书库里就是空串。</summary>
    public string FormatOf(string key) => _library.Find(key)?.Extension ?? string.Empty;

    /// <summary>这本书当前生效的目录规则名；空串表示退回了固定长度切分。</summary>
    public string TocRuleName(string key) =>
        _library.Find(key) is { } book ? AnalysisOf(book).RuleName : string.Empty;

    /// <summary>手动指定的规则号；null 表示交回自动挑选。</summary>
    public long? TocRuleChoice(string key)
    {
        lock (_analyses)
        {
            return _ruleChoices.TryGetValue(key, out var ruleId) ? ruleId : null;
        }
    }

    /// <summary>当前的规则指定，组装根拿它存回配置。</summary>
    public IReadOnlyDictionary<string, long> TocRuleChoices
    {
        get
        {
            lock (_analyses)
            {
                return new Dictionary<string, long>(_ruleChoices, StringComparer.Ordinal);
            }
        }
    }

    /// <summary>这本书当前的章节表。还在内存里就直接给，界面拿它算位置迁移。</summary>
    public IReadOnlyList<LocalChapter> Chapters(string key) =>
        _library.Find(key) is { } book ? AnalysisOf(book).Chapters : [];

    /// <summary>
    /// 手动指定这本书用哪条目录规则；传 null 表示交回自动挑选。
    /// 每个规则组合的结果各自缓存，所以来回切换不会重复解析。
    /// </summary>
    public void SetTocRule(string key, long? ruleId)
    {
        lock (_analyses)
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
    /// 会清掉「自动挑选」那一档的解析缓存——候选池变了，之前挑中的可能已经不是最优。
    /// </summary>
    public bool SetTocRuleEnable(long ruleId, bool enable)
    {
        lock (_analyses)
        {
            if (_enableOverrides.TryGetValue(ruleId, out var current) && current == enable)
            {
                return false;
            }

            _enableOverrides[ruleId] = enable;

            foreach (var cacheKey in _analyses.Keys.Where(k => k.RuleId is null).ToList())
            {
                _analyses.Remove(cacheKey);
            }

            return true;
        }
    }

    /// <summary>这条规则当前启用没有（出厂状态叠上用户的覆盖）。</summary>
    public bool IsTocRuleEnabled(long ruleId)
    {
        if (TxtTocRuleSet.BuiltInRules.FirstOrDefault(r => r.Id == ruleId) is not { } rule)
        {
            return false;
        }

        lock (_analyses)
        {
            return _enableOverrides.TryGetValue(ruleId, out var enabled) ? enabled : rule.Enable;
        }
    }

    /// <summary>当前的启停覆盖，组装根拿它存回配置。</summary>
    public IReadOnlyDictionary<long, bool> TocRuleEnableOverrides
    {
        get
        {
            lock (_analyses)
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
        var results = new List<ImportResult>(sourcePaths.Count);
        foreach (var path in sourcePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(await ImportOneAsync(path, cancellationToken));
        }

        return new ImportOutcome(results);
    }

    /// <summary>从书库里移除一本书，连同它的拷贝。</summary>
    public bool Remove(string key)
    {
        lock (_analyses)
        {
            _ruleChoices.Remove(key);
            foreach (var cacheKey in _analyses.Keys.Where(k => k.Key == key).ToList())
            {
                _analyses.Remove(cacheKey);
            }
        }

        return _library.Remove(key);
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

        var chapters = AnalysisOf(book).Chapters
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
        if (chapterIndex < 0 || chapterIndex >= analysis.Chapters.Count)
        {
            return Task.FromResult(LegadoResult<string>.Fail("章节号超出范围"));
        }

        var chapter = analysis.Chapters[chapterIndex];
        return Task.FromResult(LegadoResult<string>.Ok(analysis.Text[chapter.Start..chapter.End]));
    }

    public Task<LegadoResult<bool>> SaveProgressAsync(
        BookProgress progress,
        CancellationToken cancellationToken = default)
    {
        // 本地书没有服务端可回传：进度由组装根写进本机配置，这里什么都不该做。
        // 但也不该报失败——界面会为一条「本地书不需要回传」的错误提示打扰用户。
        return Task.FromResult(LegadoResult<bool>.Ok(true));
    }

    public Task<LegadoResult<byte[]>> GetCoverAsync(string coverUrl, CancellationToken cancellationToken = default)
    {
        // 本地书的「封面地址」就是书籍标识本身。
        if (_library.Find(coverUrl) is not { } book || AnalysisOf(book).Cover is not { } cover)
        {
            // 没有封面是常态（txt 一律没有），书架会退回首字占位，所以这里不算出错。
            return Task.FromResult(LegadoResult<byte[]>.Fail("这本书没有封面"));
        }

        return Task.FromResult(LegadoResult<byte[]>.Ok(cover));
    }

    /// <summary>
    /// 源文件是不是已经在书库目录里了。
    ///
    /// 比的是规范化之后的完整路径，而且要求书库目录带一个分隔符收尾——
    /// 否则 library-备份 这种名字会被误判成在书库里。
    /// </summary>
    private bool IsInsideLibrary(string sourcePath)
    {
        var root = Path.GetFullPath(_library.Root) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(sourcePath);
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<ImportResult> ImportOneAsync(string sourcePath, CancellationToken cancellationToken)
    {
        if (!File.Exists(sourcePath))
        {
            return ImportResult.Failed(sourcePath, "文件不存在");
        }

        if (IsInsideLibrary(sourcePath))
        {
            // 「拷贝」与「源文件」会是同一个文件，而移除时删的就是书库里那一份——
            // 那等于删掉用户自己的文件。宁可拒绝。
            return ImportResult.Rejected(sourcePath, "源文件已经在书库里了，不用再导入");
        }

        var extension = Path.GetExtension(sourcePath).TrimStart('.').ToLowerInvariant();
        if (!SupportedFormats.Contains(extension))
        {
            // 明确拒绝，不学参考实现那条「不认识的扩展名一律当纯文本」的兜底——
            // 那会把二进制垃圾读成满屏乱码，还不如直接说不行。
            return ImportResult.Rejected(sourcePath, $"不支持 {extension.ToUpperInvariant()} 格式");
        }

        byte[] bytes;
        try
        {
            bytes = await File.ReadAllBytesAsync(sourcePath, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ImportResult.Failed(sourcePath, $"读不到文件：{ex.Message}");
        }

        var fileName = Path.GetFileNameWithoutExtension(sourcePath);
        var key = "local:" + BookLibrary.ContentKey(bytes);

        // 先按内容哈希判重，再解码与解析：重复导入是常见操作，不该为它白读一遍全文。
        if (_library.Find(key) is not null)
        {
            return ImportResult.AlreadyPresent(sourcePath, fileName);
        }

        var content = extension == "epub" ? ReadEpub(bytes, fileName) : ReadTxt(bytes, fileName);
        if (content.Error is not null)
        {
            return ImportResult.Rejected(sourcePath, content.Error);
        }

        try
        {
            _library.Store(
                new LocalBook(
                    Key: key,
                    Title: content.Title,
                    Author: content.Author,
                    FileName: BookLibrary.FileNameFor(key, extension),
                    Extension: extension,
                    ChapterCount: content.Chapters.Count,
                    LatestChapterTitle: content.Chapters.Count > 0 ? content.Chapters[^1].Title : string.Empty,
                    HasCover: content.Cover is not null),
                bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ImportResult.Failed(sourcePath, $"写不进书库：{ex.Message}");
        }

        lock (_analyses)
        {
            _analyses[(key, null)] = new TocAnalysis(
                content.Chapters,
                content.RuleName,
                content.RuleId,
                content.Text,
                content.Author,
                content.Cover);
        }

        return ImportResult.Imported(sourcePath, content.Title, content.Note);
    }

    /// <summary>txt：解码、归一行尾，再交给目录规则切。</summary>
    private ImportContent ReadTxt(byte[] bytes, string fileName)
    {
        var text = LineEndings.ToLf(TextEncodingDetector.Decode(bytes));
        var (chapters, ruleName, ruleId) = Analyze(text, ruleId: null);

        return new ImportContent(
            Title: fileName,
            Author: null,
            Cover: null,
            Chapters: chapters,
            Text: text,
            RuleName: ruleName,
            RuleId: ruleId,
            // 退回兜底切分时要告诉用户：目录长这样不是识别成功，是没认出来。
            Note: ruleId is null ? FallbackNote : string.Empty,
            Error: null);
    }

    /// <summary>epub：目录来自它自己的 spine，不经过目录规则。</summary>
    private static ImportContent ReadEpub(byte[] bytes, string fileName)
    {
        var parsed = EpubReader.Read(bytes);
        if (!parsed.IsSuccess)
        {
            // 加密、损坏、结构不对：理由原样带给用户，别笼统说一句「导入失败」。
            return ImportContent.Rejected(parsed.ErrorMessage);
        }

        var epub = parsed.Value!;
        var (text, chapters) = Flatten(epub.Chapters);

        return new ImportContent(
            Title: epub.Title.Length > 0 ? epub.Title : fileName,
            Author: epub.Author.Length > 0 ? epub.Author : null,
            Cover: epub.Cover,
            Chapters: chapters,
            Text: text,
            RuleName: string.Empty,
            RuleId: null,
            Note: string.Empty,
            Error: null);
    }

    /// <summary>
    /// 把一章章的正文接成一整篇，并记下每一章在这篇里占哪一段。
    ///
    /// epub 的每一章本来各自是一个文档，而阅读管线只认「一篇正文 + 章节偏移」。
    /// 接起来之后，取正文、按偏移迁移位置这些事对两种格式就是同一套代码。
    /// </summary>
    private static (string Text, IReadOnlyList<LocalChapter> Chapters) Flatten(IReadOnlyList<EpubChapter> chapters)
    {
        var builder = new StringBuilder();
        var list = new List<LocalChapter>(chapters.Count);

        foreach (var chapter in chapters)
        {
            if (builder.Length > 0)
            {
                // 分隔符落在所有章节区间之外，所以末章的 End 仍然等于全文长度。
                builder.Append('\n');
            }

            var start = builder.Length;
            builder.Append(chapter.Text);
            list.Add(new LocalChapter(list.Count, chapter.Title, start, builder.Length));
        }

        return (builder.ToString(), list);
    }

    /// <summary>
    /// 先认手动指定的那条；没有指定就让规则自己挑一条；一条都挑不出来（或挑中了却切不出
    /// 章节）才退回固定长度切分。用户看得见的分歧只有一处：兜底切分的标题是「第 N 节」。
    /// </summary>
    private (IReadOnlyList<LocalChapter> Chapters, string RuleName, long? RuleId) Analyze(string text, long? ruleId)
    {
        if (ruleId is { } forcedId)
        {
            var forced = TxtTocRuleSet.BuiltInRules.FirstOrDefault(r => r.Id == forcedId);
            if (forced is not null)
            {
                var forcedChapters = TxtTocRuleSplitter.Split(text, forced);
                if (forcedChapters.Count > 0)
                {
                    return (forcedChapters, forced.Name, forced.Id);
                }
            }

            // 指定的规则在这本书上切不出东西：退回兜底，而不是给用户一本空书。
            return (TxtChapterSplitter.Split(text, _fallbackChunkChars), string.Empty, null);
        }

        // 自动挑选只看「已启用」的那些：出厂状态叠上用户的启停覆盖。
        var rule = TxtTocRuleSelector.Select(text, TxtTocRuleSet.Resolve(LockedOverrides()));
        if (rule is not null)
        {
            var chapters = TxtTocRuleSplitter.Split(text, rule);
            if (chapters.Count > 0)
            {
                return (chapters, rule.Name, rule.Id);
            }
        }

        return (TxtChapterSplitter.Split(text, _fallbackChunkChars), string.Empty, null);
    }

    private IReadOnlyDictionary<long, bool> LockedOverrides()
    {
        lock (_analyses)
        {
            return new Dictionary<long, bool>(_enableOverrides);
        }
    }

    private TocAnalysis AnalysisOf(LocalBook book)
    {
        long? choice;
        lock (_analyses)
        {
            choice = _ruleChoices.TryGetValue(book.Key, out var forced) ? forced : null;
            if (_analyses.TryGetValue((book.Key, choice), out var cached))
            {
                return cached;
            }
        }

        var (text, epubChapters, author, cover) = LoadContent(book);

        IReadOnlyList<LocalChapter> chapters;
        string ruleName;
        long? ruleId;

        if (epubChapters is not null)
        {
            // epub 的目录来自它自己的 spine，没有「挑哪条规则」这回事。
            chapters = epubChapters;
            ruleName = string.Empty;
            ruleId = null;
        }
        else
        {
            (chapters, ruleName, ruleId) = Analyze(text, choice);
        }

        var analysis = new TocAnalysis(chapters, ruleName, ruleId, text, author, cover);
        lock (_analyses)
        {
            _analyses[(book.Key, choice)] = analysis;
        }

        return analysis;
    }

    private (string Text, IReadOnlyList<LocalChapter>? Chapters, string Author, byte[]? Cover) LoadContent(LocalBook book)
    {
        var bytes = File.ReadAllBytes(_library.PathOf(book));

        if (book.Extension != "epub")
        {
            return (LineEndings.ToLf(TextEncodingDetector.Decode(bytes)), null, string.Empty, null);
        }

        var parsed = EpubReader.Read(bytes);
        if (!parsed.IsSuccess)
        {
            // 书库里的文件被换过了。给一份空正文，让这本书变成「没有章节」，
            // 而不是让整个书架都读不出来。
            return (string.Empty, [], string.Empty, null);
        }

        var (text, chapters) = Flatten(parsed.Value!.Chapters);
        return (text, chapters, parsed.Value.Author, parsed.Value.Cover);
    }

    /// <summary>一本书的章节表、切出它的规则名、生效的规则号，以及正文本身。</summary>
    private readonly record struct TocAnalysis(
        IReadOnlyList<LocalChapter> Chapters,
        string RuleName,
        long? RuleId,
        string Text,
        string? Author,
        byte[]? Cover);

    /// <summary>导入时一次算出来的全部东西：书的元数据，加上切好的章节与正文。</summary>
    private readonly record struct ImportContent(
        string Title,
        string? Author,
        byte[]? Cover,
        IReadOnlyList<LocalChapter> Chapters,
        string Text,
        string RuleName,
        long? RuleId,
        string Note,
        string? Error)
    {
        internal static ImportContent Rejected(string error) =>
            new(string.Empty, null, null, [], string.Empty, string.Empty, null, string.Empty, error);
    }
}
