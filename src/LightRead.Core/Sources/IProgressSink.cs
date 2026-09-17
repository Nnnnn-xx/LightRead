using LightRead.Core.Legado;

namespace LightRead.Core.Sources;

/// <summary>
/// 把阅读进度回传到服务端的能力。只有 web 书源有——本地书没有服务端可回传，
/// 它的进度只落在本机配置里。
/// </summary>
public interface IProgressSink
{
    Task<LegadoResult<bool>> SaveProgressAsync(
        BookProgress progress,
        CancellationToken cancellationToken = default);
}
