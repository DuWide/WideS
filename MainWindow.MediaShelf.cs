using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WpfButton = System.Windows.Controls.Button;
using WpfColor = System.Windows.Media.Color;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfImage = System.Windows.Controls.Image;

namespace DevCockpit;

/// <summary>
/// 3.0: личная визуальная полка «Медиа и хотелки» (Игры, Фильмы и сериалы, Манга, Гаджеты).
/// Хранится в %APPDATA%\WideS\media-shelf.json.
/// </summary>
public partial class MainWindow
{
    private static readonly string[] MediaCategories = ["Игры", "Фильмы и сериалы", "Манга", "Гаджеты"];
    private static readonly string[] MediaStatuses = ["Хочу", "В процессе", "Готово"];

    private string _mediaCategoryFilter = "Все";
    private string _mediaStatusFilter = "Все";

    private void ShowMediaShelf()
    {
        EnterView("media");
        _viewScope = "media";
        var total = _mediaShelf.Items.Count;
        var active = _mediaShelf.Items.Count(i => i.Status == "В процессе");
        SetTitle("Медиа и хотелки", total == 0
            ? "Игры, фильмы, манга и гаджеты — красивая полка вместо сухого списка"
            : $"{total} на полке · в процессе {active}");
        SetHeaderActions();
        UseFixedContentLayout();

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var shelfWrap = new WrapPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            Margin = new Thickness(0, 6, 8, 20)
        };
        var scroll = new ScrollViewer
        {
            Content = shelfWrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 0, -8, 0)
        };
        Grid.SetRow(scroll, 2);

        void RenderShelf()
        {
            shelfWrap.Children.Clear();
            var filtered = _mediaShelf.Items
                .Where(i => _mediaCategoryFilter == "Все" || i.Category.Equals(_mediaCategoryFilter, StringComparison.OrdinalIgnoreCase))
                .Where(i => _mediaStatusFilter == "Все" || i.Status.Equals(_mediaStatusFilter, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(i => i.Status == "В процессе")
                .ThenByDescending(i => i.UpdatedAt)
                .ToList();

            if (filtered.Count == 0)
            {
                shelfWrap.Children.Add(EmptyState("manga", "На полке пока пусто",
                    "Введите название игры, фильма, манги или гаджета сверху (можно вставить Ctrl+V обложку) и нажмите Enter."));
                return;
            }

            foreach (var item in filtered)
            {
                shelfWrap.Children.Add(BuildMediaPosterCard(item, () => ShowMediaShelf()));
            }
        }

        // Верхняя строка быстрого добавления на полку
        var addBar = BuildMediaQuickAddBar(() => ShowMediaShelf());
        addBar.Margin = new Thickness(0, 0, 0, 10);
        Grid.SetRow(addBar, 0);
        root.Children.Add(addBar);

        // Фильтры категорий и статусов
        var filtersStack = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        var catWrap = new WrapPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        catWrap.Children.Add(MakeFilterPill("Все", _mediaShelf.Items.Count, _mediaCategoryFilter == "Все", () => { _mediaCategoryFilter = "Все"; ShowMediaShelf(); }));
        foreach (var cat in MediaCategories)
        {
            var count = _mediaShelf.Items.Count(i => i.Category == cat);
            catWrap.Children.Add(MakeFilterPill(cat, count, _mediaCategoryFilter == cat, () => { _mediaCategoryFilter = cat; ShowMediaShelf(); }));
        }
        filtersStack.Children.Add(catWrap);

        var statusWrap = new WrapPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        statusWrap.Children.Add(MakeFilterPill("Все статусы", null, _mediaStatusFilter == "Все", () => { _mediaStatusFilter = "Все"; ShowMediaShelf(); }));
        statusWrap.Children.Add(MakeFilterPill("Хочу", _mediaShelf.Items.Count(i => i.Status == "Хочу"), _mediaStatusFilter == "Хочу", () => { _mediaStatusFilter = "Хочу"; ShowMediaShelf(); }));
        statusWrap.Children.Add(MakeFilterPill("Играю / Смотрю / Читаю", _mediaShelf.Items.Count(i => i.Status == "В процессе"), _mediaStatusFilter == "В процессе", () => { _mediaStatusFilter = "В процессе"; ShowMediaShelf(); }));
        statusWrap.Children.Add(MakeFilterPill("Готово", _mediaShelf.Items.Count(i => i.Status == "Готово"), _mediaStatusFilter == "Готово", () => { _mediaStatusFilter = "Готово"; ShowMediaShelf(); }));
        filtersStack.Children.Add(statusWrap);

        Grid.SetRow(filtersStack, 1);
        root.Children.Add(filtersStack);
        root.Children.Add(scroll);

        RenderShelf();
        ContentHost.Content = root;
    }

    private Border BuildMediaQuickAddBar(Action onAdded)
    {
        var bar = MakeGlassCard(new Thickness(12, 8, 10, 8), cornerRadius: 14);
        var outer = new StackPanel();
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var input = new WpfTextBox
        {
            BorderThickness = new Thickness(0),
            Background = System.Windows.Media.Brushes.Transparent,
            FontSize = 13.5,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        UiHelpers.ApplyWatermark(input, "Название или ссылка (Ctrl+V — обложка из буфера, Enter — на полку)…");
        row.Children.Add(input);

        var catCombo = UiHelpers.CreateToolbarComboBox(148);
        catCombo.Margin = new Thickness(8, 0, 8, 0);
        foreach (var cat in MediaCategories) catCombo.Items.Add(cat);
        catCombo.SelectedItem = _mediaCategoryFilter != "Все" ? _mediaCategoryFilter : MediaCategories[0];
        Grid.SetColumn(catCombo, 1);
        row.Children.Add(catCombo);

        string? coverPath = null;
        var coverHint = new TextBlock
        {
            Text = "",
            FontSize = 11,
            Margin = new Thickness(2, 4, 0, 0),
            Visibility = Visibility.Collapsed
        };
        coverHint.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");

        void Submit()
        {
            var raw = UiHelpers.EffectiveText(input).Trim();
            if (string.IsNullOrWhiteSpace(raw)) return;

            var url = "";
            var title = raw;
            if (Uri.TryCreate(raw, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                url = uri.AbsoluteUri;
                var seg = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
                title = string.IsNullOrWhiteSpace(seg) ? uri.Host : seg.Replace('-', ' ').Replace('_', ' ');
            }

            var item = new MediaShelfItem
            {
                Title = title,
                Category = catCombo.SelectedItem?.ToString() ?? "Игры",
                Status = "Хочу",
                Url = url,
                CoverLocalPath = coverPath ?? "",
                CreatedAt = DateTime.Now,
                UpdatedAt = DateTime.Now
            };
            _mediaShelf.Items.Insert(0, item);
            _mediaShelfStore.Save(_mediaShelf);
            AddLog("OK", $"На полку «Медиа и хотелки»: {item.Title}");
            input.Text = "";
            coverPath = null;
            coverHint.Visibility = Visibility.Collapsed;
            onAdded();
        }

        input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                if (TrySaveClipboardImage(AppPaths.MediaCoversDirectory, out var saved))
                {
                    coverPath = saved;
                    coverHint.Text = $"Обложка прикреплена ({Path.GetFileName(saved)})";
                    coverHint.Visibility = Visibility.Visible;
                    e.Handled = true;
                }
            }
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                Submit();
            }
        };

        var addBtn = new WpfButton
        {
            Content = "На полку",
            Style = RequireStyle("PrimaryButton"),
            Height = 30,
            Padding = new Thickness(12, 0, 12, 0),
            FontSize = 12
        };
        addBtn.Click += (_, _) => Submit();
        Grid.SetColumn(addBtn, 2);
        row.Children.Add(addBtn);

        outer.Children.Add(row);
        outer.Children.Add(coverHint);
        bar.Child = outer;
        return bar;
    }

    private Border BuildMediaPosterCard(MediaShelfItem item, Action refresh)
    {
        var card = MakeGlassCard(new Thickness(0), cornerRadius: 14);
        card.Width = 178;
        card.Margin = new Thickness(0, 0, 12, 12);
        card.ClipToBounds = true;

        var stack = new StackPanel();

        // Область обложки (постер)
        var coverHost = new Grid { Height = 136, ClipToBounds = true };
        coverHost.Background = BuildCategoryGradient(item.Category);

        BitmapImage? coverBmp = null;
        if (!string.IsNullOrWhiteSpace(item.CoverLocalPath) && File.Exists(item.CoverLocalPath))
        {
            coverBmp = LoadLocalBitmap(item.CoverLocalPath, 320);
        }
        else if (!string.IsNullOrWhiteSpace(item.CoverUrl) && Uri.TryCreate(item.CoverUrl, UriKind.Absolute, out var coverUri))
        {
            try { coverBmp = new BitmapImage(coverUri); } catch { }
        }

        if (coverBmp is not null)
        {
            coverHost.Children.Add(new WpfImage { Source = coverBmp, Stretch = Stretch.UniformToFill });
        }
        else
        {
            var glyph = new TextBlock
            {
                Text = item.Category switch
                {
                    "Игры" => "🎮",
                    "Фильмы и сериалы" => "🎬",
                    "Манга" => "📖",
                    "Гаджеты" => "⚡",
                    _ => "★"
                },
                FontSize = 34,
                Opacity = 0.85,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            coverHost.Children.Add(glyph);
        }

        // Категория поверх постера
        var catBadge = new Border
        {
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(WpfColor.FromArgb(0xB8, 0x10, 0x10, 0x14)),
            Padding = new Thickness(7, 2, 7, 2),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(8, 8, 0, 0),
            Child = new TextBlock { Text = item.Category, FontSize = 10, Foreground = System.Windows.Media.Brushes.White }
        };
        coverHost.Children.Add(catBadge);

        // Кнопка меню удаления / смены обложки
        var delBtn = new WpfButton
        {
            Content = "×",
            Width = 22,
            Height = 22,
            Padding = new Thickness(0),
            FontSize = 12,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 6, 6, 0),
            Background = new SolidColorBrush(WpfColor.FromArgb(0xA0, 0x10, 0x10, 0x14)),
            Foreground = System.Windows.Media.Brushes.White,
            BorderThickness = new Thickness(0),
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = "Удалить с полки"
        };
        delBtn.Click += (_, _) =>
        {
            _mediaShelf.Items.Remove(item);
            _mediaShelfStore.Save(_mediaShelf);
            refresh();
        };
        coverHost.Children.Add(delBtn);

        stack.Children.Add(coverHost);

        // Контент под постером
        var body = new StackPanel { Margin = new Thickness(10, 9, 10, 10) };

        var title = new TextBlock
        {
            Text = item.Title,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = item.Title
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        if (!string.IsNullOrWhiteSpace(item.Url))
        {
            title.Cursor = System.Windows.Input.Cursors.Hand;
            title.MouseLeftButtonDown += (_, _) =>
            {
                try { Process.Start(new ProcessStartInfo(item.Url) { UseShellExecute = true }); } catch { }
            };
        }
        body.Children.Add(title);

        // Кликабельная статус-пилюля (цикл Хочу → В процессе → Готово)
        var statusBtn = new WpfButton
        {
            Content = item.StatusDisplayLabel(),
            Height = 23,
            Padding = new Thickness(9, 0, 9, 0),
            FontSize = 11,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            Margin = new Thickness(0, 7, 0, 0),
            Style = RequireStyle(item.Status == "В процессе" ? "PrimaryButton" : "GhostButton"),
            ToolTip = "Нажмите, чтобы сменить статус"
        };
        statusBtn.Click += (_, _) =>
        {
            var idx = Array.IndexOf(MediaStatuses, item.Status);
            item.Status = MediaStatuses[(idx + 1) % MediaStatuses.Length];
            item.UpdatedAt = DateTime.Now;
            _mediaShelfStore.Save(_mediaShelf);
            refresh();
        };
        body.Children.Add(statusBtn);

        // Интерактивный рейтинг 1–5 звёзд + вставка обложки из буфера
        var bottomRow = new Grid { Margin = new Thickness(0, 7, 0, 0) };
        bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var stars = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        for (int s = 1; s <= 5; s++)
        {
            var starValue = s;
            var starBtn = new WpfButton
            {
                Content = starValue <= item.Rating ? "★" : "☆",
                Width = 18,
                Height = 20,
                Padding = new Thickness(0),
                FontSize = 12,
                Background = System.Windows.Media.Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            starBtn.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, starValue <= item.Rating ? "AccentBrush" : "SubtleBrush");
            starBtn.Click += (_, _) =>
            {
                item.Rating = item.Rating == starValue ? 0 : starValue;
                item.UpdatedAt = DateTime.Now;
                _mediaShelfStore.Save(_mediaShelf);
                refresh();
            };
            stars.Children.Add(starBtn);
        }
        bottomRow.Children.Add(stars);

        var pasteCoverBtn = new WpfButton
        {
            Content = "🖼",
            Width = 22,
            Height = 20,
            Padding = new Thickness(0),
            FontSize = 11,
            Background = System.Windows.Media.Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = "Вставить обложку из буфера обмена"
        };
        pasteCoverBtn.Click += (_, _) =>
        {
            if (TrySaveClipboardImage(AppPaths.MediaCoversDirectory, out var saved))
            {
                item.CoverLocalPath = saved;
                item.UpdatedAt = DateTime.Now;
                _mediaShelfStore.Save(_mediaShelf);
                refresh();
            }
        };
        Grid.SetColumn(pasteCoverBtn, 1);
        bottomRow.Children.Add(pasteCoverBtn);

        body.Children.Add(bottomRow);
        stack.Children.Add(body);
        card.Child = stack;
        return card;
    }

    private static LinearGradientBrush BuildCategoryGradient(string category)
    {
        var (c1, c2) = category switch
        {
            "Игры" => (WpfColor.FromRgb(0x2A, 0x16, 0x36), WpfColor.FromRgb(0x14, 0x1E, 0x34)),
            "Фильмы и сериалы" => (WpfColor.FromRgb(0x36, 0x16, 0x1E), WpfColor.FromRgb(0x1A, 0x14, 0x26)),
            "Манга" => (WpfColor.FromRgb(0x14, 0x2C, 0x2E), WpfColor.FromRgb(0x18, 0x18, 0x28)),
            "Гаджеты" => (WpfColor.FromRgb(0x2E, 0x24, 0x14), WpfColor.FromRgb(0x18, 0x1A, 0x22)),
            _ => (WpfColor.FromRgb(0x22, 0x22, 0x28), WpfColor.FromRgb(0x14, 0x14, 0x18))
        };
        return new LinearGradientBrush(c1, c2, 45);
    }

    /// <summary>Общая компактная кнопка-пилюля фильтра со счётчиком (используется в Заметках, Задачах, Подключениях и Полке).</summary>
    private WpfButton MakeFilterPill(string label, int? count, bool active, Action onClick)
    {
        var text = count is int c ? $"{label} ({c})" : label;
        var btn = new WpfButton
        {
            Content = text,
            Height = 27,
            Padding = new Thickness(11, 0, 11, 0),
            Margin = new Thickness(0, 0, 6, 6),
            FontSize = 12,
            Cursor = System.Windows.Input.Cursors.Hand,
            Style = RequireStyle(active ? "PrimaryButton" : "GhostButton")
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }
}
