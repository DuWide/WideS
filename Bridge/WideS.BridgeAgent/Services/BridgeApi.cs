using System.Text.Json;
using System.Text.Json.Nodes;
using WideS.BridgeAgent.Core;

namespace WideS.BridgeAgent.Services;

/// <summary>Обработчик HTTP-запросов агента (ключ уже проверен в MiniHttpServer).</summary>
public sealed class BridgeApi(ComHelperHost helpers)
{
    public static string AgentVersion => typeof(BridgeApi).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    public IReadOnlyList<OneCPlatform> Platforms { get; set; } = [];
    public OneCPlatform? Platform { get; set; }
    public ComRegistration? Com { get; set; }
    public bool ComProbeOk { get; set; }
    public string? ComProbeError { get; set; }

    public async Task<BridgeResponse> HandleAsync(BridgeRequest req, CancellationToken ct)
    {
        switch (req.Path.TrimEnd('/').ToLowerInvariant())
        {
            case "/status":
                return req.Method == "GET" ? BridgeResponse.Json(200, StatusJson()) : MethodNotAllowed();
            case "/extensions/list":
                return req.Method == "POST" ? await ListExtensionsAsync(req, ct) : MethodNotAllowed();
            default:
                return Error(404, "Неизвестный адрес: " + req.Path);
        }
    }

    private string StatusJson()
    {
        var o = new JsonObject
        {
            ["ok"] = true,
            ["agentVersion"] = AgentVersion,
            ["machine"] = Environment.MachineName,
            ["platforms"] = new JsonArray(Platforms.Select(p => (JsonNode)new JsonObject
            {
                ["version"] = p.Version,
                ["bitness"] = p.Bitness,
                ["binPath"] = p.BinPath,
                ["hasComConnector"] = p.HasComConnector
            }).ToArray()),
            ["selectedPlatform"] = Platform is null ? null : new JsonObject { ["version"] = Platform.Version, ["bitness"] = Platform.Bitness },
            ["comConnector"] = new JsonObject
            {
                ["state"] = Com?.StateCode,
                ["registeredPath"] = Com?.RegisteredPath,
                ["probeOk"] = ComProbeOk,
                ["probeError"] = ComProbeError
            }
        };
        return o.ToJsonString(JsonOpts);
    }

    private async Task<BridgeResponse> ListExtensionsAsync(BridgeRequest req, CancellationToken ct)
    {
        if (Platform is null || !ComProbeOk) return Error(503, "COM-коннектор 1С не готов на этом сервере.");
        BaseConnectionRequest? body;
        try { body = JsonSerializer.Deserialize<BaseConnectionRequest>(req.BodyText); }
        catch (JsonException) { return Error(400, "Тело запроса должно быть JSON."); }
        if (body is null) return Error(400, "Пустой запрос.");

        string cs;
        try { cs = OneCConnectionString.Build(body); }
        catch (ArgumentException ex) { return Error(400, ex.Message); }

        var result = await helpers.RunAsync(Platform.Bitness, "extensions", cs, TimeSpan.FromMinutes(3), ct);
        var ok = result.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True;
        return BridgeResponse.Json(ok ? 200 : 502, result.GetRawText());
    }

    private static BridgeResponse MethodNotAllowed() => Error(405, "Метод не поддерживается.");

    private static BridgeResponse Error(int status, string message) =>
        BridgeResponse.Json(status, new JsonObject { ["ok"] = false, ["error"] = message }.ToJsonString(JsonOpts));

    private static readonly JsonSerializerOptions JsonOpts = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
}
