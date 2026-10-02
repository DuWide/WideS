using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WideS.BridgeAgent.Core;

/// <summary>
/// Клиент API агента. Долгие операции конфигуратора идут «заданиями»: POST запускает задание и сразу отвечает jobId,
/// затем опрос /jobs/result — так не упираемся в 100-секундный лимит ответа Cloudflare.
/// </summary>
public sealed class AgentApiClient(HttpClient http, string baseUrl, string key)
{
    public static AgentApiClient ForLink(HttpClient http, BridgeLink link) => new(http, link.BaseUrl, link.Key);

    public async Task<JsonObject> SendAsync(HttpMethod method, string path, JsonNode? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, baseUrl.TrimEnd('/') + path);
        req.Headers.Add(SessionKey.HeaderName, key);
        if (body is not null) req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var resp = await http.SendAsync(req, ct);
        var text = await resp.Content.ReadAsStringAsync(ct);
        if ((int)resp.StatusCode == 401)
            throw new InvalidOperationException("агент отклонил ключ (строка моста устарела — нажмите «Подключиться» в агенте ещё раз)");
        try
        {
            if (JsonNode.Parse(text) is JsonObject o) return o;
        }
        catch (JsonException) { }
        throw new InvalidOperationException($"агент ответил HTTP {(int)resp.StatusCode}: {(text.Length > 200 ? text[..200] : text)}");
    }

    public async Task<JsonObject> RunJobAsync(string path, JsonNode body, TimeSpan timeout, CancellationToken ct, Action<string>? progress = null)
    {
        var start = await SendAsync(HttpMethod.Post, path, body, ct);
        var jobId = start["jobId"]?.GetValue<string>();
        if (jobId is null) return start; // ошибка до запуска задания
        var deadline = DateTime.UtcNow + timeout;
        var delay = 500;
        var failures = 0;
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(delay, ct);
            delay = Math.Min(delay + 250, 2000);
            JsonObject r;
            try
            {
                r = await SendAsync(HttpMethod.Post, "/jobs/result", new JsonObject { ["jobId"] = jobId }, ct);
                failures = 0;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                if (++failures >= 5) throw;
                continue;
            }
            if (r["done"]?.GetValue<bool>() == true) return r["result"] as JsonObject ?? new JsonObject { ["ok"] = false, ["error"] = "пустой результат" };
            if (r["ok"]?.GetValue<bool>() == false) return r; // задание не найдено и т.п.
            if (r["progress"]?.GetValue<string>() is { } p) progress?.Invoke(p);
        }
        return new JsonObject { ["ok"] = false, ["error"] = $"задание не завершилось за {timeout.TotalMinutes:0} мин" };
    }
}
