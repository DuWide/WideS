using System.Text.Json;
using System.Text.Json.Nodes;

namespace WideS.BridgeAgent.Core.Mcp;

/// <summary>
/// MCP поверх Streamable HTTP (POST /mcp, ответы JSON; SSE-поток не нужен — уведомлений от сервера пока нет).
/// Без состояния: Mcp-Session-Id не требуется. Запросы с чужим Origin отклоняются (защита от DNS rebinding).
/// </summary>
public sealed class McpEndpoint(McpToolRegistry registry, string serverName, string serverVersion, string? instructions = null)
{
    public const string Path = "/mcp";
    public static readonly string[] SupportedProtocolVersions = ["2025-06-18", "2025-03-26", "2024-11-05"];

    public async Task<BridgeResponse> HandleAsync(BridgeRequest req, CancellationToken ct)
    {
        if (!req.Path.TrimEnd('/').Equals(Path, StringComparison.OrdinalIgnoreCase))
            return BridgeResponse.Json(404, "{\"error\":\"not found\"}");
        if (req.Headers.TryGetValue("origin", out var origin) && !IsLocalOrigin(origin))
            return BridgeResponse.Json(403, "{\"error\":\"origin not allowed\"}");
        if (req.Method != "POST")
            return BridgeResponse.Json(405, "{\"error\":\"use POST\"}");

        JsonNode? payload;
        try { payload = JsonNode.Parse(req.BodyText); }
        catch (JsonException) { return BridgeResponse.Json(400, Error(null, -32700, "Parse error").ToJsonString()); }

        if (payload is JsonArray batch)
        {
            var responses = new JsonArray();
            foreach (var item in batch)
            {
                var r = await HandleMessageAsync(item as JsonObject, ct);
                if (r is not null) responses.Add(r);
            }
            return responses.Count == 0 ? new BridgeResponse(202, "") : BridgeResponse.Json(200, responses.ToJsonString(McpToolResult.JsonOptions));
        }

        var single = await HandleMessageAsync(payload as JsonObject, ct);
        return single is null ? new BridgeResponse(202, "") : BridgeResponse.Json(200, single.ToJsonString(McpToolResult.JsonOptions));
    }

    private static bool IsLocalOrigin(string origin)
    {
        if (string.Equals(origin, "null", StringComparison.OrdinalIgnoreCase)) return false;
        return Uri.TryCreate(origin, UriKind.Absolute, out var u) &&
               (u.Host is "localhost" or "127.0.0.1" or "[::1]" or "::1");
    }

    /// <summary>Возвращает ответ JSON-RPC или null для уведомлений.</summary>
    public async Task<JsonObject?> HandleMessageAsync(JsonObject? msg, CancellationToken ct)
    {
        if (msg is null || msg["jsonrpc"]?.GetValue<string>() != "2.0")
            return Error(null, -32600, "Invalid Request");
        var id = msg["id"]?.DeepClone();
        var method = msg["method"]?.GetValue<string>();
        if (method is null) return id is null ? null : Error(id, -32600, "Invalid Request"); // ответ клиента — игнорируем
        var isNotification = !msg.ContainsKey("id");
        var p = msg["params"] as JsonObject;

        JsonObject? result;
        try
        {
            switch (method)
            {
                case "initialize":
                    result = Initialize(p);
                    break;
                case "ping":
                    result = new JsonObject();
                    break;
                case "tools/list":
                    result = ToolsList();
                    break;
                case "tools/call":
                    var name = p?["name"]?.GetValue<string>();
                    if (string.IsNullOrEmpty(name) || !registry.TryGet(name, out var tool))
                        return isNotification ? null : Error(id, -32602, $"Unknown tool: {name}");
                    result = await CallToolAsync(tool, p?["arguments"], ct);
                    break;
                default:
                    if (method.StartsWith("notifications/", StringComparison.Ordinal)) return null;
                    return isNotification ? null : Error(id, -32601, $"Method not found: {method}");
            }
        }
        catch (Exception ex)
        {
            return isNotification ? null : Error(id, -32603, ex.Message);
        }

        return isNotification ? null : new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };
    }

    private JsonObject Initialize(JsonObject? p)
    {
        var requested = p?["protocolVersion"]?.GetValue<string>();
        var version = requested is not null && SupportedProtocolVersions.Contains(requested) ? requested : SupportedProtocolVersions[0];
        var r = new JsonObject
        {
            ["protocolVersion"] = version,
            ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
            ["serverInfo"] = new JsonObject { ["name"] = serverName, ["version"] = serverVersion }
        };
        if (!string.IsNullOrWhiteSpace(instructions)) r["instructions"] = instructions;
        return r;
    }

    private JsonObject ToolsList() => new()
    {
        ["tools"] = new JsonArray(registry.All().Select(t => (JsonNode)new JsonObject
        {
            ["name"] = t.Name,
            ["description"] = t.Description,
            ["inputSchema"] = t.InputSchema.DeepClone()
        }).ToArray())
    };

    private static async Task<JsonObject> CallToolAsync(IMcpTool tool, JsonNode? args, CancellationToken ct)
    {
        McpToolResult r;
        try
        {
            using var doc = JsonDocument.Parse(args?.ToJsonString() ?? "{}");
            r = await tool.CallAsync(doc.RootElement.Clone(), ct);
        }
        catch (Exception ex)
        {
            r = McpToolResult.Error(ex.Message);
        }
        return new JsonObject
        {
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = r.Text }),
            ["isError"] = r.IsError
        };
    }

    private static JsonObject Error(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["error"] = new JsonObject { ["code"] = code, ["message"] = message }
    };
}
