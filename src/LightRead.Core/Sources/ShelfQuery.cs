namespace LightRead.Core.Sources;

/// <summary>书架的来源过滤标签。</summary>
public enum ShelfFilter
{
    All,
    Web,
    Local,
}

/// <summary>
/// 书架该列出什么：先按来源标签筛，再在结果里按关键字搜。
///
/// 抽成纯函数是因为它是一条实打实的取舍规则（「搜索只作用于当前标签」「只有一类书源时
/// 不给标签」），留在界面里就只能靠手点验证。
/// </summary>
public static class ShelfQuery
{
    /// <summary>
    /// 两类书源都在，才值得给过滤标签——只有一类时那个标签没有任何可筛的东西，白占一行。
    /// </summary>
    public static bool HasBothKinds(IReadOnlyList<ShelfEntry> entries) =>
        entries.Any(e => e.Kind == BookSourceKind.Web) &&
        entries.Any(e => e.Kind == BookSourceKind.Local);

    /// <summary>先按标签筛，再按关键字搜。关键字匹配书名或作者，忽略大小写；两侧空白不算。</summary>
    public static IReadOnlyList<ShelfEntry> Apply(
        IReadOnlyList<ShelfEntry> entries,
        ShelfFilter filter,
        string keyword)
    {
        var scoped = filter switch
        {
            ShelfFilter.Web => entries.Where(e => e.Kind == BookSourceKind.Web),
            ShelfFilter.Local => entries.Where(e => e.Kind == BookSourceKind.Local),
            _ => entries.AsEnumerable(),
        };

        var trimmed = keyword.Trim();
        if (trimmed.Length == 0)
        {
            return scoped.ToList();
        }

        return scoped
            .Where(e =>
                e.Book.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                e.Book.Author.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }
}
