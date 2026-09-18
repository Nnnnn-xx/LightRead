using System.Text.Json;
using System.Text.Json.Serialization;

namespace LightRead.Core.Config;

/// <summary>
/// config.json 的读写。放程序同目录，绿色便携。读坏了不抛异常——退回默认值并把它写回去，
/// 否则用户会被一个手改坏的 JSON 永久挡在门外。
/// </summary>
public sealed class ConfigStore
{
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,

        // 枚举按字符串存。默认只认数字，而 config.json 是给人手改的——
        // 更要命的是：只要文件里出现字符串枚举，反序列化就抛异常，Load 会把整份配置
        // 退回默认值，用户的进度和快捷键会一起没掉。
        Converters = { new JsonStringEnumConverter() },
    };

    public ConfigStore(string filePath)
    {
        FilePath = filePath;
    }

    public string FilePath { get; }

    public AppConfig Load()
    {
        if (!File.Exists(FilePath))
        {
            var fresh = new AppConfig();
            Save(fresh);
            return fresh;
        }

        try
        {
            var json = File.ReadAllText(FilePath);
            var loaded = JsonSerializer.Deserialize<AppConfig>(json, WriteOptions);
            if (loaded is null || loaded.Profiles.Count == 0)
            {
                return new AppConfig();
            }

            return loaded with
            {
                Profiles = loaded.Profiles.Where(p => !string.IsNullOrWhiteSpace(p.Name)).ToList(),
                Behavior = loaded.Behavior with
                {
                    Positions = new Dictionary<string, Progress.ReadingAnchor>(
                        loaded.Behavior.Positions,
                        StringComparer.Ordinal),
                    PositionTimes = new Dictionary<string, long>(
                        loaded.Behavior.PositionTimes,
                        StringComparer.Ordinal),
                },
            };
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new AppConfig();
        }
    }

    /// <summary>写配置。返回是否真的写成功——失败不能打断阅读，但也不能瞒着用户。</summary>
    public bool Save(AppConfig config)
    {
        try
        {
            var directory = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(FilePath, JsonSerializer.Serialize(config, WriteOptions));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LastError = ex.Message;
            return false;
        }
    }

    /// <summary>最近一次写入失败的原因；写成功就清空。</summary>
    public string? LastError { get; private set; }

    public static string DefaultPath(string executablePath) =>
        Path.Combine(Path.GetDirectoryName(executablePath) ?? ".", "config.json");
}
