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

    /// <summary>Двоичный ответ (кусок файла). Ошибки агента приходят JSON-ом — превращаем в исключение.</summary>
    public async Task<byte[]> GetBytesAsync(string path, JsonNode body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, baseUrl.TrimEnd('/') + path);
        req.Headers.Add(SessionKey.HeaderName, key);
        req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var resp = await http.SendAsync(req, ct);
        var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
        if (resp.IsSuccessStatusCode && resp.Content.Headers.ContentType?.MediaType == "application/octet-stream") return bytes;
        var text = Encoding.UTF8.GetString(bytes);
        string? error = null;
        try { error = JsonNode.Parse(text)?["error"]?.GetValue<string>(); } catch (JsonException) { }
        throw new InvalidOperationException(error ?? $"агент ответил HTTP {(int)resp.StatusCode}");
    }

    /// <summary>Скачать файл агента кусками (повтор куска до 4 раз), прогресс — (скачано, всего).</summary>
    public async Task DownloadFileAsync(string fileId, long size, string destination, CancellationToken ct, Action<long, long>? progress = null, int chunk = 8 * 1024 * 1024)
    {
        await using var fs = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);
        long offset = 0;
        while (offset < size)
        {
            byte[]? data = null;
            for (var attempt = 1; data is null; attempt++)
            {
                try { data = await GetBytesAsync("/files/chunk", new JsonObject { ["fileId"] = fileId, ["offset"] = offset, ["length"] = chunk }, ct); }
                catch (Exception) when (attempt < 4 && !ct.IsCancellationRequested) { await Task.Delay(1000 * attempt, ct); }
            }
            if (data.Length == 0) throw new InvalidOperationException("агент вернул пустой кусок файла");
            await fs.WriteAsync(data, ct);
            offset += data.Length;
            progress?.Invoke(offset, size);
        }
    }

    public async Task<JsonObject> RunJobAsync(string path, JsonNode body, TimeSpan timeout, CancellationToken ct, Action<string>? progress = null)
    {
        var start = await SendAsync(HttpMethod.Post, path, body, ct);
        var jobId = start["jobId"]?.GetValue<string>();
        if (jobId is null) return start; // ошибка до запуска задания
        try
        {
            return await PollJobAsync(jobId, timeout, ct, progress);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Отмена на стороне WideS — останавливаем задание у агента (конфигуратор будет завершён).
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                await SendAsync(HttpMethod.Post, "/jobs/cancel", new JsonObject { ["jobId"] = jobId }, cts.Token);
            }
            catch { }
            throw;
        }
    }

    private async Task<JsonObject> PollJobAsync(string jobId, TimeSpan timeout, CancellationToken ct, Action<string>? progress)
    {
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
