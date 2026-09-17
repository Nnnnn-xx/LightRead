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

    internal static string FileNameFor(string key, string extension) =>
        key.Replace(':', '_') + "." + extension;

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
            // 索引坏了就当书库是空的：总比启动即崩好，下一次导入会把索引重写一遍。
            // 书库里的文件仍在，只是暂时列不出来。
            _books.Clear();
        }
    }

    private void Save()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(Path.Combine(Root, IndexFileName), JsonSerializer.Serialize(_books, JsonOptions));
    }
}
