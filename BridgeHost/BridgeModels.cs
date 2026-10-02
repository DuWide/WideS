namespace DevCockpit;

/// <summary>Клиент 1С-моста: база у клиента, учётка 1С (пароль DPAPI), привязанное расширение и локальные папки.</summary>
public sealed class BridgeClientItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    /// <summary>"File" — файловая база, "Server" — клиент-серверная (Srvr/Ref).</summary>
    public string BaseKind { get; set; } = "File";
    public string FilePath { get; set; } = "";
    public string Server { get; set; } = "";
    public string BaseRef { get; set; } = "";
    public string Login { get; set; } = "";
    public string EncryptedPassword { get; set; } = "";
    public string ExtensionName { get; set; } = "";
    /// <summary>Папка с выгрузкой конфигурации базы (метаданные для Cursor).</summary>
    public string ConfigDumpFolder { get; set; } = "";
    /// <summary>Локальная рабочая папка расширения (исходники, которые правит Cursor).</summary>
    public string ExtensionFolder { get; set; } = "";
    public string Comment { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public bool IsServerBase => string.Equals(BaseKind, "Server", StringComparison.OrdinalIgnoreCase);

    public string BaseDisplay => IsServerBase
        ? $"Сервер: {Server} / {BaseRef}"
        : $"Файловая: {FilePath}";

    public BridgeClientItem Clone() => (BridgeClientItem)MemberwiseClone();

    public override string ToString() => string.IsNullOrWhiteSpace(Name) ? "(без названия)" : Name;
}

public sealed class BridgeStoreData
{
    public List<BridgeClientItem> Clients { get; set; } = [];
    /// <summary>Выбранный (активный) клиент — к нему подключается строка моста из буфера.</summary>
    public Guid? SelectedClientId { get; set; }
}
