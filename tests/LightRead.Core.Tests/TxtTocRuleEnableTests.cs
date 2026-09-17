using LightRead.Core.Rules;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>
/// 接缝外的纯函数：把用户对内置规则的启停覆盖套到出厂规则上。
/// 只动启用状态——名称、正则、顺序都不该被碰到。
/// </summary>
public class TxtTocRuleEnableTests
{
    [Fact]
    public void 没有覆盖时就是出厂那一份()
    {
        var resolved = TxtTocRuleSet.Resolve(null);

        Assert.Same(TxtTocRuleSet.BuiltInRules, resolved);
        Assert.Equal(12, resolved.Count(r => r.Enable));
    }

    [Fact]
    public void 空覆盖也走出厂那一份()
    {
        Assert.Same(TxtTocRuleSet.BuiltInRules, TxtTocRuleSet.Resolve(new Dictionary<long, bool>()));
    }

    [Fact]
    public void 停用一条之后它不再启用而其余不动()
    {
        var resolved = TxtTocRuleSet.Resolve(new Dictionary<long, bool> { [-1] = false });

        Assert.Equal(11, resolved.Count(r => r.Enable));
        Assert.False(resolved.First(r => r.Id == -1).Enable);
        Assert.True(resolved.First(r => r.Id == -2).Enable);
    }

    [Fact]
    public void 启用一条出厂停用的规则()
    {
        var resolved = TxtTocRuleSet.Resolve(new Dictionary<long, bool> { [-5] = true });

        Assert.Equal(13, resolved.Count(r => r.Enable));
        Assert.True(resolved.First(r => r.Id == -5).Enable);
    }

    [Fact]
    public void 出厂停用的兜底占位不会自己变成启用()
    {
        var resolved = TxtTocRuleSet.Resolve(new Dictionary<long, bool> { [-2] = false });

        Assert.False(resolved.First(r => r.Id == -100).Enable);
        Assert.Equal(11, resolved.Count(r => r.Enable));
    }

    [Fact]
    public void 覆盖不改变名称正则与顺序()
    {
        var resolved = TxtTocRuleSet.Resolve(new Dictionary<long, bool> { [-1] = false });

        Assert.Equal(TxtTocRuleSet.BuiltInRules.Count, resolved.Count);
        for (var i = 0; i < resolved.Count; i++)
        {
            Assert.Equal(TxtTocRuleSet.BuiltInRules[i].Id, resolved[i].Id);
            Assert.Equal(TxtTocRuleSet.BuiltInRules[i].Name, resolved[i].Name);
            Assert.Equal(TxtTocRuleSet.BuiltInRules[i].Rule, resolved[i].Rule);
            Assert.Equal(TxtTocRuleSet.BuiltInRules[i].SerialNumber, resolved[i].SerialNumber);
            Assert.Equal(TxtTocRuleSet.BuiltInRules[i].Example, resolved[i].Example);
        }
    }

    [Fact]
    public void 覆盖出厂状态之外的空号不凭空造出规则()
    {
        var resolved = TxtTocRuleSet.Resolve(new Dictionary<long, bool> { [12345] = true });

        Assert.Equal(TxtTocRuleSet.BuiltInRules.Count, resolved.Count);
        Assert.DoesNotContain(resolved, r => r.Id == 12345);
    }
}
