using LightRead.Core.Legado;

namespace LightRead.Core.Reading;

/// <summary>
/// 一本书的章节表，外加全书进度的分母。服务端白送每章字数，所以进度按字数加权；
/// 某章没有字数就按已知章节的平均值补，整本都没字数才退化成按章节序号。
/// </summary>
public sealed class ChapterCatalog
{
    private readonly double[] _weights;
    private readonly double[] _cumulative;

    public ChapterCatalog(IReadOnlyList<Chapter> chapters)
    {
        Chapters = chapters;
        _weights = new double[chapters.Count];
        _cumulative = new double[chapters.Count + 1];

        var total = chapters.Sum(c => (double)c.WordCount);
        // 整本都没有字数字段时每章权重都是 1，等价于退化成按章节序号估算。
        var fallback = total > 0 ? total / Math.Max(1, chapters.Count(c => c.WordCount > 0)) : 1;

        for (var i = 0; i < chapters.Count; i++)
        {
            var weight = chapters[i].WordCount > 0 ? chapters[i].WordCount : fallback;
            _weights[i] = weight;
            _cumulative[i + 1] = _cumulative[i] + weight;
        }
    }

    public IReadOnlyList<Chapter> Chapters { get; }

    public int Count => Chapters.Count;

    public Chapter? At(int index) =>
        index >= 0 && index < Chapters.Count ? Chapters[index] : null;

    /// <summary>全书进度 0..1。</summary>
    public double BookProgressAt(int chapterIndex, double withinChapterFraction)
    {
        var total = _cumulative[^1];
        if (total <= 0)
        {
            return 0;
        }

        var index = Math.Clamp(chapterIndex, 0, Math.Max(0, Chapters.Count - 1));
        var within = Math.Clamp(withinChapterFraction, 0, 1);
        return Math.Clamp((_cumulative[index] + (_weights[index] * within)) / total, 0, 1);
    }
}
