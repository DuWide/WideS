using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WpfBrush = System.Windows.Media.Brush;
using WpfButton = System.Windows.Controls.Button;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfClipboard = System.Windows.Clipboard;
using WpfMessageBox = System.Windows.MessageBox;
using Forms = System.Windows.Forms;

namespace DevCockpit;

public partial class MainWindow
{
    private string _projectQuery = "";

    private void ShowProjects()
    {
        EnterView("projects");
        _viewScope = "projects";
        var all = _projects.Projects;
        int CountOf(string st) => st == "All" ? all.Count : all.Count(p => p.Status.Equals(st, StringComparison.OrdinalIgnoreCase));
        SetTitle("Проекты", $"{CountOf("Active")} активных · {all.Count} всего");
        SetHeaderActions(PrimaryAction("Новый проект", "plus", AddProject));
        UseFixedContentLayout();

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var host = new ContentControl();
        var scroll = new ScrollViewer
        {
            Content = host,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 8, 8),
            Margin = new Thickness(0, 0, -8, 0)
        };
        Grid.SetRow(scroll, 1);

        WpfTextBox search = null!;
        void Render()
        {
            _projectQuery = search.Text;
            var query = search.Text.Trim();
            var projects = all
                .Where(p => _projectStatusFilter == "All" || p.Status.Equals(_projectStatusFilter, StringComparison.OrdinalIgnoreCase))
                .Where(p => query.Length == 0 ||
                            p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                            p.ProjectFolder.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                            p.Comment.Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(p => p.LastOpenedAt ?? p.CreatedAt)
                .ToList();

            if (projects.Count == 0)
            {
                host.Content = query.Length > 0
                    ? EmptyState("search", "Ничего не найдено", $"Нет проектов по запросу «{query}».")
                    : EmptyState("nav-projects", _projectStatusFilter is "All" or "Active" ? "Проектов пока нет" : "В этом фильтре пусто",
                        "Проект — папка с кодом: WideS откроет её в Cursor, соберёт заметки и подключения в одном месте.",
                        _projectStatusFilter is "All" or "Active" ? PrimaryAction("Новый проект", "plus", AddProject) : null);
                return;
            }

            if (IsTileView(_viewScope))
            {
                var wrap = new WrapPanel { Margin = new Thickness(-6, 0, 0, 0) };
                foreach (var project in projects) wrap.Children.Add(ProjectTile(project));
                host.Content = wrap;
            }
            else
            {
                host.Content = GroupPanel(projects.Select(ProjectRow).Cast<UIElement>(), 56);
            }
        }

        search = SearchBox("Поиск по названию, папке или комментарию…", Render);
        search.Text = _projectQuery;
        void Filter(string st) { _projectStatusFilter = st; ShowProjects(); }
        root.Children.Add(Toolbar(search,
            Segmented(
            [
                new SegmentItem("Активные", _projectStatusFilter == "Active", () => Filter("Active"), Count: CountOf("Active")),
                new SegmentItem("Пауза", _projectStatusFilter == "Paused", () => Filter("Paused"), Count: CountOf("Paused")),
                new SegmentItem("Архив", _projectStatusFilter == "Archive", () => Filter("Archive"), Count: CountOf("Archive")),
                new SegmentItem("Все", _projectStatusFilter == "All", () => Filter("All"))
            ], "Статус проектов"),
            ViewModeSegment(ShowProjects)));
        root.Children.Add(scroll);
        Render();
        ContentHost.Content = root;
    }

    private static string ProjectStatusKey(ProjectProfile p) =>
        p.Status.Equals("Paused", StringComparison.OrdinalIgnoreCase) ? "Paused"
        : p.Status.Equals("Archive", StringComparison.OrdinalIgnoreCase) ? "Archive" : "Active";

    private Border ProjectStatusChip(ProjectProfile project) => ProjectStatusKey(project) switch
    {
        "Paused" => Chip("Пауза"),
        "Archive" => Chip("Архив", "SubtleBrush"),
        _ => Chip("Активный", "AccentBrush", "AccentSoftBgBrush")
    };

    private static string ShortPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "Папка не указана";
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return path.StartsWith(home, StringComparison.OrdinalIgnoreCase) ? "~" + path[home.Length..] : path;
    }

    private (string Label, Action Run)[] ProjectMenu(ProjectProfile project)
    {
        var items = new List<(string, Action)>
        {
            ("Изменить", () => EditProject(project)),
            ("Скопировать в AI", () => { _selectedProject = project; CopyForAiSelected(); }),
            ("Открыть папку дня", () => { _selectedProject = project; OpenWorkday(); }),
            ("Применить шаблон", () => ApplyProjectTemplate(project))
        };
        if (ProjectStatusKey(project) != "Active") items.Add(("Статус: активный", () => SetProjectStatus(project, "Active")));
        if (ProjectStatusKey(project) != "Paused") items.Add(("Статус: пауза", () => SetProjectStatus(project, "Paused")));
        if (ProjectStatusKey(project) != "Archive") items.Add(("В архив", () => SetProjectStatus(project, "Archive")));
        items.Add(("Удалить из WideS", () => DeleteProject(project)));
        items.Add(("Удалить с диска", () => DeleteProjectFromDisk(project)));
        return items.ToArray();
    }

    /// <summary>Строка проекта: плитка | имя + папка | статус, заметки, когда открывал | действия при наведении.</summary>
    private Border ProjectRow(ProjectProfile project)
    {
        var active = ProjectStatusKey(project) == "Active";
        var notes = _notes.Notes.Count(n => n.WorkspaceId == project.Id);
        var meta = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        if (notes > 0)
        {
            var n = MetaText($"{notes} {Plural(notes, "заметка", "заметки", "заметок")}");
            n.Margin = new Thickness(0, 0, 12, 0);
            n.VerticalAlignment = VerticalAlignment.Center;
            meta.Children.Add(n);
        }

        var when = MetaText(UiHelpers.RelativeDays(project.LastOpenedAt));
        when.Margin = new Thickness(0, 0, 12, 0);
        when.VerticalAlignment = VerticalAlignment.Center;
        meta.Children.Add(when);
        meta.Children.Add(ProjectStatusChip(project));

        var subtitle = ShortPath(project.ProjectFolder) + (string.IsNullOrWhiteSpace(project.Comment) ? "" : "  ·  " + project.Comment);
        return EntityRow(
            IconTile("nav-projects", 36, active ? "AccentSoftBgBrush" : "SurfaceRaisedBrush", active ? "AccentBrush" : "IconBrush"),
            project.Name,
            subtitle,
            meta,
            [
                IconButton("layers", () => StartFocusProject(project), "Рабочая область: папка, Cursor и заметки", 28),
                IconButton("folder-open", () => { _selectedProject = project; OpenSelectedFolder(); }, "Открыть папку", 28),
                IconButton("code", () => OpenWorkspace(project), "Открыть в Cursor", 28),
                RowOverflowButton(ProjectMenu(project))
            ],
            () => ShowProjectDetail(project),
            () => StartFocusProject(project));
    }

    /// <summary>Плитка проекта (вид «плитки»): крупная иконка, имя, папка, счётчики и быстрые действия внизу.</summary>
    private Border ProjectTile(ProjectProfile project)
    {
        var active = ProjectStatusKey(project) == "Active";
        var notes = _notes.Notes.Count(n => n.WorkspaceId == project.Id);
        var connections = _connections.Connections.Count(c => c.WorkspaceId == project.Id);
        var stack = new StackPanel();
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var tile = IconTile("nav-projects", 40, active ? "AccentSoftBgBrush" : "SurfaceRaisedBrush", active ? "AccentBrush" : "IconBrush");
        tile.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        top.Children.Add(tile);
        var chip = ProjectStatusChip(project);
        chip.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(chip, 1);
        top.Children.Add(chip);
        stack.Children.Add(top);
        stack.Children.Add(new TextBlock { Text = project.Name, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 2), TextTrimming = TextTrimming.CharacterEllipsis });
        var path = MetaText(ShortPath(project.ProjectFolder));
        path.TextTrimming = TextTrimming.CharacterEllipsis;
        stack.Children.Add(path);
        var stats = MetaText($"{notes} {Plural(notes, "заметка", "заметки", "заметок")}  ·  {connections} {Plural(connections, "подключение", "подключения", "подключений")}  ·  {UiHelpers.RelativeDays(project.LastOpenedAt)}");
        stats.Margin = new Thickness(0, 10, 0, 12);
        stack.Children.Add(stats);
        var actions = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        var work = PrimaryAction("Рабочая область", "layers", () => StartFocusProject(project));
        work.Height = 28;
        actions.Children.Add(work);
        var folder = IconButton("folder-open", () => { _selectedProject = project; OpenSelectedFolder(); }, "Открыть папку", 28);
        folder.Margin = new Thickness(6, 0, 0, 0);
        actions.Children.Add(folder);
        actions.Children.Add(IconButton("code", () => OpenWorkspace(project), "Открыть в Cursor", 28));
        actions.Children.Add(RowOverflowButton(ProjectMenu(project)));
        stack.Children.Add(actions);

        var card = new Border
        {
            Style = RequireStyle("Card"),
            Width = 300,
            Margin = new Thickness(6, 0, 6, 12),
            Child = stack,
            Cursor = System.Windows.Input.Cursors.Hand
        };
        AttachRowHover(card, "CardBrush");
        card.MouseLeftButtonUp += (_, e) =>
        {
            if (!IsInsideButton(e.OriginalSource as DependencyObject)) ShowProjectDetail(project);
        };
        return card;
    }

    private void ShowProjectDetail(ProjectProfile project, string? tab = null)
    {
        if (tab is not null) _projectDetailTab = tab;
        EnterView($"project:{project.Id}");
        _viewScope = "project-detail";
        _selectedProject = project;
        TouchProjectOpened(project);
        SetTitle(project.Name, ShortPath(project.ProjectFolder), $"Проекты › {project.Name}");
        PageSubtitle.ToolTip = project.ProjectFolder;
        SetHeaderActions(
            SecondaryAction("Папка", "folder-open", OpenSelectedFolder, project.ProjectFolder),
            SecondaryAction("Cursor", "code", () => OpenWorkspace(project), "Открыть workspace в Cursor"),
            PrimaryAction("Рабочая область", "layers", () => StartFocusProject(project), "Папка, Cursor и заметки проекта разом"),
            RowOverflowButton(ProjectMenu(project)));
        UseFixedContentLayout();

        var notes = _notes.Notes.Count(n => n.WorkspaceId == project.Id);
        var connections = _connections.Connections.Count(c => c.WorkspaceId == project.Id);
        void Tab(string key) { _projectDetailTab = key; ShowProjectDetail(project); }

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        UIElement trailing = _projectDetailTab switch
        {
            "connections" => SecondaryAction("Подключение", "plus", AddConnection, "Новое подключение"),
            "tools" => MetaText(ProjectStatusKey(project) == "Active" ? "Проект активный" : "Проект не активный"),
            _ => SecondaryAction("Заметка", "plus", () => AddNote(), $"Новая заметка ({AppHotkeys.Text("global.note")})")
        };
        var tabs = Segmented(
        [
            new SegmentItem("Заметки", _projectDetailTab == "notes", () => Tab("notes"), "nav-notes", notes),
            new SegmentItem("Подключения", _projectDetailTab == "connections", () => Tab("connections"), "nav-connections", connections),
            new SegmentItem("Инструменты", _projectDetailTab == "tools", () => Tab("tools"), "sparkles")
        ], "Разделы проекта");
        var bar = new Grid { Margin = new Thickness(0, 0, 0, 16) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tabs.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        bar.Children.Add(tabs);
        if (trailing is FrameworkElement tfe) tfe.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(trailing, 1);
        bar.Children.Add(trailing);
        root.Children.Add(bar);

        var content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 8, 8),
            Margin = new Thickness(0, 0, -8, 0),
            Content = _projectDetailTab switch
            {
                "connections" => BuildProjectConnectionsTab(project),
                "tools" => BuildProjectToolsTab(project),
                _ => BuildProjectNotesTab(project)
            }
        };
        Grid.SetRow(content, 1);
        root.Children.Add(content);
        ContentHost.Content = root;
    }

    private FrameworkElement BuildProjectNotesTab(ProjectProfile project)
    {
        var notes = _notes.Notes
            .Where(n => n.WorkspaceId == project.Id)
            .OrderByDescending(n => n.IsImportant)
            .ThenByDescending(n => n.UpdatedAt)
            .ToList();
        if (notes.Count == 0)
        {
            return EmptyState("nav-notes", "У проекта нет заметок",
                "Создайте заметку или импортируйте TXT-файлы из папки проекта.",
                SecondaryAction("Импорт TXT", "upload", () => ManualImportTxtNotes(project)));
        }

        var stack = new StackPanel();
        stack.Children.Add(GroupPanel(notes.Select(n => NoteRow(n, ViewNote)).Cast<UIElement>(), 52));
        var footer = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(4, 12, 0, 0) };
        footer.Children.Add(SubtleAction("Все заметки проекта", "nav-notes", () => ShowProjectNotes(project)));
        footer.Children.Add(SubtleAction("Импорт TXT", "upload", () => ManualImportTxtNotes(project)));
        stack.Children.Add(footer);
        return stack;
    }

    private FrameworkElement BuildProjectConnectionsTab(ProjectProfile project)
    {
        var list = new StackPanel();
        void Render()
        {
            list.Children.Clear();
            var items = _connections.Connections
                .Where(c => c.WorkspaceId == project.Id)
                .OrderByDescending(c => c.IsFavorite)
                .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            if (items.Count == 0)
            {
                list.Children.Add(EmptyState("nav-connections", "Нет подключений проекта",
                    "Привяжите RDP или AnyDesk к проекту в карточке подключения — они появятся здесь.",
                    SecondaryAction("Новое подключение", "plus", AddConnection)));
                return;
            }

            list.Children.Add(GroupPanel(items.Select(c => ConnectionRow(c, Render)).Cast<UIElement>(), 52));
            var hint = MetaText("Двойной щелчок — подключиться");
            hint.Margin = new Thickness(4, 10, 0, 0);
            list.Children.Add(hint);
        }

        Render();
        return list;
    }

    private FrameworkElement BuildProjectToolsTab(ProjectProfile project)
    {
        Border Tool(string icon, string title, string hint, string button, Action action) =>
            EntityRow(IconTile(icon, 36), title, hint, null, [SecondaryAction(button, null, action)], action, alwaysShowActions: true);

        return GroupPanel(
        [
            Tool("sparkles", "Скопировать в AI", "Собрать структуру, заметки и контекст проекта в буфер для ИИ-ассистента", "Скопировать",
                () => { _selectedProject = project; CopyForAiSelected(); }),
            Tool("file-text", "Отчёт дня", "Что сделано сегодня — по задачам и заметкам", "Собрать", BuildDailyReport),
            Tool("calendar", "Папка дня", "Папка с сегодняшней датой внутри проекта", "Открыть", () => { _selectedProject = project; OpenWorkday(); }),
            Tool("layers", "Шаблон проекта", "Создать стандартные папки и файлы", "Применить", () => ApplyProjectTemplate(project))
        ], 60);
    }

    private void StartFocusProject(ProjectProfile project)
    {
        _selectedProject = project;
        _focusProject = project;
        _focusStartedAt = DateTime.Now;
        TouchProjectOpened(project);
        AppPaths.EnsureTodayWorkDay(project);

        if (Directory.Exists(project.ProjectFolder))
        {
            var explorer = ShellHelper.OpenPath(project.ProjectFolder);
            WindowPlacementService.MoveProcessToPrimaryAsync(explorer, "explorer");
        }

        if (ProjectHasWorkspace(project))
        {
            try
            {
                AddLog("OK", ShellHelper.OpenWithEditor(project, FindWorkspaceFile(project)));
            }
            catch (Exception ex)
            {
                AddLog("ERR", $"Cursor: {ex.Message}");
            }
        }
        else
        {
            AddLog("OK", "Cursor не настроен — открыты папка и заметки проекта.");
        }

        AddLog("OK", $"Рабочая область: {project.Name}");
        ShowProjectDetail(project, "notes");
    }
    private void ApplyProjectTemplate(ProjectProfile project)
    {
        var template = _templates.Templates.FirstOrDefault();
        if (template is null)
        {
            AddLog("ERR", "Шаблон проекта не найден.");
            return;
        }

        foreach (var folder in template.Folders)
        {
            Directory.CreateDirectory(Path.Combine(project.ProjectFolder, folder));
        }

        foreach (var title in template.NoteTitles.Where(t => !_notes.Notes.Any(n => n.WorkspaceId == project.Id && n.Title == t)))
        {
            _notes.Notes.Add(new NoteItem
            {
                Title = title,
                Category = "Проект",
                WorkspaceId = project.Id,
                Text = $"Проект: {project.Name}\r\n\r\n",
                CreatedAt = DateTime.Now,
                UpdatedAt = DateTime.Now
            });
        }

        _notesStore.Save(_notes);
        AddLog("OK", $"Шаблон применен к проекту: {project.Name}");
        ShowProjectDetail(project);
    }
    private void AddProject()
    {
        var win = new WorkspaceEditorWindow() { Owner = this };
        win.Closed += (_, _) =>
        {
            if (!win.Saved) return;
            win.Workspace.CreatedAt = win.Workspace.CreatedAt.Year < 2000 ? DateTime.Now : win.Workspace.CreatedAt;
            _projects.Projects.Add(win.Workspace);
            _projectStore.Save(_projects);
            _selectedProject = win.Workspace;
            AddLog("OK", $"Проект добавлен: {win.Workspace.Name}");
            ShowProjects();
        };
        win.Show();
    }
    private void EditProject(ProjectProfile project)
    {
        var win = new WorkspaceEditorWindow(project) { Owner = this };
        win.Closed += (_, _) =>
        {
            if (!win.Saved) return;
            var index = _projects.Projects.FindIndex(w => w.Id == project.Id);
            if (index >= 0) _projects.Projects[index] = win.Workspace;
            _projectStore.Save(_projects);
            _selectedProject = win.Workspace;
            AddLog("OK", $"Проект изменён: {win.Workspace.Name}");
            ShowProjects();
        };
        win.Show();
    }
    private void DeleteProject(ProjectProfile project)
    {
        if (WpfMessageBox.Show(this,
                $"Удалить проект \"{project.Name}\" только из WideS?\nФайлы и папки на диске не будут удалены.",
                "WideS",
                MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;

        RemoveProjectFromWideS(project);
        AddLog("WARN", $"Проект удалён из WideS без удаления файлов: {project.Name}");
        ShowProjects();
    }
    private void DeleteProjectFromDisk(ProjectProfile project)
    {
        if (string.IsNullOrWhiteSpace(project.ProjectFolder) || !Directory.Exists(project.ProjectFolder))
        {
            WpfMessageBox.Show(this, "Папка проекта на диске не найдена.", "WideS");
            return;
        }

        if (WpfMessageBox.Show(this,
                $"Удалить проект \"{project.Name}\" из WideS и полностью удалить папку с диска?\n\n{project.ProjectFolder}",
                "WideS",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes) return;

        if (WpfMessageBox.Show(this,
                "Это действие нельзя отменить. Точно удалить папку проекта со всеми файлами?",
                "WideS",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes) return;

        Directory.Delete(project.ProjectFolder, true);
        RemoveProjectFromWideS(project);
        AddLog("WARN", $"Проект и папка удалены с диска: {project.Name}");
        ShowProjects();
    }
    private void RemoveProjectFromWideS(ProjectProfile project)
    {
        _projects.Projects.Remove(project);
        foreach (var note in _notes.Notes.Where(n => n.WorkspaceId == project.Id)) note.WorkspaceId = null;
        foreach (var connection in _connections.Connections.Where(c => c.WorkspaceId == project.Id)) connection.WorkspaceId = null;
        if (_selectedProject?.Id == project.Id) _selectedProject = _projects.Projects.FirstOrDefault();
        if (_focusProject?.Id == project.Id) _focusProject = null;

        _projectStore.Save(_projects);
        _notesStore.Save(_notes);
        _connectionsStore.Save(_connections);
        _tasksStore.Save(_tasks);
    }
    private void OpenSelectedFolder()
    {
        var project = RequireProject();
        if (project is null) return;
        TouchProjectOpened(project);
        var explorer = ShellHelper.OpenPath(project.ProjectFolder);
        WindowPlacementService.MoveProcessToPrimaryAsync(explorer, "explorer");
        AddLog("OK", $"Открыта папка: {project.ProjectFolder}");
    }
    private void OpenWorkspace(ProjectProfile project)
    {
        _selectedProject = project;
        try
        {
            AddLog("OK", ShellHelper.OpenWithEditor(project, FindWorkspaceFile(project)));
        }
        catch (Exception ex)
        {
            AddLog("ERR", $"Cursor/workspace: {ex.Message}");
        }
    }
    private void OpenWorkday()
    {
        var project = RequireProject();
        if (project is null) return;
        var day = AppPaths.EnsureTodayWorkDay(project);
        var explorer = ShellHelper.OpenPath(day);
        WindowPlacementService.MoveProcessToPrimaryAsync(explorer, "explorer");
        AddLog("OK", $"Открыта папка дня: {day}");
    }
}
