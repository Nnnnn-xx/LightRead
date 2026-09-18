namespace LightRead.Core.Legado;

/// <summary>服务端书架项里我们真正用得到的部分。</summary>
/// <param name="DurChapterTime">
/// 服务端记的「最近一次读这本书的时间」（Unix 毫秒）。服务端是客户端提交什么就存什么，
/// 所以它是「谁最后保存」的时刻，不是「谁读得更靠后」。0 表示服务端没有这份信息。
/// </param>
public sealed record Book(
    string Name,
    string Author,
    string BookUrl,
    string TocUrl,
    string CoverUrl,
    string LatestChapterTitle,
    string DurChapterTitle,
    int DurChapterIndex,
    int DurChapterPos,
    int TotalChapterNum,
    long DurChapterTime = 0)
{
}

public sealed record Chapter(int Index, string Title, string Url, int WordCount);

public sealed record BookProgress(
    string Name,
    string Author,
    int DurChapterIndex,
    int DurChapterPos,
    long DurChapterTime,
    string? DurChapterTitle);
