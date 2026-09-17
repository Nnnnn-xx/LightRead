namespace LightRead.Core.Library;

/// <summary>
/// 本地书里的一节。
///
/// <see cref="Start"/> 与 <see cref="End"/> 是<b>全文的字符下标</b>，左闭右开。
/// 偏移必须留着：换目录规则之后要靠它把阅读位置换算成全书绝对偏移，再在新目录里反查。
/// </summary>
public sealed record LocalChapter(int Index, string Title, int Start, int End);
