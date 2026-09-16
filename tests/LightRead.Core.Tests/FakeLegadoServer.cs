using System.Net;
using System.Net.Sockets;
using System.Text;

namespace LightRead.Core.Tests;

/// <summary>
/// 一个真的本地 HTTP 服务，复刻那台 Legado 服务实测到的每一种怪癖：
/// JSON 也带 text/html、未知路径返回 200 加回显路径、可以按序排队响应、可以让某个路径持续 500。
/// </summary>
internal sealed class FakeLegadoServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Task _loop;
    private readonly object _gate = new();
    private readonly List<string> _paths = [];
    private readonly List<string> _queries = [];
    private readonly List<string> _bodies = [];
    private readonly Dictionary<string, string> _fixedBodies = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> _binaryBodies = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _contentTypes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Queue<string>> _queuedBodies = new(StringComparer.Ordinal);
    private readonly HashSet<string> _failingPaths = new(StringComparer.Ordinal);

    public FakeLegadoServer()
    {
        var port = FreePort();
        BaseAddress = $"http://localhost:{port}/";
        _listener.Prefixes.Add(BaseAddress);
        _listener.Start();
        _loop = Task.Run(LoopAsync);
    }

    public string BaseAddress { get; }

    public IReadOnlyList<string> RequestedPaths
    {
        get
        {
            lock (_gate)
            {
                return _paths.ToArray();
            }
        }
    }

    public IReadOnlyList<string> RequestedQueries
    {
        get
        {
            lock (_gate)
            {
                return _queries.ToArray();
            }
        }
    }

    public IReadOnlyList<string> RequestedBodies
    {
        get
        {
            lock (_gate)
            {
                return _bodies.ToArray();
            }
        }
    }

    /// <summary>该路径的默认响应体。没配的路径走"回显路径"这条兜底。</summary>
    public void SetBody(string path, string body)
    {
        lock (_gate)
        {
            _fixedBodies[path] = body;
        }
    }

    /// <summary>给封面这类二进制端点用。</summary>
    public void SetBinaryBody(string path, byte[] body, string contentType = "image/png")
    {
        lock (_gate)
        {
            _binaryBodies[path] = body;
            _contentTypes[path] = contentType;
        }
    }

    /// <summary>排队一个只生效一次的响应，用来复刻冷启动时的假失败。</summary>
    public void EnqueueBody(string path, string body)
    {
        lock (_gate)
        {
            if (!_queuedBodies.TryGetValue(path, out var queue))
            {
                queue = new Queue<string>();
                _queuedBodies[path] = queue;
            }

            queue.Enqueue(body);
        }
    }

    public void FailPath(string path)
    {
        lock (_gate)
        {
            _failingPaths.Add(path);
        }
    }

    public void Dispose()
    {
        _cancellation.Cancel();
        _listener.Stop();
        _listener.Close();
        try
        {
            _loop.Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // 关服务时的异常不重要。
        }

        _cancellation.Dispose();
    }

    private async Task LoopAsync()
    {
        while (!_cancellation.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch
            {
                return;
            }

            await RespondAsync(context);
        }
    }

    private async Task RespondAsync(HttpListenerContext context)
    {
        var url = context.Request.Url!;
        var path = url.AbsolutePath;

        byte[] payload;
        var status = 200;
        var contentType = "text/html; charset=UTF-8";
        lock (_gate)
        {
            _paths.Add(path);
            _queries.Add(url.Query);
            _bodies.Add(ReadBody(context.Request));

            if (_failingPaths.Contains(path))
            {
                status = 500;
                payload = Encoding.UTF8.GetBytes("boom");
            }
            else if (_queuedBodies.TryGetValue(path, out var queue) && queue.Count > 0)
            {
                payload = Encoding.UTF8.GetBytes(queue.Dequeue());
            }
            else if (_binaryBodies.TryGetValue(path, out var binaryBody))
            {
                payload = binaryBody;
                contentType = _contentTypes.TryGetValue(path, out var custom) ? custom : "application/octet-stream";
            }
            else if (_fixedBodies.TryGetValue(path, out var fixedBody))
            {
                payload = Encoding.UTF8.GetBytes(fixedBody);
            }
            else
            {
                // 这就是那台服务唯一的"404 信号"。
                payload = Encoding.UTF8.GetBytes("web" + path);
            }
        }

        context.Response.StatusCode = status;
        context.Response.ContentType = contentType;
        context.Response.ContentLength64 = payload.Length;
        await context.Response.OutputStream.WriteAsync(payload);
        context.Response.Close();
    }

    private static string ReadBody(HttpListenerRequest request)
    {
        if (!request.HasEntityBody)
        {
            return string.Empty;
        }

        using var reader = new StreamReader(request.InputStream, request.ContentEncoding);
        return reader.ReadToEnd();
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }
}
