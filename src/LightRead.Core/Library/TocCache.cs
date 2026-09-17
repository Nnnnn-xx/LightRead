using System.Text.Encodings.Web;
using System.Text.Json;

namespace LightRead.Core.Library;

/// <summary>
/// 派生数据的落盘处：每本书一份章节表，放在书库目录下的 .cache/，与导入的原文件分开。
///
/// 存的是<b>章节表</b>，不是正文。正文就是原文件本身，再存一份等于把书存两遍；而章节表
/// 小得多（一本一千章的书也就几十 KB），换掉的是「只为拿一个章节标题就把整本书解一遍」——
/// 书架上摆着一排读过的书时，这件事本来每本都要做一次。
///
/// 缓存一律是「可以没有」的东西：读不动、写不进、与源文件对不上账，都当成没有。
/// 书库目录只读、缓存文件被写坏，都不该影响导入与阅读。所以这里所有失败都是静默的，
/// 唯一的代价是下一次重新解析。
/// </summary>
internal sealed class TocCache
{
    /// <summary>放派生数据的子目录。删掉它没有任何损失，只是下次全都要重算。</summary>
    internal const string DirectoryName = ".cache";

    /// <summary>格式版本。章节表的形状变了就加一，旧缓存自然作废。</summary>
    private const int Version = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        // 章节标题是中文，不转义才看得懂（与书库索引同一套路子）。
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string _root;

    internal TocCache(string libraryRoot) => _root = Path.Combine(libraryRoot, DirectoryName);

    /// <summary>
    /// 这本书在这个规则指定下的章节表。没有缓存、缓存与源文件对不上账、或者读不动，
    /// 一律返回 null——调用方照「没缓存」处理，重新解析一遍。
    /// </summary>
    internal ChapterTable? TryGet(string key, string sourcePath, long? choice, int fallbackChunkChars)
    {
        if (Read(key) is not { } file || !Matches(file, sourcePath, fallbackChunkChars))
        {
            return null;
        }

        return file.Tables.FirstOrDefault(table => table.Choice == choice) is { } entry
            ? new ChapterTable(entry.RuleName, entry.RuleId, entry.Chapters)
            : null;
    }

    /// <summary>记下这本书在这个规则指定下切出来的章节表。写不进去就当没这回事。</summary>
    internal void Put(
        string key,
        string sourcePath,
        long? choice,
        int fallbackChunkChars,
        ChapterTable table)
    {
        if (StampOf(sourcePath) is not { } stamp)
        {
            return;
        }

        // 源文件换过了就把整份丢掉重写：同一个键在另一份文件上切出来的偏移没有意义。
        var file = Read(key) is { } existing && Matches(existing, sourcePath, fallbackChunkChars)
            ? existing
            : new TocCacheFile(Version, stamp.Length, stamp.Ticks, fallbackChunkChars, []);

        file.Tables.RemoveAll(entry => entry.Choice == choice);
        file.Tables.Add(new TocCacheEntry(choice, table.RuleName, table.RuleId, [.. table.Chapters]));

        Write(key, file);
    }

    /// <summary>
    /// 丢掉「自动挑选」那一档。规则的启停变了，之前自动挑中的那条可能已经不是最优，
    /// 而缓存里记的是上一次挑的结果。手挑的那些不动——用户指定的规则不因候选池变化而变。
    /// </summary>
    /// <summary>
    /// 全丢掉。兜底切分长度这类全局设置一变，所有书的章节表都不作数了；与其逐本去改
    /// （那还得先把书单列一遍、逐份读出来改），不如整份删掉——缓存本来就可再生。
    /// 代价是书库里每本书下次各要重新解析一次。
    /// </summary>
    internal void DropAll()
    {
        try
        {
            if (!Directory.Exists(_root))
            {
                return;
            }

            foreach (var path in Directory.EnumerateFiles(_root, "*.json"))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 丢不掉就丢不掉：缓存是对不上账就作废的东西，留下最多多解析一次。
        }
    }

    /// <summary>这本书整个丢掉（书被移出书库了）。</summary>
    internal void Drop(string key)
    {
        try
        {
            File.Delete(PathOf(key));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 删不掉就留着：它对应的书已经不在书单里，没人会再来问这一份。
        }
    }

    private string PathOf(string key) => Path.Combine(_root, $"{BookLibrary.KeyToken(key)}.json");

    private TocCacheFile? Read(string key)
    {
        try
        {
            var path = PathOf(key);
            return File.Exists(path)
                ? JsonSerializer.Deserialize<TocCacheFile>(File.ReadAllText(path), JsonOptions)
                : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // 坏了就当没有缓存。它本来就是可再生的东西，不值得为它报错、更不值得为它崩。
            return null;
        }
    }

    private void Write(string key, TocCacheFile file)
    {
        try
        {
            Directory.CreateDirectory(_root);
            File.WriteAllText(PathOf(key), JsonSerializer.Serialize(file, JsonOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 写不进去不是错误：书库目录可能只读，下一次解析照样能出结果，只是白算一遍。
        }
    }

    private static bool Matches(TocCacheFile file, string sourcePath, int fallbackChunkChars) =>
        file.Version == Version &&
        file.FallbackChunkChars == fallbackChunkChars &&
        StampOf(sourcePath) is { } stamp &&
        file.SourceLength == stamp.Length &&
        file.SourceTicks == stamp.Ticks;

    /// <summary>
    /// 源文件的身份：长度加修改时间。两者都对得上才认为它还是当初那份文件——
    /// 换了文件却长度正好相同、修改时间也正好相同，这种巧合不值得为它加内容哈希。
    /// </summary>
    private static (long Length, long Ticks)? StampOf(string sourcePath)
    {
        try
        {
            var info = new FileInfo(sourcePath);
            return info.Exists ? (info.Length, info.LastWriteTimeUtc.Ticks) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>一份缓存文件的全部内容。它对应书库里的一本书。</summary>
    private sealed record TocCacheFile(
        int Version,
        long SourceLength,
        long SourceTicks,
        int FallbackChunkChars,
        List<TocCacheEntry> Tables);

    /// <summary>其中一档：哪个规则指定，切出来的是什么。</summary>
    private sealed record TocCacheEntry(
        long? Choice,
        string RuleName,
        long? RuleId,
        List<LocalChapter> Chapters);
}
