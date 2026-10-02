using System.Net;
using System.Net.Sockets;
using System.Text;

namespace WideS.BridgeAgent.Core;

public sealed record BridgeRequest(string Method, string Path, IReadOnlyDictionary<string, string> Headers, byte[] Body)
{
    public string BodyText => Encoding.UTF8.GetString(Body);
}

public sealed record BridgeResponse(int Status, string Body, string ContentType = "application/json; charset=utf-8")
{
    public static BridgeResponse Json(int status, string json) => new(status, json);
}

/// <summary>
/// Минимальный HTTP/1.1-сервер на 127.0.0.1 (без http.sys: не нужны права администратора и URL ACL).
/// Каждый запрос обязан нести заголовок <see cref="SessionKey.HeaderName"/> с ключом сессии, иначе 401.
/// Одно соединение = один запрос (Connection: close).
/// </summary>
public sealed class MiniHttpServer : IAsyncDisposable
{
    private const int MaxHeaderBytes = 32 * 1024;
    private const int MaxBodyBytes = 4 * 1024 * 1024;

    private readonly SessionKey _key;
    private readonly Func<BridgeRequest, CancellationToken, Task<BridgeResponse>> _handler;
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cts = new();
    private Task? _acceptLoop;

    public event Action<string>? Log;

    public MiniHttpServer(SessionKey key, Func<BridgeRequest, CancellationToken, Task<BridgeResponse>> handler)
    {
        _key = key;
        _handler = handler;
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public void Start()
    {
        _listener.Start();
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
            catch { break; }
            _ = Task.Run(() => HandleClientAsync(client));
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using var _ = client;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        var ct = timeout.Token;
        try
        {
            var stream = client.GetStream();
            var request = await ReadRequestAsync(stream, ct);
            BridgeResponse response;
            if (request is null)
                response = BridgeResponse.Json(400, "{\"ok\":false,\"error\":\"Некорректный HTTP-запрос\"}");
            else if (!_key.Matches(request.Headers.GetValueOrDefault(SessionKey.HeaderName.ToLowerInvariant())))
            {
                Log?.Invoke($"Отклонён запрос без верного ключа: {request.Method} {request.Path}");
                response = BridgeResponse.Json(401, "{\"ok\":false,\"error\":\"Неверный или отсутствующий ключ сессии\"}");
            }
            else
            {
                try { response = await _handler(request, ct); }
                catch (Exception ex)
                {
                    response = BridgeResponse.Json(500, "{\"ok\":false,\"error\":" + System.Text.Json.JsonSerializer.Serialize(ex.Message) + "}");
                }
            }
            await WriteResponseAsync(stream, response, ct);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException)
        {
        }
    }

    internal static async Task<BridgeRequest?> ReadRequestAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[8192];
        using var head = new MemoryStream();
        int headerEnd = -1;
        while (headerEnd < 0)
        {
            var n = await stream.ReadAsync(buffer, ct);
            if (n == 0) return null;
            head.Write(buffer, 0, n);
            if (head.Length > MaxHeaderBytes + MaxBodyBytes) return null;
            headerEnd = IndexOfHeaderEnd(head.GetBuffer(), (int)head.Length);
            if (headerEnd < 0 && head.Length > MaxHeaderBytes) return null;
        }

        var all = head.ToArray();
        var headerText = Encoding.ASCII.GetString(all, 0, headerEnd);
        var lines = headerText.Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length < 3) return null;

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var colon = line.IndexOf(':');
            if (colon > 0) headers[line[..colon].Trim().ToLowerInvariant()] = line[(colon + 1)..].Trim();
        }

        var contentLength = 0;
        if (headers.TryGetValue("content-length", out var cl) && (!int.TryParse(cl, out contentLength) || contentLength < 0 || contentLength > MaxBodyBytes))
            return null;
        if (headers.TryGetValue("transfer-encoding", out var te) && te.Contains("chunked", StringComparison.OrdinalIgnoreCase))
            return null; // не поддерживаем; клиенты WideS всегда шлют Content-Length

        var body = new byte[contentLength];
        var already = Math.Min(all.Length - (headerEnd + 4), contentLength);
        Array.Copy(all, headerEnd + 4, body, 0, already);
        var read = already;
        while (read < contentLength)
        {
            var n = await stream.ReadAsync(body.AsMemory(read, contentLength - read), ct);
            if (n == 0) return null;
            read += n;
        }

        var path = first[1];
        var q = path.IndexOf('?');
        if (q >= 0) path = path[..q];
        return new BridgeRequest(first[0].ToUpperInvariant(), path, headers, body);
    }

    private static int IndexOfHeaderEnd(byte[] data, int length)
    {
        for (var i = 0; i + 3 < length; i++)
            if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n') return i;
        return -1;
    }

    private static async Task WriteResponseAsync(Stream stream, BridgeResponse response, CancellationToken ct)
    {
        var body = Encoding.UTF8.GetBytes(response.Body);
        var head = $"HTTP/1.1 {response.Status} {Reason(response.Status)}\r\n" +
                   $"Content-Type: {response.ContentType}\r\n" +
                   $"Content-Length: {body.Length}\r\n" +
                   "Cache-Control: no-store\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), ct);
        await stream.WriteAsync(body, ct);
        await stream.FlushAsync(ct);
    }

    private static string Reason(int status) => status switch
    {
        200 => "OK", 400 => "Bad Request", 401 => "Unauthorized", 404 => "Not Found",
        405 => "Method Not Allowed", 500 => "Internal Server Error", 502 => "Bad Gateway", _ => "Status"
    };

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        if (_acceptLoop is not null) { try { await _acceptLoop; } catch { } }
        _cts.Dispose();
    }
}
