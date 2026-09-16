namespace LightRead.Core.Legado;

/// <summary>
/// 一次请求的结果。失败是返回值而不是异常——调用方要能区分"服务没开"、"这个接口不存在"
/// 和"数据变了"，而不是被一个异常打断渲染。
/// </summary>
public sealed class LegadoResult<T>
{
    private LegadoResult(bool isSuccess, T? value, string errorMessage)
    {
        IsSuccess = isSuccess;
        Value = value;
        ErrorMessage = errorMessage;
    }

    public bool IsSuccess { get; }

    public T? Value { get; }

    public string ErrorMessage { get; }

    public static LegadoResult<T> Ok(T value) => new(true, value, string.Empty);

    public static LegadoResult<T> Fail(string errorMessage) => new(false, default, errorMessage);
}

/// <summary>把"等一会儿"抽出来，好让重试策略在不真的等待的情况下可断言。</summary>
public interface IDelayScheduler
{
    Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken);
}

public sealed class SystemDelayScheduler : IDelayScheduler
{
    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) =>
        Task.Delay(delay, cancellationToken);
}

public sealed record LegadoClientOptions
{
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>重试之间的退避。条数就是重试次数，所以默认是"重试三次"。</summary>
    public IReadOnlyList<TimeSpan> RetryDelays { get; init; } =
    [
        TimeSpan.FromSeconds(0.5),
        TimeSpan.FromSeconds(1.5),
        TimeSpan.FromSeconds(4),
    ];
}
