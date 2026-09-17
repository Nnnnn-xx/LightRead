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
}
