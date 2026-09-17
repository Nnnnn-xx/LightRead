using LightRead.Core.Legado;

namespace LightRead.Core.Sources;

/// <summary>
/// 书源：书籍内容的来源。目前两种——web 书源（局域网里的 Legado 服务）与本地书。
/// 阅读会话、组装根与书架都只认这个接口，不认具体实现。
/// </summary>
public interface IBookSource
{
    Task<LegadoResult<IReadOnlyList<Book>>> GetBookshelfAsync(CancellationToken cancellationToken = default);

    Task<LegadoResult<IReadOnlyList<Chapter>>> GetChapterListAsync(
        string bookUrl,
        CancellationToken cancellationToken = default);

    /// <summary>注意：取正文用的是<b>书籍</b>地址加章序号，不是章节自己的地址。</summary>
    Task<LegadoResult<string>> GetBookContentAsync(
        string bookUrl,
        int chapterIndex,
        CancellationToken cancellationToken = default);

    Task<LegadoResult<byte[]>> GetCoverAsync(string coverUrl, CancellationToken cancellationToken = default);

    /// <summary>
    /// 回传进度的那条出口；本地书是 <c>null</c>。
    ///
    /// 「本地书不往网上传进度」因此<b>不是</b>靠一个条件判断挡住的：本地书源根本没有这个能力，
    /// 调用方拿到 null 就没东西可调。原先这里挂着一个「什么都不做的 SaveProgressAsync」——
    /// 那是个会撒谎的实现：接口说有这块能力，实现说我不做，而真正决定发不发的是调用方的一个 if。
    /// </summary>
    IProgressSink? ProgressSink { get; }
}
