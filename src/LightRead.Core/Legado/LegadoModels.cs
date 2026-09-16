namespace LightRead.Core.Legado;

/// <summary>服务端书架项里我们真正用得到的部分。</summary>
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
    int TotalChapterNum)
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
