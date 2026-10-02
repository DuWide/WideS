using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WideS.BridgeAgent.Core;

/// <summary>
/// Выгрузка ОСНОВНОЙ конфигурации базы клиента в локальный кэш: &lt;root&gt;\&lt;клиент&gt;\&lt;конфигурация&gt;_&lt;версия&gt;.
/// Сначала имя и версия через COM; если кэш той же версии уже полный — повторно не качаем.
/// </summary>
public static class ConfigDump
{
    public const string MarkerName = ".wides-config.json";
    private static readonly TimeSpan JobTimeout = TimeSpan.FromHours(4);

    public static string Safe(string s)
    {
        var bad = Path.GetInvalidFileNameChars().Concat("<>:\"/\\|?*").ToHashSet();
        var r = new string((s ?? "").Select(ch => bad.Contains(ch) || ch == ' ' ? '_' : ch).ToArray()).Trim('.', '_');
        return r.Length == 0 ? "_" : r.Length > 60 ? r[..60] : r;
    }

    public static string CacheFolder(string root, string client, string configName, string version) =>
        Path.Combine(root, Safe(client), Safe(configName) + "_" + Safe(string.IsNullOrWhiteSpace(version) ? "без_версии" : version));

    public static JsonObject? ReadMarker(string folder)
    {
        var path = Path.Combine(folder, MarkerName);
        if (!File.Exists(path)) return null;
        try { return JsonNode.Parse(File.ReadAllText(path)) as JsonObject; } catch (JsonException) { return null; }
    }

    public static async Task<JsonObject> GetInfoAsync(AgentApiClient api, BaseConnectionRequest conn, CancellationToken ct) =>
        await api.SendAsync(HttpMethod.Post, "/config/info", JsonSerializer.SerializeToNode(conn), ct);

    public static async Task<JsonObject> DumpAsync(AgentApiClient api, BaseConnectionRequest conn, string cacheRoot, string clientName,
        bool force, CancellationToken ct, Action<string>? progress = null)
    {
        var started = DateTime.Now;
        progress?.Invoke("читаю имя и версию конфигурации (COM)…");
        var info = await GetInfoAsync(api, conn, ct);
        if (info["ok"]?.GetValue<bool>() != true)
            return new JsonObject { ["ok"] = false, ["error"] = "Не удалось прочитать конфигурацию через COM: " + info["error"] };
        var name = info["name"]?.GetValue<string>() ?? "";
        var version = info["version"]?.GetValue<string>() ?? "";
        var folder = CacheFolder(cacheRoot, clientName, name, version);

        JsonObject Base(bool reused) => new()
        {
            ["ok"] = true,
            ["reused"] = reused,
            ["folder"] = folder,
            ["config"] = name,
            ["synonym"] = info["synonym"]?.DeepClone(),
            ["version"] = version,
            ["vendor"] = info["vendor"]?.DeepClone()
        };

        var marker = ReadMarker(folder);
        if (!force && marker is not null)
        {
            var r = Base(true);
            r["dumpedAt"] = marker["dumpedAt"]?.DeepClone();
            r["files"] = marker["files"]?.DeepClone();
            return r;
        }

        progress?.Invoke($"выгрузка {name} {version} на сервере клиента…");
        var job = await api.RunJobAsync("/config/dump", JsonSerializer.SerializeToNode(conn)!, JobTimeout, ct, progress);
        if (job["ok"]?.GetValue<bool>() != true)
        {
            job["config"] = name;
            job["version"] = version;
            return job;
        }

        var fileId = job["fileId"]!.GetValue<string>();
        var size = job["size"]!.GetValue<long>();
        Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
        var tag = Guid.NewGuid().ToString("N")[..8];
        var zip = folder + ".download-" + tag + ".zip";
        var staging = folder + ".tmp-" + tag;
        var dl = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await api.DownloadFileAsync(fileId, size, zip, ct, (done, total) =>
                progress?.Invoke($"скачивание: {done / 1048576.0:0.0} из {total / 1048576.0:0.0} МБ"));
            var downloadSeconds = Math.Round(dl.Elapsed.TotalSeconds, 1);
            progress?.Invoke("распаковка…");
            var ex = System.Diagnostics.Stopwatch.StartNew();
            ZipFile.ExtractToDirectory(zip, staging);
            ct.ThrowIfCancellationRequested();
            var result = Base(false);
            result["dumpedAt"] = DateTime.Now.ToString("s");
            result["files"] = job["files"]?.DeepClone();
            result["zipBytes"] = size;
            result["rawBytes"] = job["rawBytes"]?.DeepClone();
            var timings = (job["timings"] as JsonObject)?.DeepClone() as JsonObject ?? [];
            timings["download"] = downloadSeconds;
            timings["extract"] = Math.Round(ex.Elapsed.TotalSeconds, 1);
            timings["total"] = Math.Round((DateTime.Now - started).TotalSeconds, 1);
            result["timings"] = timings;
            File.WriteAllText(Path.Combine(staging, MarkerName), result.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.Move(staging, folder);
            return result;
        }
        finally
        {
            try { File.Delete(zip); } catch { }
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                await api.SendAsync(HttpMethod.Post, "/files/delete", new JsonObject { ["fileId"] = fileId }, cts.Token);
            }
            catch { }
        }
    }
}
