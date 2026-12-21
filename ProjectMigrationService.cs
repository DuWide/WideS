using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace DevCockpit;

public sealed record MigrationReport(
    bool AlreadyMigrated,
    string? BackupPath,
    int NotesMigrated,
    int TasksMigrated,
    int ConnectionsMigrated,
    int DockConnectionsEnabled)
{
    public bool Changed => NotesMigrated > 0 || TasksMigrated > 0 || ConnectionsMigrated > 0 || DockConnectionsEnabled > 0 || !AlreadyMigrated;
}

/// <summary>
/// 3.0: безопасная идемпотентная миграция из раздела «Проекты» в общие разделы Заметок, Задач и Подключений.
/// Перед первым переносом создаёт ровно один свежий ZIP-бэкап (старые backup-pre-v3-*.zip удаляются).
/// </summary>
public static class ProjectMigrationService
{
    private static readonly Regex CompanyServerName = new(@"^WS\s?\d+$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private const string FallbackProjectGroup = "Архив проектов";
    private static readonly string[] BackupFileNames =
    [
        "projects.json",
        "notes.json",
        "tasks.json",
        "connections.json",
        "settings.json",
        "activity.json"
    ];

    public static MigrationReport MigrateIfNeeded(
        string dataDirectory,
        ProjectStoreData projects,
        NotesStoreData notes,
        TasksStoreData tasks,
        ConnectionsStoreData connections,
        ActivityStoreData activity,
        AppSettingsData settings)
    {
        // 3.0.1: старый или повреждённый JSON может содержать null вместо списка или строки.
        projects.Projects ??= [];
        notes.Notes ??= [];
        tasks.Tasks ??= [];
        connections.Connections ??= [];
        activity.Entries ??= [];
        projects.Projects.RemoveAll(p => p is null);
        notes.Notes.RemoveAll(n => n is null);
        tasks.Tasks.RemoveAll(t => t is null);
        connections.Connections.RemoveAll(c => c is null);
        activity.Entries.RemoveAll(e => e is null);
        foreach (var p in projects.Projects) { p.Name ??= ""; }
        foreach (var n in notes.Notes) { n.Title ??= ""; n.Category ??= ""; n.Tags ??= ""; n.Text ??= ""; n.Group ??= ""; n.ImagePath ??= ""; }
        foreach (var t in tasks.Tasks) { t.Title ??= ""; t.Description ??= ""; t.Status ??= ""; t.Group ??= ""; }
        foreach (var c in connections.Connections) { c.Name ??= ""; c.Tags ??= ""; c.Comment ??= ""; c.Group ??= ""; c.Address ??= ""; c.Type ??= ""; }

        var hasUnmigratedNotes = notes.Notes.Any(n => n.WorkspaceId is not null);
        var hasUnmigratedTasks = tasks.Tasks.Any(t => t.WorkspaceId is not null);
        var hasUnmigratedConnections = connections.Connections.Any(c => c.WorkspaceId is not null);
        var needsProjectMigration = !settings.MigratedFromProjectsV3 || hasUnmigratedNotes || hasUnmigratedTasks || hasUnmigratedConnections;
        var needsDockInit = !settings.ShowInDockInitializedV3;

        if (!needsProjectMigration && !needsDockInit)
        {
            return new MigrationReport(true, null, 0, 0, 0, 0);
        }

        string? backupPath = null;
        if (needsProjectMigration && !settings.MigratedFromProjectsV3)
        {
            backupPath = CreatePreV3Backup(dataDirectory);
        }

        var projectNames = new Dictionary<Guid, string>();
        foreach (var p in projects.Projects)
        {
            if (p.Id != Guid.Empty && !projectNames.ContainsKey(p.Id))
            {
                projectNames[p.Id] = string.IsNullOrWhiteSpace(p.Name) ? FallbackProjectGroup : p.Name.Trim();
            }
        }

        int notesMigrated = 0;
        int tasksMigrated = 0;
        int connectionsMigrated = 0;

        foreach (var note in notes.Notes)
        {
            if (note.WorkspaceId is not Guid projectId) continue;
            var groupName = ResolveProjectName(projectNames, projectId);
            if (string.IsNullOrWhiteSpace(note.Group))
            {
                note.Group = groupName;
            }
            if (string.IsNullOrWhiteSpace(note.Category) ||
                note.Category.Equals("Общее", StringComparison.OrdinalIgnoreCase))
            {
                note.Category = groupName;
            }
            note.Tags = AppendTagIfMissing(note.Tags, groupName);
            note.WorkspaceId = null;
            notesMigrated++;
        }

        foreach (var task in tasks.Tasks)
        {
            if (task.WorkspaceId is not Guid projectId) continue;
            var groupName = ResolveProjectName(projectNames, projectId);
            if (string.IsNullOrWhiteSpace(task.Group))
            {
                task.Group = groupName;
            }
            task.WorkspaceId = null;
            tasksMigrated++;
        }

        foreach (var conn in connections.Connections)
        {
            if (conn.WorkspaceId is not Guid projectId) continue;
            var groupName = ResolveProjectName(projectNames, projectId);
            if (string.IsNullOrWhiteSpace(conn.Group))
            {
                conn.Group = groupName;
            }
            conn.WorkspaceId = null;
            connectionsMigrated++;
        }

        int dockEnabled = 0;
        if (needsDockInit)
        {
            dockEnabled = InitializeShowInDock(connections, activity);
            settings.ShowInDockInitializedV3 = true;
        }

        var wasAlready = settings.MigratedFromProjectsV3;
        settings.MigratedFromProjectsV3 = true;

        return new MigrationReport(
            AlreadyMigrated: wasAlready,
            BackupPath: backupPath,
            NotesMigrated: notesMigrated,
            TasksMigrated: tasksMigrated,
            ConnectionsMigrated: connectionsMigrated,
            DockConnectionsEnabled: dockEnabled);
    }

    private static string ResolveProjectName(Dictionary<Guid, string> map, Guid id) =>
        map.TryGetValue(id, out var name) && !string.IsNullOrWhiteSpace(name) ? name : FallbackProjectGroup;

    private static string AppendTagIfMissing(string existingTags, string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return existingTags ?? "";
        var parts = (existingTags ?? "")
            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        if (parts.Any(p => p.Equals(tag, StringComparison.OrdinalIgnoreCase)))
        {
            return string.Join(", ", parts);
        }
        parts.Add(tag);
        return string.Join(", ", parts);
    }

    private static int InitializeShowInDock(ConnectionsStoreData connections, ActivityStoreData activity)
    {
        if (connections.Connections.Count == 0) return 0;
        if (connections.Connections.Any(c => c.ShowInDock))
        {
            return connections.Connections.Count(c => c.ShowInDock);
        }

        var favorites = connections.Connections.Where(c => c.IsFavorite).ToList();
        if (favorites.Count > 0)
        {
            foreach (var c in connections.Connections)
            {
                c.ShowInDock = c.IsFavorite;
            }
            return favorites.Count;
        }

        // Если избранных нет — выбираем топ-7 самых частых (с учётом ConnectCount, журнала activity.json и серверов компании).
        var activityHits = new Dictionary<Guid, int>();
        if (activity.Entries.Count > 0)
        {
            foreach (var c in connections.Connections)
            {
                if (string.IsNullOrWhiteSpace(c.Name)) continue;
                var hits = activity.Entries.Count(e =>
                    !string.IsNullOrWhiteSpace(e.Message) &&
                    e.Message.Contains(c.Name, StringComparison.OrdinalIgnoreCase));
                if (hits > 0) activityHits[c.Id] = hits;
            }
        }

        var top = connections.Connections
            .OrderByDescending(c => c.ConnectCount + activityHits.GetValueOrDefault(c.Id))
            .ThenByDescending(c => IsCompanyServer(c))
            .ThenByDescending(c => c.LastConnectedAt ?? DateTime.MinValue)
            .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(7)
            .Select(c => c.Id)
            .ToHashSet();

        foreach (var c in connections.Connections)
        {
            c.ShowInDock = top.Contains(c.Id);
        }
        return top.Count;
    }

    private static bool IsCompanyServer(ConnectionItem item) =>
        CompanyServerName.IsMatch(item.Name.Trim()) ||
        item.Tags.Contains("компан", StringComparison.OrdinalIgnoreCase);

    private static string? CreatePreV3Backup(string dataDirectory)
    {
        if (string.IsNullOrWhiteSpace(dataDirectory) || !Directory.Exists(dataDirectory))
        {
            return null;
        }

        var existingFiles = BackupFileNames
            .Select(name => Path.Combine(dataDirectory, name))
            .Where(File.Exists)
            .ToList();

        if (existingFiles.Count == 0) return null;

        try
        {
            // Оставляем максимум 1 свежий бэкап (правило Олега против мусора).
            // Сначала собираем новый архив во временный файл: если запись не удалась, прежний бэкап не теряется.
            var zipPath = Path.Combine(dataDirectory, $"backup-pre-v3-{DateTime.Now:yyyyMMdd}.zip");
            var tempPath = zipPath + ".tmp";
            if (File.Exists(tempPath)) File.Delete(tempPath);
            using (var archive = ZipFile.Open(tempPath, ZipArchiveMode.Create))
            {
                foreach (var file in existingFiles)
                {
                    archive.CreateEntryFromFile(file, Path.GetFileName(file), CompressionLevel.Optimal);
                }
            }

            if (File.Exists(zipPath)) File.Delete(zipPath);
            File.Move(tempPath, zipPath);

            // Оставляем максимум 1 свежий бэкап (правило Олега против мусора).
            foreach (var old in Directory.GetFiles(dataDirectory, "backup-pre-v3-*.zip"))
            {
                if (string.Equals(Path.GetFullPath(old), Path.GetFullPath(zipPath), StringComparison.OrdinalIgnoreCase)) continue;
                try { File.Delete(old); } catch { }
            }
            return zipPath;
        }
        catch
        {
            return null;
        }
    }
}
