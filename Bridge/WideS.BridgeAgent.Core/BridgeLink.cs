namespace WideS.BridgeAgent.Core;

/// <summary>
/// Строка, которую агент кладёт в буфер обмена RDP/AnyDesk: <c>wides-bridge://&lt;tunnel-host&gt;#&lt;key&gt;</c>.
/// WideS на ПК разработчика разбирает её тем же классом.
/// </summary>
public sealed record BridgeLink(string Host, string Key)
{
    public const string Scheme = "wides-bridge://";

    public string BaseUrl => "https://" + Host;

    public override string ToString() => Scheme + Host + "#" + Key;

    public static BridgeLink Create(string hostOrUrl, string key)
    {
        var host = NormalizeHost(hostOrUrl);
        if (host is null) throw new ArgumentException("Некорректный адрес туннеля.", nameof(hostOrUrl));
        if (!SessionKey.IsWellFormed(key)) throw new ArgumentException("Некорректный ключ сессии.", nameof(key));
        return new BridgeLink(host, key);
    }

    /// <summary>Ищет строку моста в произвольном тексте буфера (с пробелами, переводами строк и т.п.).</summary>
    public static bool TryParse(string? text, out BridgeLink? link)
    {
        link = null;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim();
        var start = s.IndexOf(Scheme, StringComparison.OrdinalIgnoreCase);
        if (start < 0) return false;
        s = s[(start + Scheme.Length)..];
        var end = s.IndexOfAny([' ', '\t', '\r', '\n', '"', '\'', '<', '>']);
        if (end >= 0) s = s[..end];

        var hash = s.IndexOf('#');
        if (hash <= 0 || hash == s.Length - 1) return false;
        var host = NormalizeHost(s[..hash]);
        var key = s[(hash + 1)..];
        if (host is null || !SessionKey.IsWellFormed(key)) return false;
        link = new BridgeLink(host, key);
        return true;
    }

    private static string? NormalizeHost(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = value.Trim();
        if (v.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) v = v[8..];
        else if (v.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) v = v[7..];
        v = v.TrimEnd('/').ToLowerInvariant();
        if (v.Length is 0 or > 253) return null;
        foreach (var ch in v)
            if (!(char.IsAsciiLetterOrDigit(ch) || ch is '-' or '.' or ':')) return null;
        return Uri.CheckHostName(v.Split(':')[0]) == UriHostNameType.Dns ? v : null;
    }
}
