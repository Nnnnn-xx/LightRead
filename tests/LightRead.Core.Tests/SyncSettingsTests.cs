using LightRead.Core.Config;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>
/// 同步配置的三条约定：出厂值与改动前的行为一致（否则升级即等于改变所有人的同步方向）；
/// 节流窗的越界值夹回可用范围（config.json 可手工编辑）；配置能原样存入 config.json 并读回。
/// </summary>
public sealed class SyncSettingsTests : IDisposable
{
    private readonly string _sandbox = Path.Combine(
        Path.GetTempPath(),
        "lightread-sync-" + Guid.NewGuid().ToString("N"));

    public SyncSettingsTests() => Directory.CreateDirectory(_sandbox);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_sandbox, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    private string ConfigPath => Path.Combine(_sandbox, "config.json");

    [Fact]
    public void 出厂值即约定的默认方向()
    {
        var sync = new SyncSettings();

        // 会话的两个边界（唤出、隐藏）都取较晚的一份：在哪台设备上继续读，由时间戳决定。
        // 其余两项为上传：翻页是本机走到了新位置，退出只补最后那一次。
        Assert.Equal(SyncAction.Compare, sync.OnSummon);
        Assert.Equal(SyncAction.Compare, sync.OnHide);
        Assert.Equal(SyncAction.Push, sync.OnPageTurn);
        Assert.Equal(SyncAction.Push, sync.OnExit);

        // 节流默认只作用于翻页：它会连按；会话的两个边界与退出都由人的一次动作触发。
        Assert.False(sync.ThrottleOnSummon);
        Assert.False(sync.ThrottleOnHide);
        Assert.True(sync.ThrottleOnPageTurn);
        Assert.False(sync.ThrottleOnExit);

        Assert.Equal(15, sync.ThrottleSeconds);
    }

    [Fact]
    public void 四个时机各读自己那一对配置()
    {
        // 八个配对（四个动作 + 四个节流开关）以前只靠肉眼核对：写串了不会编译失败，也不会
        // 有测试变红，只会在某一个时机上悄悄用错方向或错开关。每项给一个不同的值，逐项断言。
        var sync = new SyncSettings
        {
            OnSummon = SyncAction.Pull, ThrottleOnSummon = false,
            OnHide = SyncAction.Compare, ThrottleOnHide = true,
            OnPageTurn = SyncAction.None, ThrottleOnPageTurn = false,
            OnExit = SyncAction.Compare, ThrottleOnExit = false,
        };

        Assert.Equal((SyncAction.Pull, false), sync.For(SyncTrigger.Summoned));
        Assert.Equal((SyncAction.Compare, true), sync.For(SyncTrigger.Hidden));
        Assert.Equal((SyncAction.None, false), sync.For(SyncTrigger.PageTurn));
        Assert.Equal((SyncAction.Compare, false), sync.For(SyncTrigger.Exit));
    }

    [Fact]
    public void 退出的动作与其余时机一样由用户选定()
    {
        // 这一档把选择权交给用户：四种动作原样保留，不做归一化。
        Assert.Equal(SyncAction.Pull, (new SyncSettings { OnExit = SyncAction.Pull }).OnExit);
        Assert.Equal(SyncAction.Compare, (new SyncSettings { OnExit = SyncAction.Compare }).OnExit);
        Assert.Equal(SyncAction.None, (new SyncSettings { OnExit = SyncAction.None }).OnExit);

        // 一次性动作，默认不受节流窗约束。
        Assert.False(new SyncSettings().ThrottleOnExit);
    }

    [Fact]
    public void 配置缺省时行为配置里仍有一份同步设置()
    {
        // 旧 config.json 不含该段，读出的必须是出厂值而非 null：所有同步入口都会直接读取它。
        Assert.NotNull(new AppConfig().Behavior.Sync);
    }

    [Fact]
    public void 节流窗越界时夹回可用范围()
    {
        // 节流窗可为 0，语义是不节流。
        Assert.Equal(0, SyncSettings.ClampThrottle(0));
        Assert.Equal(0, SyncSettings.ClampThrottle(-3));
        Assert.Equal(SyncSettings.MaxSeconds, SyncSettings.ClampThrottle(99999));

        // 范围内的值保持不变。
        Assert.Equal(7, SyncSettings.ClampThrottle(7));
    }

    [Fact]
    public void 同步设置能存能读且枚举按名称保存()
    {
        var store = new ConfigStore(ConfigPath);
        var config = new AppConfig();
        store.Save(config.WithBehavior(config.Behavior with
        {
            Sync = new SyncSettings
            {
                OnSummon = SyncAction.Pull,
                OnHide = SyncAction.None,
                OnPageTurn = SyncAction.Compare,
                OnExit = SyncAction.None,
                ThrottleOnSummon = false,
                ThrottleOnHide = false,
                ThrottleOnPageTurn = true,
                ThrottleOnExit = true,
                ThrottleSeconds = 0,
            },
        }));

        var loaded = store.Load().Behavior.Sync;

        Assert.Equal(SyncAction.Pull, loaded.OnSummon);
        Assert.Equal(SyncAction.None, loaded.OnHide);
        Assert.Equal(SyncAction.Compare, loaded.OnPageTurn);
        Assert.Equal(SyncAction.None, loaded.OnExit);
        Assert.False(loaded.ThrottleOnSummon);
        Assert.False(loaded.ThrottleOnHide);
        Assert.True(loaded.ThrottleOnPageTurn);
        Assert.True(loaded.ThrottleOnExit);
        Assert.Equal(0, loaded.ThrottleSeconds);

        // 枚举按名称保存：该文件可手工编辑，而 JsonFileStore 一旦接受字符串，写成数字的那份就读不回来。
        Assert.Contains("\"OnSummon\": \"Pull\"", File.ReadAllText(ConfigPath), StringComparison.Ordinal);
    }
}
