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
    private string _taskQuery = "";
    private string _taskGroupFilter = "__all__";

    private void ShowTasks()
    {
        EnterView("tasks");
        _viewScope = "tasks";
        var all = _tasks.Tasks;
        bool Running(TaskItem t) => !t.IsDone && (IsTaskRunning(t) || IsTaskPaused(t));
        bool Planned(TaskItem t) => !t.IsDone && !IsTaskRunning(t) && !IsTaskPaused(t);
        var runningCount = all.Count(Running);
        var plannedCount = all.Count(Planned);
        var doneCount = all.Count(t => t.IsDone);
        var overdue = all.Count(t => Planned(t) && t.StartAt.Year > 2000 && t.StartAt < DateTime.Now);
        SetTitle("Задачи", overdue > 0
            ? $"{plannedCount + runningCount} активных · {overdue} просрочено"
            : $"{plannedCount + runningCount} активных · {doneCount} выполнено");
        SetHeaderActions(PrimaryAction("Новая задача", "plus", () => AddTask(), $"Новая задача ({AppHotkeys.Text("global.task")})"));
        UseFixedContentLayout();

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var list = new StackPanel { Margin = new Thickness(0, 0, 8, 8) };
        var scroll = new ScrollViewer
        {
            Content = list,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 0, -8, 0)
        };
        Grid.SetRow(scroll, 3);

        WpfTextBox search = null!;
        search = SearchBox("Поиск задач по названию и описанию…", () =>
        {
            _taskQuery = search.Text;
            Render();
        });
        search.Text = _taskQuery;
        void Tab(string tab) { _taskTab = tab; ShowTasks(); }
        var quickTaskBar = BuildInstantCaptureBar(defaultTask: true, onAdded: ShowTasks);
        quickTaskBar.Margin = new Thickness(0, 0, 0, 8);
        Grid.SetRow(quickTaskBar, 0);
        root.Children.Add(quickTaskBar);

        void SetTaskSort(string s) { _settings.TasksSort = s; _settingsStore.Save(_settings); ShowTasks(); }
        var toolbar = Toolbar(search, Segmented(
        [
            new SegmentItem("Все", _taskTab == "Все", () => Tab("Все"), Count: all.Count),
            new SegmentItem("В работе", _taskTab == "В работе", () => Tab("В работе"), "play", runningCount),
            new SegmentItem("Запланировано", _taskTab == "Запланировано", () => Tab("Запланировано"), "calendar", plannedCount),
            new SegmentItem("Выполнено", _taskTab == "Выполнено", () => Tab("Выполнено"), "circle-check", doneCount)
        ], "Фильтр задач"), Segmented(
        [
            new SegmentItem("", _settings.TasksSort == "status", () => SetTaskSort("status"), Icon: "zap", Tooltip: "По статусу"),
            new SegmentItem("", _settings.TasksSort == "title", () => SetTaskSort("title"), Icon: "list", Tooltip: "По алфавиту"),
            new SegmentItem("", _settings.TasksSort == "group", () => SetTaskSort("group"), Icon: "folder", Tooltip: "По группе")
        ], "Сортировка задач"));
        toolbar.Margin = new Thickness(0, 0, 0, 8);
        Grid.SetRow(toolbar, 1);
        root.Children.Add(toolbar);

        var taskGroupWrap = new WrapPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        var taskGroups = all.Where(t => !string.IsNullOrWhiteSpace(t.Group))
            .GroupBy(t => t.Group.Trim(), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (taskGroups.Count > 0)
        {
            taskGroupWrap.Children.Add(MakeFilterPill("Все группы", all.Count, _taskGroupFilter == "__all__", () => { _taskGroupFilter = "__all__"; ShowTasks(); }));
            var noGrp = all.Count(t => string.IsNullOrWhiteSpace(t.Group));
            if (noGrp > 0)
                taskGroupWrap.Children.Add(MakeFilterPill("Без группы", noGrp, _taskGroupFilter == "__none__", () => { _taskGroupFilter = "__none__"; ShowTasks(); }));
            foreach (var g in taskGroups)
            {
                var gKey = g.Key;
                taskGroupWrap.Children.Add(MakeFilterPill(gKey, g.Count(), string.Equals(_taskGroupFilter, gKey, StringComparison.OrdinalIgnoreCase), () => { _taskGroupFilter = gKey; ShowTasks(); }));
            }
        }
        Grid.SetRow(taskGroupWrap, 2);
        root.Children.Add(taskGroupWrap);
        root.Children.Add(scroll);

        void Render()
        {
            list.Children.Clear();
            var query = search.Text.Trim();
            var tasks = all
                .Where(t => _taskTab switch
                {
                    "В работе" => Running(t),
                    "Запланировано" => Planned(t),
                    "Выполнено" => t.IsDone,
                    _ => true
                })
                .Where(t => _taskGroupFilter switch
                {
                    "__all__" => true,
                    "__none__" => string.IsNullOrWhiteSpace(t.Group),
                    _ => string.Equals(t.Group?.Trim(), _taskGroupFilter, StringComparison.OrdinalIgnoreCase)
                })
                .Where(t => query.Length == 0 ||
                            t.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                            t.Group.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                            t.Description.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (tasks.Count == 0)
            {
                list.Children.Add(query.Length > 0
                    ? EmptyState("search", "Ничего не найдено", $"Нет задач по запросу «{query}».")
                    : EmptyState("nav-tasks", _taskTab == "Выполнено" ? "Выполненных пока нет" : "Задач нет",
                        $"Создайте задачу кнопкой справа сверху или {AppHotkeys.Text("global.task")} из любого окна.",
                        PrimaryAction("Новая задача", "plus", () => AddTask())));
                return;
            }

            void Section(string title, IEnumerable<TaskItem> items)
            {
                var rows = items.Select(TaskRow).Cast<UIElement>().ToList();
                if (rows.Count == 0) return;
                list.Children.Add(SectionHeader(title, rows.Count, first: list.Children.Count == 0));
                list.Children.Add(GroupPanel(rows, 48));
            }

            if (_settings.TasksSort == "title")
            {
                Section("Все задачи (А–Я)", tasks.OrderBy(t => t.IsDone).ThenBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase));
            }
            else if (_settings.TasksSort == "group")
            {
                foreach (var grp in tasks.GroupBy(t => string.IsNullOrWhiteSpace(t.Group) ? "Без группы" : t.Group.Trim(), StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key == "Без группы" ? "яяя" : g.Key, StringComparer.CurrentCultureIgnoreCase))
                {
                    Section(grp.Key, grp.OrderBy(t => t.IsDone).ThenBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase));
                }
            }
            else
            {
                Section("В работе", tasks.Where(Running).OrderByDescending(t => t.WorkStartedAt));
                Section("Просрочено", tasks.Where(t => Planned(t) && t.StartAt.Year > 2000 && t.StartAt < DateTime.Now).OrderBy(t => t.StartAt));
                Section("Запланировано", tasks.Where(t => Planned(t) && !(t.StartAt.Year > 2000 && t.StartAt < DateTime.Now)).OrderBy(t => t.StartAt.Year <= 2000 ? DateTime.MaxValue : t.StartAt));
                Section("Выполнено", tasks.Where(t => t.IsDone).OrderByDescending(t => t.StartAt));
            }
        }

        Render();
        ContentHost.Content = root;
    }

    private static string TaskWhen(TaskItem task)
    {
        if (task.StartAt.Year <= 2000) return "Без даты";
        var d = task.StartAt;
        var day = d.Date == DateTime.Today ? "Сегодня"
            : d.Date == DateTime.Today.AddDays(1) ? "Завтра"
            : d.Date == DateTime.Today.AddDays(-1) ? "Вчера"
            : d.ToString(d.Year == DateTime.Today.Year ? "d MMM" : "d MMM yyyy");
        return $"{day}, {d:HH:mm}";
    }

    /// <summary>Строка задачи 2.1: кружок «выполнить» | название + когда | статус | действия при наведении.</summary>
    private Border TaskRow(TaskItem task)
    {
        var running = IsTaskRunning(task);
        var paused = IsTaskPaused(task);

        // Кружок слева — отметить выполненной (или вернуть). Цвет обводки — важность.
        var circle = new System.Windows.Shapes.Ellipse { Width = 18, Height = 18, StrokeThickness = 1.5 };
        circle.Stroke = ImportanceBrush(task.Importance);
        UIElement toggleContent = task.IsDone ? UiIconFactory.Create("circle-check", 20, "AccentBrush") : circle;
        var toggle = new WpfButton
        {
            Content = toggleContent,
            Style = RequireStyle("IconButtonSmall"),
            ToolTip = task.IsDone ? "Вернуть в работу" : "Отметить выполненной"
        };
        System.Windows.Automation.AutomationProperties.SetName(toggle, task.IsDone ? "Вернуть задачу" : "Выполнить задачу");
        toggle.Click += (_, _) =>
        {
            if (task.IsDone) RestoreTask(task);
            else CompleteTaskWithRecurrence(task);
        };
        var leading = new Border { Child = toggle, Width = 28 };

        UIElement? meta = null;
        if (running) meta = Chip($"В работе · {FormatTaskDuration(task.WorkStartedAt)}", "AccentBrush", "AccentSoftBgBrush");
        else if (paused) meta = Chip("На паузе");
        else if (!task.IsDone && task.StartAt.Year > 2000 && task.StartAt < DateTime.Now) meta = Chip("Просрочено", "DangerTextBrush");
        else if (!string.Equals(task.Recurrence, "None", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(task.Recurrence)) meta = Chip("Повтор");

        var actions = new List<UIElement>();
        if (!task.IsDone)
        {
            actions.Add(running
                ? IconButton("pause", () => PauseTask(task), "Пауза", 28)
                : IconButton("play", () => StartTask(task, openEditor: false), paused ? "Продолжить" : "Начать", 28));
        }

        actions.Add(IconButton("edit", () => EditTask(task), "Изменить", 28));
        actions.Add(RowOverflowButton(
            task.IsDone
                ? [("Вернуть", () => RestoreTask(task)), ("Изменить", () => EditTask(task)), ("Удалить", () => DeleteTask(task))]
                : [("Готово", () => CompleteTaskWithRecurrence(task)), ("Изменить", () => EditTask(task)), ("В архив", () => ArchiveTask(task)), ("Удалить", () => DeleteTask(task))]));

        var grpText = string.IsNullOrWhiteSpace(task.Group) ? "" : $"[{task.Group}]  ·  ";
        var subtitle = grpText + TaskWhen(task) + (string.IsNullOrWhiteSpace(task.Description) ? "" : "  ·  " + task.Description.Replace('\n', ' ').Trim());
        var row = EntityRow(leading, task.Title, subtitle, meta, actions, () => EditTask(task), selected: running);
        if (task.IsDone) row.Opacity = 0.62;
        return row;
    }

    private void AddTask(bool forceCommon = false)
    {
        var win = new TaskEditorWindow(null) { Owner = this };
        EditorWindowHelper.Register(win.Task.Id, win);
        win.Closed += (_, _) =>
        {
            if (!win.Saved) return;
            win.Task.CreatedAt = DateTime.Now;
            _tasks.Tasks.Add(win.Task);
            _tasksStore.Save(_tasks);
            AddLog("OK", $"Задача добавлена: {win.Task.Title}");
            RefreshAfterTaskChange(win.Task);
        };
        EditorWindowHelper.ShowNearOwner(win);
    }
    private void EditTask(TaskItem task)
    {
        if (EditorWindowHelper.TryActivate(task.Id)) return;

        var win = new TaskEditorWindow(task) { Owner = this };
        EditorWindowHelper.Register(task.Id, win);
        win.Closed += (_, _) =>
        {
            if (!win.Saved) return;
            var index = _tasks.Tasks.FindIndex(t => t.Id == task.Id);
            if (index >= 0) _tasks.Tasks[index] = win.Task;
            _tasksStore.Save(_tasks);
            AddLog("OK", $"Задача изменена: {win.Task.Title}");
            RefreshAfterTaskChange(win.Task);
        };
        EditorWindowHelper.ShowNearOwner(win);
    }
    private void StartTask(TaskItem task, bool openEditor = false)
    {
        ClearOtherRunningTasks(task.Id);
        task.IsDone = false;
        task.Status = "Выполняется";
        task.WorkStartedAt ??= DateTime.Now;
        task.ReminderAt = null;
        task.LastNotifiedAt = null;
        _trackedTaskId = task.Id;
        _tasksStore.Save(_tasks);
        AddLog("OK", $"Задача в работе: {task.Title}");
        TaskNotificationService.ClearReminder(task.Id);
        UpdateActiveTaskPill();
        if (openEditor)
        {
            EditTask(task);
            return;
        }

        RefreshTasksView();
    }
    private void PauseTask(TaskItem task)
    {
        if (!IsTaskRunning(task)) return;
        task.Status = "На паузе";
        _trackedTaskId = task.Id;
        _tasksStore.Save(_tasks);
        AddLog("OK", $"Задача на паузе: {task.Title}");
        UpdateActiveTaskPill();
        RefreshTasksView();
    }
    private void RefreshTasksView()
    {
        if (_currentViewKey == "tasks")
        {
            ShowTasks();
            return;
        }

    }
    private void ArchiveTask(TaskItem task)
    {
        task.IsDone = true;
        task.Status = "Архив";
        task.WorkStartedAt = null;
        task.ReminderAt = null;
        task.LastNotifiedAt = null;
        if (_trackedTaskId == task.Id) _trackedTaskId = null;
        _tasksStore.Save(_tasks);
        AddLog("OK", $"Задача завершена и отправлена в архив: {task.Title}");
        UpdateActiveTaskPill();
        RefreshTasksView();
    }
    private void RestoreTask(TaskItem task)
    {
        task.IsDone = false;
        task.Status = "Новая";
        _tasksStore.Save(_tasks);
        AddLog("OK", $"Задача возвращена из архива: {task.Title}");
        ShowTasks();
    }
    private void DeleteTask(TaskItem task)
    {
        if (WpfMessageBox.Show(this, $"Удалить задачу \"{task.Title}\"?", "WideS", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        EditorWindowHelper.CloseRegistered(task.Id);
        _tasks.Tasks.Remove(task);
        _tasksStore.Save(_tasks);
        AddLog("WARN", $"Задача удалена: {task.Title}");
        ShowTasks();
    }
    private void RefreshAfterTaskChange(TaskItem task)
    {
        ShowTasks();
    }
    private void CheckTaskReminders()
    {
        if (_activeReminderWindow is not null) return;

        var now = DateTime.Now;
        var task = _tasks.Tasks.FirstOrDefault(t => ShouldRemindTask(t, now));
        if (task is null) return;

        task.LastNotifiedAt = now;
        _tasksStore.Save(_tasks);

        if (_settings.ToastNotificationsEnabled && ShouldUseToastReminder())
        {
            TaskNotificationService.ShowReminder(task);
            return;
        }

        var win = new TaskReminderWindow(task);
        _activeReminderWindow = win;
        if (IsVisible && WindowState != WindowState.Minimized)
        {
            win.Owner = this;
        }

        win.Closed += (_, _) =>
        {
            _activeReminderWindow = null;
            if (win.StartRequested)
            {
                StartTask(task, openEditor: false);
            }
            else if (win.Snooze is { } snooze)
            {
                SnoozeTask(task, snooze);
            }

            _tasksStore.Save(_tasks);
        };
        win.Show();
    }

    private void ClearOtherRunningTasks(Guid activeTaskId)
    {
        foreach (var other in _tasks.Tasks.Where(t => t.Id != activeTaskId && IsTaskRunning(t)))
        {
            other.Status = "На паузе";
        }
    }

    private void UpdateActiveTaskPill()
    {
        PushIslandState();
        // 2.1.1: плашка активной задачи в шапке убрана по просьбе пользователя — статус «В работе» виден в разделе «Задачи».
        ActiveTaskPill.Visibility = Visibility.Collapsed;
        _activeTaskPillId = null;
        _pillTimer.Stop();
        if (ActiveTaskPill.Visibility == Visibility.Collapsed) return;
        var task = _tasks.Tasks.FirstOrDefault(IsTaskRunning)
                   ?? (_trackedTaskId is { } trackedId
                       ? _tasks.Tasks.FirstOrDefault(t => t.Id == trackedId && IsTaskPaused(t))
                       : null);
        if (task is null)
        {
            ActiveTaskPill.Visibility = Visibility.Collapsed;
            _activeTaskPillId = null;
            _pillTimer.Stop();
            return;
        }

        if (IsTaskRunning(task) && task.WorkStartedAt is null)
        {
            task.WorkStartedAt = DateTime.Now;
        }

        _activeTaskPillId = task.Id;
        _trackedTaskId = task.Id;
        ActiveTaskPill.Visibility = Visibility.Visible;
        var icon = IsTaskRunning(task) ? "⏸" : "▶";
        ActiveTaskPillText.Text = $"{icon} {Preview(task.Title, 28)} · {FormatTaskDuration(task.WorkStartedAt)}";
        if (IsTaskRunning(task))
        {
            _pillTimer.Start();
        }
        else
        {
            _pillTimer.Stop();
        }
    }

    private void ActiveTaskPill_Click(object sender, MouseButtonEventArgs e)
    {
        if (_activeTaskPillId is not { } taskId)
        {
            return;
        }

        var task = _tasks.Tasks.FirstOrDefault(t => t.Id == taskId);
        if (task is null)
        {
            UpdateActiveTaskPill();
            return;
        }

        if (IsTaskRunning(task))
        {
            PauseTask(task);
            return;
        }

        if (IsTaskPaused(task))
        {
            StartTask(task, openEditor: false);
        }
    }

    private static string FormatTaskDuration(DateTime? startedAt)
    {
        if (startedAt is null)
        {
            return "0м";
        }

        var span = DateTime.Now - startedAt.Value;
        if (span.TotalHours >= 1)
        {
            return $"{(int)span.TotalHours}ч {span.Minutes}м";
        }

        return $"{Math.Max(0, (int)span.TotalMinutes)}м";
    }
    private Border TaskTableHeader() => BuildTableHeader(
        ("Задача", new GridLength(2, GridUnitType.Star)),
        ("Дата", new GridLength(110)),
        ("Статус", new GridLength(100)),
        ("Действия", GridLength.Auto));

    /// <summary>Raycast-стиль: отдельные стеклянные строки, одна главная кнопка + меню «⋯».</summary>
    private Border TaskRaycastRow(TaskItem task)
    {
        var row = RaycastRowShell(allowTile: false);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel();
        var titleRow = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        titleRow.Children.Add(new Border
        {
            Width = 8,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Background = ImportanceBrush(task.Importance),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        titleRow.Children.Add(new TextBlock
        {
            Text = task.Title,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = (WpfBrush)FindResource("TextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        });
        left.Children.Add(titleRow);

        var meta = new TextBlock
        {
            Text = $"{(task.StartAt.Year <= 2000 ? "Без даты" : task.StartAt.ToString("dd.MM.yyyy HH:mm"))}  ·  {(IsTaskRunning(task) ? "В работе" : IsTaskPaused(task) ? "На паузе" : TaskStatusText(task))}",
            FontSize = 11,
            Foreground = (WpfBrush)FindResource("MutedBrush"),
            Margin = new Thickness(16, 4, 0, 0)
        };
        left.Children.Add(meta);
        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        var actions = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };

        var menuItems = new List<(string Label, Action Run)>();
        if (task.IsDone)
        {
            actions.Children.Add(CompactActionButton("Вернуть", () => RestoreTask(task)));
        }
        else if (IsTaskRunning(task))
        {
            actions.Children.Add(CompactActionButton("Пауза", () => PauseTask(task)));
            menuItems.Add(("Готово", () => CompleteTaskWithRecurrence(task)));
        }
        else if (IsTaskPaused(task))
        {
            actions.Children.Add(CompactActionButton("Далее", () => StartTask(task, openEditor: false)));
            menuItems.Add(("Готово", () => CompleteTaskWithRecurrence(task)));
        }
        else
        {
            actions.Children.Add(CompactActionButton("Начать", () => StartTask(task)));
            menuItems.Add(("Готово", () => CompleteTaskWithRecurrence(task)));
        }

        menuItems.Add(("Изменить", () => EditTask(task)));
        actions.Children.Add(RowOverflowButton(menuItems.ToArray()));
        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);

        row.Child = grid;
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (!IsInsideButton(e.OriginalSource as DependencyObject))
            {
                EditTask(task);
            }
        };
        return row;
    }

    private WpfButton RowOverflowButton(params (string Label, Action Run)[] items)
    {
        var button = new WpfButton
        {
            Content = UiIconFactory.CreateInherit("more", 14),
            Style = RequireStyle("IconButtonSmall"),
            Margin = new Thickness(2, 0, 0, 0),
            ToolTip = "Ещё действия"
        };
        System.Windows.Automation.AutomationProperties.SetName(button, "Ещё действия");

        // Меню 2.1: у каждого пункта иконка из общего набора; удаление — красным и отделено линией.
        var menu = new ContextMenu();
        foreach (var (label, run) in items)
        {
            var danger = label.StartsWith("Удалить", StringComparison.OrdinalIgnoreCase) || label.StartsWith("Удалить", StringComparison.CurrentCultureIgnoreCase);
            if (danger && menu.Items.Count > 0) menu.Items.Add(new Separator());
            menu.Items.Add(MenuEntry(label, MenuIconFor(label), run, danger: danger));
        }

        button.Click += (_, e) =>
        {
            e.Handled = true;
            menu.PlacementTarget = button;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        };
        return button;
    }

    /// <summary>Иконка пункта меню по смыслу подписи — один словарь на всё приложение.</summary>
    private static string? MenuIconFor(string label)
    {
        var l = label.ToLowerInvariant();
        if (l.StartsWith("подключ")) return "connect";
        if (l.Contains("избранн")) return "star";
        if (l.Contains("горяч") || l.Contains("клавиш")) return "keyboard";
        if (l.StartsWith("измен") || l.StartsWith("редакт") || l.StartsWith("переимен")) return "edit";
        if (l.StartsWith("копир")) return "copy";
        if (l.Contains("парол")) return "key";
        if (l.StartsWith("удал")) return "delete";
        if (l.StartsWith("открыть пап") || l.Contains("папк")) return "folder-open";
        if (l.StartsWith("открыть") || l.StartsWith("просмотр")) return "open";
        if (l.StartsWith("пауз")) return "pause";
        if (l.StartsWith("начать") || l.StartsWith("старт") || l.StartsWith("далее") || l.StartsWith("продолж")) return "play";
        if (l.StartsWith("готово") || l.StartsWith("заверш") || l.StartsWith("выполн")) return "check";
        if (l.StartsWith("отлож") || l.Contains("напомн")) return "clock";
        if (l.StartsWith("архив") || l.StartsWith("в архив")) return "archive";
        if (l.StartsWith("вернуть") || l.StartsWith("восстан")) return "reload";
        if (l.Contains("статус")) return "tag";
        if (l.Contains("workspace") || l.Contains("рабоч")) return "code";
        if (l.Contains("ии") || l.Contains("ai") || l.Contains("context")) return "sparkles";
        if (l.Contains("заметк")) return "nav-notes";
        if (l.Contains("задач")) return "nav-tasks";
        return null;
    }

    private Border TaskCompactRow(TaskItem task)
    {
        var grid = CreateTableGrid(
            new GridLength(2, GridUnitType.Star),
            new GridLength(110),
            new GridLength(100),
            GridLength.Auto);

        var titlePanel = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        titlePanel.Children.Add(new Border
        {
            Width = 8,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Background = ImportanceBrush(task.Importance),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        titlePanel.Children.Add(new TextBlock
        {
            Text = task.Title,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = (WpfBrush)FindResource("TextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = task.Title
        });
        AddCell(grid, 0, titlePanel);
        AddCell(grid, 1, Muted(task.StartAt.Year <= 2000 ? "—" : task.StartAt.ToString("dd.MM.yyyy HH:mm")));

        var statusText = IsTaskRunning(task) ? "В работе" : IsTaskPaused(task) ? "На паузе" : TaskStatusText(task);
        AddCell(grid, 2, Muted(statusText));

        var actions = CompactRowActions();
        if (task.IsDone)
        {
            actions.Children.Add(CompactActionButton("Вернуть", () => RestoreTask(task)));
        }
        else if (IsTaskRunning(task))
        {
            actions.Children.Add(CompactActionButton("Пауза", () => PauseTask(task)));
            actions.Children.Add(CompactActionButton("Готово", () => CompleteTaskWithRecurrence(task)));
        }
        else if (IsTaskPaused(task))
        {
            actions.Children.Add(CompactActionButton("Далее", () => StartTask(task, openEditor: false)));
            actions.Children.Add(CompactActionButton("Готово", () => CompleteTaskWithRecurrence(task)));
        }
        else
        {
            actions.Children.Add(CompactActionButton("Начать", () => StartTask(task)));
            actions.Children.Add(CompactActionButton("Готово", () => CompleteTaskWithRecurrence(task)));
        }

        actions.Children.Add(CompactIconButton(EditIconButton(() => EditTask(task))));
        AddCell(grid, 3, actions);

        return WrapTableRow(grid, () => EditTask(task));
    }
}
