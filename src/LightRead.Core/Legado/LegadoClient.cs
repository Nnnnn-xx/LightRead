using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LightRead.Core.Legado;

/// <summary>
/// 把那台服务所有反直觉的行为封在这里：
/// 判断成功只看返回体里的成功标志（未知路径同样返回 200，正文是回显的路径）；
/// 地址参数一律百分号编码；失败退避重试；只走白名单。
/// </summary>
public sealed partial class LegadoClient : ILegadoClient
{
    private const string BookshelfPath = "/getBookshelf";
    private const string ChapterListPath = "/getChapterList";
    private const string BookContentPath = "/getBookContent";
    private const string SaveProgressPath = "/saveBookProgress";
    private const string CoverPath = "/cover";

    public const string MissingAddress = "尚未配置服务端地址，可在页面头的「服务端」中设置";

    /// <summary>
    /// 这条失败是不是「够不着服务端」。给状态徽章用：够不着才该变红。
    ///
    /// 刻意排除两类。一是<b>服务端有回应</b>的失败（"不支持该接口"、"无法解析的内容"、
    /// 业务错误）——它是连着的，只是说的话不对；二是<b>"连接已被重置"</b>——那是我们自己
    /// 换了地址、释放了旧客户端，属于主动行为，报成故障会把"改地址"画成"服务器挂了"。
    ///
    /// 判定放在这个文件里，是因为这些字符串就出生在这里：判断跟着字符串走，
    /// 界面层就不必再抄一份前缀表，也就不会在下次改文案时悄悄失配。
    /// </summary>
    public static bool IsConnectivityFailure(string? message) =>
        !string.IsNullOrEmpty(message) &&
        (message == MissingAddress ||
         message.StartsWith("无法连接到服务端", StringComparison.Ordinal) ||
         message.StartsWith("服务端未在", StringComparison.Ordinal));

    /// <summary>
    /// 永不可调用的端点。前者单次返回 5.3 MB、实测把服务打挂过；后者会删表重写章节表。
    /// 拦在唯一的发送口上，而不是靠"没人写这个调用"。
    /// </summary>
    private static readonly HashSet<string> BannedPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "/getBookSources",
        "/refreshToc",
    };

    private readonly HttpClient _http;
    private readonly LegadoClientOptions _options;
    private readonly IDelayScheduler _delays;

    // 官方前端发的是原样 UTF-8，不是 \uXXXX 转义，跟着它对省一半字节。
    private static readonly JsonSerializerOptions ProgressJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public LegadoClient(
        HttpClient http,
        LegadoClientOptions? options = null,
        IDelayScheduler? delays = null)
    {
        _http = http;
        _options = options ?? new LegadoClientOptions();
        _delays = delays ?? new SystemDelayScheduler();
    }

    public Task<LegadoResult<IReadOnlyList<Book>>> GetBookshelfAsync(CancellationToken cancellationToken = default) =>
        GetAsync(
            BookshelfPath,
            string.Empty,
            data => (IReadOnlyList<Book>)ReadArray(data, ReadBook).ToList(),
            cancellationToken);

    public Task<LegadoResult<IReadOnlyList<Chapter>>> GetChapterListAsync(
        string bookUrl,
        CancellationToken cancellationToken = default) =>
        GetAsync(
            ChapterListPath,
            "url=" + Uri.EscapeDataString(bookUrl),
            data => (IReadOnlyList<Chapter>)ReadArray(data, ReadChapter).ToList(),
            cancellationToken);

    public Task<LegadoResult<string>> GetBookContentAsync(
        string bookUrl,
        int chapterIndex,
        CancellationToken cancellationToken = default) =>
        GetAsync(
            BookContentPath,
            $"url={Uri.EscapeDataString(bookUrl)}&index={chapterIndex.ToString(CultureInfo.InvariantCulture)}",
            data => data.ValueKind == JsonValueKind.String ? data.GetString() ?? string.Empty : string.Empty,
            cancellationToken);

    public async Task<LegadoResult<bool>> SaveProgressAsync(
        BookProgress progress,
        CancellationToken cancellationToken = default)
    {
        // 写回只试一次：位置马上会再写，重试带来的收益不抵把请求翻四倍的代价。
        var payload = JsonSerializer.Serialize(new
        {
            name = progress.Name,
            author = progress.Author,
            durChapterIndex = progress.DurChapterIndex,
            durChapterPos = progress.DurChapterPos,
            durChapterTime = progress.DurChapterTime,
            durChapterTitle = progress.DurChapterTitle,
        }, ProgressJsonOptions);
        // ConfigureAwait(false)：关机路径上的保险（AppHost.FlushProgressAndWait）会在界面线程上有界地等这次回传，
        // 这条链因此不能回到界面线程。
        var outcome = await SendAsync(
            SaveProgressPath,
            () => new HttpRequestMessage(HttpMethod.Post, SaveProgressPath)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            },
            cancellationToken).ConfigureAwait(false);

        return outcome.Ok ? LegadoResult<bool>.Ok(true) : LegadoResult<bool>.Fail(outcome.Message);
    }

    public async Task<LegadoResult<byte[]>> GetCoverAsync(
        string coverUrl,
        CancellationToken cancellationToken = default)
    {
        var query = "path=" + Uri.EscapeDataString(coverUrl);
        var url = CoverPath + "?" + query;

        for (var attempt = 0; ; attempt++)
        {
            var (ok, bytes, message, retryable) = await TryGetBytesAsync(url, CoverPath, cancellationToken).ConfigureAwait(false);
            if (ok)
            {
                return LegadoResult<byte[]>.Ok(bytes!);
            }

            // 同上：请求根本没可能发出去时不进退避。
            if (!retryable || attempt >= _options.RetryDelays.Count)
            {
                return LegadoResult<byte[]>.Fail(message);
            }

            await _delays.DelayAsync(_options.RetryDelays[attempt], cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<LegadoResult<T>> GetAsync<T>(
        string path,
        string query,
        Func<JsonElement, T> project,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            var outcome = await SendAsync(
                path,
                () => new HttpRequestMessage(HttpMethod.Get, query.Length == 0 ? path : path + "?" + query),
                cancellationToken).ConfigureAwait(false);

            if (outcome.Ok)
            {
                try
                {
                    return LegadoResult<T>.Ok(project(outcome.Data));
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
                {
                    return LegadoResult<T>.Fail($"服务端返回的内容无法解析：{ex.Message}");
                }
            }

            // 根本不出去的那几种失败不进退避：重试只是白白睡满 0.5+1.5+4 秒，
            // 结局与第一次完全一样。（没配地址时就是这样白等了 6 秒。）
            if (!outcome.Retryable || attempt >= _options.RetryDelays.Count)
            {
                return LegadoResult<T>.Fail(outcome.Message);
            }

            await _delays.DelayAsync(_options.RetryDelays[attempt], cancellationToken).ConfigureAwait(false);
        }
    }

    /// <returns>
    /// Retryable 为假表示「这次请求根本没可能发出去」：没配地址、端点被禁、客户端已释放。
    /// 这些状态重试一万次也不会变，所以不进 <see cref="LegadoClientOptions.RetryDelays"/> 的退避。
    /// 服务端有回应的失败（含 5xx 与 isSuccess=false）仍然算可重试。
    /// </returns>
    private async Task<(bool Ok, JsonElement Data, string Message, bool Retryable)> SendAsync(
        string path,
        Func<HttpRequestMessage> requestFactory,
        CancellationToken cancellationToken)
    {
        if (BannedPaths.Contains(path))
        {
            return (false, default, $"{path} 不在允许请求的接口列表中", false);
        }

        if (_http.BaseAddress is null)
        {
            return (false, default, MissingAddress, false);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.Timeout);

        try
        {
            using var request = requestFactory();
            using var response = await _http.SendAsync(request, timeout.Token).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);

            if (IsEchoOfMissingEndpoint(body, path))
            {
                return (false, default, "服务端不支持该接口", true);
            }

            if (!TryReadEnvelope(body, out var data, out var errorMessage))
            {
                var message = string.IsNullOrWhiteSpace(errorMessage)
                    ? $"服务端返回了无法解析的内容（HTTP {(int)response.StatusCode}）"
                    : errorMessage;

                // 服务端确实回了话，只是内容没法用：这可能是它刚启动/升级中，值得退避一次。
                return (false, default, message, true);
            }

            return (true, data, string.Empty, false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return (false, default, $"服务端未在 {_options.Timeout.TotalSeconds:0} 秒内响应", true);
        }
        catch (HttpRequestException ex)
        {
            return (false, default, $"无法连接到服务端：{ex.Message}", true);
        }
        catch (ObjectDisposedException)
        {
            // 改地址或程序退出时 _http 会被释放，这次请求就发不出去了。让它穿出这个方法，
            // 只会变成一个没人 await 的 Task 异常，一直挂到 GC 才在终结器线程上炸响
            // （crash.log 里那条就是这么来的）。当成一次普通失败收尾。
            return (false, default, "连接已中断，请重试", false);
        }
    }

    private async Task<(bool Ok, byte[]? Bytes, string Message, bool Retryable)> TryGetBytesAsync(
        string url,
        string path,
        CancellationToken cancellationToken)
    {
        if (BannedPaths.Contains(path))
        {
            return (false, null, $"{path} 不在允许请求的接口列表中", false);
        }

        if (_http.BaseAddress is null)
        {
            return (false, null, MissingAddress, false);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.Timeout);

        try
        {
            using var response = await _http.GetAsync(url, timeout.Token).ConfigureAwait(false);
            var bytes = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);

            if (IsEchoOfMissingEndpoint(Encoding.UTF8.GetString(bytes), path))
            {
                return (false, null, "服务端不支持该接口", true);
            }

            return (true, bytes, string.Empty, false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return (false, null, $"服务端未在 {_options.Timeout.TotalSeconds:0} 秒内响应", true);
        }
        catch (HttpRequestException ex)
        {
            return (false, null, $"无法连接到服务端：{ex.Message}", true);
        }
        catch (ObjectDisposedException)
        {
            // 同上：封面是刷新流程里最后跑的一段，最容易撞上被释放的 _http。
            return (false, null, "连接已中断，请重试", false);
        }
    }

    /// <summary>
    /// 这台服务没有 404：未匹配的路径返回 200，正文就是 "web" 加上那个路径。
    /// 这是判断"接口不存在"的唯一信号，不看状态码。
    /// </summary>
    private static bool IsEchoOfMissingEndpoint(string body, string path) =>
        body.Trim().Equals("web" + path, StringComparison.Ordinal);

    private static bool TryReadEnvelope(string body, out JsonElement data, out string errorMessage)
    {
        data = default;
        errorMessage = string.Empty;

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (root.TryGetProperty("errorMsg", out var message) && message.ValueKind == JsonValueKind.String)
            {
                errorMessage = message.GetString() ?? string.Empty;
            }

            if (root.TryGetProperty("data", out var payload))
            {
                data = payload.Clone();
            }

            return root.TryGetProperty("isSuccess", out var success) && success.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static IEnumerable<T> ReadArray<T>(JsonElement data, Func<JsonElement, int, T> project)
    {
        if (data.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        var position = 0;
        foreach (var element in data.EnumerateArray())
        {
            yield return project(element, position);
            position++;
        }
    }

    private static Book ReadBook(JsonElement element, int position) => new(
        Name: ReadString(element, "name"),
        Author: ReadString(element, "author"),
        BookUrl: ReadString(element, "bookUrl"),
        TocUrl: ReadString(element, "tocUrl"),
        CoverUrl: ReadString(element, "coverUrl"),
        LatestChapterTitle: ReadString(element, "latestChapterTitle"),
        DurChapterTitle: ReadString(element, "durChapterTitle"),
        DurChapterIndex: ReadInt(element, "durChapterIndex"),
        DurChapterPos: ReadInt(element, "durChapterPos"),
        TotalChapterNum: ReadInt(element, "totalChapterNum"),
        DurChapterTime: ReadLong(element, "durChapterTime"));

    private static Chapter ReadChapter(JsonElement element, int position) => new(
        Index: ReadInt(element, "index", position),
        Title: ReadString(element, "title"),
        Url: ReadString(element, "url"),
        WordCount: ParseWordCount(ReadString(element, "wordCount")));

    private static string ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString() ?? string.Empty
            : string.Empty;

    /// <summary>durChapterTime 是毫秒时间戳，int 装不下，所以单独一个读取口。</summary>
    private static long ReadLong(JsonElement element, string name, long fallback = 0) =>
        element.TryGetProperty(name, out var property) &&
        property.ValueKind == JsonValueKind.Number &&
        property.TryGetInt64(out var value)
            ? value
            : fallback;

    private static int ReadInt(JsonElement element, string name, int fallback = 0) =>
        element.TryGetProperty(name, out var property) &&
        property.ValueKind == JsonValueKind.Number &&
        property.TryGetInt32(out var value)
            ? value
            : fallback;

    /// <summary>服务端的字数是"2384字"、"1.2万字"这样的文字，解析不出来就算零。</summary>
    internal static int ParseWordCount(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return 0;
        }

        var match = WordCountPattern().Match(raw);
        if (!match.Success)
        {
            return 0;
        }

        var value = double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        if (match.Groups[2].Success)
        {
            value *= 10000;
        }

        return (int)value;
    }

    [GeneratedRegex(@"(\d+(?:\.\d+)?)\s*(万)?")]
    private static partial Regex WordCountPattern();
}
