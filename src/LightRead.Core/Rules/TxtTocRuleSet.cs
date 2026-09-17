using System.Text.Json;

namespace LightRead.Core.Rules;

/// <summary>
/// 出厂的内置目录规则，抄自参考实现的 assets/defaultData/txtTocRule.json。
///
/// 作为嵌入资源随程序集走：它是数据不是代码，留成 JSON 才好跟上游逐条对照。
/// </summary>
public static class TxtTocRuleSet
{
    private const string ResourceName = "LightRead.Core.Rules.TxtTocRules.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private static readonly Lazy<IReadOnlyList<TxtTocRule>> LazyRules = new(Load);

    /// <summary>按 serialNumber 升序——挑选顺序就是它。</summary>
    public static IReadOnlyList<TxtTocRule> BuiltInRules => LazyRules.Value;

    /// <summary>
    /// 把用户的启停覆盖套上去之后的规则表。出厂状态来自资产文件，用户改过的那些以覆盖为准。
    ///
    /// 只改启用状态——名称、正则、顺序一律不动。本版不提供新增规则、编辑正则、拖拽排序。
    /// </summary>
    public static IReadOnlyList<TxtTocRule> Resolve(IReadOnlyDictionary<long, bool>? enableOverrides)
    {
        if (enableOverrides is null || enableOverrides.Count == 0)
        {
            return BuiltInRules;
        }

        return BuiltInRules
            .Select(rule => enableOverrides.TryGetValue(rule.Id, out var enabled)
                ? rule with { Enable = enabled }
                : rule)
            .ToList();
    }

    private static IReadOnlyList<TxtTocRule> Load()
    {
        using var stream = typeof(TxtTocRuleSet).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"内置目录规则没有嵌进程序集：{ResourceName}");

        var rules = JsonSerializer.Deserialize<List<TxtTocRule>>(stream, JsonOptions)
            ?? throw new InvalidOperationException($"内置目录规则解不出来：{ResourceName}");

        return rules.OrderBy(r => r.SerialNumber).ToList();
    }
}
