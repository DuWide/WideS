using System.Text.Json;
using System.Text.Json.Nodes;
using WideS.BridgeAgent.Core;

namespace WideS.BridgeAgent.Services;

/// <summary>Обработчик HTTP-запросов агента (ключ уже проверен в MiniHttpServer).</summary>
public sealed class BridgeApi(ComHelperHost helpers)
{
    private readonly JobRunner _jobs = new();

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
            case "/jobs/result":
                {
                    if (req.Method != "POST") return MethodNotAllowed();
                    var id = JsonNode.Parse(req.BodyText)?["jobId"]?.GetValue<string>();
                    return id is null ? Error(400, "Нет jobId.") : BridgeResponse.Json(200, _jobs.Result(id).ToJsonString(JsonOpts));
                }
            case "/extension/dump":
            case "/extension/backup":
            case "/extension/load":
            case "/extension/apply":
            case "/extension/restore":
                return req.Method == "POST" ? StartExtensionJob(req) : MethodNotAllowed();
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

    /// <summary>Операции конфигуратора с расширением — фоновым заданием; ответ сразу {ok, jobId}.</summary>
    private BridgeResponse StartExtensionJob(BridgeRequest req)
    {
        if (Platform is null) return Error(503, "Платформа 1С не найдена.");
        ExtensionRequest? body;
        try { body = JsonSerializer.Deserialize<ExtensionRequest>(req.BodyText); }
        catch (JsonException) { return Error(400, "Тело запроса должно быть JSON."); }
        if (body is null) return Error(400, "Пустой запрос.");
        if (!DesignerArgs.IsValidExtensionName(body.Extension)) return Error(400, "Некорректное имя расширения.");
        try { DesignerArgs.Connection(body.Base); }
        catch (ArgumentException ex) { return Error(400, ex.Message); }

        var designer = new DesignerBatch(Platform);
        var path = req.Path.TrimEnd('/').ToLowerInvariant();
        Func<CancellationToken, Task<JsonObject>> work = path switch
        {
            "/extension/dump" => ct => designer.DumpAsync(body, ct),
            "/extension/backup" => ct => designer.BackupAsync(body, ct),
            "/extension/load" => ct => designer.LoadAsync(body, ct),
            "/extension/apply" => ct => designer.ApplyAsync(body, ct),
            _ => ct => designer.RestoreAsync(body, ct)
        };
        var id = _jobs.Start(work);
        return BridgeResponse.Json(200, new JsonObject { ["ok"] = true, ["jobId"] = id }.ToJsonString(JsonOpts));
    }

    private static BridgeResponse MethodNotAllowed() => Error(405, "Метод не поддерживается.");

    private static BridgeResponse Error(int status, string message) =>
        BridgeResponse.Json(status, new JsonObject { ["ok"] = false, ["error"] = message }.ToJsonString(JsonOpts));

    private static readonly JsonSerializerOptions JsonOpts = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
}
