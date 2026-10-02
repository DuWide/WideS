using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WideS.BridgeAgent.Core.Mcp;

/// <summary>
/// Инструмент MCP. Новые инструменты моста (pull/push/apply/rollback/журнал регистрации/запрос/отложенная очередь)
/// добавляются отдельным классом и регистрируются в <see cref="McpToolRegistry"/> — сервер менять не нужно.
/// </summary>
public interface IMcpTool
{
    string Name { get; }
    string Description { get; }
    /// <summary>JSON Schema аргументов (type: object).</summary>
    JsonObject InputSchema { get; }
    Task<McpToolResult> CallAsync(JsonElement arguments, CancellationToken ct);
}

public sealed record McpToolResult(string Text, bool IsError = false)
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static McpToolResult Json(JsonNode? node) => new(node?.ToJsonString(JsonOptions) ?? "null");
    public static McpToolResult Error(string message) => new(message, true);
}

/// <summary>Инструмент из делегата — для простых случаев.</summary>
public sealed class DelegateMcpTool(string name, string description, JsonObject inputSchema,
    Func<JsonElement, CancellationToken, Task<McpToolResult>> call) : IMcpTool
{
    public string Name => name;
    public string Description => description;
    public JsonObject InputSchema => inputSchema;
    public Task<McpToolResult> CallAsync(JsonElement arguments, CancellationToken ct) => call(arguments, ct);

    /// <summary>Схема без аргументов.</summary>
    public static JsonObject NoArgs() => new() { ["type"] = "object", ["properties"] = new JsonObject() };
}

public sealed class McpToolRegistry
{
    private readonly Dictionary<string, IMcpTool> _tools = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public McpToolRegistry Register(IMcpTool tool)
    {
        lock (_gate) _tools[tool.Name] = tool;
        return this;
    }

    public IReadOnlyList<IMcpTool> All()
    {
        lock (_gate) return _tools.Values.OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
    }

    public bool TryGet(string name, out IMcpTool tool)
    {
        lock (_gate) return _tools.TryGetValue(name, out tool!);
    }
}
