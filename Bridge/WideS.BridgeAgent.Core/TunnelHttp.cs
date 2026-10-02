using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text.Json;

namespace WideS.BridgeAgent.Core;

public sealed record ResolveResult(IReadOnlyList<IPAddress> Addresses, string Source, string Diagnostics);

/// <summary>
/// HttpClient для свежих адресов *.trycloudflare.com.
/// Системный DNS часто кэширует «нет такого имени» (запрос ушёл раньше, чем Cloudflare опубликовал запись),
/// а UDP 53 / отдельные DoH-серверы бывают закрыты. Поэтому имя резолвим по очереди:
///   1) DNS-over-HTTPS параллельно: 1.1.1.1, 1.0.0.1, dns.google, 8.8.8.8;
///   2) системный DNS;
///   3) для *.trycloudflare.com — известные anycast-адреса Cloudflare (край маршрутизирует по SNI/Host).
/// Подключаемся к найденному IP, TLS/SNI и Host остаются на исходное имя.
/// </summary>
public static class TunnelHttp
{
    private const string TryCloudflareSuffix = ".trycloudflare.com";
    // Адреса, на которые резолвятся *.trycloudflare.com (anycast Cloudflare). Последний запасной вариант.
    private static readonly IPAddress[] CloudflareAnycast = [IPAddress.Parse("104.16.230.132"), IPAddress.Parse("104.16.231.132")];

    private static readonly (string Name, string UrlFormat)[] DohServers =
    [
        ("DoH 1.1.1.1", "https://1.1.1.1/dns-query?name={0}&type=A"),
        ("DoH 1.0.0.1", "https://1.0.0.1/dns-query?name={0}&type=A"),
        ("DoH dns.google", "https://dns.google/resolve?name={0}&type=A"),
        ("DoH 8.8.8.8", "https://8.8.8.8/resolve?name={0}&type=A")
    ];

    private static readonly HttpClient Doh = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(5) }) { Timeout = TimeSpan.FromSeconds(7) };
    private static readonly ConcurrentDictionary<string, IPAddress[]> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Последняя диагностика резолва (для сообщений об ошибке).</summary>
    public static string LastDiagnostics { get; private set; } = "";

    public static HttpClient Create(TimeSpan timeout)
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectCallback = async (ctx, ct) =>
            {
                var host = ctx.DnsEndPoint.Host;
                var resolved = await ResolveAsync(host, ct);
                Exception? last = null;
                foreach (var ip in resolved.Addresses)
                {
                    var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    try
                    {
                        await socket.ConnectAsync(new IPEndPoint(ip, ctx.DnsEndPoint.Port), ct);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch (Exception ex) when (ex is SocketException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
                    {
                        socket.Dispose();
                        last = ex;
                    }
                }
                Cache.TryRemove(host, out _);
                throw new HttpRequestException(resolved.Addresses.Count == 0
                    ? $"адрес {host} не найден ({resolved.Diagnostics})"
                    : $"не удалось подключиться к {host} ({resolved.Source}): {last?.Message}", last);
            }
        };
        return new HttpClient(handler) { Timeout = timeout };
    }

    public static async Task<ResolveResult> ResolveAsync(string host, CancellationToken ct, bool useCache = true)
    {
        if (IPAddress.TryParse(host, out var literal)) return new([literal], "literal", "");
        if (useCache && Cache.TryGetValue(host, out var cached)) return new(cached, "cache", "");

        var diag = new List<string>();
        var isTunnel = host.EndsWith(TryCloudflareSuffix, StringComparison.OrdinalIgnoreCase);

        if (isTunnel)
        {
            var doh = await ResolveViaDohAsync(host, diag, ct);
            if (doh is not null) return Remember(host, doh.Value.Addresses, doh.Value.Source, diag);
        }

        try
        {
            var sys = await Dns.GetHostAddressesAsync(host, ct);
            if (sys.Length > 0) return Remember(host, sys, "системный DNS", diag);
            diag.Add("системный DNS: пусто");
        }
        catch (SocketException ex) { diag.Add($"системный DNS: {ex.SocketErrorCode}"); }

        if (isTunnel)
        {
            diag.Add("использую anycast-адреса Cloudflare");
            var d = string.Join("; ", diag);
            LastDiagnostics = d;
            return new(CloudflareAnycast, "anycast Cloudflare (запасной)", d); // не кэшируем
        }

        LastDiagnostics = string.Join("; ", diag);
        return new([], "", LastDiagnostics);
    }

    private static ResolveResult Remember(string host, IPAddress[] addresses, string source, List<string> diag)
    {
        Cache[host] = addresses;
        diag.Add($"{source}: {string.Join(", ", addresses.Select(a => a.ToString()))}");
        LastDiagnostics = string.Join("; ", diag);
        return new(addresses, source, LastDiagnostics);
    }

    /// <summary>Все DoH-серверы параллельно; первый с ответом побеждает.</summary>
    private static async Task<(IPAddress[] Addresses, string Source)?> ResolveViaDohAsync(string host, List<string> diag, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pending = DohServers.Select(s => QueryDohAsync(s.Name, string.Format(s.UrlFormat, Uri.EscapeDataString(host)), cts.Token)).ToList();
        while (pending.Count > 0)
        {
            var done = await Task.WhenAny(pending);
            pending.Remove(done);
            var (name, addresses, note) = await done;
            if (addresses.Length > 0)
            {
                cts.Cancel();
                return (addresses, name);
            }
            lock (diag) diag.Add($"{name}: {note}");
        }
        return null;
    }

    private static async Task<(string Name, IPAddress[] Addresses, string Note)> QueryDohAsync(string name, string url, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/dns-json"));
            using var resp = await Doh.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return (name, [], $"HTTP {(int)resp.StatusCode}");
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var list = new List<IPAddress>();
            if (doc.RootElement.TryGetProperty("Answer", out var answers))
                foreach (var a in answers.EnumerateArray())
                    if (a.TryGetProperty("type", out var t) && t.GetInt32() == 1 &&
                        IPAddress.TryParse(a.GetProperty("data").GetString(), out var ip))
                        list.Add(ip);
            var status = doc.RootElement.TryGetProperty("Status", out var st) ? st.GetInt32() : -1;
            return (name, list.ToArray(), list.Count > 0 ? "ok" : status == 3 ? "имя ещё не опубликовано (NXDOMAIN)" : $"нет A-записей (Status {status})");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or OperationCanceledException)
        {
            return (name, [], ex is TaskCanceledException or OperationCanceledException ? "таймаут/недоступен" : (ex.InnerException?.Message ?? ex.Message));
        }
    }

    /// <summary>
    /// GET {baseUrl}{path} с ключом, повторяя с нарастающей паузой до <paramref name="total"/>.
    /// Возвращает null при успехе (HTTP 2xx) или текст последней ошибки.
    /// </summary>
    public static async Task<string?> WaitForOkAsync(HttpClient http, string url, string key, TimeSpan total, CancellationToken ct, Action<string>? progress = null)
    {
        var deadline = DateTime.UtcNow + total;
        int[] delays = [2, 3, 5, 8, 10];
        var attempt = 0;
        string? lastError = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Add(SessionKey.HeaderName, key);
                using var resp = await http.SendAsync(req, ct);
                if (resp.IsSuccessStatusCode) return null;
                lastError = $"HTTP {(int)resp.StatusCode}";
            }
            catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
            {
                lastError = ex.Message;
            }
            var delay = TimeSpan.FromSeconds(delays[Math.Min(attempt++, delays.Length - 1)]);
            if (DateTime.UtcNow + delay > deadline) return lastError ?? "нет ответа";
            progress?.Invoke($"попытка {attempt}: {lastError}; повтор через {delay.TotalSeconds:0} с");
            await Task.Delay(delay, ct);
        }
    }
}
