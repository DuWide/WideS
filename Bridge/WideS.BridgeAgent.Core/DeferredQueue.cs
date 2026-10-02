using System.Text.Json;

namespace WideS.BridgeAgent.Core;

/// <summary>Отложенная операция: применение/загрузка, которые упёрлись в занятую базу. Повторяется по расписанию до успеха.</summary>
public sealed class DeferredItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ClientId { get; set; }
    public string ClientName { get; set; } = "";
    public string Extension { get; set; } = "";
    /// <summary>push | apply | rollback</summary>
    public string Kind { get; set; } = "apply";
    public string? BackupName { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime NextAttemptAt { get; set; } = DateTime.Now.AddMinutes(10);
    public int IntervalMinutes { get; set; } = 10;
    public int Attempts { get; set; }
    public DateTime? LastAttemptAt { get; set; }
    public string LastError { get; set; } = "";
    /// <summary>pending | done | cancelled</summary>
    public string Status { get; set; } = "pending";
    public DateTime? DoneAt { get; set; }
}

public sealed class DeferredQueue(string path)
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly object _gate = new();

    public List<DeferredItem> Load()
    {
        lock (_gate)
        {
            if (!File.Exists(path)) return [];
            try { return JsonSerializer.Deserialize<List<DeferredItem>>(File.ReadAllText(path), Options) ?? []; }
            catch (JsonException) { return []; }
        }
    }

    public void Save(List<DeferredItem> items)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var keep = items.Where(i => i.Status == "pending" || (i.DoneAt ?? i.CreatedAt) > DateTime.Now.AddDays(-7)).ToList();
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(keep, Options));
            File.Move(path + ".tmp", path, true);
        }
    }

    /// <summary>Добавить или обновить ожидающую операцию для клиента (одна pending-операция на клиента; push важнее apply).</summary>
    public DeferredItem Enqueue(Guid clientId, string clientName, string extension, string kind, string error, int intervalMinutes = 10, string? backupName = null)
    {
        var items = Load();
        var item = items.FirstOrDefault(i => i.ClientId == clientId && i.Status == "pending");
        if (item is null)
        {
            item = new DeferredItem { ClientId = clientId, ClientName = clientName, Extension = extension };
            items.Add(item);
        }
        if (!(item.Kind == "push" && kind == "apply")) item.Kind = kind;
        item.BackupName = backupName ?? item.BackupName;
        item.LastError = error;
        item.IntervalMinutes = intervalMinutes;
        item.NextAttemptAt = DateTime.Now.AddMinutes(intervalMinutes);
        Save(items);
        return item;
    }
}
