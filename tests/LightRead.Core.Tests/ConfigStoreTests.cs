using LightRead.Core.Config;
using LightRead.Core.Progress;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>
/// 配置侧的规矩，两条：写是原子的（不留半截文件），以及——<b>config.json 里不装阅读记录</b>。
/// 第二条是这次拆分的全部要点：只要阅读记录还在那个文件里，程序每翻一页就会把用户手写的设置整体重写一遍。
/// </summary>
public sealed class ConfigStoreTests : IDisposable
{
    private readonly string _sandbox = Path.Combine(
        Path.GetTempPath(),
        "lightread-config-" + Guid.NewGuid().ToString("N"));

    public ConfigStoreTests() => Directory.CreateDirectory(_sandbox);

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
    public void 配置不存在时建一份默认的()
    {
        var loaded = new ConfigStore(ConfigPath).Load();

        Assert.True(File.Exists(ConfigPath));
        Assert.Single(loaded.Profiles);
    }

    [Fact]
    public void 保存后的config里不再有阅读记录()
    {
        var store = new ConfigStore(ConfigPath);

        Assert.True(store.Save(new AppConfig()));

        var json = File.ReadAllText(ConfigPath);
        Assert.DoesNotContain("Positions", json, StringComparison.Ordinal);
        Assert.DoesNotContain("PositionTimes", json, StringComparison.Ordinal);
        Assert.DoesNotContain("LastBookUrl", json, StringComparison.Ordinal);
    }

    [Fact]
    public void 写完不留临时文件()
    {
        var store = new ConfigStore(ConfigPath);

        store.Save(new AppConfig());
        store.Save(new AppConfig());

        Assert.False(File.Exists(ConfigPath + ".tmp"));
    }

    [Fact]
    public void 读不动的配置退回默认值但原文件留着副本()
    {
        // 退回默认值是早就定下的取舍（否则用户会被一个手改坏的 JSON 永久挡在门外），
        // 但副本是新的：不留的话，下面任何一次落盘都会把这份只差一个逗号的内容整体盖掉。
        File.WriteAllText(ConfigPath, "{ 手改坏了 ");

        var loaded = new ConfigStore(ConfigPath).Load();

        Assert.Equal(string.Empty, loaded.Behavior.ServerAddress);
        Assert.Equal("{ 手改坏了 ", File.ReadAllText(ConfigPath + ".corrupt"));
    }

    [Fact]
    public void 阅读记录与配置是两个文件互不影响()
    {
        var config = new ConfigStore(ConfigPath);
        var progress = new ProgressStore(ProgressStore.DefaultPath(Path.Combine(_sandbox, "LightRead.exe")));

        config.Save(new AppConfig());
        progress.Save(new ReadingProgress
        {
            Positions = new Dictionary<string, ReadingAnchor> { ["book://1"] = new(9, 9) },
        });

        Assert.True(File.Exists(ConfigPath));
        Assert.True(File.Exists(Path.Combine(_sandbox, "progress.json")));

        // 改设置不该动阅读记录，反之亦然。
        config.Save(new AppConfig { CurrentProfileName = "另一套" });
        Assert.Equal(new ReadingAnchor(9, 9), progress.Load().Positions["book://1"]);
    }
}
