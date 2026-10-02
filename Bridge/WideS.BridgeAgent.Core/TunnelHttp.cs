using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text.Json;

namespace WideS.BridgeAgent.Core;

/// <summary>
/// HttpClient для свежих адресов *.trycloudflare.com. Системный DNS часто кэширует «нет такого имени»
/// (запрос ушёл раньше, чем Cloudflare опубликовал запись), поэтому имя туннеля резолвим через
/// DNS-over-HTTPS 1.1.1.1 / 1.0.0.1, а при неудаче — обычным DNS. TLS/SNI остаются на исходное имя.
/// </summary>
public static class TunnelHttp
{
    private static readonly HttpClient Doh = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(5) }) { Timeout = TimeSpan.FromSeconds(8) };

    public static HttpClient Create(TimeSpan timeout)
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectCallback = async (ctx, ct) =>
            {
                var addresses = await ResolveAsync(ctx.DnsEndPoint.Host, ct);
                Exception? last = null;
                foreach (var ip in addresses)
                {
                    var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    try
                    {
                        await socket.ConnectAsync(new IPEndPoint(ip, ctx.DnsEndPoint.Port), ct);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch (Exception ex) when (ex is SocketException or OperationCanceledException && !ct.IsCancellationRequested)
                    {
                        socket.Dispose();
                        last = ex;
                    }
                }
                throw new HttpRequestException($"Не удалось подключиться к {ctx.DnsEndPoint.Host}: {last?.Message ?? "адрес не найден"}", last);
            }
        };
        return new HttpClient(handler) { Timeout = timeout };
    }

    public static async Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken ct)
    {
        if (IPAddress.TryParse(host, out var literal)) return [literal];
        var result = new List<IPAddress>();
        if (host.EndsWith(".trycloudflare.com", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var server in new[] { "1.1.1.1", "1.0.0.1" })
            {
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, $"https://{server}/dns-query?name={Uri.EscapeDataString(host)}&type=A");
                    req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/dns-json"));
                    using var resp = await Doh.SendAsync(req, ct);
                    if (!resp.IsSuccessStatusCode) continue;
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                    if (doc.RootElement.TryGetProperty("Answer", out var answers))
                        foreach (var a in answers.EnumerateArray())
                            if (a.TryGetProperty("type", out var t) && t.GetInt32() == 1 &&
                                IPAddress.TryParse(a.GetProperty("data").GetString(), out var ip))
                                result.Add(ip);
                    if (result.Count > 0) return result;
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
                {
                }
            }
        }
        try { result.AddRange(await Dns.GetHostAddressesAsync(host, ct)); } catch (SocketException) { }
        return result;
    }
}
