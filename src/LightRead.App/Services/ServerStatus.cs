namespace LightRead.App.Services;

/// <summary>服务端当前的可用状态。</summary>
public enum ServerState
{
    /// <summary>没填地址。这<b>不是错误</b>：本地书完全不依赖服务端。</summary>
    NotConfigured,

    /// <summary>正在测。只有过渡意义。</summary>
    Testing,

    /// <summary>上一次结论是通的：探活通过，或最近一次进度回传送达。</summary>
    Connected,

    /// <summary>上一次结论是不通（含超时）。</summary>
    Unreachable,
}

/// <summary>
/// 一次结论，同时也是徽章与面板共用的那份状态。
///
/// 结论有两个来源：一次探活，或一次真实请求的结果（进度回传送达即绿、够不着即红）。
/// 它是<b>快照</b>，不是实时状态：绿了只代表上一次结论是通的，不代表接下来取章节正文
/// 一定成功（书架接口通 ≠ 正文接口通，进度写得回去 ≠ 正文取得回来）。所以文案说的是
/// 「服务端」，不是「一切正常」。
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

    /// <summary>
    /// 阅读页页脚上显示的文字，短于 <see cref="Label"/>。
    /// 与徽章取自同一份快照，两处结论必然一致；未配置不表述为「已断开」（未填地址并非连不上）。
    /// </summary>
    public string FooterLabel => State switch
    {
        ServerState.NotConfigured => "web 未配置",
        ServerState.Testing => "web 检测中",
        ServerState.Connected => "web 已连接",
        _ => "web 已断开",
    };
}
