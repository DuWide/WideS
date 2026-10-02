using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using WideS.BridgeAgent.Core;

namespace WideS.BridgeAgent.Services;

public sealed record DesignerResult(bool Ok, bool Locked, int ExitCode, string Log, double Seconds);

/// <summary>
/// Операции с расширением через пакетный запуск конфигуратора (1cv8 DESIGNER ... /Out).
/// Режим агента конфигуратора (/AgentMode, SSH) требует пользователя ИБ — в базах без пользователей вход запрещён,
/// поэтому основной путь — пакетный. Операции выполняются строго по одной. Учётка 1С только в памяти на время операции.
/// Пользователей никогда не выгоняем: при занятой базе возвращаем locked=true.
/// </summary>
public sealed class DesignerBatch(OneCPlatform platform)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly TimeSpan RunTimeout = TimeSpan.FromMinutes(20);
    private string Exe => Path.Combine(platform.BinPath, "1cv8.exe");

    public async Task<DesignerResult> RunAsync(BaseConnectionRequest conn, string command, CancellationToken ct, TimeSpan? timeout = null)
    {
        var limit = timeout ?? RunTimeout;
        var dir = Path.Combine(Path.GetTempPath(), "WideS.Designer." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var log = Path.Combine(dir, "out.log");
        var sw = Stopwatch.StartNew();
        try
        {
            var args = $"DESIGNER {DesignerArgs.Connection(conn)} /DisableStartupDialogs /DisableStartupMessages /Out {DesignerArgs.Quote(log)} {command}";
            using var p = Process.Start(new ProcessStartInfo(Exe, args) { UseShellExecute = false, CreateNoWindow = true })
                          ?? throw new InvalidOperationException("Не удалось запустить конфигуратор.");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(limit);
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch { }
                return new DesignerResult(false, false, -1, ct.IsCancellationRequested
                    ? "Операция отменена, конфигуратор остановлен."
                    : $"Конфигуратор не завершился за {limit.TotalMinutes:0} мин и был остановлен.", sw.Elapsed.TotalSeconds);
            }
            var text = ReadLog(log);
            var ok = p.ExitCode == 0;
            return new DesignerResult(ok, !ok && DesignerArgs.LooksLocked(text), p.ExitCode, text, Math.Round(sw.Elapsed.TotalSeconds, 1));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static string ReadLog(string path)
    {
        if (!File.Exists(path)) return "";
        var bytes = File.ReadAllBytes(path);
        string text;
        try { text = new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            text = Encoding.GetEncoding(1251).GetString(bytes);
        }
        return text.TrimStart('\uFEFF').Trim();
    }

    private static JsonObject Result(DesignerResult r, string stage, JsonObject? extra = null)
    {
        var o = extra ?? new JsonObject();
        o["ok"] = r.Ok;
        if (!r.Ok)
        {
            o["stage"] = stage;
            o["locked"] = r.Locked;
            o["error"] = r.Locked
                ? $"База занята ({stage}): {FirstLine(r.Log)}. Пользователей не отключаем — операцию можно отложить."
                : $"Ошибка конфигуратора ({stage}, код {r.ExitCode}): {FirstLine(r.Log)}";
            o["log"] = r.Log;
        }
        return o;
    }

    private static string FirstLine(string log) => string.IsNullOrWhiteSpace(log) ? "без сообщения" : log.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";

    private static string NewTemp() { var d = Path.Combine(Path.GetTempPath(), "WideS.Ext." + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(d); return d; }
    private static void Cleanup(string d) { try { Directory.Delete(d, true); } catch { } }

    public async Task<JsonObject> DumpAsync(ExtensionRequest req, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        var temp = NewTemp();
        try
        {
            var dumpDir = Path.Combine(temp, "dump");
            var r = await RunAsync(req.Base, $"/DumpConfigToFiles {DesignerArgs.Quote(dumpDir)} -Extension {req.Extension} -Format Hierarchical", ct);
            if (!r.Ok) return Result(r, "dump");
            var zipPath = Path.Combine(temp, "dump.zip");
            ZipFile.CreateFromDirectory(dumpDir, zipPath, CompressionLevel.Optimal, false);
            return new JsonObject
            {
                ["ok"] = true,
                ["zipBase64"] = Convert.ToBase64String(await File.ReadAllBytesAsync(zipPath, ct)),
                ["files"] = Directory.GetFiles(dumpDir, "*", SearchOption.AllDirectories).Length,
                ["seconds"] = r.Seconds
            };
        }
        finally { Cleanup(temp); Gate.Release(); }
    }

    /// <summary>
    /// Выгрузка ОСНОВНОЙ конфигурации (без расширений) в файлы и упаковка в zip в папке filesDir.
    /// Файл потом забирают кусками через /files/chunk. Прогресс — число уже выгруженных файлов.
    /// </summary>
    public async Task<JsonObject> DumpConfigAsync(BaseConnectionRequest conn, string filesDir, CancellationToken ct, Action<string> progress)
    {
        progress("ждёт очереди конфигуратора…");
        await Gate.WaitAsync(ct);
        var temp = NewTemp();
        try
        {
            var dir = Path.Combine(temp, "cfg");
            Directory.CreateDirectory(dir);
            var sw = Stopwatch.StartNew();
            using var watchCts = new CancellationTokenSource();
            var watch = Task.Run(async () =>
            {
                while (!watchCts.IsCancellationRequested)
                {
                    try { await Task.Delay(3000, watchCts.Token); } catch (OperationCanceledException) { break; }
                    var n = 0;
                    try { n = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Count(); } catch { }
                    progress($"выгрузка конфигурации: {n} файлов, {sw.Elapsed.TotalSeconds:0} с");
                }
            });
            var r = await RunAsync(conn, $"/DumpConfigToFiles {DesignerArgs.Quote(dir)} -Format Hierarchical", ct, TimeSpan.FromHours(4));
            watchCts.Cancel();
            await watch;
            if (!r.Ok) return Result(r, "dump");
            ct.ThrowIfCancellationRequested();
            var all = new DirectoryInfo(dir).GetFiles("*", SearchOption.AllDirectories);
            long raw = all.Sum(f => f.Length);
            progress($"упаковка {all.Length} файлов ({raw / 1048576} МБ)…");
            var zsw = Stopwatch.StartNew();
            Directory.CreateDirectory(filesDir);
            var id = Guid.NewGuid().ToString("N");
            var zip = Path.Combine(filesDir, id + ".zip");
            ZipFile.CreateFromDirectory(dir, zip, CompressionLevel.Optimal, false);
            return new JsonObject
            {
                ["ok"] = true,
                ["fileId"] = id,
                ["size"] = new FileInfo(zip).Length,
                ["files"] = all.Length,
                ["rawBytes"] = raw,
                ["timings"] = new JsonObject { ["dump"] = r.Seconds, ["zip"] = Math.Round(zsw.Elapsed.TotalSeconds, 1) }
            };
        }
        finally { Cleanup(temp); Gate.Release(); }
    }

    public async Task<JsonObject> BackupAsync(ExtensionRequest req, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        var temp = NewTemp();
        try
        {
            var cfe = Path.Combine(temp, "backup.cfe");
            var r = await RunAsync(req.Base, $"/DumpCfg {DesignerArgs.Quote(cfe)} -Extension {req.Extension}", ct);
            if (!r.Ok) return Result(r, "backup");
            return new JsonObject { ["ok"] = true, ["cfeBase64"] = Convert.ToBase64String(await File.ReadAllBytesAsync(cfe, ct)), ["seconds"] = r.Seconds };
        }
        finally { Cleanup(temp); Gate.Release(); }
    }

    /// <summary>Загрузка изменённых файлов: частичная (-partial), при неудаче — полная (текущая выгрузка + изменения). Затем применение.</summary>
    public async Task<JsonObject> LoadAsync(ExtensionRequest req, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        var temp = NewTemp();
        var timings = new JsonObject();
        try
        {
            var filesDir = Path.Combine(temp, "files");
            Directory.CreateDirectory(filesDir);
            if (!string.IsNullOrEmpty(req.ZipBase64))
                using (var ms = new MemoryStream(Convert.FromBase64String(req.ZipBase64)))
                    ZipFile.ExtractToDirectory(ms, filesDir);
            foreach (var rel in req.Files.Concat(req.Deleted))
                if (rel.Contains("..") || Path.IsPathRooted(rel)) return new JsonObject { ["ok"] = false, ["error"] = "Недопустимый путь: " + rel };

            DesignerResult? load = null;
            string mode;
            if (req.Deleted.Count == 0 && req.Files.Count > 0)
            {
                var list = Path.Combine(temp, "list.txt");
                await File.WriteAllLinesAsync(list, req.Files.Select(f => Path.Combine(filesDir, f.Replace('/', '\\'))), new UTF8Encoding(true), ct);
                load = await RunAsync(req.Base, $"/LoadConfigFromFiles {DesignerArgs.Quote(filesDir)} -Extension {req.Extension} -listFile {DesignerArgs.Quote(list)} -Format Hierarchical -partial", ct);
                timings["partialLoad"] = load.Seconds;
                if (load.Locked) return Result(load, "load", new JsonObject { ["loaded"] = false, ["timings"] = timings });
            }

            if (load is { Ok: true }) mode = "partial";
            else
            {
                if (load is not null) timings["partialError"] = FirstLine(load.Log);
                // Полная загрузка: текущая выгрузка расширения + изменения поверх.
                var full = Path.Combine(temp, "full");
                var dump = await RunAsync(req.Base, $"/DumpConfigToFiles {DesignerArgs.Quote(full)} -Extension {req.Extension} -Format Hierarchical", ct);
                timings["dump"] = dump.Seconds;
                if (!dump.Ok) return Result(dump, "load", new JsonObject { ["loaded"] = false, ["timings"] = timings });
                foreach (var rel in req.Files)
                {
                    var dst = Path.Combine(full, rel.Replace('/', '\\'));
                    Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                    File.Copy(Path.Combine(filesDir, rel.Replace('/', '\\')), dst, true);
                }
                foreach (var rel in req.Deleted)
                {
                    var p = Path.Combine(full, rel.Replace('/', '\\'));
                    if (File.Exists(p)) File.Delete(p);
                }
                load = await RunAsync(req.Base, $"/LoadConfigFromFiles {DesignerArgs.Quote(full)} -Extension {req.Extension} -Format Hierarchical", ct);
                timings["fullLoad"] = load.Seconds;
                if (!load.Ok) return Result(load, "load", new JsonObject { ["loaded"] = false, ["timings"] = timings });
                mode = "full";
            }

            var result = new JsonObject { ["loaded"] = true, ["mode"] = mode, ["timings"] = timings };
            if (!req.Apply) { result["ok"] = true; return result; }
            var apply = await RunAsync(req.Base, $"/UpdateDBCfg -Extension {req.Extension}", ct);
            timings["apply"] = apply.Seconds;
            return Result(apply, "apply", result);
        }
        finally { Cleanup(temp); Gate.Release(); }
    }

    public async Task<JsonObject> ApplyAsync(ExtensionRequest req, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var apply = await RunAsync(req.Base, $"/UpdateDBCfg -Extension {req.Extension}", ct);
            return Result(apply, "apply", new JsonObject { ["seconds"] = apply.Seconds });
        }
        finally { Gate.Release(); }
    }

    public async Task<JsonObject> RestoreAsync(ExtensionRequest req, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(req.CfeBase64)) return new JsonObject { ["ok"] = false, ["error"] = "Нет файла резервной копии." };
        await Gate.WaitAsync(ct);
        var temp = NewTemp();
        var timings = new JsonObject();
        try
        {
            var cfe = Path.Combine(temp, "restore.cfe");
            await File.WriteAllBytesAsync(cfe, Convert.FromBase64String(req.CfeBase64), ct);
            var load = await RunAsync(req.Base, $"/LoadCfg {DesignerArgs.Quote(cfe)} -Extension {req.Extension}", ct);
            timings["load"] = load.Seconds;
            if (!load.Ok) return Result(load, "load", new JsonObject { ["loaded"] = false, ["timings"] = timings });
            var result = new JsonObject { ["loaded"] = true, ["timings"] = timings };
            if (!req.Apply) { result["ok"] = true; return result; }
            var apply = await RunAsync(req.Base, $"/UpdateDBCfg -Extension {req.Extension}", ct);
            timings["apply"] = apply.Seconds;
            return Result(apply, "apply", result);
        }
        finally { Cleanup(temp); Gate.Release(); }
    }
}

/// <summary>Фоновые задания агента: долгие операции не держат HTTP-запрос (лимит Cloudflare ~100 с).</summary>
public sealed class JobRunner
{
    private sealed class Job
    {
        public Task<JsonObject> Task = null!;
        public DateTime StartedAt = DateTime.UtcNow;
        public readonly CancellationTokenSource Cts = new();
        public volatile string? Progress;
    }
    private readonly Dictionary<string, Job> _jobs = [];
    private readonly object _gate = new();

    public string Start(Func<CancellationToken, Task<JsonObject>> work) => Start((ct, _) => work(ct));

    /// <summary>Задание с текстом прогресса и возможностью отмены (/jobs/cancel).</summary>
    public string Start(Func<CancellationToken, Action<string>, Task<JsonObject>> work)
    {
        var id = Guid.NewGuid().ToString("N");
        var job = new Job();
        lock (_gate)
        {
            foreach (var old in _jobs.Where(j => j.Value.StartedAt < DateTime.UtcNow.AddHours(-6)).Select(j => j.Key).ToList()) _jobs.Remove(old);
            _jobs[id] = job;
        }
        job.Task = Task.Run(async () =>
        {
            try { return await work(job.Cts.Token, p => job.Progress = p); }
            catch (OperationCanceledException) { return new JsonObject { ["ok"] = false, ["cancelled"] = true, ["error"] = "Операция отменена." }; }
            catch (Exception ex) { return new JsonObject { ["ok"] = false, ["error"] = ex.Message }; }
        });
        return id;
    }

    public bool Cancel(string id)
    {
        Job? job;
        lock (_gate) _jobs.TryGetValue(id, out job);
        if (job is null) return false;
        job.Cts.Cancel();
        return true;
    }

    public JsonObject Result(string id)
    {
        Job? job;
        lock (_gate) _jobs.TryGetValue(id, out job);
        if (job is null) return new JsonObject { ["ok"] = false, ["done"] = false, ["error"] = "Задание не найдено (агент перезапускался?)." };
        if (!job.Task.IsCompleted)
            return new JsonObject { ["ok"] = true, ["done"] = false, ["progress"] = job.Progress ?? $"выполняется {(DateTime.UtcNow - job.StartedAt).TotalSeconds:0} с" };
        lock (_gate) _jobs.Remove(id);
        return new JsonObject { ["ok"] = true, ["done"] = true, ["result"] = job.Task.Result };
    }
}
