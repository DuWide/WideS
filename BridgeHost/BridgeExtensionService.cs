using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using WideS.BridgeAgent.Core;
using WideS.BridgeAgent.Core.Mcp;

namespace DevCockpit;

/// <summary>
/// Работа с привязанным расширением активного клиента: pull / push / откат / резервные копии / отложенная очередь.
/// Пишем только в привязанное расширение — имя берётся из карточки клиента, а не из запроса.
/// Логин и пароль администратора 1С уходят агенту с каждым запросом и на сервере не сохраняются.
/// </summary>
public sealed class BridgeExtensionService(IBridgeContext ctx)
{
    private static readonly HttpClient Http = TunnelHttp.Create(TimeSpan.FromMinutes(35));
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DeferredQueue Queue { get; } = new(AppPaths.BridgeDeferredJson);
    public string? BusyWith { get; private set; }
    public JsonObject? LastOperation { get; private set; }

    public static string DefaultExtensionFolder(BridgeClientItem c) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "WideS-1C", Safe(c.Name), Safe(c.ExtensionName));

    private static string Safe(string s)
    {
        var bad = Path.GetInvalidFileNameChars();
        var r = new string(s.Select(ch => bad.Contains(ch) ? '_' : ch).ToArray()).Trim();
        return r.Length == 0 ? "_" : r;
    }

    private sealed record Prepared(BridgeClientItem Client, BridgeLink? Link, ExtensionOps Ops, string Folder);

    private async Task<(Prepared? P, string? Error)> PrepareAsync(bool needLink, bool ensureFolder, Guid? clientId = null)
    {
        var s = await ctx.GetSnapshotAsync();
        var c = s.Client;
        if (c is null) return (null, "В WideS не выбран клиент (раздел «1С-мост»).");
        if (clientId is not null && c.Id != clientId) return (null, "Активен другой клиент.");
        if (!DesignerArgs.IsValidExtensionName(c.ExtensionName))
            return (null, $"У клиента «{c.Name}» не выбрано расширение: раздел «1С-мост» → «Расширения».");
        if (needLink && s.Link is null) return (null, BridgeMcpTools.NotConnectedHint);
        var folder = c.ExtensionFolder;
        if (string.IsNullOrWhiteSpace(folder))
            folder = ensureFolder ? await ctx.EnsureExtensionFolderAsync(c.Id) : DefaultExtensionFolder(c);
        var api = s.Link is null ? new AgentApiClient(Http, "http://127.0.0.1:9", "-") : AgentApiClient.ForLink(Http, s.Link);
        var conn = new BaseConnectionRequest
        {
            File = c.IsServerBase ? null : c.FilePath,
            Server = c.IsServerBase ? c.Server : null,
            Ref = c.IsServerBase ? c.BaseRef : null,
            User = c.Login,
            Password = SecretService.Unprotect(c.EncryptedPassword)
        };
        var ops = new ExtensionOps(api, conn, c.ExtensionName, folder, AppPaths.BridgeClientStateDirectory(c.Id));
        return (new Prepared(c, s.Link, ops, folder), null);
    }

    /// <summary>Операция выполняется до конца, даже если Cursor перестал ждать (результат — в журнале и в bridge_status).</summary>
    private async Task<JsonObject> RunAsync(string title, bool needLink, Func<Prepared, Task<JsonObject>> op, Guid? clientId = null)
    {
        var (p, error) = await PrepareAsync(needLink, true, clientId);
        if (p is null) return new JsonObject { ["ok"] = false, ["status"] = "error", ["error"] = error };
        await _gate.WaitAsync();
        var started = DateTime.Now;
        try
        {
            BusyWith = $"{title}: {p.Client.Name} / {p.Client.ExtensionName}";
            ctx.Log("OK", BusyWith + "…");
            JsonObject r;
            try { r = await op(p); }
            catch (Exception ex) { r = new JsonObject { ["ok"] = false, ["status"] = "error", ["error"] = ex.Message }; }
            r["client"] = p.Client.Name;
            r["extension"] = p.Client.ExtensionName;
            var ok = r["ok"]?.GetValue<bool>() == true;
            ctx.Log(ok ? "OK" : r["status"]?.ToString() == "locked" ? "WARN" : "ERR",
                $"{title}: {(ok ? "готово" : r["error"]?.ToString())} ({(DateTime.Now - started).TotalSeconds:0.0} с)");
            LastOperation = new JsonObject
            {
                ["operation"] = title,
                ["at"] = started.ToString("s"),
                ["seconds"] = Math.Round((DateTime.Now - started).TotalSeconds, 1),
                ["result"] = Compact(r)
            };
            return r;
        }
        finally
        {
            BusyWith = null;
            _gate.Release();
            ctx.ExtensionStateChanged();
        }
    }

    public Task<JsonObject> PullAsync(bool force) => RunAsync("pull", true, p => p.Ops.PullAsync(force, CancellationToken.None, m => ctx.Log("OK", m)));

    public Task<JsonObject> PushAsync(Guid? clientId = null) => RunAsync("push", true, async p =>
    {
        var r = await p.Ops.PushAsync(CancellationToken.None, m => ctx.Log("OK", m));
        if (r["status"]?.ToString() == "locked")
            Defer(p, r, r["loaded"]?.GetValue<bool>() == true ? "apply" : "push", null);
        else if (r["ok"]?.GetValue<bool>() == true) CompleteDeferred(p.Client.Id);
        return r;
    }, clientId);

    public Task<JsonObject> RollbackAsync(string? backup, Guid? clientId = null) => RunAsync("rollback", true, async p =>
    {
        var r = await p.Ops.RollbackAsync(backup, CancellationToken.None, m => ctx.Log("OK", m));
        if (r["status"]?.ToString() == "locked")
            Defer(p, r, r["loaded"]?.GetValue<bool>() == true ? "apply" : "rollback", r["backup"]?.ToString());
        else if (r["ok"]?.GetValue<bool>() == true)
        {
            CompleteDeferred(p.Client.Id);
            // Локальная папка — снова как в базе, если в ней не было неотправленных правок.
            if (p.Ops.GetLocalChanges()?.Any != true)
            {
                var pull = await p.Ops.PullAsync(true, CancellationToken.None);
                r["localFolderRefreshed"] = pull["ok"]?.GetValue<bool>() == true;
            }
            else r["localFolderRefreshed"] = false;
        }
        return r;
    }, clientId);

    private Task<JsonObject> ApplyAsync(Guid clientId) => RunAsync("apply", true, async p =>
    {
        var r = await p.Ops.ApplyAsync(CancellationToken.None, m => ctx.Log("OK", m));
        if (r["ok"]?.GetValue<bool>() == true) CompleteDeferred(p.Client.Id);
        return r;
    }, clientId);

    public async Task<JsonObject> ListBackupsAsync()
    {
        var (p, error) = await PrepareAsync(false, false);
        if (p is null) return new JsonObject { ["ok"] = false, ["error"] = error };
        return new JsonObject
        {
            ["ok"] = true,
            ["client"] = p.Client.Name,
            ["extension"] = p.Client.ExtensionName,
            ["folder"] = p.Ops.BackupsDir,
            ["backups"] = new JsonArray(p.Ops.ListBackups().Select(b => (JsonNode)new JsonObject
            {
                ["name"] = b.Name,
                ["createdAt"] = b.CreatedAt.ToString("s"),
                ["sizeKb"] = b.Size / 1024
            }).ToArray())
        };
    }

    public async Task<JsonObject> LocalStateAsync()
    {
        var (p, _) = await PrepareAsync(false, false);
        if (p is null) return [];
        var changes = Directory.Exists(p.Folder) ? p.Ops.GetLocalChanges() : null;
        return new JsonObject
        {
            ["extensionFolder"] = p.Folder,
            ["extensionFolderHasFiles"] = Directory.Exists(p.Folder) && Directory.EnumerateFiles(p.Folder, "*", SearchOption.AllDirectories).Any(),
            ["pulled"] = File.Exists(p.Ops.SnapshotPath),
            ["localChanges"] = changes is null ? null : ExtensionOps.ChangesJson(changes),
            ["backups"] = p.Ops.ListBackups().Count,
            ["deferredPending"] = Queue.Load().Count(i => i.Status == "pending" && i.ClientId == p.Client.Id),
            ["busy"] = BusyWith
        };
    }

    // ---------- отложенная очередь ----------

    private void Defer(Prepared p, JsonObject r, string kind, string? backup)
    {
        var item = Queue.Enqueue(p.Client.Id, p.Client.Name, p.Client.ExtensionName, kind, r["error"]?.ToString() ?? "база занята", 10, backup);
        r["deferred"] = DeferredJson(item);
        r["message"] = $"База занята — пользователей не отключаем. Операция «{KindTitle(kind)}» поставлена в очередь WideS: повтор каждые {item.IntervalMinutes} мин, " +
                       $"следующая попытка в {item.NextAttemptAt:HH:mm}. Состояние — deferred_status.";
        ctx.Log("WARN", $"Отложено ({KindTitle(kind)}), повтор в {item.NextAttemptAt:HH:mm}: {r["error"]}");
    }

    private void CompleteDeferred(Guid clientId)
    {
        var items = Queue.Load();
        var changed = false;
        foreach (var i in items.Where(i => i.ClientId == clientId && i.Status == "pending"))
        {
            i.Status = "done";
            i.DoneAt = DateTime.Now;
            changed = true;
        }
        if (changed) Queue.Save(items);
    }

    public static string KindTitle(string kind) => kind switch
    {
        "push" => "загрузка и применение",
        "rollback" => "откат",
        _ => "применение"
    };

    public static JsonObject DeferredJson(DeferredItem i) => new()
    {
        ["id"] = i.Id.ToString(),
        ["client"] = i.ClientName,
        ["extension"] = i.Extension,
        ["kind"] = i.Kind,
        ["backup"] = i.BackupName,
        ["status"] = i.Status,
        ["createdAt"] = i.CreatedAt.ToString("s"),
        ["nextAttemptAt"] = i.Status == "pending" ? i.NextAttemptAt.ToString("s") : null,
        ["intervalMinutes"] = i.IntervalMinutes,
        ["attempts"] = i.Attempts,
        ["lastError"] = i.LastError,
        ["doneAt"] = i.DoneAt?.ToString("s")
    };

    public JsonObject DeferredStatus() => new()
    {
        ["ok"] = true,
        ["busy"] = BusyWith,
        ["items"] = new JsonArray(Queue.Load().OrderByDescending(i => i.CreatedAt).Select(i => (JsonNode)DeferredJson(i)).ToArray()),
        ["note"] = "Отложенные операции повторяет WideS, пока подключён агент этого клиента. Пользователей 1С не отключаем."
    };

    /// <summary>Повтор одной отложенной операции (по таймеру или кнопкой «Повторить сейчас»).</summary>
    public async Task<JsonObject> RetryAsync(Guid itemId)
    {
        var item = Queue.Load().FirstOrDefault(i => i.Id == itemId && i.Status == "pending");
        if (item is null) return new JsonObject { ["ok"] = false, ["error"] = "Операция не найдена." };
        var r = item.Kind switch
        {
            "push" => await PushAsync(item.ClientId),
            "rollback" => await RollbackAsync(item.BackupName, item.ClientId),
            _ => await ApplyAsync(item.ClientId)
        };
        var items = Queue.Load();
        var cur = items.FirstOrDefault(i => i.Id == itemId);
        if (cur is not null)
        {
            cur.Attempts++;
            cur.LastAttemptAt = DateTime.Now;
            var ok = r["ok"]?.GetValue<bool>() == true || r["status"]?.ToString() == "no-changes";
            if (ok)
            {
                cur.Status = "done";
                cur.DoneAt = DateTime.Now;
            }
            else
            {
                cur.LastError = r["error"]?.ToString() ?? "";
                cur.NextAttemptAt = DateTime.Now.AddMinutes(Math.Max(1, cur.IntervalMinutes));
            }
            Queue.Save(items);
        }
        ctx.ExtensionStateChanged();
        return r;
    }

    public void RemoveDeferred(Guid itemId)
    {
        var items = Queue.Load();
        items.RemoveAll(i => i.Id == itemId);
        Queue.Save(items);
        ctx.ExtensionStateChanged();
    }

    /// <summary>Таймер: повторить подошедшие по времени операции подключённого клиента.</summary>
    public async Task RetryDueAsync(Guid connectedClientId)
    {
        if (BusyWith is not null) return;
        var due = Queue.Load().FirstOrDefault(i => i.Status == "pending" && i.ClientId == connectedClientId && i.NextAttemptAt <= DateTime.Now);
        if (due is not null) await RetryAsync(due.Id);
    }

    private static JsonNode Compact(JsonObject r)
    {
        var c = (JsonObject)r.DeepClone();
        if (c["log"] is JsonNode log && log.ToString().Length > 3000) c["log"] = log.ToString()[..3000] + "…";
        c.Remove("zipBase64");
        c.Remove("cfeBase64");
        return c;
    }

    public static McpToolResult ToMcp(JsonObject r)
    {
        var c = Compact(r);
        return r["status"]?.ToString() == "error" || (r["ok"]?.GetValue<bool>() != true && r["status"] is null)
            ? new McpToolResult(c.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), true)
            : McpToolResult.Json(c);
    }
}

/// <summary>Инструменты MCP для расширения: pull_extension, push_extension, rollback_extension, list_backups, deferred_status.</summary>
public static class BridgeExtensionTools
{
    private static JsonObject Schema(params (string Name, string Type, string Description)[] props)
    {
        var p = new JsonObject();
        foreach (var (name, type, description) in props) p[name] = new JsonObject { ["type"] = type, ["description"] = description };
        return new JsonObject { ["type"] = "object", ["properties"] = p };
    }

    private static async Task<McpToolResult> Wait(Task<JsonObject> op, CancellationToken ct)
    {
        try { return BridgeExtensionService.ToMcp(await op.WaitAsync(ct)); }
        catch (OperationCanceledException) { return McpToolResult.Error("Ожидание прервано; операция продолжается в WideS — результат смотрите в bridge_status (lastOperation)."); }
    }

    public static IEnumerable<IMcpTool> Create(BridgeExtensionService svc) =>
    [
        new DelegateMcpTool("pull_extension",
            "Выгрузить привязанное расширение из базы 1С клиента в локальную папку расширения (XML/BSL, иерархический формат конфигуратора). " +
            "Пустая папка заполняется; при неотправленных локальных правках pull отказывается, если не передан force=true (правки будут потеряны).",
            Schema(("force", "boolean", "Перезаписать локальные неотправленные изменения")),
            (a, ct) => Wait(svc.PullAsync(a.ValueKind == JsonValueKind.Object && a.TryGetProperty("force", out var f) && f.ValueKind == JsonValueKind.True), ct)),
        new DelegateMcpTool("push_extension",
            "Отправить изменённые файлы локальной папки в привязанное расширение: резервная копия .cfe → загрузка (частичная, иначе полная) → обновление конфигурации БД. " +
            "status: applied | no-changes | locked (база занята — операция поставлена в отложенную очередь, пользователей не отключаем) | error.",
            DelegateMcpTool.NoArgs(),
            (_, ct) => Wait(svc.PushAsync(), ct)),
        new DelegateMcpTool("rollback_extension",
            "Откатить привязанное расширение из резервной копии .cfe (по умолчанию — последней, см. list_backups) и применить. После отката локальная папка обновляется из базы, если в ней не было неотправленных правок.",
            Schema(("backup", "string", "Имя резервной копии из list_backups (необязательно)")),
            (a, ct) => Wait(svc.RollbackAsync(a.ValueKind == JsonValueKind.Object && a.TryGetProperty("backup", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString() : null), ct)),
        new DelegateMcpTool("list_backups",
            "Резервные копии привязанного расширения (.cfe), которые WideS делает перед каждой загрузкой. Хранятся на этом компьютере, последние 10.",
            DelegateMcpTool.NoArgs(),
            async (_, _) => BridgeExtensionService.ToMcp(await svc.ListBackupsAsync())),
        new DelegateMcpTool("deferred_status",
            "Отложенные операции (база была занята): что ждёт, когда следующая попытка, последняя ошибка.",
            DelegateMcpTool.NoArgs(),
            (_, _) => Task.FromResult(McpToolResult.Json(svc.DeferredStatus())))
    ];
}
