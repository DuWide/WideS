using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace WideS.BridgeAgent.Core;

/// <summary>Запрос операции с расширением: база + имя расширения + данные операции. Учётка 1С приходит в каждом запросе и нигде не сохраняется.</summary>
public sealed class ExtensionRequest
{
    [JsonPropertyName("base")] public BaseConnectionRequest Base { get; set; } = new();
    [JsonPropertyName("extension")] public string Extension { get; set; } = "";
    /// <summary>Zip с изменёнными файлами (иерархическая выгрузка), base64.</summary>
    [JsonPropertyName("zipBase64")] public string? ZipBase64 { get; set; }
    /// <summary>Относительные пути изменённых/новых файлов внутри zip.</summary>
    [JsonPropertyName("files")] public List<string> Files { get; set; } = [];
    /// <summary>Относительные пути удалённых файлов.</summary>
    [JsonPropertyName("deleted")] public List<string> Deleted { get; set; } = [];
    [JsonPropertyName("apply")] public bool Apply { get; set; } = true;
    /// <summary>Резервная копия расширения (.cfe), base64 — для отката.</summary>
    [JsonPropertyName("cfeBase64")] public string? CfeBase64 { get; set; }
}

/// <summary>Аргументы пакетного запуска конфигуратора (1cv8 DESIGNER ...).</summary>
public static partial class DesignerArgs
{
    [GeneratedRegex(@"^[\p{L}_][\p{L}\p{Nd}_]{0,79}$")]
    private static partial Regex ExtensionNameRegex();

    public static bool IsValidExtensionName(string? name) => name is not null && ExtensionNameRegex().IsMatch(name);

    public static string Quote(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";

    /// <summary>/F "путь" или /S "сервер\база", плюс /N и /P.</summary>
    public static string Connection(BaseConnectionRequest r)
    {
        string target;
        if (!string.IsNullOrWhiteSpace(r.File)) target = "/F " + Quote(r.File.Trim());
        else if (!string.IsNullOrWhiteSpace(r.Server) && !string.IsNullOrWhiteSpace(r.Ref)) target = "/S " + Quote(r.Server.Trim() + "\\" + r.Ref.Trim());
        else throw new ArgumentException("Укажите file (путь к файловой базе) или server + ref.");
        if (!string.IsNullOrEmpty(r.User)) target += " /N " + Quote(r.User);
        if (!string.IsNullOrEmpty(r.Password)) target += " /P " + Quote(r.Password);
        return target;
    }

    private static readonly string[] LockMarkers =
    [
        "заблокирован", "монопольн", "блокировк", "уже запущен", "используется другим", "уже используется",
        "другим пользователем", "exclusive", "locked", "lock "
    ];

    /// <summary>Похоже ли сообщение конфигуратора на занятость базы (монопольный режим, другой конфигуратор и т.п.).</summary>
    public static bool LooksLocked(string? log) =>
        !string.IsNullOrEmpty(log) && LockMarkers.Any(m => log.Contains(m, StringComparison.OrdinalIgnoreCase));
}
