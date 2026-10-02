using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WideS.BridgeAgent.Core;

public sealed record LocalChanges(List<string> Changed, List<string> Added, List<string> Deleted)
{
    public bool Any => Changed.Count + Added.Count + Deleted.Count > 0;
    public int Count => Changed.Count + Added.Count + Deleted.Count;
}

public sealed record BackupInfo(string Name, string Path, long Size, DateTime CreatedAt);

/// <summary>
/// Операции с привязанным расширением на стороне WideS: pull (выгрузка в локальную папку), push (резервная копия → загрузка → применение),
/// откат из .cfe. Состояние клиента (снимок файлов последней синхронизации, резервные копии) — в <paramref name="stateDir"/>.
/// Работает только с расширением <paramref name="extension"/> — другого имени операции не принимают.
/// </summary>
public sealed class ExtensionOps(AgentApiClient agent, BaseConnectionRequest connection, string extension, string extensionFolder, string stateDir, int keepBackups = 10)
{
    private static readonly TimeSpan JobTimeout = TimeSpan.FromMinutes(30);
    public string SnapshotPath => Path.Combine(stateDir, "snapshot.json");
    public string BackupsDir => Path.Combine(stateDir, "backups");

    private JsonObject Request(Action<JsonObject>? extra = null)
    {
        if (!DesignerArgs.IsValidExtensionName(extension)) throw new InvalidOperationException("Не выбрано (или некорректно) привязанное расширение.");
        var r = new JsonObject
        {
            ["base"] = JsonSerializer.SerializeToNode(connection),
            ["extension"] = extension
        };
        extra?.Invoke(r);
        return r;
    }

    // ---------- pull ----------

    public async Task<JsonObject> PullAsync(bool force, CancellationToken ct, Action<string>? progress = null)
    {
        var started = DateTime.UtcNow;
        var res = await agent.RunJobAsync("/extension/dump", Request(), JobTimeout, ct, progress);
        if (res["ok"]?.GetValue<bool>() != true) return res;
        var zip = Convert.FromBase64String(res["zipBase64"]!.GetValue<string>());

        var temp = Path.Combine(Path.GetTempPath(), "wides-pull-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var ms = new MemoryStream(zip)) ZipFile.ExtractToDirectory(ms, temp);
            var remote = HashTree(temp);
            Directory.CreateDirectory(extensionFolder);
            var local = HashTree(extensionFolder);
            var snapshot = LoadSnapshot();

            if (!force && local.Count > 0)
            {
                // Локальные правки, которые ещё не отправлены, не затираем.
                var baseline = snapshot ?? remote;
                var changes = Diff(baseline, local);
                if (changes.Any)
                    return new JsonObject
                    {
                        ["ok"] = false,
                        ["error"] = $"В локальной папке есть неотправленные изменения ({changes.Count} файлов). Сначала push_extension или повторите pull с force=true (изменения будут потеряны).",
                        ["localChanges"] = ChangesJson(changes)
                    };
            }

            var overwritten = 0;
            foreach (var (rel, hash) in remote)
            {
                if (local.TryGetValue(rel, out var lh) && lh == hash) continue;
                var dst = Path.Combine(extensionFolder, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Copy(Path.Combine(temp, rel), dst, true);
                overwritten++;
            }
            var removed = 0;
            foreach (var rel in local.Keys.Where(k => !remote.ContainsKey(k)))
            {
                File.Delete(Path.Combine(extensionFolder, rel));
                removed++;
            }
            RemoveEmptyDirs(extensionFolder);
            SaveSnapshot(remote);
            return new JsonObject
            {
                ["ok"] = true,
                ["extension"] = extension,
                ["folder"] = extensionFolder,
                ["files"] = remote.Count,
                ["updated"] = overwritten,
                ["removed"] = removed,
                ["seconds"] = Math.Round((DateTime.UtcNow - started).TotalSeconds, 1),
                ["designerSeconds"] = res["seconds"]?.DeepClone()
            };
        }
        finally
        {
            TryDeleteDir(temp);
        }
    }

    // ---------- push ----------

    public LocalChanges? GetLocalChanges()
    {
        var snapshot = LoadSnapshot();
        return snapshot is null ? null : Diff(snapshot, HashTree(extensionFolder));
    }

    /// <summary>Резервная копия → загрузка изменённых файлов → применение. Поле status: applied | no-changes | locked | error.</summary>
    public async Task<JsonObject> PushAsync(CancellationToken ct, Action<string>? progress = null)
    {
        var started = DateTime.UtcNow;
        var snapshot = LoadSnapshot();
        if (snapshot is null) return Fail("Нет снимка последней выгрузки: сначала выполните pull_extension.");
        var local = HashTree(extensionFolder);
        var changes = Diff(snapshot, local);
        if (!changes.Any) return new JsonObject { ["ok"] = true, ["status"] = "no-changes", ["message"] = "Изменений нет." };

        var backup = await BackupAsync(ct, progress);
        if (backup["ok"]?.GetValue<bool>() != true) return WithStage(backup, "backup");

        var files = changes.Changed.Concat(changes.Added).ToList();
        var zip = ZipFiles(extensionFolder, files);
        progress?.Invoke($"Загрузка {files.Count} файлов (удалено: {changes.Deleted.Count})…");
        var load = await agent.RunJobAsync("/extension/load", Request(r =>
        {
            r["zipBase64"] = Convert.ToBase64String(zip);
            r["files"] = new JsonArray(files.Select(f => (JsonNode)f).ToArray());
            r["deleted"] = new JsonArray(changes.Deleted.Select(f => (JsonNode)f).ToArray());
            r["apply"] = true;
        }), JobTimeout, ct, progress);

        var loaded = load["loaded"]?.GetValue<bool>() == true;
        if (loaded) SaveSnapshot(local); // в расширении теперь локальная версия, даже если применение отложено
        var result = new JsonObject
        {
            ["ok"] = load["ok"]?.GetValue<bool>() == true,
            ["status"] = load["ok"]?.GetValue<bool>() == true ? "applied" : load["locked"]?.GetValue<bool>() == true ? "locked" : "error",
            ["stage"] = load["stage"]?.DeepClone(),
            ["loaded"] = loaded,
            ["loadMode"] = load["mode"]?.DeepClone(),
            ["changes"] = ChangesJson(changes),
            ["backup"] = backup["name"]?.DeepClone(),
            ["error"] = load["error"]?.DeepClone(),
            ["log"] = load["log"]?.DeepClone(),
            ["timings"] = load["timings"]?.DeepClone(),
            ["seconds"] = Math.Round((DateTime.UtcNow - started).TotalSeconds, 1)
        };
        return result;
    }

    /// <summary>Только применение (UpdateDBCfg) — для отложенной очереди.</summary>
    public async Task<JsonObject> ApplyAsync(CancellationToken ct, Action<string>? progress = null)
    {
        var r = await agent.RunJobAsync("/extension/apply", Request(), JobTimeout, ct, progress);
        r["status"] = r["ok"]?.GetValue<bool>() == true ? "applied" : r["locked"]?.GetValue<bool>() == true ? "locked" : "error";
        r["stage"] ??= "apply";
        return r;
    }

    public async Task<JsonObject> BackupAsync(CancellationToken ct, Action<string>? progress = null)
    {
        progress?.Invoke("Резервная копия расширения (.cfe)…");
        var res = await agent.RunJobAsync("/extension/backup", Request(), JobTimeout, ct, progress);
        if (res["ok"]?.GetValue<bool>() != true) return res;
        Directory.CreateDirectory(BackupsDir);
        var name = $"{extension}_{DateTime.Now:yyyyMMdd_HHmmss}.cfe";
        var path = Path.Combine(BackupsDir, name);
        await File.WriteAllBytesAsync(path, Convert.FromBase64String(res["cfeBase64"]!.GetValue<string>()), ct);
        foreach (var old in ListBackups().Skip(keepBackups)) TryDelete(old.Path);
        return new JsonObject { ["ok"] = true, ["name"] = name, ["path"] = path, ["size"] = new FileInfo(path).Length };
    }

    public IReadOnlyList<BackupInfo> ListBackups() =>
        !Directory.Exists(BackupsDir) ? [] :
        new DirectoryInfo(BackupsDir).GetFiles("*.cfe")
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Select(f => new BackupInfo(f.Name, f.FullName, f.Length, f.LastWriteTime))
            .ToList();

    /// <summary>Откат из резервной копии (по умолчанию — последней) + применение.</summary>
    public async Task<JsonObject> RollbackAsync(string? backupName, CancellationToken ct, Action<string>? progress = null)
    {
        var backups = ListBackups();
        var b = string.IsNullOrWhiteSpace(backupName) ? backups.FirstOrDefault() : backups.FirstOrDefault(x => x.Name.Equals(backupName, StringComparison.OrdinalIgnoreCase));
        if (b is null) return Fail(backups.Count == 0 ? "Резервных копий нет." : $"Резервная копия не найдена: {backupName}");
        progress?.Invoke($"Откат из {b.Name}…");
        var cfe = await File.ReadAllBytesAsync(b.Path, ct);
        var r = await agent.RunJobAsync("/extension/restore", Request(x =>
        {
            x["cfeBase64"] = Convert.ToBase64String(cfe);
            x["apply"] = true;
        }), JobTimeout, ct, progress);
        r["backup"] = b.Name;
        r["status"] = r["ok"]?.GetValue<bool>() == true ? "applied" : r["locked"]?.GetValue<bool>() == true ? "locked" : "error";
        return r;
    }

    // ---------- helpers ----------

    private static JsonObject Fail(string message) => new() { ["ok"] = false, ["status"] = "error", ["error"] = message };

    private static JsonObject WithStage(JsonObject r, string stage)
    {
        r["stage"] = stage;
        r["status"] = r["locked"]?.GetValue<bool>() == true ? "locked" : "error";
        return r;
    }

    public static JsonObject ChangesJson(LocalChanges c) => new()
    {
        ["changed"] = new JsonArray(c.Changed.Select(x => (JsonNode)x).ToArray()),
        ["added"] = new JsonArray(c.Added.Select(x => (JsonNode)x).ToArray()),
        ["deleted"] = new JsonArray(c.Deleted.Select(x => (JsonNode)x).ToArray())
    };

    /// <summary>SHA-256 всех файлов (пути относительные, через "/"). Файлы и папки, начинающиеся с точки (.git, .cursor), пропускаются.</summary>
    public static Dictionary<string, string> HashTree(string root)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(root)) return result;
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (rel.Split('/').Any(p => p.StartsWith('.'))) continue;
            using var s = File.OpenRead(file);
            result[rel] = Convert.ToHexString(SHA256.HashData(s));
        }
        return result;
    }

    public static LocalChanges Diff(IReadOnlyDictionary<string, string> baseline, IReadOnlyDictionary<string, string> current) => new(
        current.Where(kv => baseline.TryGetValue(kv.Key, out var h) && h != kv.Value).Select(kv => kv.Key).OrderBy(x => x).ToList(),
        current.Keys.Where(k => !baseline.ContainsKey(k)).OrderBy(x => x).ToList(),
        baseline.Keys.Where(k => !current.ContainsKey(k)).OrderBy(x => x).ToList());

    public static byte[] ZipFiles(string root, IEnumerable<string> relPaths)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var rel in relPaths)
                zip.CreateEntryFromFile(Path.Combine(root, rel), rel, CompressionLevel.Optimal);
        return ms.ToArray();
    }

    private Dictionary<string, string>? LoadSnapshot()
    {
        if (!File.Exists(SnapshotPath)) return null;
        var node = JsonNode.Parse(File.ReadAllText(SnapshotPath));
        if (!string.Equals(node?["extension"]?.GetValue<string>(), extension, StringComparison.OrdinalIgnoreCase)) return null;
        return node!["files"]!.AsObject().ToDictionary(kv => kv.Key, kv => kv.Value!.GetValue<string>(), StringComparer.OrdinalIgnoreCase);
    }

    private void SaveSnapshot(Dictionary<string, string> files)
    {
        Directory.CreateDirectory(stateDir);
        var o = new JsonObject { ["extension"] = extension, ["savedAt"] = DateTime.Now.ToString("s"), ["files"] = new JsonObject(files.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))) };
        File.WriteAllText(SnapshotPath, o.ToJsonString());
    }

    private static void RemoveEmptyDirs(string root)
    {
        foreach (var dir in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
        {
            if (Path.GetFileName(dir).StartsWith('.')) continue;
            try { if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); } catch { }
        }
    }

    private static void TryDelete(string path) { try { File.Delete(path); } catch { } }
    private static void TryDeleteDir(string path) { try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { } }
}
