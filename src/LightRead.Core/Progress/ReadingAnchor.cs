namespace LightRead.Core.Progress;

/// <summary>
/// 阅读锚点：章节序号 + 章内字符偏移。偏移量以服务端返回的<b>原始</b>正文为基准，
/// 这样清洗规则变化不会让已存的位置失效，也能和服务端的 durChapterPos 直接比较。
/// 页码永远是从排版结果算出来的展示值，不在这里出现。
/// </summary>
public readonly record struct ReadingAnchor(int ChapterIndex, int ChapterPos)
{
    public static readonly ReadingAnchor Start = new(0, 0);
}
