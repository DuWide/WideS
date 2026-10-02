using System.Security.Cryptography;
using System.Text;

namespace WideS.BridgeAgent.Core;

/// <summary>Случайный ключ сессии агента (живёт только в памяти) и проверка за постоянное время.</summary>
public sealed class SessionKey
{
    public const string HeaderName = "X-WideS-Key";
    private const int MinLength = 32;

    public string Value { get; }

    public SessionKey(string value)
    {
        if (!IsWellFormed(value)) throw new ArgumentException("Некорректный ключ сессии.", nameof(value));
        Value = value;
    }

    /// <summary>32 случайных байта в base64url (43 символа).</summary>
    public static SessionKey Generate() =>
        new(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_'));

    public static bool IsWellFormed(string? key)
    {
        if (key is null || key.Length < MinLength || key.Length > 256) return false;
        foreach (var ch in key)
            if (!(char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_')) return false;
        return true;
    }

    public bool Matches(string? candidate)
    {
        if (candidate is null) return false;
        var a = Encoding.UTF8.GetBytes(Value);
        var b = Encoding.UTF8.GetBytes(candidate.Trim());
        return CryptographicOperations.FixedTimeEquals(a, b);
    }
}
