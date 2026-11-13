using System.Text.Json.Nodes;
using WideS.BridgeAgent.Core;

namespace DevCockpit;

/// <summary>Снимок состояния моста (без пароля и ключа).</summary>
public sealed record BridgeSnapshot(BridgeClientItem? Client, BridgeLink? Link, JsonNode? AgentStatus, DateTime? StatusAt);

/// <summary>То, что операциям моста нужно от WideS. Реализует MainWindow (данные живут в UI-потоке).</summary>
public interface IBridgeContext
{
    Task<BridgeSnapshot> GetSnapshotAsync();
    void Log(string status, string message);
    /// <summary>Папка расширения клиента; если не задана — создаёт папку по умолчанию и сохраняет её в карточке.</summary>
    Task<string> EnsureExtensionFolderAsync(Guid clientId);
    /// <summary>Изменилось состояние операций/очереди — обновить раздел.</summary>
    void ExtensionStateChanged();
    /// <summary>Текст прогресса выгрузки конфигурации (null — завершено).</summary>
    void DumpProgressChanged(string? text);
    /// <summary>Запомнить в карточке клиента последнюю выгрузку конфигурации из базы.</summary>
    Task SaveMetadataDumpAsync(Guid clientId, string folder, string config, string version, DateTime dumpedAt);
}

public static class BridgeHints
{
    public const string NotConnectedHint =
        "Нет подключения к агенту. На сервере клиента запустите WideS.BridgeAgent.exe и нажмите «Подключиться» — " +
        "строка wides-bridge:// попадёт в буфер обмена, и WideS подключится сам.";
}
