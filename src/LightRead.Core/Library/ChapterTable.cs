namespace LightRead.Core.Library;

/// <summary>
/// 一本书切出来的章节表：每章的标题与它在正文里的起止，外加是哪条规则切出来的。
///
/// <b>正文不在这里面。</b>章节表是书架与目录唯一需要的派生数据，所以它能被缓存、能被
/// 落盘；而「读正文」那条路仍然每次都从原文件来。
/// </summary>
internal sealed record ChapterTable(
    string RuleName,
    long? RuleId,
    IReadOnlyList<LocalChapter> Chapters);
