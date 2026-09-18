using LightRead.Core.Legado;

namespace LightRead.Core.Tests;

/// <summary>
/// 地址校验是"配置错误不再伪装成未配置"的唯一防线，所以逐条钉住。
/// </summary>
public class ServerAddressTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void 空地址是合法的表示只用本地书(string? text)
    {
        Assert.True(ServerAddress.TryNormalize(text, out var normalized, out var error));
        Assert.Equal(string.Empty, normalized);
        Assert.Equal(string.Empty, error);
    }

    [Theory]
    [InlineData("http://192.168.1.10:1122")]
    [InlineData("https://reader.example.com")]
    [InlineData("http://localhost:1122/")]
    public void 完整地址能通过并去掉首尾空格(string text)
    {
        Assert.True(ServerAddress.TryNormalize($"  {text}  ", out var normalized, out var error));
        Assert.Equal(text, normalized);
        Assert.Equal(string.Empty, error);
    }

    [Fact]
    public void 半截地址被拒绝()
    {
        // 这台机器上真实存在过的值。以前它能被存进去，然后 BaseAddress 静默保持 null，
        // 于是客户端表现得像「没配置」——用户看到的和实际发生的完全是两件事。
        Assert.False(ServerAddress.TryNormalize("htt", out _, out var error));
        Assert.NotEqual(string.Empty, error);
    }

    [Theory]
    [InlineData("192.168.1.10:1122")] // 少了协议头，连 URI 都算不上
    [InlineData("ftp://192.168.1.10")] // 协议不对
    [InlineData("file:///c:/books")] // 更不对
    [InlineData("http://")] // 没有主机名
    public void 不合法的写法被拒绝(string text)
    {
        Assert.False(ServerAddress.TryNormalize(text, out _, out var error));
        Assert.NotEqual(string.Empty, error);
    }

    [Fact]
    public void 只写主机名与端口时提示缺协议头()
    {
        // "localhost:1122" 会被解析成 scheme=localhost，所以它必须由协议检查拦下，
        // 而不是靠 URI 解析失败——错误信息也要指得出方向。
        Assert.False(ServerAddress.TryNormalize("localhost:1122", out _, out var error));
        Assert.Contains("http", error);
    }
}
