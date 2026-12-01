using System.Security.Cryptography;
using System.Text;

namespace DevCockpit;

internal static class RdpHelper
{
    private static readonly byte[] PasswordEntropy = [0x01, 0x00, 0x00, 0x00];
    private static readonly UnicodeEncoding RdpEncoding = new(false, false);

    public static (string Host, int Port) ParseAddress(string address)
    {
        address = address.Trim();
        if (string.IsNullOrWhiteSpace(address))
        {
            return ("", 3389);
        }

        var host = address;
        var port = 3389;
        if (address.Contains(':'))
        {
            var parts = address.Split(':', 2);
            host = parts[0].Trim();
            if (parts.Length > 1 && int.TryParse(parts[1].Trim(), out var parsedPort) && parsedPort > 0)
            {
                port = parsedPort;
            }
        }

        return (host, port);
    }

    public static (string Username, string Domain) SplitLogin(string login)
    {
        login = login.Trim();
        if (string.IsNullOrWhiteSpace(login))
        {
            return ("", "");
        }

        var slash = login.IndexOf('\\');
        if (slash > 0)
        {
            return (login[(slash + 1)..], login[..slash]);
        }

        var at = login.IndexOf('@');
        if (at > 0)
        {
            return (login[..at], login[(at + 1)..]);
        }

        return (login, "");
    }

    public static string EncodePassword(string password)
    {
        var data = Encoding.Unicode.GetBytes(password + "\0");
        if (data.Length % 2 != 0)
        {
            data = data.Concat(new byte[] { 0, 0 }).ToArray();
        }

        var protectedBytes = ProtectedData.Protect(data, PasswordEntropy, DataProtectionScope.CurrentUser);
        for (var i = 0; i + 1 < protectedBytes.Length; i += 2)
        {
            (protectedBytes[i], protectedBytes[i + 1]) = (protectedBytes[i + 1], protectedBytes[i]);
        }

        return Convert.ToBase64String(protectedBytes);
    }

    private static string RdpRoot => Path.Combine(AppPaths.DataDirectory, "rdp");

    /// <summary>
    /// Путь к .rdp для одного запуска: своя подпапка на каждый запуск (одновременные подключения не мешают
    /// друг другу), а имя файла — имя подключения. mstsc берёт заголовок окна из имени файла, поэтому
    /// в панели задач и Alt+Tab видно «WS3 — …», а не GUID.
    /// </summary>
    public static string GetRdpLaunchPath(Guid connectionId, string connectionName)
    {
        SweepOldLaunchFolders();
        var dir = Path.Combine(RdpRoot, $"{connectionId:N}-{DateTime.Now:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..6]}");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, SafeFileName(connectionName) + ".rdp");
    }

    /// <summary>Имя подключения → допустимое имя файла: без запрещённых символов, точек и пробелов по краям.</summary>
    public static string SafeFileName(string? name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder();
        foreach (var ch in (name ?? "").Trim())
        {
            if (invalid.Contains(ch) || char.IsControl(ch)) sb.Append(' ');
            else sb.Append(ch);
        }

        var result = System.Text.RegularExpressions.Regex.Replace(sb.ToString(), @"\s+", " ").Trim().Trim('.', ' ');
        if (result.Length > 60) result = result[..60].TrimEnd('.', ' ');
        var stem = result.Split('.')[0].ToUpperInvariant();
        string[] reserved = ["CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"];
        if (result.Length == 0) return "RDP";
        return reserved.Contains(stem) ? "_" + result : result;
    }

    /// <summary>Удалить файл запуска и его подпапку (если пуста).</summary>
    public static void DeleteLaunchFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
            var dir = Path.GetDirectoryName(path);
            if (dir is not null && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any() &&
                !string.Equals(Path.GetFullPath(dir).TrimEnd('\\'), Path.GetFullPath(RdpRoot).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                Directory.Delete(dir);
            }
        }
        catch
        {
        }
    }

    /// <summary>Подстраховка: папки запусков старше суток (mstsc давно прочитал файл) и пустые папки убираются.</summary>
    private static void SweepOldLaunchFolders()
    {
        try
        {
            if (!Directory.Exists(RdpRoot)) return;
            // Файлы старого формата (rdp\\<id>.rdp, до 2.2.2) старше суток.
            foreach (var file in Directory.EnumerateFiles(RdpRoot, "*.rdp"))
            {
                try { if (File.GetLastWriteTime(file) < DateTime.Now.AddDays(-1)) File.Delete(file); } catch { }
            }

            foreach (var dir in Directory.EnumerateDirectories(RdpRoot))
            {
                try
                {
                    var created = Directory.GetCreationTime(dir);
                    var empty = !Directory.EnumerateFileSystemEntries(dir).Any();
                    // Пустую папку не трогаем первые минуты: в неё может как раз записываться файл другого запуска.
                    if ((empty && created < DateTime.Now.AddMinutes(-5)) || created < DateTime.Now.AddDays(-1)) Directory.Delete(dir, true);
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
    }

    /// <summary>Старое место файла (до 2.2.2): rdp\&lt;id&gt;.rdp.</summary>
    private static string LegacyRdpFilePath(Guid connectionId) => Path.Combine(RdpRoot, $"{connectionId:N}.rdp");

    public static void WriteRdpFile(string path, string host, int port, string login, string? password, bool promptForCredentials = false)
    {
        var (username, domain) = SplitLogin(login);
        var lines = new List<string>
        {
            "screen mode id:i:2",
            "use multimon:i:0",
            "session bpp:i:32",
            "compression:i:1",
            "keyboardhook:i:2",
            "displayconnectionbar:i:1",
            "disable wallpaper:i:1",
            "disable full window drag:i:1",
            "allow desktop composition:i:0",
            "allow font smoothing:i:0",
            "disable menu anims:i:1",
            "bitmapcachepersistenable:i:1",
            "autoreconnection enabled:i:1",
            "authentication level:i:2",
            $"prompt for credentials:i:{(promptForCredentials ? 1 : 0)}",
            "negotiate security layer:i:1",
            "enablecredsspsupport:i:1",
            $"full address:s:{host}"
        };

        if (port != 3389)
        {
            lines.Add($"server port:i:{port}");
        }

        if (!string.IsNullOrWhiteSpace(domain))
        {
            lines.Add($"domain:s:{domain}");
        }

        if (!string.IsNullOrWhiteSpace(username))
        {
            lines.Add($"username:s:{username}");
        }
        else if (!string.IsNullOrWhiteSpace(login))
        {
            lines.Add($"username:s:{login}");
        }

        if (!string.IsNullOrWhiteSpace(password))
        {
            lines.Add($"password 46:b:{EncodePassword(password)}");
        }

        var content = string.Join("\r\n", lines) + "\r\n";
        File.WriteAllText(path, content, RdpEncoding);
    }

    public static void WriteRdpFileWithoutPassword(string path, string host, int port, string login, bool promptForCredentials = false)
    {
        WriteRdpFile(path, host, port, login, null, promptForCredentials);
    }

    public static void DeleteRdpFile(Guid connectionId)
    {
        var legacy = LegacyRdpFilePath(connectionId);
        if (File.Exists(legacy))
        {
            File.Delete(legacy);
        }

        if (!Directory.Exists(RdpRoot)) return;
        foreach (var dir in Directory.EnumerateDirectories(RdpRoot, $"{connectionId:N}-*"))
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
