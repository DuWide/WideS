using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WideS.BridgeAgent.Core;

namespace DevCockpit;

/// <summary>HTTP-вызовы агента на сервере клиента через Cloudflare quick tunnel (DNS через 1.1.1.1, ключ в заголовке).</summary>
public static class BridgeAgentClient
{
    private static readonly HttpClient Http = TunnelHttp.Create(TimeSpan.FromMinutes(4));

    public static async Task<JsonNode> GetStatusAsync(BridgeLink link, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        var (status, json) = await SendAsync(link, HttpMethod.Get, "/status", null, cts.Token);
        if (status != 200 || json?["ok"]?.GetValue<bool>() != true)
            throw new InvalidOperationException(ErrorText(status, json));
        return json!;
    }

    /// <summary>
    /// /status с повторами (свежий адрес туннеля публикуется в DNS не сразу; резолв через DoH и anycast — см. TunnelHttp).
    /// Неверный ключ (401) не повторяем.
    /// </summary>
    public static async Task<JsonNode> GetStatusWithRetryAsync(BridgeLink link, TimeSpan total, Action<string>? progress, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + total;
        int[] delays = [2, 3, 5, 8, 10];
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await GetStatusAsync(link, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && !ex.Message.StartsWith("агент отклонил ключ", StringComparison.Ordinal))
            {
                var delay = TimeSpan.FromSeconds(delays[Math.Min(attempt, delays.Length - 1)]);
                if (DateTime.UtcNow + delay > deadline)
                    throw new InvalidOperationException($"{ex.Message} (DNS: {TunnelHttp.LastDiagnostics})", ex);
                progress?.Invoke($"агент пока не отвечает ({ex.Message}), повтор через {delay.TotalSeconds:0} с");
                await Task.Delay(delay, ct);
            }
        }
    }

    public static async Task<JsonNode> ListExtensionsAsync(BridgeLink link, BridgeClientItem client, CancellationToken ct)
    {
        var body = new BaseConnectionRequest
        {
            File = client.IsServerBase ? null : client.FilePath,
            Server = client.IsServerBase ? client.Server : null,
            Ref = client.IsServerBase ? client.BaseRef : null,
            User = client.Login,
            Password = SecretService.Unprotect(client.EncryptedPassword)
        };
        var (status, json) = await SendAsync(link, HttpMethod.Post, "/extensions/list", JsonSerializer.Serialize(body), ct);
        if (status != 200 || json?["ok"]?.GetValue<bool>() != true)
            throw new InvalidOperationException(ErrorText(status, json));
        return json!;
    }

    private static async Task<(int Status, JsonNode? Json)> SendAsync(BridgeLink link, HttpMethod method, string path, string? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, link.BaseUrl + path);
        req.Headers.Add(SessionKey.HeaderName, link.Key);
        if (body is not null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var resp = await Http.SendAsync(req, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        JsonNode? json = null;
        try { json = text.Length > 0 ? JsonNode.Parse(text) : null; } catch (JsonException) { }
        return ((int)resp.StatusCode, json);
    }

    private static string ErrorText(int status, JsonNode? json)
    {
        var error = json?["error"]?.GetValue<string>();
        return status switch
        {
            401 => "агент отклонил ключ (строка моста устарела — нажмите «Подключиться» в агенте ещё раз)",
            530 or 502 or 404 when error is null => $"туннель не отвечает (HTTP {status}) — агент закрыт или туннель остановлен",
            _ => error ?? $"HTTP {status}"
        };
    }
}
