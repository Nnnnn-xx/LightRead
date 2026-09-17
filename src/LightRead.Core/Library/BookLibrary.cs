using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace LightRead.Core.Library;

/// <summary>
/// 书库：程序所在目录下的 library/。存导入书籍的<b>拷贝</b>，外加一份书单索引。
///
/// 是拷贝，所以源文件之后被移动、改名或删掉都不影响阅读；反过来，移除一本书时
/// 删的也只是书库里这一份，源文件从来没被写过。
/// </summary>
internal sealed class BookLibrary
{
    private const string IndexFileName = "library.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        // 书名是中文，不转义才看得懂。
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly List<LocalBook> _books = [];

    internal BookLibrary(string root)
    {
        Root = root;
        Load();
    }

    internal string Root { get; }

    internal IReadOnlyList<LocalBook> Books => _books;

    /// <summary>
    /// 索引文件读不动（写坏了、被改坏了）。这时书单是空的，但书库里的文件还在——
    /// 上层可以照文件重建，重建完这个标志会自己落回去。
    /// </summary>
    internal bool IndexCorrupt { get; private set; }

    internal string PathOf(LocalBook book) => Path.Combine(Root, book.FileName);

    internal LocalBook? Find(string key) => _books.FirstOrDefault(b => b.Key == key);

    /// <summary>把一本书的拷贝与记录写进书库。书库目录不可写会在这里抛。</summary>
    internal void Store(LocalBook book, byte[] content)
    {
        Directory.CreateDirectory(Root);
        File.WriteAllBytes(PathOf(book), content);
        _books.RemoveAll(b => b.Key == book.Key);
        _books.Add(book);
        Save();
    }

    internal bool Remove(string key)
    {
        if (Find(key) is not { } book)
        {
            return false;
        }

        try
        {
            File.Delete(PathOf(book));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 文件删不掉就别把记录也抹了：那样会留下一个谁也看不见、也再删不掉的孤儿文件。
            // 保留记录，用户下次还能再试一次。
            return false;
        }

        _books.RemoveAll(b => b.Key == key);
        Save();
        return true;
    }

    /// <summary>内容哈希：既当书的身份，也让重复导入自然落到同一本书上。</summary>
    internal static string ContentKey(byte[] content) =>
        Convert.ToHexString(SHA256.HashData(content))[..16].ToLowerInvariant();

    /// <summary>
    /// 书库里那份拷贝的文件名：<c>书名.键.扩展名</c>。
    ///
    /// 书名进文件名是为了让索引真的只是一份索引——它丢了能照文件重建，而书名一点不少。
    /// 书名若只活在那份拷贝之外，重建出来的书就叫「local_3f2a…」，等于把用户的书改了名。
    /// 唯一性由键保证（书名相同、内容不同的两本书不会撞名），所以键必须在名字里。
    /// </summary>
    internal static string FileNameFor(string title, string key, string extension) =>
        $"{SafeTitle(title)}.{KeyToken(key)}.{extension}";

    /// <summary>从 <see cref="FileNameFor"/> 造出来的文件名里把书名反解回来。</summary>
    internal static string TitleOf(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);

        // 键里没有点，所以最后一个点之后那一段就是键；书名自己带点也不受影响。
        var separator = stem.LastIndexOf('.');
        return separator > 0 ? stem[..separator] : stem;
    }

    /// <summary>书籍标识里那个不能当文件名的冒号。</summary>
    internal static string KeyToken(string key) => key.Replace(':', '_');

    /// <summary>
    /// 书名里能当文件名用的那一段。书名是用户给的（txt 更是直接拿他的文件名当书名），
    /// 里面可能有路径非法字符，也可能长得离谱——清掉、截断，但绝不让导入因此失败。
    /// </summary>
    private static string SafeTitle(string title)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(title.Select(c => invalid.Contains(c) ? '_' : c).ToArray());

        if (cleaned.Length > 80)
        {
            cleaned = cleaned[..80];
        }

        // 尾部的点与空白是文件名里不能收尾的东西（Windows 会悄悄去掉它们），
        // 留着还会把「书名.键」的切分点弄糊。
        cleaned = cleaned.Trim().TrimEnd('.');
        return cleaned.Length == 0 ? "未命名" : cleaned;
    }

    private void Load()
    {
        var path = Path.Combine(Root, IndexFileName);
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            var loaded = JsonSerializer.Deserialize<List<LocalBook>>(File.ReadAllText(path), JsonOptions);
            if (loaded is not null)
            {
                _books.AddRange(loaded.Where(b => !string.IsNullOrWhiteSpace(b.Key)));
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // 索引坏了不在这里收拾：书库里的文件一份都没少，谁来接班由上层定
            // （LocalBookSource 会照文件重建书单）。这里只把话说明白，绝不假装书库是空的——
            // 那正是「书忽然全不见了」的由来，而且用户看不到任何解释。
            IndexCorrupt = true;
        }
    }

    /// <summary>
    /// 整份书单一次换掉，用来从书库里的文件重建索引。传进来的记录必须都已经确认对应书库里
    /// 真实存在的文件——这里既不校验也不删文件，重建不是清理。
    ///
    /// 返回索引有没有成功写回去。写不回去也算重建成功了一半：书已经在内存里，这一次照样
    /// 能读，只是下次启动得再来一遍。**不能为此抛出去**——它在启动路径上，抛出去就是程序
    /// 起不来，而「索引读不动」本来常常只是被别的程序占着。
    /// </summary>
    internal bool Rebuild(IReadOnlyList<LocalBook> books)
    {
        _books.Clear();
        _books.AddRange(books);
        IndexCorrupt = false;

        try
        {
            Save();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// 写索引。先写一份临时文件，再把它换到索引的位置——不做「先截断再写」。
    ///
    /// 原来那一句 File.WriteAllText 是先截断再写的：进程若在写的过程中被杀掉（或断电、
    /// 或另一个实例同时在写），留下的就是半个文件，而半个文件是解不动的——下次启动就
    /// 得靠重建来兜。换成「写临时文件 + 原子替换」之后，索引这个位置要么是旧的整份，
    /// 要么是新的整份，不存在半份。临时文件与索引同目录，替换才是原子的。
    /// </summary>
    private void Save()
    {
        Directory.CreateDirectory(Root);

        var path = Path.Combine(Root, IndexFileName);
        var temp = path + ".tmp";

        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(_books, JsonOptions));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 留下半截临时文件不好看，但它不是书（扩展名不认得），下次写也会盖掉它。
            TryDelete(temp);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 删不掉就算了：它是 .tmp，重建时扫描按扩展名认书，不会把它当书读。
        }
    }
}
