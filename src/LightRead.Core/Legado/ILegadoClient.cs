namespace LightRead.Core.Legado;

/// <summary>
/// 对 Legado Web 服务的唯一出入口。这是全项目唯一允许发 HTTP 请求的地方。
/// </summary>
public interface ILegadoClient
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
