using LightRead.Core.Progress;
using Xunit;

namespace LightRead.Core.Tests;

/// <summary>
/// 阅读记录单独一个文件之后的读写规矩。这一组测的都是「出错时不能把用户已有的东西赔进去」：
/// 写要原子（不留半截文件），读坏文件要退得回来。
/// </summary>
public sealed class ProgressStoreTests : IDisposable
{
    private const string Book = "book://1";

    private readonly string _sandbox = Path.Combine(
        Path.GetTempPath(),
        "lightread-progress-" + Guid.NewGuid().ToString("N"));

    public ProgressStoreTests() => Directory.CreateDirectory(_sandbox);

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

    private string ProgressPath => Path.Combine(_sandbox, "progress.json");

    [Fact]
    public void 存过再读回来位置时间与上次那本都在()
    {
        var store = new ProgressStore(ProgressPath);

        Assert.True(store.Save(new ReadingProgress
        {
            Positions = new Dictionary<string, ReadingAnchor> { [Book] = new(3, 120) },
            PositionTimes = new Dictionary<string, long> { [Book] = 42 },
            LastBookUrl = Book,
        }));

        var loaded = new ProgressStore(ProgressPath).Load();

        Assert.Equal(new ReadingAnchor(3, 120), loaded.Positions[Book]);
        Assert.Equal(42, loaded.PositionTimes[Book]);
        Assert.Equal(Book, loaded.LastBookUrl);
    }

    [Fact]
    public void 写完不留临时文件()
    {
        new ProgressStore(ProgressPath).Save(new ReadingProgress());

        Assert.True(File.Exists(ProgressPath));
        Assert.False(File.Exists(ProgressPath + ".tmp"));
    }

    [Fact]
    public void 还没读过书时既不建文件也读到空记录()
    {
        var loaded = new ProgressStore(ProgressPath).Load();

        Assert.Empty(loaded.Positions);
        Assert.Empty(loaded.PositionTimes);
        Assert.Null(loaded.LastBookUrl);

        // 配置那边文件不存在会顺手建一份默认的；阅读记录<b>不</b>——还没读过书的人不该在目录里
        // 凭空看到一个空文件。
        Assert.False(File.Exists(ProgressPath));
    }

    [Fact]
    public void 半截文件退回空记录并留下副本()
    {
        // 原子写之前，写到一半断电留下的就是这个形状；读它不能抛异常，也不能一声不响地删掉。
        File.WriteAllText(ProgressPath, """{"Positions":{"book://1":{"ChapterIndex":7,""");

        var loaded = new ProgressStore(ProgressPath).Load();

        Assert.Empty(loaded.Positions);
        Assert.True(File.Exists(ProgressPath + ".corrupt"));
    }

    [Fact]
    public void 字典被手改成null时不抛异常()
    {
        File.WriteAllText(ProgressPath, """{"Positions":null,"PositionTimes":null,"LastBookUrl":null}""");

        var loaded = new ProgressStore(ProgressPath).Load();

        Assert.Empty(loaded.Positions);
        Assert.Empty(loaded.PositionTimes);
    }
}
