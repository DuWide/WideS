using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace WideS.BridgeAgent.Services;

public sealed record OneCPlatform(string Version, string Bitness, string BinPath)
{
    public string ComConnectorDll => Path.Combine(BinPath, "comcntr.dll");
    public bool HasComConnector => File.Exists(ComConnectorDll);
    public Version ParsedVersion => System.Version.TryParse(Version, out var v) ? v : new Version(0, 0);
    public override string ToString() => $"{Version} {Bitness}";
}

public static class OneCPlatforms
{
    private static readonly Regex VersionDir = new(@"^\d+\.\d+\.\d+\.\d+$");

    /// <summary>Ищет Program Files\1cv8\&lt;версия&gt;\bin и Program Files (x86)\1cv8\&lt;версия&gt;\bin.</summary>
    public static List<OneCPlatform> Detect()
    {
        var result = new List<OneCPlatform>();
        var roots = new List<(string Root, string Bitness)>();
        if (Environment.Is64BitOperatingSystem)
        {
            var pf64 = Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            roots.Add((pf64, "x64"));
            roots.Add((Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "x86"));
        }
        else
        {
            roots.Add((Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "x86"));
        }

        foreach (var (root, bitness) in roots.DistinctBy(r => r.Root.ToLowerInvariant()))
        {
            var dir = Path.Combine(root, "1cv8");
            if (!Directory.Exists(dir)) continue;
            foreach (var versionDir in Directory.EnumerateDirectories(dir))
            {
                var name = Path.GetFileName(versionDir);
                if (!VersionDir.IsMatch(name)) continue;
                var bin = Path.Combine(versionDir, "bin");
                if (File.Exists(Path.Combine(bin, "1cv8.exe")) || File.Exists(Path.Combine(bin, "comcntr.dll")))
                    result.Add(new OneCPlatform(name, bitness, bin));
            }
        }

        return result.OrderByDescending(p => p.ParsedVersion).ThenBy(p => p.Bitness == "x64" ? 0 : 1).ToList();
    }
}

public enum ComState { Registered, OtherVersion, NotRegistered }

public sealed record ComRegistration(ComState State, string? RegisteredPath)
{
    public string StateCode => State switch
    {
        ComState.Registered => "registered",
        ComState.OtherVersion => "otherVersion",
        _ => "notRegistered"
    };
}

/// <summary>Проверка регистрации V83.COMConnector в реестре нужной разрядности (64- или 32-битное представление).</summary>
public static class ComConnectorRegistry
{
    public const string ProgId = "V83.COMConnector";

    public static string? GetRegisteredPath(string bitness)
    {
        var view = bitness == "x64" ? RegistryView.Registry64 : RegistryView.Registry32;
        using var root = RegistryKey.OpenBaseKey(RegistryHive.ClassesRoot, view);
        using var clsidKey = root.OpenSubKey(ProgId + @"\CLSID");
        if (clsidKey?.GetValue(null) is not string clsid) return null;
        using var inproc = root.OpenSubKey($@"CLSID\{clsid}\InprocServer32");
        return inproc?.GetValue(null) as string;
    }

    public static ComRegistration Check(OneCPlatform platform)
    {
        var path = GetRegisteredPath(platform.Bitness);
        if (string.IsNullOrWhiteSpace(path)) return new ComRegistration(ComState.NotRegistered, null);
        var expanded = Environment.ExpandEnvironmentVariables(path.Trim('"'));
        var same = string.Equals(Path.GetFullPath(expanded), Path.GetFullPath(platform.ComConnectorDll), StringComparison.OrdinalIgnoreCase);
        return new ComRegistration(same && File.Exists(expanded) ? ComState.Registered : ComState.OtherVersion, expanded);
    }

    /// <summary>Выбор платформы: та, чей comcntr уже зарегистрирован (ничего не меняем), иначе самая новая (x64 в приоритете).</summary>
    public static OneCPlatform Choose(IReadOnlyList<OneCPlatform> platforms)
    {
        var withCom = platforms.Where(p => p.HasComConnector).ToList();
        var candidates = withCom.Count > 0 ? withCom : platforms.ToList();
        return candidates.FirstOrDefault(p => Check(p).State == ComState.Registered) ?? candidates[0];
    }

    /// <summary>Регистрирует comcntr.dll через regsvr32 нужной разрядности с запросом UAC. Возвращает текст ошибки или null.</summary>
    public static async Task<string?> RegisterElevatedAsync(OneCPlatform platform)
    {
        var regsvr = platform.Bitness == "x64" || !Environment.Is64BitOperatingSystem
            ? Path.Combine(Environment.SystemDirectory, "regsvr32.exe")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SystemX86), "regsvr32.exe");
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(regsvr, $"/s \"{platform.ComConnectorDll}\"")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
            });
            if (p is null) return "не удалось запустить regsvr32";
            await p.WaitForExitAsync();
            return p.ExitCode == 0 ? null : $"regsvr32 завершился с кодом {p.ExitCode}";
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return "запрос прав администратора (UAC) отклонён";
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }
}
