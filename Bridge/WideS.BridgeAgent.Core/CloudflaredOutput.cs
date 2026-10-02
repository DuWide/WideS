using System.Text.RegularExpressions;

namespace WideS.BridgeAgent.Core;

/// <summary>Разбор вывода <c>cloudflared tunnel --url ...</c>: ищем адрес quick tunnel.</summary>
public static partial class CloudflaredOutput
{
    [GeneratedRegex(@"https://(?<host>[a-z0-9](?:[a-z0-9-]*[a-z0-9])?\.trycloudflare\.com)", RegexOptions.IgnoreCase)]
    private static partial Regex TunnelUrlRegex();

    public static bool TryGetTunnelHost(string? line, out string host)
    {
        host = "";
        if (string.IsNullOrEmpty(line)) return false;
        var m = TunnelUrlRegex().Match(line);
        if (!m.Success) return false;
        var h = m.Groups["host"].Value.ToLowerInvariant();
        if (h == "api.trycloudflare.com") return false; // служебный адрес из сообщений об ошибках
        host = h;
        return true;
    }

    /// <summary>Строка cloudflared о зарегистрированном соединении с краем Cloudflare (доказательство, что туннель поднят).</summary>
    public static bool IsRegisteredConnection(string? line) =>
        line is not null && line.Contains("Registered tunnel connection", StringComparison.OrdinalIgnoreCase);
}
