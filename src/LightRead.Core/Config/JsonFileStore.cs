using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LightRead.Core.Config;

/// <summary>
/// 一个 JSON 文件的读写。config.json 与 progress.json 都走这里，于是两条路上各只有一份实现。
///
/// 写是<b>原子</b>的：先写同目录的 .tmp，把数据刷到盘上，再整体替换目标文件。
/// 以前直接 File.WriteAllText 是先截断再写——写到一半断电、或者进程被杀，磁盘上就只剩半截 JSON，
/// 而读到半截 JSON 的代价是「整份退回默认值」。原子写把「半截文件」这个状态从磁盘上消掉。
///
/// 读坏文件不抛异常，返回 false：调用方退回默认值，让用户至少还进得去。
/// </summary>
public static class JsonFileStore
{
    /// <summary>
    /// 两个文件共用一套序列化选项。枚举按字符串存：默认只认数字，而这两个文件都是给人看的，
    /// 更要命的是文件里一旦出现字符串枚举，反序列化就抛异常，读的那一方会把整份数据退回默认值。
    /// </summary>
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters = { new JsonStringEnumConverter() },
    };

    public static bool TryLoad<T>(string filePath, out T? value)
    {
        value = default;

        try
        {
            var json = File.ReadAllText(filePath);
            value = JsonSerializer.Deserialize<T>(json, Options);
            return value is not null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static bool Save<T>(string filePath, T value, out string? error)
    {
        try
        {
            WriteAtomic(filePath, JsonSerializer.Serialize(value, Options));
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// 读不动的文件先留一份副本，再让调用方退回默认值。不留的话，程序下面任何一次落盘都会把这份
    /// （用户手改坏了、但可能只差一个逗号的）内容整体覆盖掉——而那份内容用户自己也没别的备份。
    /// 只尽力而为：副本写不出来不该影响启动。
    /// </summary>
    public static void PreserveCorrupt(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
            {
                File.Copy(filePath, filePath + ".corrupt", overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void WriteAtomic(string filePath, string content)
    {
        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // 临时文件必须与目标同目录：Move 的原子替换只在同一个卷上成立。
        var tempPath = filePath + ".tmp";

        try
        {
            using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var bytes = Encoding.UTF8.GetBytes(content);
                stream.Write(bytes, 0, bytes.Length);

                // 少了 Flush(true)，掉电时可能是「换名成功了但内容还在缓存里」——
                // 那比压根不做原子写更难查：文件完整、JSON 合法、内容却是空的。
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, filePath, overwrite: true);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
