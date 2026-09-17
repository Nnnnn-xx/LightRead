namespace LightRead.Core.Sources;

/// <summary>一次导入里，单个文件的结果。</summary>
public enum ImportStatus
{
    Imported,
    Failed,

    /// <summary>书库里已经有同样的内容了。按内容哈希判，所以改了文件名也算。</summary>
    AlreadyPresent,

    /// <summary>格式本身就不支持——文件根本没被读过，这不是「出错」。</summary>
    Rejected,
}

/// <summary>
/// 一个文件的导入结果。<see cref="Message"/> 是给人看的失败原因——
/// 导入失败时界面要说得清是编码、格式还是权限问题，而不是笼统的「导入失败」。
/// <see cref="Note"/> 则是「成功了但不完全如愿」时的补充，例如没识别到章节。
/// </summary>
public sealed record ImportResult(
    string SourcePath,
    string Title,
    ImportStatus Status,
    string Message,
    string Note = "")
{
    public static ImportResult Imported(string sourcePath, string title, string note = "") =>
        new(sourcePath, title, ImportStatus.Imported, string.Empty, note);

    public static ImportResult Failed(string sourcePath, string message) =>
        new(sourcePath, Path.GetFileNameWithoutExtension(sourcePath), ImportStatus.Failed, message);

    public static ImportResult AlreadyPresent(string sourcePath, string title) =>
        new(sourcePath, title, ImportStatus.AlreadyPresent, "已存在，已跳过");

    public static ImportResult Rejected(string sourcePath, string message) =>
        new(sourcePath, Path.GetFileNameWithoutExtension(sourcePath), ImportStatus.Rejected, message);
}

/// <summary>一次导入的全部结果，按用户选中的文件逐个对应。</summary>
public sealed record ImportOutcome(IReadOnlyList<ImportResult> Results);
