using LightRead.Core.Library;
using LightRead.Core.Text;

namespace LightRead.Core.Sources;

/// <summary>
/// 把一本书的字节解成正文与章节表。导入与阅读两条路都从这里走——两条路各写一份解析，
/// 迟早会在某本书上给出不一样的目录，而那种分歧最难发现。
/// </summary>
internal static class LocalBookParser
{
    internal const string TxtFormat = "txt";
    internal const string EpubFormat = "epub";

    /// <summary>
    /// 认得的两种格式。别的扩展名一律明确拒绝，不学参考实现那条「不认识的扩展名一律当
    /// 纯文本」的兜底——那会把二进制垃圾读成满屏乱码，还不如直接说不行。
    /// </summary>
    private static readonly string[] SupportedFormats = [TxtFormat, EpubFormat];

    internal static bool Supports(string extension) => SupportedFormats.Contains(extension);

    /// <summary>
    /// txt：解码、归一行尾，再交给目录规则切。<paramref name="split"/> 由调用方给，
    /// 因为「哪条规则、兜底多长」是设置，不是解析的事。
    /// </summary>
    internal static ParsedBook Txt(
        byte[] bytes,
        string title,
        long? choice,
        int fallbackChunkChars,
        Func<string, long?, int, ChapterTable> split)
    {
        var text = LineEndings.ToLf(TextEncodingDetector.Decode(bytes));
        return new ParsedBook(title, null, null, split(text, choice, fallbackChunkChars), text);
    }

    /// <summary>epub：目录来自它自己的 spine 与 nav/ncx，不经过目录规则。</summary>
    internal static ParsedBook Epub(byte[] bytes, string fallbackTitle)
    {
        var parsed = EpubReader.Read(bytes);
        if (!parsed.IsSuccess)
        {
            return ParsedBook.Rejected(parsed.Error);
        }

        var epub = parsed.Book!;
        var (text, chapters) = EpubReader.Flatten(epub);

        return new ParsedBook(
            // 内嵌的元数据比文件名可信；元数据空着才退回文件名。
            epub.Title.Length > 0 ? epub.Title : fallbackTitle,
            epub.Author.Length > 0 ? epub.Author : null,
            epub.Cover,
            new ChapterTable(string.Empty, null, chapters),
            text);
    }
}

/// <summary>解析出来的全部东西：书的元数据，加上章节表与正文本身。</summary>
internal sealed record ParsedBook(
    string Title,
    string? Author,
    byte[]? Cover,
    ChapterTable Table,
    string Text,
    string Error = "")
{
    /// <summary>
    /// 读不出来（加密、损坏、结构不对）时给一份空正文与空章节表——让它变成一本
    /// 「没有章节」的书，而不是让整个书架翻倒。理由照原样带回去给用户。
    /// </summary>
    internal static ParsedBook Rejected(string error) =>
        new(string.Empty, null, null, new ChapterTable(string.Empty, null, []), string.Empty, error);
}
