namespace LightRead.App.Services;

/// <summary>服务端当前的可用状态。</summary>
public enum ServerState
{
    /// <summary>没填地址。这<b>不是错误</b>：本地书完全不依赖服务端。</summary>
    NotConfigured,

    /// <summary>正在测。只有过渡意义。</summary>
    Testing,

    /// <summary>上一次探测通了。</summary>
    Connected,

    /// <summary>上一次探测不通（含超时）。</summary>
    Unreachable,
}

/// <summary>
/// 一次探测的结论，同时也是徽章与面板共用的那份状态。
///
/// 它是<b>快照</b>，不是实时状态：绿了只代表上一次探测成功，不代表接下来取章节正文
/// 一定成功（书架接口通 ≠ 正文接口通）。所以文案说的是「服务端」，不是「一切正常」。
/// </summary>
public sealed record ServerStatus(ServerState State, string Detail)
{
    public static readonly ServerStatus NotConfigured = new(
        ServerState.NotConfigured,
        "尚未配置服务端地址。本地书不受影响，可正常阅读。");

    public static readonly ServerStatus Testing = new(
        ServerState.Testing,
        "正在检测连接……");

    /// <summary>徽章上的短标签。四种状态各一句，避免各处自己拼。</summary>
    public string Label => State switch
    {
        ServerState.NotConfigured => "服务端：未配置",
        ServerState.Testing => "服务端：检测中",
        ServerState.Connected => "服务端：已连接",
        _ => "服务端：连接失败",
    };
}
