namespace LightRead.Core.Config;

/// <summary>
/// config.json 的读写。放程序同目录，绿色便携。读坏了不抛异常——退回默认值，否则用户会被一个
/// 手改坏的 JSON 永久挡在门外。
///
/// 这里<b>只装设置</b>：阅读记录（positions / positionTimes / lastBookUrl）搬去了 progress.json，
/// 见 <see cref="LightRead.Core.Progress.ReadingProgress"/>。理由是那两份数据的性子正相反——
/// 这份是给人手改、改一次管很久的，那份是机器写的、翻一页就要整体重写一次。混在一个文件里，
/// 用户手动改完设置后翻一页就会被覆盖，而文件里任何一处 JSON 坏了又会把设置和进度一起赔掉。
/// </summary>
public sealed class ConfigStore
{
    public ConfigStore(string filePath)
    {
        FilePath = filePath;
    }

    public string FilePath { get; }

    /// <summary>最近一次写入失败的原因；写成功就清空。</summary>
    public string? LastError { get; private set; }

    public AppConfig Load()
    {
        if (!File.Exists(FilePath))
        {
            var fresh = new AppConfig();
            Save(fresh);
            return fresh;
        }

        if (!JsonFileStore.TryLoad(FilePath, out AppConfig? loaded) || loaded is null)
        {
            // 退回默认值之前先把这份读不动的内容留个副本：程序下面任何一次落盘（改设置、退出时记窗口）
            // 都会把它整体覆盖掉，而那份内容用户自己也没有别的备份。
            JsonFileStore.PreserveCorrupt(FilePath);
            return new AppConfig();
        }

        if (loaded.Profiles.Count == 0)
        {
            return new AppConfig();
        }

        return loaded with
        {
            Profiles = loaded.Profiles.Where(p => !string.IsNullOrWhiteSpace(p.Name)).ToList(),
        };
    }

    /// <summary>写配置。返回是否真的写成功——失败不能打断阅读，但也不能瞒着用户。</summary>
    public bool Save(AppConfig config)
    {
        var saved = JsonFileStore.Save(FilePath, config, out var error);
        LastError = saved ? null : error;
        return saved;
    }

    public static string DefaultPath(string executablePath) =>
        Path.Combine(Path.GetDirectoryName(executablePath) ?? ".", "config.json");
}
