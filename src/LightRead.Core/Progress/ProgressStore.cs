using LightRead.Core.Config;

namespace LightRead.Core.Progress;

/// <summary>
/// progress.json 的读写。与 config.json 同样的规矩：放程序同目录，绿色便携；读坏了不抛异常，
/// 退回空记录并留一份 .corrupt 副本（见 <see cref="JsonFileStore.PreserveCorrupt"/>）。
///
/// 与 <see cref="ConfigStore"/> 有一处<b>故意</b>不同：文件不存在时不顺手建一个空的。
/// 还没读过书的人不该在目录里凭空看到一个空文件；配置那边建，是因为一份默认配置本身就是可用的东西。
/// </summary>
public sealed class ProgressStore
{
    public ProgressStore(string filePath)
    {
        FilePath = filePath;
    }

    public string FilePath { get; }

    /// <summary>最近一次写入失败的原因；写成功就清空。</summary>
    public string? LastError { get; private set; }

    public ReadingProgress Load()
    {
        if (!File.Exists(FilePath))
        {
            return new ReadingProgress();
        }

        if (!JsonFileStore.TryLoad(FilePath, out ReadingProgress? loaded) || loaded is null)
        {
            JsonFileStore.PreserveCorrupt(FilePath);
            return new ReadingProgress();
        }

        // 键的比较器显式定成 Ordinal：书籍地址是 base64 + 一段 JSON，交给区域相关的比较会出错。
        // （"Positions": null 这种手改也能读出 null，所以这里不能只信类型标注。）
        return loaded with
        {
            Positions = new Dictionary<string, ReadingAnchor>(
                loaded.Positions ?? new Dictionary<string, ReadingAnchor>(StringComparer.Ordinal),
                StringComparer.Ordinal),
            PositionTimes = new Dictionary<string, long>(
                loaded.PositionTimes ?? new Dictionary<string, long>(StringComparer.Ordinal),
                StringComparer.Ordinal),
        };
    }

    public bool Save(ReadingProgress progress)
    {
        var saved = JsonFileStore.Save(FilePath, progress, out var error);
        LastError = saved ? null : error;
        return saved;
    }

    public static string DefaultPath(string executablePath) =>
        Path.Combine(Path.GetDirectoryName(executablePath) ?? ".", "progress.json");
}
