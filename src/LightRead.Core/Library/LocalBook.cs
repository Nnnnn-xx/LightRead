namespace LightRead.Core.Library;

/// <summary>
/// 书库里的一本书。
///
/// <see cref="Key"/> 是合成的不透明标识，直接当书籍地址用——现有的进度字典和
/// 「上次阅读」字段本来就装的是不透明字符串（服务端自己也用 data:;base64,… 表示本机书），
/// 所以本地书不必另立一套存储。它由内容哈希得来，于是「同一个文件导入两次」
/// 自然落到同一本书上。
///
/// <see cref="Author"/> 只有 epub 有（来自它的元数据）；txt 里没地方放作者，留空。
/// <see cref="HasCover"/> 同理——书架据此决定要不要去取封面。
/// </summary>
internal sealed record LocalBook(
    string Key,
    string Title,
    string? Author,
    string FileName,
    string Extension,
    int ChapterCount,
    string LatestChapterTitle,
    bool HasCover = false);
