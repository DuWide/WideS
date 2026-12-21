using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using WpfBrush = System.Windows.Media.Brush;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfButton = System.Windows.Controls.Button;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfMessageBox = System.Windows.MessageBox;
using WpfClipboard = System.Windows.Clipboard;

namespace DevCockpit;

public partial class MainWindow
{
    private int _logSessionCount;
    private int _logSessionErrorCount;
    // Действия пунктов меню по порядку — для Ctrl+1…9.
    private readonly List<Action> _navActions = new();
    // Разделители групп меню, видимые только в компактной панели (там скрыты заголовки групп).
    private readonly List<FrameworkElement> _navCompactDividers = new();
    private string _breadcrumb = "";
    private string _taskTab = "Все";
    private string _projectStatusFilter = "Active";
    private readonly List<TextBlock> _navGroups = [];
    private readonly Dictionary<string, TextBlock> _navLabels = new(StringComparer.OrdinalIgnoreCase);

    private void AfterLoadData()
    {
        var smokeTheme = Environment.GetEnvironmentVariable("WIDES_THEME");
        ApplyTheme(string.IsNullOrWhiteSpace(smokeTheme) ? _settings.AccentTheme : smokeTheme);
        UpdateResponsiveSidebar();
    }

    /// <summary>В узком окне (половина экрана) полная боковая панель съедает слишком много места.</summary>
    private const double CompactSidebarWidthThreshold = 940;

    private bool? _compactSidebarApplied;

    private void UpdateResponsiveSidebar()
    {
        if (_immersiveMode)
        {
            // В режиме чтения боковая панель скрыта; ширину восстановим при выходе.
            return;
        }

        var width = IsLoaded ? ActualWidth : Width;
        var compact = _settings.CompactSidebar || width < CompactSidebarWidthThreshold;
        if (_compactSidebarApplied == compact)
        {
            return;
        }

        _compactSidebarApplied = compact;
        ApplyCompactSidebar(compact);
    }

    private void ApplyCompactSidebar(bool compact)
    {
        // Узкая панель (64 px): только иконки; подписи, группы, быстрые подключения и плеер скрыты.
        SidebarColumn.Width = new GridLength(compact ? 64 : 236);
        SidebarInnerGrid.Margin = compact ? new Thickness(8, 0, 8, 8) : new Thickness(12, 0, 12, 12);
        BrandText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        BrandPanel.Margin = compact ? new Thickness(6, 0, 0, 0) : new Thickness(6, 0, 0, 0);
        GlobalSearchLabel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        GlobalSearchKeyHint.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        GlobalSearchButton.Padding = compact ? new Thickness(15, 0, 0, 0) : new Thickness(10, 0, 6, 0);
        QuickConnectPanel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;

        foreach (var group in _navGroups)
        {
            group.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        }

        foreach (var divider in _navCompactDividers)
        {
            divider.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        }

        foreach (var (key, button) in _sideNavButtons)
        {
            if (_navLabels.TryGetValue(key, out var label))
            {
                label.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            }

            if (_navBadges.TryGetValue(key, out var badge))
            {
                // В узкой панели счётчик садится на угол иконки, в широкой — справа в строке.
                Grid.SetColumn(badge.Badge, compact ? 0 : 2);
                badge.Badge.VerticalAlignment = compact ? VerticalAlignment.Top : VerticalAlignment.Center;
                badge.Badge.Margin = compact ? new Thickness(0, -7, -12, 0) : new Thickness(0);
                badge.Badge.Height = compact ? 16 : 18;
                badge.Badge.MinWidth = compact ? 16 : 18;
            }

            button.MinWidth = 0;
            button.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = compact
                ? System.Windows.HorizontalAlignment.Center
                : System.Windows.HorizontalAlignment.Stretch;
            button.Padding = compact ? new Thickness(0) : new Thickness(10, 0, 8, 0);
            button.Height = compact ? 40 : 34;
        }

        // Низ панели: в узкой — Dock и Журнал под «Настройками» столбиком.
        Grid.SetColumn(SidebarToolsPanel, compact ? 0 : 1);
        Grid.SetRow(SidebarToolsPanel, compact ? 1 : 0);
        SidebarToolsPanel.Orientation = compact ? System.Windows.Controls.Orientation.Vertical : System.Windows.Controls.Orientation.Horizontal;
        SidebarToolsPanel.HorizontalAlignment = compact ? System.Windows.HorizontalAlignment.Center : System.Windows.HorizontalAlignment.Right;
        SidebarToolsPanel.Margin = compact ? new Thickness(0, 4, 0, 0) : new Thickness(4, 0, 0, 0);

        _lastNowPlayingKey = null;
        if (compact) NowPlayingPanel.Visibility = Visibility.Collapsed;
        UpdateNavHighlight();
    }

    private void UpdateLogPreview()
    {
        JournalBadge.Visibility = _logSessionCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        JournalBadgeText.Text = _logSessionCount > 99 ? "99+" : _logSessionCount.ToString();
        // Обычные записи — нейтральный серый счётчик; красный только при ошибках.
        var hasErrors = _logSessionErrorCount > 0;
        JournalBadge.SetResourceReference(Border.BackgroundProperty, hasErrors ? "DangerBrush" : "ElevatedBgBrush");
        JournalBadgeText.SetResourceReference(TextBlock.ForegroundProperty, hasErrors ? "AccentForegroundBrush" : "MutedBrush");
        if (_logSessionCount > 0)
        {
            JournalButton.ToolTip = hasErrors
                ? $"Журнал действий ({_logSessionCount} новых, ошибок: {_logSessionErrorCount})"
                : $"Журнал действий ({_logSessionCount} новых)";
        }
        else
        {
            JournalButton.ToolTip = "Журнал действий";
        }
    }

    private void AddNavGroup(string title)
    {
        var header = new TextBlock
        {
            Text = title,
            FontSize = DesignTokens.FontCaption,
            FontWeight = FontWeights.SemiBold,
            Foreground = (WpfBrush)FindResource("SubtleBrush"),
            Margin = new Thickness(10, NavPanel.Children.Count == 0 ? 4 : 18, 0, 6)
        };
        _navGroups.Add(header);
        if (NavPanel.Children.Count > 0)
        {
            var divider = new Border
            {
                Height = 1,
                Margin = new Thickness(10, 8, 10, 8),
                Visibility = Visibility.Collapsed
            };
            divider.SetResourceReference(Border.BackgroundProperty, "HairlineStrongBrush");
            _navCompactDividers.Add(divider);
            NavPanel.Children.Add(divider);
        }

        NavPanel.Children.Add(header);
    }

    private void BuildNavGrouped()
    {
        NavPanel.Children.Clear();
        NavBottomPanel.Children.Clear();
        _sideNavButtons.Clear();
        _navBadges.Clear();
        _navGroups.Clear();
        _navLabels.Clear();
        _navActions.Clear();
        _navCompactDividers.Clear();

        AddNavGroup("Главное");
        AddNav("Личный Хаб", "hub", ShowHub);
        AddNav("Инбокс", "inbox", ShowInbox);
        AddNav("Заметки", "notes", ShowNotes);
        AddNav("Подключения", "connections", ShowConnections);
        AddNav("Задачи", "tasks", ShowTasks);
        // 3.0: разделы можно выключить в «Настройки → Разделы».
        if (SectionEnabled("media") || SectionEnabled("messengers") || SectionEnabled("music") || SectionEnabled("tiktok") || SectionEnabled("manga"))
        {
            AddNavGroup("Личное и медиа");
        }

        if (SectionEnabled("media")) AddNav("Медиа и хотелки", "media", ShowMediaShelf);
        if (SectionEnabled("messengers")) AddNav("Мессенджеры", "messengers", ShowMessengers);
        if (SectionEnabled("music")) AddNav("Музыка", "music", ShowMusic);
        if (SectionEnabled("tiktok")) AddNav("TikTok", "tiktok", ShowTikTok);
        if (SectionEnabled("manga")) AddNav("Манга", "manga", ShowManga);
        AddNav("Настройки", "settings", ShowSettings, NavBottomPanel);
        UpdateNavHighlight();
        _compactSidebarApplied = null;
        UpdateResponsiveSidebar();
        UpdateUnreadIndicators();
        RenderSidebarQuickConnect();
    }

    /// <summary>
    /// «Быстрое подключение» в боковой панели: до 5 избранных (или частых) серверов — подключение одним щелчком,
    /// без перехода в раздел. Справа — глобальная горячая клавиша сервера, если назначена.
    /// </summary>
    private void RenderSidebarQuickConnect()
    {
        QuickConnectPanel.Children.Clear();
        var items = QuickConnections(5);
        if (items.Count == 0)
        {
            return;
        }

        var header = new Grid { Margin = new Thickness(10, 18, 4, 6) };
        header.Children.Add(new TextBlock
        {
            Text = "Быстрое подключение",
            FontSize = DesignTokens.FontCaption,
            FontWeight = FontWeights.SemiBold,
            Foreground = (WpfBrush)FindResource("SubtleBrush"),
            VerticalAlignment = VerticalAlignment.Center
        });
        QuickConnectPanel.Children.Add(header);

        foreach (var item in items)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var dot = new Border
            {
                Width = 20,
                Height = 20,
                CornerRadius = new CornerRadius(6),
                Child = UiIconFactory.CreateInherit(item.Type.Equals("RDP", StringComparison.OrdinalIgnoreCase) ? "server" : "nav-connections", 12),
                VerticalAlignment = VerticalAlignment.Center
            };
            dot.SetResourceReference(Border.BackgroundProperty, item.IsFavorite ? "AccentSoftBgBrush" : "SurfaceRaisedBrush");
            if (item.IsFavorite) dot.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "AccentBrush");
            row.Children.Add(dot);
            var name = new TextBlock
            {
                Text = item.ToString(),
                Margin = new Thickness(12, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(name, 1);
            row.Children.Add(name);
            if (!string.IsNullOrWhiteSpace(item.Hotkey))
            {
                var hint = new TextBlock
                {
                    Text = item.Hotkey.Replace("Ctrl+", "^").Replace("Alt+", "⌥").Replace("Shift+", "⇧"),
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center
                };
                hint.SetResourceReference(TextBlock.ForegroundProperty, "SubtleBrush");
                Grid.SetColumn(hint, 2);
                row.Children.Add(hint);
            }

            var button = new WpfButton
            {
                Content = row,
                Style = RequireStyle("NavButton"),
                Height = 32,
                Padding = new Thickness(10, 0, 8, 0),
                HorizontalContentAlignment = System.Windows.HorizontalAlignment.Stretch,
                ToolTip = string.IsNullOrWhiteSpace(item.Hotkey)
                    ? $"Подключиться: {item} ({item.Type})"
                    : $"Подключиться: {item} ({item.Type}) · {item.Hotkey}"
            };
            System.Windows.Automation.AutomationProperties.SetName(button, $"Подключиться к {item}");
            var captured = item;
            button.Click += (_, _) => Connect(captured);
            QuickConnectPanel.Children.Add(button);
        }
    }

    private void SetProjectStatus(ProjectProfile project, string status)
    {
        project.Status = status;
        _projectStore.Save(_projects);
        AddLog("OK", $"Статус «{project.Name}»: {UiHelpers.ProjectStatusDisplay(status)}");
        if (_currentViewKey == "projects") ShowProjects();
        else RefreshCurrentView();
    }

    private void SetTitle(string title, string subtitle, string? breadcrumb = null)
    {
        UseStandardContentLayout();
        ContentScrollViewer.ScrollToTop();
        _breadcrumb = breadcrumb ?? title;
        PageTitle.Text = title;
        PageTitle.ToolTip = null;
        // 2.2.0: компактная шапка — только у мессенджеров; остальные разделы возвращают обычную.
        if (!_immersiveMode) TitleBarRow.Height = new GridLength(56);
        PageTitle.Visibility = Visibility.Visible;
        WebZoomGroup.Visibility = Visibility.Visible;
        PageSubtitle.ToolTip = null;
        SetSubtitle(subtitle);
        HeaderActionsPanel.Children.Clear();
        // 3.0.1: переключатель мессенджеров слева убираем при переходе в любой другой раздел.
        HeaderLeadingPanel.Content = null;
    }

    /// <summary>Подзаголовок страницы под названием (счётчики, путь проекта). Пусто — скрыт.</summary>
    private void SetSubtitle(string? subtitle)
    {
        PageSubtitle.Text = subtitle ?? "";
        PageSubtitle.Visibility = string.IsNullOrWhiteSpace(subtitle) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Действия страницы в шапке справа (главная кнопка, переключатели). Заменяет прежние.</summary>
    private void SetHeaderActions(params UIElement?[] items)
    {
        HeaderActionsPanel.Children.Clear();
        foreach (var item in items)
        {
            if (item is null) continue;
            if (HeaderActionsPanel.Children.Count > 0 && item is FrameworkElement fe && fe.Margin == default)
            {
                fe.Margin = new Thickness(8, 0, 0, 0);
            }

            HeaderActionsPanel.Children.Add(item);
        }
    }

    private Storyboard? _raycastGlowStoryboard;
    private bool _glowAnimationRunning;

    private const int WmEnterSizeMove = 0x0231;
    private const int WmExitSizeMove = 0x0232;
    private bool _inSizeMove;

    /// <summary>
    /// Окно начали перетаскивать или тянуть за край. Пульсацию свечения ставим на паузу (кадр замирает
    /// как есть, без скачка): иначе 20 раз в секунду перерисовывается всё окно, пока Windows его двигает,
    /// а при переходе на монитор с другим масштабом это накладывается на полную перестройку окна.
    /// </summary>
    private void OnEnterSizeMove()
    {
        _inSizeMove = true;
        if (_glowAnimationRunning)
        {
            _raycastGlowStoryboard?.Pause(AmbientGlowLayer);
        }
    }

    private void OnExitSizeMove()
    {
        _inSizeMove = false;
        if (_glowAnimationRunning)
        {
            _raycastGlowStoryboard?.Resume(AmbientGlowLayer);
        }
    }

    /// <summary>Переход на монитор с другим масштабом: замеряем, сколько окно перестраивалось (видно в «Журнале»).</summary>
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        base.OnDpiChanged(oldDpi, newDpi);
        Dispatcher.BeginInvoke(() =>
        {
            AddLog("INFO", $"Монитор {Math.Round(oldDpi.DpiScaleX * 100)}% → {Math.Round(newDpi.DpiScaleX * 100)}%: окно перестроено за {watch.ElapsedMilliseconds} мс.");
        }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    /// <summary>
    /// Пульсация свечения темы Raycast — бесконечная анимация поверх размытых слоёв на всё окно:
    /// каждый её кадр заставляет перерисовывать весь интерфейс. Поэтому она идёт только когда окно
    /// реально видно и не включён режим производительности; иначе свечение остаётся статичным.
    /// </summary>
    private void UpdateGlowAnimationState()
    {
        if (_raycastGlowStoryboard is null && AmbientGlowLayer.Resources["RaycastGlowPulse"] is Storyboard sb)
        {
            _raycastGlowStoryboard = sb;
        }

        if (_raycastGlowStoryboard is null)
        {
            return;
        }

        var shouldRun = AmbientGlowLayer.Visibility == Visibility.Visible &&
                        !PerformanceProfile.ReducedEffects &&
                        IsVisible &&
                        WindowState != WindowState.Minimized;
        if (shouldRun == _glowAnimationRunning)
        {
            return;
        }

        _glowAnimationRunning = shouldRun;
        if (shouldRun)
        {
            _raycastGlowStoryboard.Begin(AmbientGlowLayer, true);
            if (_inSizeMove)
            {
                _raycastGlowStoryboard.Pause(AmbientGlowLayer);
            }
        }
        else
        {
            _raycastGlowStoryboard.Stop(AmbientGlowLayer);
            AmbientGlowLayer.Opacity = 0.85;
            GlowParallax.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, null);
            GlowParallax.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, null);
            GlowParallax.X = 0;
            GlowParallax.Y = 0;
        }
    }

    private long _lastGlowParallaxTick;

    /// <summary>
    /// Лёгкий параллакс: свечение плавно смещается за курсором (до ±18 px), будто лежит глубже интерфейса.
    /// Обновление не чаще 8 раз в секунду, короткая анимация с малой частотой кадров — почти бесплатно.
    /// </summary>
    private void OnGlowMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_glowAnimationRunning || _inSizeMove || ActualWidth <= 0 || ActualHeight <= 0)
        {
            return;
        }

        var now = Environment.TickCount64;
        if (now - _lastGlowParallaxTick < 120)
        {
            return;
        }

        _lastGlowParallaxTick = now;
        var p = e.GetPosition(this);
        var dx = (p.X / ActualWidth - 0.5) * 36;
        var dy = (p.Y / ActualHeight - 0.5) * 24;
        AnimateParallax(System.Windows.Media.TranslateTransform.XProperty, dx);
        AnimateParallax(System.Windows.Media.TranslateTransform.YProperty, dy);
    }

    private void AnimateParallax(DependencyProperty property, double to)
    {
        var animation = new DoubleAnimation(to, TimeSpan.FromMilliseconds(900))
        {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseOut }
        };
        Timeline.SetDesiredFrameRate(animation, 30);
        animation.Freeze();
        GlowParallax.BeginAnimation(property, animation, HandoffBehavior.SnapshotAndReplace);
    }

    private void ApplyTheme(string theme)
    {
        ThemeService.Apply(theme);
        var raycast = ThemeService.UsesAmbientGlow(theme);
        AmbientGlowLayer.Visibility = raycast ? Visibility.Visible : Visibility.Collapsed;

        _glowAnimationRunning = false;
        _raycastGlowStoryboard?.Stop(AmbientGlowLayer);
        UpdateGlowAnimationState();

        // Raycast UX: воздух + просвечивающий контент; обычные темы — как раньше.
        ContentScrollViewer.Background = System.Windows.Media.Brushes.Transparent;
        ContentScrollViewer.Padding = DesignTokens.PagePadding;
        // Рамка окна — волосяная линия (видна на светлых обоях), боковая панель отделена такой же линией.
        RootChromeBorder.BorderThickness = new Thickness(1);

        _dockWindow?.RefreshTheme();
        _dynamicIsland?.ApplyAccent(ThemeService.GlowPrimaryColor(theme));
    }

    private void CompleteTaskWithRecurrence(TaskItem task)
    {
        if (!task.Recurrence.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            var next = task.Recurrence.Equals("Weekly", StringComparison.OrdinalIgnoreCase)
                ? task.StartAt.AddDays(7)
                : task.StartAt.AddDays(1);
            var clone = new TaskItem
            {
                Title = task.Title,
                Description = task.Description,
                Importance = task.Importance,
                StartAt = next,
                EndAt = next.AddHours(1),
                ReminderAt = next,
                Recurrence = task.Recurrence,
                Status = "Новая",
                CreatedAt = DateTime.Now
            };
            _tasks.Tasks.Add(clone);
        }

        ArchiveTask(task);
    }

    private void TouchProjectOpened(ProjectProfile? project)
    {
        if (project is null) return;
        project.LastOpenedAt = DateTime.Now;
        _projectStore.Save(_projects);
    }

    private async void StartReachabilityIndicator(ConnectionItem item, TextBlock indicator)
    {
        indicator.Text = "Проверка…";
        indicator.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        var ok = await UiHelpers.CheckReachabilityAsync(item.Address, item.Type);
        indicator.Text = ok == true ? "● Доступен" : ok == false ? "○ Не отвечает" : "Проверка недоступна для этого типа";
        indicator.SetResourceReference(TextBlock.ForegroundProperty, ok == true ? "SuccessDotBrush" : ok == false ? "DangerTextBrush" : "MutedBrush");
    }

    private void ExportData()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "ZIP archive|*.zip",
            FileName = $"WideS-data-export-{DateTime.Now:yyyyMMdd}.zip"
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            if (File.Exists(dialog.FileName)) File.Delete(dialog.FileName);
            System.IO.Compression.ZipFile.CreateFromDirectory(AppPaths.DataDirectory, dialog.FileName);
            AddLog("OK", $"Экспорт данных: {dialog.FileName}");
        }
        catch (Exception ex)
        {
            AddLog("ERR", ex.Message);
        }
    }

    // =====================================================================
    // UI-кит WideS 2.1: общие строительные блоки страниц.
    // Каждая страница собирается из них — так у всех экранов одинаковые
    // отступы (сетка 4/8), радиусы (8 / 12), шрифты, состояния и иконки.
    // =====================================================================

    /// <summary>Элемент сегментированного переключателя (фильтры, вкладки, вид).</summary>
    private sealed record SegmentItem(string Text, bool Selected, Action Action, string? Icon = null, int? Count = null, string? Tooltip = null);

    /// <summary>Содержимое кнопки «иконка + подпись» (иконка берёт цвет текста кнопки).</summary>
    private static FrameworkElement IconLabel(string? icon, string text, double iconSize = 16)
    {
        var stack = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (!string.IsNullOrWhiteSpace(icon))
        {
            var glyph = UiIconFactory.CreateInherit(icon, iconSize);
            glyph.VerticalAlignment = VerticalAlignment.Center;
            stack.Children.Add(glyph);
        }

        if (!string.IsNullOrEmpty(text))
        {
            stack.Children.Add(new TextBlock
            {
                Text = text,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(string.IsNullOrWhiteSpace(icon) ? 0 : 8, 0, 0, 0)
            });
        }

        return stack;
    }

    /// <summary>Главное действие страницы: красная кнопка с иконкой. На экране — одна.</summary>
    private WpfButton PrimaryAction(string text, string? icon, Action action, string? tooltip = null)
    {
        var button = new WpfButton
        {
            Style = RequireStyle("PrimaryButton"),
            Content = IconLabel(icon, text),
            Padding = new Thickness(string.IsNullOrWhiteSpace(icon) ? 14 : 12, 0, 14, 0),
            ToolTip = tooltip
        };
        System.Windows.Automation.AutomationProperties.SetName(button, text);
        button.Click += (_, _) => action();
        return button;
    }

    /// <summary>Второстепенное действие: стеклянная кнопка с иконкой.</summary>
    private WpfButton SecondaryAction(string text, string? icon, Action action, string? tooltip = null, bool danger = false)
    {
        var button = new WpfButton
        {
            Style = RequireStyle(danger ? "DangerButton" : "GhostButton"),
            Content = IconLabel(icon, text),
            Padding = new Thickness(string.IsNullOrWhiteSpace(icon) ? 14 : 10, 0, 12, 0),
            ToolTip = tooltip
        };
        System.Windows.Automation.AutomationProperties.SetName(button, text);
        button.Click += (_, _) => action();
        return button;
    }

    /// <summary>Тихое действие (текст + иконка без подложки до наведения).</summary>
    private WpfButton SubtleAction(string text, string? icon, Action action, string? tooltip = null)
    {
        var button = new WpfButton
        {
            Style = RequireStyle("SubtleButton"),
            Content = IconLabel(icon, text, 14),
            ToolTip = tooltip
        };
        System.Windows.Automation.AutomationProperties.SetName(button, text);
        button.Click += (_, _) => action();
        return button;
    }

    /// <summary>
    /// Сегментированный переключатель: все варианты в одной капсуле, выбранный — светлый.
    /// Заменяет россыпь отдельных кнопок-фильтров.
    /// </summary>
    private Border Segmented(IEnumerable<SegmentItem> items, string? automationName = null)
    {
        var stack = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        foreach (var item in items)
        {
            var content = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            if (!string.IsNullOrWhiteSpace(item.Icon))
            {
                var glyph = UiIconFactory.CreateInherit(item.Icon, 14);
                glyph.VerticalAlignment = VerticalAlignment.Center;
                content.Children.Add(glyph);
            }

            if (!string.IsNullOrEmpty(item.Text))
            {
                content.Children.Add(new TextBlock
                {
                    Text = item.Text,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(string.IsNullOrWhiteSpace(item.Icon) ? 0 : 6, 0, 0, 0)
                });
            }

            if (item.Count is int count && count > 0)
            {
                var countText = new TextBlock
                {
                    Text = count > 99 ? "99+" : count.ToString(),
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(6, 0, 0, 0)
                };
                countText.SetResourceReference(TextBlock.ForegroundProperty, "SubtleBrush");
                content.Children.Add(countText);
            }

            var button = new WpfButton
            {
                Content = content,
                Style = RequireStyle(item.Selected ? "SegmentButtonActive" : "SegmentButton"),
                ToolTip = item.Tooltip,
                Padding = string.IsNullOrEmpty(item.Text) ? new Thickness(7, 0, 7, 0) : new Thickness(10, 0, 10, 0)
            };
            System.Windows.Automation.AutomationProperties.SetName(button, item.Selected ? $"{item.Text ?? item.Tooltip} (выбрано)" : item.Text ?? item.Tooltip ?? "");
            var action = item.Action;
            button.Click += (_, _) => action();
            stack.Children.Add(button);
        }

        var host = new Border { Style = RequireStyle("SegmentHost"), Child = stack };
        if (automationName is not null) System.Windows.Automation.AutomationProperties.SetName(host, automationName);
        return host;
    }

    /// <summary>
    /// Панель инструментов раздела: лупа + поле поиска на всю ширину и справа переключатели —
    /// одна полоса вместо отдельных полей и кнопок.
    /// </summary>
    private Border Toolbar(WpfTextBox? search, params UIElement?[] trailing)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 120 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (search is not null)
        {
            var glass = UiIconFactory.Create("search", 16, "SubtleBrush");
            glass.Margin = new Thickness(6, 0, 4, 0);
            glass.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(glass);
            search.Style = RequireStyle("SearchTextBox");
            search.MinWidth = 120;
            search.Margin = new Thickness(0);
            search.Width = double.NaN;
            search.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
            Grid.SetColumn(search, 1);
            grid.Children.Add(search);
        }

        var right = new WrapPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var item in trailing)
        {
            if (item is null) continue;
            if (item is FrameworkElement fe) fe.Margin = new Thickness(6, 0, 0, 0);
            right.Children.Add(item);
        }

        Grid.SetColumn(right, search is null ? 0 : 2);
        if (search is null) Grid.SetColumnSpan(right, 3);
        grid.Children.Add(right);
        return new Border { Style = RequireStyle("SectionToolbar"), Child = grid };
    }

    /// <summary>Заголовок группы в списке: «Избранные  3» и необязательное действие справа.</summary>
    private FrameworkElement SectionHeader(string title, int? count = null, UIElement? trailing = null, bool first = false)
    {
        var grid = new Grid { Margin = new Thickness(4, first ? 0 : 20, 4, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var stack = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var text = new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        text.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        stack.Children.Add(text);
        if (count is int c)
        {
            var pill = new Border { Style = RequireStyle("Chip"), Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(6, 0, 6, 1) };
            var pillText = new TextBlock { Text = c.ToString(), FontSize = 11, FontWeight = FontWeights.SemiBold };
            pillText.SetResourceReference(TextBlock.ForegroundProperty, "SubtleBrush");
            pill.Child = pillText;
            stack.Children.Add(pill);
        }

        grid.Children.Add(stack);
        if (trailing is not null)
        {
            Grid.SetColumn(trailing, 1);
            grid.Children.Add(trailing);
        }

        return grid;
    }

    /// <summary>Одна поверхность на группу строк; строки разделены волосяной линией с отступом под иконку.</summary>
    private Border GroupPanel(IEnumerable<UIElement> rows, double dividerIndent = 52)
    {
        var stack = new StackPanel();
        foreach (var row in rows)
        {
            if (stack.Children.Count > 0)
            {
                var line = new Border { Height = 1, Margin = new Thickness(dividerIndent, 0, 8, 0), IsHitTestVisible = false };
                line.SetResourceReference(Border.BackgroundProperty, "HairlineBrush");
                stack.Children.Add(line);
            }

            stack.Children.Add(row);
        }

        return new Border { Style = RequireStyle("GroupPanel"), Child = stack };
    }

    /// <summary>Квадратная плитка-иконка строки: тонированный фон + контурная иконка.</summary>
    private static Border IconTile(string icon, double size = 32, string backgroundKey = "SurfaceRaisedBrush", string iconKey = "IconBrush")
    {
        var tile = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size >= 40 ? 12 : 8),
            Child = UiIconFactory.Create(icon, size >= 40 ? 20 : 16, iconKey),
            VerticalAlignment = VerticalAlignment.Center
        };
        tile.SetResourceReference(Border.BackgroundProperty, backgroundKey);
        tile.SetResourceReference(Border.BorderBrushProperty, "HairlineBrush");
        tile.BorderThickness = new Thickness(1);
        return tile;
    }

    /// <summary>Маленькая метка (тип, статус, тег).</summary>
    private Border Chip(string text, string? foregroundKey = null, string? backgroundKey = null)
    {
        var label = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.Medium };
        label.SetResourceReference(TextBlock.ForegroundProperty, foregroundKey ?? "MutedBrush");
        var chip = new Border { Style = RequireStyle("Chip"), Child = label };
        if (backgroundKey is not null) chip.SetResourceReference(Border.BackgroundProperty, backgroundKey);
        return chip;
    }

    /// <summary>
    /// Строка списка 2.1: плитка-иконка | название + подпись | метаданные | действия (появляются при наведении).
    /// Щелчок по строке — open, двойной щелчок — activate (например, подключиться).
    /// </summary>
    private Border EntityRow(
        Border? leading,
        string title,
        string? subtitle,
        UIElement? meta,
        IReadOnlyList<UIElement>? actions,
        Action? open,
        Action? activate = null,
        bool selected = false,
        bool alwaysShowActions = false)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (leading is not null)
        {
            leading.Margin = new Thickness(0, 0, 12, 0);
            grid.Children.Add(leading);
        }

        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            var sub = new TextBlock
            {
                Text = subtitle,
                FontSize = 12,
                Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            texts.Children.Add(sub);
        }

        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);

        if (meta is not null)
        {
            if (meta is FrameworkElement metaElement)
            {
                metaElement.Margin = new Thickness(12, 0, 4, 0);
                metaElement.VerticalAlignment = VerticalAlignment.Center;
            }

            Grid.SetColumn(meta, 2);
            grid.Children.Add(meta);
        }

        StackPanel? actionPanel = null;
        if (actions is { Count: > 0 })
        {
            actionPanel = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
                Opacity = alwaysShowActions || selected ? 1 : 0
            };
            foreach (var action in actions) actionPanel.Children.Add(action);
            Grid.SetColumn(actionPanel, 3);
            grid.Children.Add(actionPanel);
        }

        var row = new Border
        {
            Child = grid,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 8, 8, 8),
            MinHeight = 52,
            Cursor = open is null && activate is null ? null : System.Windows.Input.Cursors.Hand,
            Background = WpfBrushes.Transparent,
            Focusable = false
        };
        if (selected) row.SetResourceReference(Border.BackgroundProperty, "SurfaceSelectedBrush");
        row.MouseEnter += (_, _) =>
        {
            if (!selected) row.SetResourceReference(Border.BackgroundProperty, "SurfaceHoverBrush");
            if (actionPanel is not null) actionPanel.Opacity = 1;
        };
        row.MouseLeave += (_, _) =>
        {
            if (!selected) row.Background = WpfBrushes.Transparent;
            if (actionPanel is not null && !alwaysShowActions && !selected) actionPanel.Opacity = 0;
        };
        // Кнопки действий доступны и с клавиатуры: при фокусе внутри строки они тоже видны.
        row.IsKeyboardFocusWithinChanged += (_, _) =>
        {
            if (actionPanel is not null && !alwaysShowActions && !selected) actionPanel.Opacity = row.IsKeyboardFocusWithin || row.IsMouseOver ? 1 : 0;
        };
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (IsInsideButton(e.OriginalSource as DependencyObject)) return;
            e.Handled = true;
            open?.Invoke();
        };
        if (activate is not null)
        {
            row.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ClickCount == 2 && !IsInsideButton(e.OriginalSource as DependencyObject))
                {
                    e.Handled = true;
                    activate();
                }
            };
        }

        return row;
    }

    /// <summary>Пустое состояние: иконка в светящемся круге, заголовок, подсказка и действие.</summary>
    private FrameworkElement EmptyState(string icon, string title, string hint, UIElement? action = null)
    {
        var stack = new StackPanel
        {
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(24, 48, 24, 48),
            MaxWidth = 420
        };
        var circle = new Border
        {
            Width = 56,
            Height = 56,
            CornerRadius = new CornerRadius(16),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            Child = UiIconFactory.Create(icon, 24, "AccentBrush"),
            BorderThickness = new Thickness(1),
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = System.Windows.Media.Color.FromRgb(0xE1, 0x1D, 0x2E),
                BlurRadius = 28,
                ShadowDepth = 0,
                Opacity = 0.35
            }
        };
        circle.SetResourceReference(Border.BackgroundProperty, "AccentSoftBgBrush");
        circle.SetResourceReference(Border.BorderBrushProperty, "AccentBorderBrush");
        stack.Children.Add(circle);
        stack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 16, 0, 4),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        });
        var hintText = new TextBlock
        {
            Text = hint,
            FontSize = 13,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        hintText.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        stack.Children.Add(hintText);
        if (action is FrameworkElement actionElement)
        {
            actionElement.Margin = new Thickness(0, 16, 0, 0);
            actionElement.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
            stack.Children.Add(actionElement);
        }

        return stack;
    }

    /// <summary>Мелкий вторичный текст (дата, счётчик) для правой колонки строки.</summary>
    private static TextBlock MetaText(string text)
    {
        var block = new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        block.SetResourceReference(TextBlock.ForegroundProperty, "SubtleBrush");
        return block;
    }

    /// <summary>Пункт меню «⋮» с иконкой слева.</summary>
    private static System.Windows.Controls.MenuItem MenuEntry(string header, string? icon, Action action, string? gesture = null, bool danger = false)
    {
        var item = new System.Windows.Controls.MenuItem { Header = header, InputGestureText = gesture ?? "" };
        if (!string.IsNullOrWhiteSpace(icon))
        {
            item.Icon = UiIconFactory.Create(icon, 16, danger ? "DangerTextBrush" : "MutedBrush");
        }

        if (danger) item.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "DangerTextBrush");
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>Кнопка «⋮», открывающая меню под собой.</summary>
    private WpfButton OverflowMenuButton(string tooltip, params System.Windows.Controls.Control[] items)
    {
        var button = IconButton("more", () => { }, tooltip, 28);
        var menu = new System.Windows.Controls.ContextMenu();
        foreach (var item in items) menu.Items.Add(item);
        button.Click += (_, _) =>
        {
            menu.PlacementTarget = button;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        };
        return button;
    }

    /// <summary>Простой вертикальный стек с одинаковым шагом между блоками.</summary>
    private static StackPanel VStack(double gap, params UIElement?[] children)
    {
        var stack = new StackPanel();
        foreach (var child in children)
        {
            if (child is null) continue;
            if (stack.Children.Count > 0 && child is FrameworkElement fe && fe.Margin == default) fe.Margin = new Thickness(0, gap, 0, 0);
            stack.Children.Add(child);
        }

        return stack;
    }
}
