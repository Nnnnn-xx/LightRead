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

    Task<LegadoResult<bool>> SaveProgressAsync(
        BookProgress progress,
        CancellationToken cancellationToken = default);

    Task<LegadoResult<byte[]>> GetCoverAsync(string coverUrl, CancellationToken cancellationToken = default);
}
