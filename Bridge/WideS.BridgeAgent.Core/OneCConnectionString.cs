using System.Text;
using System.Text.Json.Serialization;

namespace WideS.BridgeAgent.Core;

/// <summary>Параметры подключения к базе 1С из запроса WideS.</summary>
public sealed class BaseConnectionRequest
{
    /// <summary>Путь к файловой базе (каталог с 1Cv8.1CD).</summary>
    [JsonPropertyName("file")] public string? File { get; set; }
    /// <summary>Сервер 1С (Srvr), например <c>srv1c</c> или <c>srv1c:1541</c>.</summary>
    [JsonPropertyName("server")] public string? Server { get; set; }
    /// <summary>Имя базы на сервере (Ref).</summary>
    [JsonPropertyName("ref")] public string? Ref { get; set; }
    [JsonPropertyName("user")] public string? User { get; set; }
    [JsonPropertyName("password")] public string? Password { get; set; }
    /// <summary>Готовая строка соединения (если указана, остальное не используется, кроме Usr/Pwd).</summary>
    [JsonPropertyName("connectionString")] public string? ConnectionString { get; set; }
}

public static class OneCConnectionString
{
    public static string Build(BaseConnectionRequest r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(r.ConnectionString))
        {
            sb.Append(r.ConnectionString.Trim());
            if (sb[^1] != ';') sb.Append(';');
        }
        else if (!string.IsNullOrWhiteSpace(r.File))
        {
            Append(sb, "File", r.File.Trim());
        }
        else if (!string.IsNullOrWhiteSpace(r.Server) && !string.IsNullOrWhiteSpace(r.Ref))
        {
            Append(sb, "Srvr", r.Server.Trim());
            Append(sb, "Ref", r.Ref.Trim());
        }
        else
        {
            throw new ArgumentException("Укажите file (путь к файловой базе) или server + ref.");
        }

        if (!string.IsNullOrEmpty(r.User)) Append(sb, "Usr", r.User);
        if (!string.IsNullOrEmpty(r.Password)) Append(sb, "Pwd", r.Password);
        return sb.ToString();
    }

    private static void Append(StringBuilder sb, string name, string value) =>
        sb.Append(name).Append("=\"").Append(value.Replace("\"", "\"\"")).Append("\";");
}
