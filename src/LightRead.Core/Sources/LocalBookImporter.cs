using LightRead.Core.Library;

namespace LightRead.Core.Sources;

/// <summary>
/// 把用户选中的文件搬进书库：认格式、读字节、解析、落库。
///
/// 从书源里分出来，是因为这两件事的变化理由不同：导入要处理源文件存不存在、格式认不认得、
/// 读不读得动、是不是重复导入；而书源只面对书库里已经摆好的文件。混在一个类里，
/// 改导入的提示语和改解析缓存会互相牵动。
/// </summary>
internal sealed class LocalBookImporter
{
    private readonly BookLibrary _library;

    /// <summary>txt 怎么切章：正文、规则指定、兜底长度进去，章节表出来。导入器自己不懂规则。</summary>
    private readonly Func<string, long?, int, ChapterTable> _split;

    internal LocalBookImporter(BookLibrary library, Func<string, long?, int, ChapterTable> split)
    {
        _library = library;
        _split = split;
    }

    /// <summary>
    /// 逐个文件导入。逐个给结果，因为用户一次可能选好几个，而其中一个失败不该让其余的也白做。
    /// </summary>
    internal async Task<IReadOnlyList<LocalImport>> ImportAsync(
        IReadOnlyList<string> sourcePaths,
        int fallbackChunkChars,
        CancellationToken cancellationToken)
    {
        var results = new List<LocalImport>(sourcePaths.Count);

        foreach (var path in sourcePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add(await ImportOneAsync(path, fallbackChunkChars, cancellationToken));
        }

        return results;
    }

    private async Task<LocalImport> ImportOneAsync(
        string sourcePath,
        int fallbackChunkChars,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(sourcePath))
        {
            return new LocalImport(ImportResult.Failed(sourcePath, "文件不存在"));
        }

        if (IsInsideLibrary(sourcePath))
        {
            // 「拷贝」与「源文件」会是同一个文件，而移除时删的就是书库里那一份——
            // 那等于删掉用户自己的文件。宁可拒绝。
            return new LocalImport(ImportResult.Rejected(sourcePath, "源文件已经在书库里了，不用再导入"));
        }

        var extension = Path.GetExtension(sourcePath).TrimStart('.').ToLowerInvariant();
        if (!LocalBookParser.Supports(extension))
        {
            // 明确拒绝，而不是硬着头皮当纯文本读进来。理由原样带给用户。
            return new LocalImport(ImportResult.Rejected(sourcePath, $"不支持 {extension.ToUpperInvariant()} 格式"));
        }

        byte[] bytes;
        try
        {
            bytes = await File.ReadAllBytesAsync(sourcePath, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new LocalImport(ImportResult.Failed(sourcePath, $"读不到文件：{ex.Message}"));
        }

        var fileName = Path.GetFileNameWithoutExtension(sourcePath);
        var key = "local:" + BookLibrary.ContentKey(bytes);

        // 先按内容哈希判重，再解码与解析：重复导入是常见操作，不该为它白读一遍全文。
        if (_library.Find(key) is not null)
        {
            return new LocalImport(ImportResult.AlreadyPresent(sourcePath, fileName));
        }

        var isTxt = extension == LocalBookParser.TxtFormat;
        var parsed = isTxt
            ? LocalBookParser.Txt(bytes, fileName, null, fallbackChunkChars, _split)
            : LocalBookParser.Epub(bytes, fileName);

        if (parsed.Error.Length > 0)
        {
            // 加密、损坏、结构不对：理由原样带给用户，别笼统说一句「导入失败」。
            return new LocalImport(ImportResult.Rejected(sourcePath, parsed.Error));
        }

        var book = new LocalBook(
            Key: key,
            Title: parsed.Title,
            Author: parsed.Author,
            FileName: BookLibrary.FileNameFor(parsed.Title, key, extension),
            Extension: extension,
            ChapterCount: parsed.Table.Chapters.Count,
            LatestChapterTitle: parsed.Table.Chapters.Count > 0 ? parsed.Table.Chapters[^1].Title : string.Empty,
            HasCover: parsed.Cover is not null);

        try
        {
            _library.Store(book, bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new LocalImport(ImportResult.Failed(sourcePath, $"写不进书库：{ex.Message}"));
        }

        return new LocalImport(
            ImportResult.Imported(
                sourcePath,
                parsed.Title,
                // 退回兜底切分时要告诉用户：目录长这样不是识别成功，是没认出来。
                // 只有 txt 会退回——epub 的规则号空着是因为它本来就不经过规则。
                isTxt && parsed.Table.RuleId is null ? LocalBookSource.FallbackNote : string.Empty),
            book,
            parsed.Table);
    }

    /// <summary>
    /// 源文件是不是已经在书库目录里了。
    ///
    /// 比的是规范化之后的完整路径，而且要求书库目录带一个分隔符收尾——
    /// 否则 `library-备份` 这种名字会被前缀匹配误判成「在书库里」。
    /// </summary>
    private bool IsInsideLibrary(string sourcePath)
    {
        var root = Path.GetFullPath(_library.Root) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(sourcePath);
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// 一个文件的导入结果；成功时把刚解析出来的东西一并带出来，好让书源把章节表收进缓存——
/// 那份解析已经做过了，扔掉就得在用户点开这本书时再算一遍。
/// </summary>
internal sealed record LocalImport(
    ImportResult Result,
    LocalBook? Book = null,
    ChapterTable? Table = null);
