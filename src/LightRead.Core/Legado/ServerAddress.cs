namespace LightRead.Core.Legado;

/// <summary>
/// 手填的 web 服务端地址该长什么样。
///
/// 这件事属于 Legado 客户端的地盘，因为地址最终是喂给 <c>HttpClient.BaseAddress</c> 的：
/// 界面层不该自己再判一遍，两处各判一次早晚会不一致。
///
/// 为什么必须有这一步：<c>BuildHttpClient</c> 用的是 <c>Uri.TryCreate(..., UriKind.Absolute)</c>，
/// 不合法时它只是**静默地不给** BaseAddress。于是"htt"这种半截地址会让客户端
/// 表现得像「没配地址」，而不是像「配错了」——用户看到的是"尚未配置"，可他明明填过。
/// 与其让它在运行期伪装成另一种状态，不如在保存那一刻就说清楚。
/// </summary>
public static class ServerAddress
{
    /// <summary>
    /// 校验并规范化一个手填的服务端地址。
    /// 空串是**合法**的：它的语义是「只用本地书，不走服务端」，不是错误。
    /// </summary>
    /// <param name="normalized">去掉首尾空格之后的地址；空串表示不配置服务端。</param>
    /// <param name="error">不能保存时的原因，可以直接显示给用户。</param>
    /// <returns>true 表示这个值可以保存。</returns>
    public static bool TryNormalize(string? text, out string normalized, out string error)
    {
        normalized = (text ?? string.Empty).Trim();
        error = string.Empty;

        if (normalized.Length == 0)
        {
            return true;
        }

        if (!Uri.TryCreate(normalized, UriKind.Absolute, out var uri))
        {
            // "htt"、"192.168.1.10:1122" 都落在这里：它们不是合法的绝对 URI。
            error = "地址格式不完整，正确示例：http://192.168.1.10:1122";
            return false;
        }

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            // "localhost:1122" 会以 localhost 为 scheme 解析成功，也在这里被拦下——
            // 这正是我们想要的那句提醒：少了协议头。
            error = $"仅支持 http 与 https 协议，当前为 {uri.Scheme}";
            return false;
        }

        if (string.IsNullOrEmpty(uri.Host))
        {
            error = "地址中缺少主机名";
            return false;
        }

        return true;
    }
}
