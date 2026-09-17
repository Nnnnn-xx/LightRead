namespace LightRead.Core.Rules;

/// <summary>
/// 一条 txt 目录规则：怎么把一本没有目录的 txt 切成章节。
///
/// 字段与参考实现的同名实体一一对应，只少了那个 JavaScript 钩子（`replacement`）——
/// 内置规则里它全是空串，移植它没有收益。
/// </summary>
public sealed record TxtTocRule(
    long Id,
    string Name,
    string Rule,
    string? Example,
    int SerialNumber,
    bool Enable)
{
    /// <summary>这条规则有没有正则。出厂那条兜底占位是空的，它永远不参与挑选与切分。</summary>
    public bool HasPattern => Rule.Length > 0;

    /// <summary>
    /// 匹配一条规则的正则时给多久。参考实现没有超时，一条写得糟的正则（灾难性回溯）
    /// 会把导入或切分整个卡死；这里必须有上限，超时就当它一条也没匹配上。
    /// 挑选与切分用同一个值：两处对「这条规则能不能用」的判断不该有分歧。
    /// </summary>
    public static TimeSpan MatchTimeout { get; } = TimeSpan.FromSeconds(5);
}
