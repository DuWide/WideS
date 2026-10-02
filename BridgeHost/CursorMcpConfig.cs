using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DevCockpit;

/// <summary>
/// Запись сервера WideS в %USERPROFILE%\.cursor\mcp.json: резервная копия, остальные серверы не трогаем,
/// UTF-8 без BOM, повторный вызов ничего не меняет.
/// </summary>
public static class CursorMcpConfig
{
    public const string ServerKey = "wides-1c-bridge";
    private const string LegacyKey = "wides-1c";

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cursor", "mcp.json");

    public static string Url(int port) => $"http://localhost:{port}/mcp";

    public sealed record Result(bool Changed, string Path, string? BackupPath, string Message);

    /// <summary>Записать/обновить запись. onlyIfPresent — обновлять только если запись уже есть (смена порта).</summary>
    public static Result Apply(int port, string? path = null, bool onlyIfPresent = false)
    {
        path ??= DefaultPath;
        JsonObject root;
        string? original = null;
        if (File.Exists(path))
        {
            original = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(original)) root = [];
            else
            {
                try
                {
                    root = JsonNode.Parse(original, documentOptions: new JsonDocumentOptions
                    {
                        CommentHandling = JsonCommentHandling.Skip,
                        AllowTrailingCommas = true
                    }) as JsonObject ?? throw new InvalidOperationException("в mcp.json не JSON-объект");
                }
                catch (JsonException ex)
                {
                    throw new InvalidOperationException($"mcp.json повреждён ({ex.Message}). Исправьте или удалите файл: {path}", ex);
                }
            }
        }
        else root = [];

        if (root["mcpServers"] is not JsonObject servers)
        {
            if (onlyIfPresent) return new Result(false, path, null, "Записи WideS в mcp.json нет — не трогаю.");
            servers = [];
            root["mcpServers"] = servers;
        }
        if (onlyIfPresent && servers[ServerKey] is null)
            return new Result(false, path, null, "Записи WideS в mcp.json нет — не трогаю.");

        var url = Url(port);
        var alreadyOk = servers[ServerKey] is JsonObject cur && cur.Count == 1 && cur["url"]?.GetValueKind() == JsonValueKind.String &&
                        cur["url"]!.GetValue<string>() == url;
        var legacy = IsOurLegacy(servers[LegacyKey]);
        if (alreadyOk && !legacy)
            return new Result(false, path, null, $"Cursor уже подключён к WideS ({url}).");

        servers[ServerKey] = new JsonObject { ["url"] = url };
        if (legacy) servers.Remove(LegacyKey);

        string? backup = null;
        if (original is not null)
        {
            backup = path + ".wides-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            for (var n = 2; File.Exists(backup); n++) backup = path + ".wides-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + n;
            File.Copy(path, backup);
        }
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var json = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        var tmp = path + ".wides-tmp";
        File.WriteAllText(tmp, json + Environment.NewLine, new UTF8Encoding(false));
        File.Move(tmp, path, true);
        return new Result(true, path, backup, "Готово. Перезапустите Cursor один раз.");
    }

    /// <summary>Старая запись «wides-1c» из этапа 2 — только если она указывает на наш localhost/mcp.</summary>
    private static bool IsOurLegacy(JsonNode? node) =>
        node is JsonObject o && o["url"]?.GetValueKind() == JsonValueKind.String &&
        Uri.TryCreate(o["url"]!.GetValue<string>(), UriKind.Absolute, out var u) &&
        (u.Host is "localhost" or "127.0.0.1") && u.AbsolutePath.TrimEnd('/') == "/mcp";
}
