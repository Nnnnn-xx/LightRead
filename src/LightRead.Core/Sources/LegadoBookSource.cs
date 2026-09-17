using LightRead.Core.Legado;

namespace LightRead.Core.Sources;

/// <summary>
/// web 书源：把书源端口接到 Legado HTTP 客户端上。
///
/// 它同时就是那个「能回传进度」的出口——HTTP 仍然只发生在 <see cref="ILegadoClient"/> 里，
/// 那句「全项目唯一允许发 HTTP 请求的地方」继续成立。
/// </summary>
public sealed class LegadoBookSource : IBookSource, IProgressSink
{
    private readonly ILegadoClient _client;

    public LegadoBookSource(ILegadoClient client)
    {
        _client = client;
    }

    /// <summary>能回传进度的正是它自己。</summary>
    public IProgressSink? ProgressSink => this;

    public Task<LegadoResult<IReadOnlyList<Book>>> GetBookshelfAsync(CancellationToken cancellationToken = default) =>
        _client.GetBookshelfAsync(cancellationToken);

    public Task<LegadoResult<IReadOnlyList<Chapter>>> GetChapterListAsync(
        string bookUrl,
        CancellationToken cancellationToken = default) =>
        _client.GetChapterListAsync(bookUrl, cancellationToken);

    public Task<LegadoResult<string>> GetBookContentAsync(
        string bookUrl,
        int chapterIndex,
        CancellationToken cancellationToken = default) =>
        _client.GetBookContentAsync(bookUrl, chapterIndex, cancellationToken);

    public Task<LegadoResult<byte[]>> GetCoverAsync(string coverUrl, CancellationToken cancellationToken = default) =>
        _client.GetCoverAsync(coverUrl, cancellationToken);

    public Task<LegadoResult<bool>> SaveProgressAsync(
        BookProgress progress,
        CancellationToken cancellationToken = default) =>
        _client.SaveProgressAsync(progress, cancellationToken);
}
