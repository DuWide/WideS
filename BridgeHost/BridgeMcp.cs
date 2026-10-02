using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using WideS.BridgeAgent.Core;
using WideS.BridgeAgent.Core.Mcp;

namespace DevCockpit;

/// <summary>Снимок состояния моста для инструментов MCP (без пароля и ключа).</summary>
public sealed record BridgeSnapshot(BridgeClientItem? Client, BridgeLink? Link, JsonNode? AgentStatus, DateTime? StatusAt);

/// <summary>
/// То, что инструментам MCP нужно от WideS. Реализует MainWindow (данные живут в UI-потоке).
/// Будущие инструменты (pull/push/apply/rollback/журнал/запрос/очередь) берут отсюда клиента и ссылку на агента.
/// </summary>
public interface IBridgeContext
{
    Task<BridgeSnapshot> GetSnapshotAsync();
    void Log(string status, string message);
    /// <summary>Папка расширения клиента; если не задана — создаёт папку по умолчанию и сохраняет её в карточке.</summary>
    Task<string> EnsureExtensionFolderAsync(Guid clientId);
    /// <summary>Изменилось состояние операций/очереди — обновить раздел.</summary>
    void ExtensionStateChanged();
    /// <summary>Текст прогресса выгрузки конфигурации (null — завершено).</summary>
    void DumpProgressChanged(string? text);
    /// <summary>Запомнить в карточке клиента последнюю выгрузку конфигурации из базы.</summary>
    Task SaveMetadataDumpAsync(Guid clientId, string folder, string config, string version, DateTime dumpedAt);
}

public static class BridgeMcpTools
{
    public static McpToolRegistry CreateRegistry(IBridgeContext ctx, BridgeExtensionService svc)
    {
        var r = new McpToolRegistry()
            .Register(new BridgeStatusTool(ctx, svc))
            .Register(new ListExtensionsTool(ctx));
        foreach (var t in BridgeExtensionTools.Create(svc)) r.Register(t);
        return r;
    }

    internal static JsonObject ClientJson(BridgeClientItem c) => new()
    {
        ["name"] = c.Name,
        ["base"] = c.IsServerBase
            ? new JsonObject { ["kind"] = "server", ["server"] = c.Server, ["ref"] = c.BaseRef }
            : new JsonObject { ["kind"] = "file", ["path"] = c.FilePath },
        ["login"] = c.Login,
        ["extension"] = c.ExtensionName,
        ["extensionFolder"] = c.ExtensionFolder,
        ["extensionFolderExists"] = !string.IsNullOrWhiteSpace(c.ExtensionFolder) && Directory.Exists(c.ExtensionFolder),
        ["metadataSource"] = c.MetadataFromBase ? "base" : "folder",
        ["metadataFolder"] = c.EffectiveMetadataFolder,
        ["metadataFolderExists"] = !string.IsNullOrWhiteSpace(c.EffectiveMetadataFolder) && Directory.Exists(c.EffectiveMetadataFolder),
        ["metadataConfig"] = c.MetadataFromBase && c.MetadataConfigName.Length > 0
            ? new JsonObject { ["name"] = c.MetadataConfigName, ["version"] = c.MetadataConfigVersion, ["dumpedAt"] = c.MetadataDumpedAt?.ToString("s") }
            : null
    };

    internal const string NotConnectedHint =
        "Нет подключения к агенту. На сервере клиента запустите WideS.BridgeAgent.exe и нажмите «Подключиться» — " +
        "строка wides-bridge:// попадёт в буфер обмена, и WideS подключится сам.";
}

/// <summary>bridge_status — активный клиент, база, расширение, состояние агента и локальные папки.</summary>
public sealed class BridgeStatusTool(IBridgeContext ctx, BridgeExtensionService svc) : IMcpTool
{
    public string Name => "bridge_status";
    public string Description =>
        "Состояние 1С-моста WideS: активный клиент, база 1С, привязанное расширение, подключён ли агент на сервере клиента " +
        "(версии платформ, COM-коннектор), локальная папка расширения (её правите и отправляете push_extension), " +
        "metadataFolder — папка с метаданными основной конфигурации (только чтение; если её нет — dump_base_config), резервные копии, отложенные операции, результат последней операции.";
    public JsonObject InputSchema => DelegateMcpTool.NoArgs();

    public async Task<McpToolResult> CallAsync(JsonElement arguments, CancellationToken ct)
    {
        var s = await ctx.GetSnapshotAsync();
        var result = new JsonObject
        {
            ["connected"] = false,
            ["client"] = s.Client is null ? null : BridgeMcpTools.ClientJson(s.Client)
        };
        if (s.Client is null)
        {
            result["hint"] = "В WideS не выбран клиент: раздел «1С-мост» → добавьте или выберите клиента.";
            return McpToolResult.Json(result);
        }
        var local = await svc.LocalStateAsync();
        result["extensionWork"] = local;
        var md = s.Client.EffectiveMetadataFolder;
        result["metadataFolder"] = string.IsNullOrWhiteSpace(md) || !Directory.Exists(md) ? null : md;
        result["metadata"] = !string.IsNullOrWhiteSpace(md) && Directory.Exists(md)
            ? $"Метаданные основной конфигурации читайте из {md} (только чтение)."
            : s.Client.MetadataFromBase
                ? "Выгрузки конфигурации из базы ещё нет — вызовите dump_base_config."
                : "Папка «Моя выгрузка» не указана или не найдена (карточка клиента в WideS); можно выбрать «Выгрузить из базы».";
        result["lastOperation"] = svc.LastOperation?.DeepClone();
        result["workflow"] = "pull_extension → правка файлов в extensionFolder → push_extension (резервная копия, загрузка, применение) → при необходимости rollback_extension.";
        if (s.Link is null)
        {
            result["hint"] = BridgeMcpTools.NotConnectedHint;
            return McpToolResult.Json(result);
        }

        result["tunnelHost"] = s.Link.Host;
        try
        {
            var status = await BridgeAgentClient.GetStatusAsync(s.Link, ct);
            result["connected"] = true;
            result["agent"] = status.DeepClone();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            result["agentError"] = ex.Message;
            result["lastAgentStatus"] = s.AgentStatus?.DeepClone();
            result["lastStatusAt"] = s.StatusAt?.ToString("s");
            result["hint"] = BridgeMcpTools.NotConnectedHint;
        }
        return McpToolResult.Json(result);
    }
}

/// <summary>list_extensions — расширения, установленные в базе активного клиента (через COM-коннектор агента).</summary>
public sealed class ListExtensionsTool(IBridgeContext ctx) : IMcpTool
{
    public string Name => "list_extensions";
    public string Description =>
        "Список расширений конфигурации в базе 1С активного клиента (имя, версия, активно, безопасный режим, защита от опасных действий, назначение). " +
        "Поле boundExtension — расширение, с которым работаем.";
    public JsonObject InputSchema => DelegateMcpTool.NoArgs();

    public async Task<McpToolResult> CallAsync(JsonElement arguments, CancellationToken ct)
    {
        var s = await ctx.GetSnapshotAsync();
        if (s.Client is null) return McpToolResult.Error("В WideS не выбран клиент (раздел «1С-мост»).");
        if (s.Link is null) return McpToolResult.Error(BridgeMcpTools.NotConnectedHint);
        try
        {
            var json = await BridgeAgentClient.ListExtensionsAsync(s.Link, s.Client, ct);
            ctx.Log("OK", $"MCP list_extensions: {s.Client.Name}");
            return McpToolResult.Json(new JsonObject
            {
                ["client"] = s.Client.Name,
                ["boundExtension"] = s.Client.ExtensionName,
                ["extensions"] = json["extensions"]?.DeepClone()
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            ctx.Log("ERR", $"MCP list_extensions: {ex.Message}");
            return McpToolResult.Error("Не удалось получить список расширений: " + ex.Message);
        }
    }
}

/// <summary>Локальный MCP-сервер WideS на фиксированном порту (только 127.0.0.1 и [::1]).</summary>
public sealed class BridgeMcpHost : IAsyncDisposable
{
    public const int DefaultPort = 47821;
    private MiniHttpServer? _server;

    public int Port { get; private set; }
    public bool IsRunning => _server is not null;
    public string Url => $"http://localhost:{Port}{McpEndpoint.Path}";

    public static string AppVersion =>
        (typeof(BridgeMcpHost).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0")
        .Split('+')[0];

    public static string CursorConfigJson(int port) =>
        "{\n  \"mcpServers\": {\n    \"" + CursorMcpConfig.ServerKey + "\": {\n      \"url\": \"" + CursorMcpConfig.Url(port) + "\"\n    }\n  }\n}";

    public async Task StartAsync(McpToolRegistry registry, int port)
    {
        await StopAsync();
        var endpoint = new McpEndpoint(registry, "wides-1c-bridge", AppVersion,
            "Инструменты 1С-моста WideS. Начинайте с bridge_status: там активный клиент, расширение и пути к локальным папкам.");
        var server = new MiniHttpServer(null, endpoint.HandleAsync, port, alsoIPv6Loopback: true);
        server.Start(); // SocketException, если порт занят
        _server = server;
        Port = port;
    }

    public async Task StopAsync()
    {
        var s = _server;
        _server = null;
        if (s is not null) await s.DisposeAsync();
    }

    public ValueTask DisposeAsync() => new(StopAsync());
}
