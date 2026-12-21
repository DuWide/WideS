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
    private Guid? _selectedNoteId;
    private string _notesFilter = "all";
    private string _notesSort = "recent";
    private string _notesGroupFilter = "__all__";

    private static string EffectiveNoteGroup(NoteItem note)
    {
        if (!string.IsNullOrWhiteSpace(note.Group)) return note.Group.Trim();
        if (!string.IsNullOrWhiteSpace(note.Category) && !note.Category.Equals("Общее", StringComparison.OrdinalIgnoreCase))
            return note.Category.Trim();
        return "";
    }

    private void ShowNotes()
    {
        EnterView("notes");
        _viewScope = "notes";
        BuildNotesPage("Заметки", _ => true, null);
    }

    private void ViewNote(NoteItem note)
    {
        if (EditorWindowHelper.TryActivate(note.Id)) return;

        var win = new NoteViewWindow(note) { Owner = this };
        EditorWindowHelper.Register(note.Id, win);
        win.Closed += (_, _) =>
        {
            if (!win.Saved) return;
            _notesStore.Save(_notes);
            AddLog("OK", $"Заметка сохранена: {note.Title}");
            RefreshAfterNoteChange(note);
        };
        WindowPlacementService.PlaceNearOwner(win);
        win.Show();
        EditorWindowHelper.BringToFrontTemporarily(win);
    }
    private void ShowProjectNotes(ProjectProfile project)
    {
        _selectedProject = project;
        _viewScope = "project-notes";
        BuildNotesPage($"Заметки: {project.Name}", n => n.WorkspaceId == project.Id, project);
    }

    /// <summary>
    /// Заметки 2.1 — список и панель предпросмотра.
    /// Текст заметки показывается только после щелчка по ней (в заметках бывают пароли),
    /// двойной щелчок открывает отдельное окно заметки.
    /// </summary>
    private void BuildNotesPage(string title, Func<NoteItem, bool> scope, ProjectProfile? project)
    {
        var all = _notes.Notes.Where(scope).ToList();
        var important = all.Count(n => n.IsImportant);
        SetTitle(title, all.Count == 0
            ? (project is null ? "Общие заметки, не привязанные к проектам" : "Заметки, привязанные к проекту")
            : $"{all.Count} {Plural(all.Count, "заметка", "заметки", "заметок")}" + (important > 0 ? $" · важных {important}" : ""));
        SetHeaderActions(
            project is null ? null : SecondaryAction("Импорт TXT", "upload", () => ManualImportTxtNotes(project)),
            PrimaryAction("Новая заметка", "plus", () => AddNote(), $"{AppHotkeys.Text("global.note")} — из любого окна"));
        UseFixedContentLayout();

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 320 });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        var previewColumn = new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) };
        root.ColumnDefinitions.Add(previewColumn);
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var list = new StackPanel { Margin = new Thickness(0, 0, 8, 8) };
        var listScroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 0, -8, 0) };
        Grid.SetRow(listScroll, 3);
        root.Children.Add(listScroll);

        var previewHost = new ContentControl { Focusable = false };
        Grid.SetColumn(previewHost, 2);
        Grid.SetRowSpan(previewHost, 4);
        root.Children.Add(previewHost);
        root.SizeChanged += (_, _) =>
        {
            var narrow = root.ActualWidth < 820;
            previewColumn.Width = narrow ? new GridLength(0) : new GridLength(1.15, GridUnitType.Star);
            root.ColumnDefinitions[1].Width = new GridLength(narrow ? 0 : 16);
            previewHost.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        };

        WpfTextBox search = null!;
        void Render()
        {
            list.Children.Clear();
            var query = UiHelpers.EffectiveText(search);
            IEnumerable<NoteItem> notes = all
                .Where(n => _notesFilter != "important" || n.IsImportant)
                .Where(n => _notesGroupFilter switch
                {
                    "__all__" => true,
                    "__none__" => string.IsNullOrWhiteSpace(EffectiveNoteGroup(n)),
                    _ => string.Equals(EffectiveNoteGroup(n), _notesGroupFilter, StringComparison.OrdinalIgnoreCase)
                })
                .Where(n => string.IsNullOrWhiteSpace(query) ||
                            n.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                            n.Tags.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                            n.Group.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                            n.Category.Contains(query, StringComparison.CurrentCultureIgnoreCase));
            notes = _notesSort switch
            {
                "name" => notes.OrderBy(n => n.Title, StringComparer.CurrentCultureIgnoreCase),
                "group" => notes.OrderBy(n => string.IsNullOrWhiteSpace(EffectiveNoteGroup(n)) ? "яяя" : EffectiveNoteGroup(n), StringComparer.CurrentCultureIgnoreCase)
                                .ThenByDescending(n => n.UpdatedAt),
                _ => notes.OrderByDescending(n => n.UpdatedAt)
            };
            var items = notes.ToList();
            if (items.Count == 0)
            {
                list.Children.Add(all.Count == 0
                    ? EmptyState("nav-notes", "Заметок пока нет", $"Создайте первую — или нажмите {AppHotkeys.Text("global.note")} в любом окне Windows.",
                        PrimaryAction("Новая заметка", "plus", () => AddNote()))
                    : EmptyState("search", "Ничего не найдено", "Поиск идёт по заголовкам, категориям и тегам."));
            }
            else
            {
                var pinned = items.Where(n => n.IsImportant && _notesFilter != "important").ToList();
                var rest = _notesFilter == "important" ? items : items.Where(n => !n.IsImportant).ToList();
                if (pinned.Count > 0)
                {
                    list.Children.Add(SectionHeader("Важные", pinned.Count, first: true));
                    list.Children.Add(GroupPanel(pinned.Select(n => (UIElement)NoteRow(n, Select, InlineEdit))));
                }

                if (rest.Count > 0)
                {
                    list.Children.Add(SectionHeader(_notesFilter == "important" ? "Важные" : "Все заметки", rest.Count, first: list.Children.Count == 0));
                    list.Children.Add(GroupPanel(rest.Select(n => (UIElement)NoteRow(n, Select, InlineEdit))));
                }
            }

            var selected = all.FirstOrDefault(n => n.Id == _selectedNoteId);
            previewHost.Content = selected is null ? NotePreviewEmpty(all.Count) : NotePreview(selected, Render);
        }

        void Select(NoteItem note)
        {
            if (_inlineEditNoteId is { } editing && editing != note.Id) _inlineEditNoteId = null;
            _selectedNoteId = note.Id;
            Render();
        }

        // «Изменить» — редактирование прямо в панели предпросмотра; если панель скрыта (узкое окно) — в отдельном окне.
        void InlineEdit(NoteItem note)
        {
            if (!previewHost.IsVisible)
            {
                EditNote(note);
                return;
            }

            _inlineEditNoteId = note.Id;
            Select(note);
        }

        search = SearchBox("Поиск по заголовку, категории и тегам", Render);
        var toolbar = Toolbar(search,
            Segmented([
                new SegmentItem("Все", _notesFilter == "all", () => { _notesFilter = "all"; RefreshNotesPage(project); }, Count: all.Count),
                new SegmentItem("Важные", _notesFilter == "important", () => { _notesFilter = "important"; RefreshNotesPage(project); }, Count: important)
            ], "Фильтр заметок"),
            Segmented([
                new SegmentItem("", _notesSort == "recent", () => { _notesSort = "recent"; RefreshNotesPage(project); }, Icon: "clock", Tooltip: "Сначала недавно изменённые"),
                new SegmentItem("", _notesSort == "name", () => { _notesSort = "name"; RefreshNotesPage(project); }, Icon: "list", Tooltip: "По алфавиту"),
                new SegmentItem("", _notesSort == "group", () => { _notesSort = "group"; RefreshNotesPage(project); }, Icon: "folder", Tooltip: "По группе")
            ], "Сортировка"));
        toolbar.Margin = new Thickness(0, 0, 0, 8);
        var quickCapture = BuildInstantCaptureBar(defaultTask: false, onAdded: () => RefreshNotesPage(project));
        quickCapture.Margin = new Thickness(0, 0, 0, 8);
        Grid.SetRow(quickCapture, 0);
        root.Children.Add(quickCapture);
        Grid.SetRow(toolbar, 1);
        root.Children.Add(toolbar);

        var groupWrap = new WrapPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        var noteGroups = all.Select(EffectiveNoteGroup).Where(g => !string.IsNullOrWhiteSpace(g))
            .GroupBy(g => g, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (noteGroups.Count > 0)
        {
            groupWrap.Children.Add(MakeFilterPill("Все группы", all.Count, _notesGroupFilter == "__all__", () => { _notesGroupFilter = "__all__"; RefreshNotesPage(project); }));
            var noGroupCount = all.Count(n => string.IsNullOrWhiteSpace(EffectiveNoteGroup(n)));
            if (noGroupCount > 0)
                groupWrap.Children.Add(MakeFilterPill("Без группы", noGroupCount, _notesGroupFilter == "__none__", () => { _notesGroupFilter = "__none__"; RefreshNotesPage(project); }));
            foreach (var g in noteGroups)
            {
                var gKey = g.Key;
                groupWrap.Children.Add(MakeFilterPill(gKey, g.Count(), string.Equals(_notesGroupFilter, gKey, StringComparison.OrdinalIgnoreCase), () => { _notesGroupFilter = gKey; RefreshNotesPage(project); }));
            }
        }
        Grid.SetRow(groupWrap, 2);
        root.Children.Add(groupWrap);
        Render();
        ContentHost.Content = root;
    }

    private void RefreshNotesPage(ProjectProfile? project)
    {
        if (project is null) ShowNotes();
        else ShowProjectNotes(project);
    }

    private Border NoteRow(NoteItem note, Action<NoteItem> select, Action<NoteItem>? edit = null)
    {
        edit ??= EditNote;
        var tile = note.IsImportant
            ? IconTile("zap", 36, "AccentSoftBgBrush", "AccentBrush")
            : IconTile("file-text", 36);
        var subtitle = $"Изменена {NoteWhen(note.UpdatedAt)}" + (string.IsNullOrWhiteSpace(note.Category) || note.Category == "Общее" ? "" : $"  ·  {note.Category}");
        UIElement? meta = string.IsNullOrWhiteSpace(note.SourcePath) ? null : Chip("TXT");
        var row = EntityRow(tile, string.IsNullOrWhiteSpace(note.Title) ? "(без заголовка)" : note.Title, subtitle, meta,
            [
                IconButton("open", () => ViewNote(note), "Открыть в окне", 28),
                IconButton("edit", () => edit(note), "Изменить", 28),
                RowOverflowButton(("В задачу", () => ConvertNoteToTask(note)), ("Копировать текст", () => Copy(note.Text, $"Текст скопирован: {note.Title}")), ("Удалить", () => DeleteNote(note)))
            ],
            () => select(note),
            () => ViewNote(note),
            note.Id == _selectedNoteId);
        row.ToolTip = "Щелчок — предпросмотр · двойной щелчок — открыть в окне";
        return row;
    }

    private static string NoteWhen(DateTime when)
    {
        var days = (DateTime.Now.Date - when.Date).Days;
        return days switch
        {
            0 => $"сегодня в {when:HH:mm}",
            1 => $"вчера в {when:HH:mm}",
            < 7 => $"{days} дн. назад",
            _ => when.ToString("dd.MM.yyyy")
        };
    }

    private FrameworkElement NotePreviewEmpty(int total) => new Border
    {
        Style = RequireStyle("Card"),
        VerticalAlignment = VerticalAlignment.Stretch,
        Child = EmptyState("eye-off", total == 0 ? "Здесь появится текст заметки" : "Заметка не выбрана",
            "Текст показывается только после щелчка по заметке — удобно, если в заметках хранятся доступы.")
    };

    /// <summary>Предпросмотр выбранной заметки: заголовок, мета и текст; действия — в шапке панели.</summary>
    private Guid? _inlineEditNoteId;

    private FrameworkElement NotePreview(NoteItem note, Action refresh)
    {
        if (_inlineEditNoteId == note.Id) return NoteInlineEditor(note, refresh);

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var head = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titles = new StackPanel();
        titles.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(note.Title) ? "(без заголовка)" : note.Title,
            FontFamily = (System.Windows.Media.FontFamily)FindResource("DisplayFont"),
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var meta = MetaText($"Изменена {NoteWhen(note.UpdatedAt)}  ·  создана {note.CreatedAt:dd.MM.yyyy}");
        meta.Margin = new Thickness(0, 4, 0, 0);
        titles.Children.Add(meta);
        head.Children.Add(titles);
        var actions = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        actions.Children.Add(IconButton("copy", () => Copy(note.Text, $"Текст скопирован: {note.Title}"), "Копировать текст"));
        actions.Children.Add(IconButton("open", () => ViewNote(note), "Открыть в окне"));
        var edit = SecondaryAction("Изменить", "edit", () => { _inlineEditNoteId = note.Id; refresh(); }, "Редактировать здесь");
        edit.Margin = new Thickness(6, 0, 0, 0);
        actions.Children.Add(edit);
        Grid.SetColumn(actions, 1);
        head.Children.Add(actions);
        grid.Children.Add(head);

        var body = new StackPanel();
        UiHelpers.BuildNotePreview(body, note.Text);
        var scroll = new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 12, 4, 0),
            BorderThickness = new Thickness(0, 1, 0, 0)
        };
        Grid.SetRow(scroll, 1);
        var divider = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Top };
        divider.SetResourceReference(Border.BackgroundProperty, "HairlineBrush");
        Grid.SetRow(divider, 1);
        grid.Children.Add(scroll);
        grid.Children.Add(divider);

        return new Border { Style = RequireStyle("Card"), Padding = new Thickness(20), Child = grid };
    }

    /// <summary>2.1.1: редактор заметки в панели предпросмотра — заголовок и текст, Ctrl+S сохраняет, Esc отменяет.</summary>
    private FrameworkElement NoteInlineEditor(NoteItem note, Action refresh)
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var title = new WpfTextBox { Text = note.Title, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) };
        System.Windows.Automation.AutomationProperties.SetName(title, "Заголовок заметки");
        grid.Children.Add(title);
        var text = new WpfTextBox
        {
            Text = note.Text,
            AcceptsReturn = true,
            AcceptsTab = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalContentAlignment = VerticalAlignment.Top,
            VerticalAlignment = VerticalAlignment.Stretch,
            FontFamily = (System.Windows.Media.FontFamily)FindResource("MonoFont"),
            FontSize = 13.5,
            Padding = new Thickness(12, 10, 12, 10)
        };
        System.Windows.Automation.AutomationProperties.SetName(text, "Текст заметки");
        Grid.SetRow(text, 1);
        grid.Children.Add(text);

        bool Dirty() => title.Text.Trim() != note.Title || (text.Text ?? "") != (note.Text ?? "");
        void Save()
        {
            if (string.IsNullOrWhiteSpace(title.Text))
            {
                WpfMessageBox.Show(this, "Укажите заголовок заметки.", "WideS");
                return;
            }

            if (Dirty())
            {
                note.Title = title.Text.Trim();
                note.Text = text.Text;
                note.UpdatedAt = DateTime.Now;
                _notesStore.Save(_notes);
                AddLog("OK", $"Заметка изменена: {note.Title}");
            }

            _inlineEditNoteId = null;
            refresh();
        }

        void Cancel()
        {
            if (Dirty() && WpfMessageBox.Show(this, "Отменить изменения в заметке?", "WideS", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            _inlineEditNoteId = null;
            refresh();
        }

        var footer = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var hint = MetaText($"{AppHotkeys.Text("note.save")} — сохранить  ·  Esc — отмена");
        hint.VerticalAlignment = VerticalAlignment.Center;
        footer.Children.Add(hint);
        var buttons = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        buttons.Children.Add(IconButton("open", () => { _inlineEditNoteId = null; refresh(); EditNote(note); }, "Открыть в отдельном окне"));
        var cancel = SecondaryAction("Отмена", null, Cancel);
        cancel.Margin = new Thickness(6, 0, 8, 0);
        buttons.Children.Add(cancel);
        buttons.Children.Add(PrimaryAction("Сохранить", "check", Save));
        Grid.SetColumn(buttons, 1);
        footer.Children.Add(buttons);
        Grid.SetRow(footer, 2);
        grid.Children.Add(footer);

        var card = new Border { Style = RequireStyle("Card"), Padding = new Thickness(20), Child = grid };
        card.PreviewKeyDown += (_, e) =>
        {
            if (AppHotkeys.Matches("note.save", e))
            {
                e.Handled = true;
                Save();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Cancel();
            }
        };
        card.Loaded += (_, _) =>
        {
            text.Focus();
            text.CaretIndex = text.Text.Length;
        };
        return card;
    }

    private void AddNote(bool forceCommon = false)
    {
        var contextProject = GetCreationContextProject(forceCommon);
        var source = contextProject is not null
            ? new NoteItem { WorkspaceId = contextProject.Id, Category = "Проект" }
            : null;
        var win = CreateNoteEditor(source);
        EditorWindowHelper.Register(win.Note.Id, win);
        win.Closed += (_, _) =>
        {
            if (!win.Saved) return;
            win.Note.CreatedAt = DateTime.Now;
            _notes.Notes.Add(win.Note);
            _notesStore.Save(_notes);
            AddLog("OK", $"Заметка добавлена: {win.Note.Title}");
            RefreshAfterNoteChange(win.Note);
        };
        WindowPlacementService.PlaceNearOwner(win);
        win.Show();
        EditorWindowHelper.BringToFrontTemporarily(win);
    }
    private void EditNote(NoteItem note)
    {
        if (EditorWindowHelper.TryActivate<NoteEditorWindow>(note.Id)) return;
        EditorWindowHelper.CloseRegistered(note.Id);

        var win = CreateNoteEditor(note);
        EditorWindowHelper.Register(note.Id, win);
        win.Closed += (_, _) =>
        {
            if (!win.Saved) return;
            var index = _notes.Notes.FindIndex(n => n.Id == note.Id);
            if (index >= 0) _notes.Notes[index] = win.Note;
            _notesStore.Save(_notes);
            AddLog("OK", $"Заметка изменена: {win.Note.Title}");
            RefreshAfterNoteChange(win.Note);
        };
        WindowPlacementService.PlaceNearOwner(win);
        win.Show();
        EditorWindowHelper.BringToFrontTemporarily(win);
    }
    private NoteEditorWindow CreateNoteEditor(NoteItem? source)
    {
        var win = new NoteEditorWindow(_projects.Projects, source) { Owner = this };
        return win;
    }

    private void DeleteNote(NoteItem note)
    {
        if (WpfMessageBox.Show(this, $"Удалить заметку \"{note.Title}\" только из WideS?\nИсходный TXT-файл на диске не будет удалён.", "WideS", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        EditorWindowHelper.CloseRegistered(note.Id);
        _notes.Notes.Remove(note);
        _notesStore.Save(_notes);
        AddLog("WARN", $"Заметка удалена: {note.Title}");
        RefreshAfterNoteChange(note);
    }
    private void DeleteNoteFromDisk(NoteItem note)
    {
        if (string.IsNullOrWhiteSpace(note.SourcePath) || !File.Exists(note.SourcePath))
        {
            WpfMessageBox.Show(this, "У этой заметки нет сохраненного пути к TXT-файлу на диске.", "WideS");
            return;
        }

        if (WpfMessageBox.Show(this,
                $"Удалить заметку \"{note.Title}\" из WideS и файл с диска?\n\n{note.SourcePath}",
                "WideS",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes) return;

        File.Delete(note.SourcePath);
        EditorWindowHelper.CloseRegistered(note.Id);
        _notes.Notes.Remove(note);
        _notesStore.Save(_notes);
        AddLog("WARN", $"Заметка и файл удалены: {note.Title}");
        RefreshAfterNoteChange(note);
    }
    private void RefreshAfterNoteChange(NoteItem note)
    {
        var project = note.WorkspaceId is { } id ? _projects.Projects.FirstOrDefault(p => p.Id == id) : null;
        if (project is not null)
        {
            if (_viewScope == "project-notes")
            {
                ShowProjectNotes(project);
                return;
            }
            ShowProjectDetail(project);
            return;
        }

        ShowNotes();
    }
    private void ManualImportTxtNotes(ProjectProfile project)
    {
        using var dialog = new System.Windows.Forms.OpenFileDialog
        {
            Title = "Выберите TXT для заметок проекта",
            Filter = "TXT и LOG (*.txt;*.log)|*.txt;*.log|Все файлы (*.*)|*.*",
            Multiselect = true,
            InitialDirectory = Directory.Exists(project.ProjectFolder)
                ? project.ProjectFolder
                : Environment.GetFolderPath(Environment.SpecialFolder.Desktop)
        };

        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;

        var imported = 0;
        foreach (var file in dialog.FileNames)
        {
            if (!File.Exists(file)) continue;
            var info = new FileInfo(file);
            if (_notes.Notes.Any(n => n.WorkspaceId == project.Id && n.Title.Equals(info.Name, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            string text;
            try
            {
                text = info.Length > 2 * 1024 * 1024
                    ? $"Файл больше 2 МБ и не импортирован полностью.\r\nПуть: {file}"
                    : File.ReadAllText(file);
            }
            catch (Exception ex)
            {
                text = $"Не удалось прочитать файл: {ex.Message}\r\nПуть: {file}";
            }

            var relative = Directory.Exists(project.ProjectFolder)
                ? ProjectScanner.Relative(project.ProjectFolder, file)
                : info.Name;
            _notes.Notes.Add(new NoteItem
            {
                Title = info.Name,
                Category = ProjectScanner.IsSuspiciousTextName(info.Name) ? "Доступы" : "Проект",
                Text = $"Источник: {relative}\r\nПроект: {project.Name}\r\n\r\n{text}",
                SourcePath = file,
                CreatedAt = DateTime.Now,
                UpdatedAt = DateTime.Now,
                WorkspaceId = project.Id,
                IsImportant = ProjectScanner.IsSuspiciousTextName(info.Name)
            });
            imported++;
        }

        _notesStore.Save(_notes);
        AddLog("OK", $"TXT добавлены в заметки проекта: {imported}");
        ShowProjectDetail(project);
    }
    private Border NoteTableHeader() => BuildTableHeader(
        ("Заголовок", new GridLength(2, GridUnitType.Star)),
        ("Обновлено", new GridLength(120)),
        ("Действия", GridLength.Auto));

    private Border NoteRaycastRow(NoteItem note) => NoteRow(note, _ => ViewNote(note));

    private Border NoteCompactRow(NoteItem note)
    {
        var grid = CreateTableGrid(
            new GridLength(2, GridUnitType.Star),
            new GridLength(120),
            GridLength.Auto);

        var title = note.IsImportant ? "! " + note.Title : note.Title;
        var name = new TextBlock
        {
            Text = title,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = (WpfBrush)FindResource("TextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = title
        };
        AddCell(grid, 0, name);
        AddCell(grid, 1, Muted(note.UpdatedAt.ToString("dd.MM.yyyy HH:mm")));

        var actions = CompactRowActions(
            CompactIconButton(EditIconButton(() => EditNote(note))));
        AddCell(grid, 2, actions);

        return WrapTableRow(grid, () => ViewNote(note));
    }
}
