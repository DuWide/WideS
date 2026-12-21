using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WpfBrush = System.Windows.Media.Brush;
using WpfButton = System.Windows.Controls.Button;
using WpfColor = System.Windows.Media.Color;
using WpfImage = System.Windows.Controls.Image;

namespace DevCockpit;

/// <summary>
/// 3.0: «Личный Хаб» + «Живое стекло» — новый стартовый экран WideS вместо «Проектов».
/// Часы, погода в Атырау, курс USD→KZT, стеклянный плеер YouTube Music со свечением,
/// карточка «Продолжить мангу», мгновенная строка инбокса и 4 любимых сервера.
/// Адаптирован под полуэкранное узкое окно Олега.
/// </summary>
public partial class MainWindow
{
    private DispatcherTimer? _hubClockTimer;
    private TextBlock? _hubClockText;
    private TextBlock? _hubDateText;
    private TextBlock? _hubWeatherText;
    private TextBlock? _hubRateText;
    private Border? _hubPlayerCard;
    private WpfImage? _hubPlayerArt;
    private TextBlock? _hubPlayerFallback;
    private TextBlock? _hubPlayerTitle;
    private TextBlock? _hubPlayerArtist;
    private WpfButton? _hubPlayerPlayBtn;
    private DropShadowEffect? _hubPlayerGlow;
    private HubLiveSnapshot _hubSnapshot = new();

    private void ShowHub()
    {
        EnterView("hub");
        _viewScope = "hub";
        SetTitle("Личный Хаб", BuildGreeting());
        SetHeaderActions(
            SecondaryAction("Инбокс", "plus", ShowInbox, "Быстрая запись или задача"),
            SecondaryAction("Скриншот", "crop", StartScreenshot, "Снимок области экрана"));
        ContentScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        ContentScrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        ContentScrollViewer.Padding = DesignTokens.PagePadding;

        var root = new StackPanel { Margin = new Thickness(0, 4, 0, 24) };

        // 1. Hero: часы, дата, погода в Атырау, USD/KZT, переключатель тем настроения
        root.Children.Add(BuildHubHeroCard());

        // 2. Мгновенная строка захвата мысли / задачи прямо с Хаба
        var captureWrap = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        captureWrap.Children.Add(BuildInstantCaptureBar(defaultTask: false, onAdded: () =>
        {
            if (_currentViewKey == "hub") ShowHub();
        }));
        root.Children.Add(captureWrap);

        // 3. Две главные стеклянные карточки: Плеер YouTube Music + Продолжить мангу
        var mediaGrid = new WrapPanel { Margin = new Thickness(0, 14, 0, 0), Orientation = System.Windows.Controls.Orientation.Horizontal };
        mediaGrid.Children.Add(BuildHubMusicCard());
        mediaGrid.Children.Add(BuildHubMangaCard());
        root.Children.Add(mediaGrid);

        // 4. Быстрые любимые серверы (3–4 карточки)
        root.Children.Add(BuildHubFavoriteServers());

        ContentHost.Content = root;
        StartHubClock();
        _ = RefreshHubLiveDataAsync();
        _ = UpdateHubPlayerFromMediaAsync();
    }

    private string BuildGreeting()
    {
        var name = string.IsNullOrWhiteSpace(_settings.UserName) ? "Олег" : _settings.UserName.Trim();
        var hour = DateTime.Now.Hour;
        var part = hour switch
        {
            >= 5 and < 12 => "Доброе утро",
            >= 12 and < 18 => "Добрый день",
            >= 18 and < 23 => "Добрый вечер",
            _ => "Доброй ночи"
        };
        return $"{part}, {name}";
    }

    private Border BuildHubHeroCard()
    {
        var card = MakeGlassCard(new Thickness(20, 18, 20, 18), cornerRadius: 16);
        var stack = new StackPanel();

        var topRow = new WrapPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };

        var clockStack = new StackPanel { Margin = new Thickness(0, 0, 24, 6) };
        _hubClockText = new TextBlock
        {
            Text = DateTime.Now.ToString("HH:mm"),
            FontSize = 44,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, -4, 0, 0)
        };
        _hubClockText.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        _hubDateText = new TextBlock
        {
            Text = FormatRussianDate(DateTime.Now),
            FontSize = 13,
            Margin = new Thickness(2, 2, 0, 0)
        };
        _hubDateText.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        clockStack.Children.Add(_hubClockText);
        clockStack.Children.Add(_hubDateText);
        topRow.Children.Add(clockStack);

        // Пилюли погоды, курса и тем настроения
        var pillsWrap = new WrapPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0)
        };

        _hubSnapshot = HubDataService.LoadCached();
        _hubWeatherText = new TextBlock { Text = _hubSnapshot.WeatherLabel(), FontSize = 12.5, FontWeight = FontWeights.Medium };
        _hubWeatherText.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        pillsWrap.Children.Add(MakeGlassPill(_hubWeatherText, "Погода в Атырау (Open-Meteo)"));

        _hubRateText = new TextBlock { Text = _hubSnapshot.RateLabel(), FontSize = 12.5, FontWeight = FontWeights.Medium };
        _hubRateText.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        pillsWrap.Children.Add(MakeGlassPill(_hubRateText, "Курс USD → KZT"));

        // Переключатель тем настроения
        pillsWrap.Children.Add(BuildThemeMoodSwitcher());

        topRow.Children.Add(pillsWrap);
        stack.Children.Add(topRow);
        card.Child = stack;
        return card;
    }

    private Border BuildThemeMoodSwitcher()
    {
        var current = ThemeService.NormalizePresetId(_settings.AccentTheme);
        var host = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(4, 3, 4, 3),
            Margin = new Thickness(0, 0, 8, 6),
            BorderThickness = new Thickness(1)
        };
        host.SetResourceReference(Border.BackgroundProperty, "SurfaceSunkenBrush");
        host.SetResourceReference(Border.BorderBrushProperty, "HairlineBrush");

        var row = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        void AddMood(string id, string label)
        {
            var active = string.Equals(current, id, StringComparison.OrdinalIgnoreCase);
            var btn = new WpfButton
            {
                Content = label,
                Height = 24,
                Padding = new Thickness(10, 0, 10, 0),
                FontSize = 11.5,
                Cursor = System.Windows.Input.Cursors.Hand,
                BorderThickness = new Thickness(0),
                Margin = new Thickness(1, 0, 1, 0)
            };
            btn.Style = RequireStyle(active ? "PrimaryButton" : "GhostButton");
            btn.Click += (_, _) =>
            {
                _settings.AccentTheme = id;
                SaveSettingsQuietly("тема оформления");
                ApplyTheme(id);
                ShowHub();
            };
            row.Children.Add(btn);
        }

        AddMood("Raycast", "Рубин");
        AddMood("Graphite", "Графит");
        AddMood("WarmNeon", "Неон");

        host.Child = row;
        return host;
    }

    private Border BuildHubMusicCard()
    {
        _hubPlayerGlow = new DropShadowEffect
        {
            Color = ThemeService.GlowPrimaryColor(_settings.AccentTheme),
            BlurRadius = 26,
            ShadowDepth = 0,
            Opacity = 0.28
        };

        _hubPlayerCard = MakeGlassCard(new Thickness(16, 14, 16, 14), cornerRadius: 16);
        _hubPlayerCard.Width = 320;
        _hubPlayerCard.Margin = new Thickness(0, 0, 14, 14);
        _hubPlayerCard.Effect = _hubPlayerGlow;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var artBorder = new Border
        {
            Width = 58,
            Height = 58,
            CornerRadius = new CornerRadius(12),
            ClipToBounds = true,
            Margin = new Thickness(0, 0, 14, 0),
            Cursor = System.Windows.Input.Cursors.Hand
        };
        artBorder.SetResourceReference(Border.BackgroundProperty, "AccentSoftBgBrush");
        artBorder.MouseLeftButtonDown += (_, _) => { if (SectionEnabled("music")) ShowMusic(); };

        var artGrid = new Grid();
        _hubPlayerArt = new WpfImage { Stretch = Stretch.UniformToFill, Visibility = Visibility.Collapsed };
        _hubPlayerFallback = new TextBlock
        {
            Text = "♪",
            FontSize = 24,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        _hubPlayerFallback.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        artGrid.Children.Add(_hubPlayerArt);
        artGrid.Children.Add(_hubPlayerFallback);
        artBorder.Child = artGrid;
        Grid.SetRowSpan(artBorder, 2);
        grid.Children.Add(artBorder);

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var caption = new TextBlock { Text = "YOUTUBE MUSIC · ПЛЕЕР", FontSize = 10, FontWeight = FontWeights.SemiBold };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        _hubPlayerTitle = new TextBlock
        {
            Text = "Тишина в эфире",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 2, 0, 0)
        };
        _hubPlayerTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        _hubPlayerArtist = new TextBlock
        {
            Text = "Откройте YouTube Music — трек подхватится сам",
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 1, 0, 0)
        };
        _hubPlayerArtist.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        textStack.Children.Add(caption);
        textStack.Children.Add(_hubPlayerTitle);
        textStack.Children.Add(_hubPlayerArtist);
        Grid.SetColumn(textStack, 1);
        grid.Children.Add(textStack);

        var controls = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            Margin = new Thickness(0, 10, 0, 0)
        };
        var prevBtn = IconButton("prev", () => _ = _mediaService.PreviousAsync(), "Предыдущий трек", 30);
        _hubPlayerPlayBtn = IconButton("play", () => _ = ToggleHubMediaAsync(), "Играть / Пауза", 32);
        _hubPlayerPlayBtn.Margin = new Thickness(6, 0, 6, 0);
        var nextBtn = IconButton("next", () => _ = _mediaService.NextAsync(), "Следующий трек", 30);
        var openMusicBtn = new WpfButton
        {
            Content = "Открыть",
            Style = RequireStyle("GhostButton"),
            Height = 28,
            Padding = new Thickness(10, 0, 10, 0),
            FontSize = 11.5,
            Margin = new Thickness(10, 0, 0, 0)
        };
        openMusicBtn.Click += (_, _) => { if (SectionEnabled("music")) ShowMusic(); };
        controls.Children.Add(prevBtn);
        controls.Children.Add(_hubPlayerPlayBtn);
        controls.Children.Add(nextBtn);
        controls.Children.Add(openMusicBtn);
        Grid.SetColumn(controls, 1);
        Grid.SetRow(controls, 1);
        grid.Children.Add(controls);

        _hubPlayerCard.Child = grid;
        return _hubPlayerCard;
    }

    private Border BuildHubMangaCard()
    {
        var card = MakeGlassCard(new Thickness(16, 14, 16, 14), cornerRadius: 16);
        card.Width = 300;
        card.Margin = new Thickness(0, 0, 14, 14);

        var (title, chapter) = ParseMangaResume(_settings.MangaLibLastUrl, _settings.MangaLastTitle);
        var hasUrl = !string.IsNullOrWhiteSpace(_settings.MangaLibLastUrl);

        var stack = new StackPanel();
        var caption = new TextBlock { Text = "ПРОДОЛЖИТЬ МАНГУ", FontSize = 10, FontWeight = FontWeights.SemiBold };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");

        var titleText = new TextBlock
        {
            Text = title,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 4, 0, 0)
        };
        titleText.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");

        var chapterText = new TextBlock
        {
            Text = chapter,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 2, 0, 12)
        };
        chapterText.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");

        var btnRow = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        var openBtn = new WpfButton
        {
            Content = hasUrl ? "Продолжить чтение" : "Открыть мангу",
            Style = RequireStyle("PrimaryButton"),
            Height = 30,
            Padding = new Thickness(14, 0, 14, 0),
            FontSize = 12
        };
        openBtn.Click += (_, _) =>
        {
            if (SectionEnabled("manga")) ShowManga();
        };
        btnRow.Children.Add(openBtn);

        if (SectionEnabled("media"))
        {
            var shelfBtn = new WpfButton
            {
                Content = "Полка",
                Style = RequireStyle("GhostButton"),
                Height = 30,
                Padding = new Thickness(10, 0, 10, 0),
                FontSize = 12,
                Margin = new Thickness(8, 0, 0, 0)
            };
            shelfBtn.Click += (_, _) => ShowMediaShelf();
            btnRow.Children.Add(shelfBtn);
        }

        stack.Children.Add(caption);
        stack.Children.Add(titleText);
        stack.Children.Add(chapterText);
        stack.Children.Add(btnRow);
        card.Child = stack;
        return card;
    }

    private StackPanel BuildHubFavoriteServers()
    {
        var wrap = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        var servers = QuickConnections(4);
        if (servers.Count == 0)
        {
            servers = RankedConnections().Take(4).ToList();
        }

        var headerGrid = new Grid { Margin = new Thickness(2, 0, 2, 10) };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var heading = new TextBlock { Text = "Любимые серверы", FontSize = 13, FontWeight = FontWeights.SemiBold };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        headerGrid.Children.Add(heading);

        var allBtn = new WpfButton
        {
            Content = $"Все подключения ({_connections.Connections.Count})",
            Style = RequireStyle("GhostButton"),
            Height = 26,
            Padding = new Thickness(10, 0, 10, 0),
            FontSize = 11.5
        };
        allBtn.Click += (_, _) => ShowConnections();
        Grid.SetColumn(allBtn, 1);
        headerGrid.Children.Add(allBtn);
        wrap.Children.Add(headerGrid);

        if (servers.Count == 0)
        {
            wrap.Children.Add(EmptyState("nav-connections", "Серверов пока нет", "Добавьте RDP или AnyDesk подключение — любимые появятся здесь.",
                PrimaryAction("Новое подключение", "plus", AddConnection)));
            return wrap;
        }

        var cards = new WrapPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        foreach (var conn in servers)
        {
            var card = MakeGlassCard(new Thickness(14, 12, 14, 12), cornerRadius: 14);
            card.Width = 196;
            card.Margin = new Thickness(0, 0, 12, 12);
            card.Cursor = System.Windows.Input.Cursors.Hand;
            card.MouseLeftButtonDown += (_, _) => Connect(conn);

            var stack = new StackPanel();
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var name = new TextBlock
            {
                Text = conn.ToString(),
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            name.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            top.Children.Add(name);

            var badge = Chip(conn.Type, "AccentBrush", "AccentSoftBgBrush");
            Grid.SetColumn(badge, 1);
            top.Children.Add(badge);

            var meta = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(conn.Group) ? conn.Address : $"{conn.Group} · {conn.Address}",
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 5, 0, 0)
            };
            meta.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");

            stack.Children.Add(top);
            stack.Children.Add(meta);
            card.Child = stack;
            cards.Children.Add(card);
        }

        wrap.Children.Add(cards);
        return wrap;
    }

    private Border MakeGlassCard(Thickness padding, double cornerRadius = 14)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(cornerRadius),
            Padding = padding,
            BorderThickness = new Thickness(1)
        };
        border.SetResourceReference(Border.BackgroundProperty, "CardBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "HairlineStrongBrush");
        return border;
    }

    private Border MakeGlassPill(UIElement content, string tooltip)
    {
        var pill = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 6, 12, 6),
            Margin = new Thickness(0, 0, 8, 6),
            BorderThickness = new Thickness(1),
            Child = content,
            ToolTip = tooltip
        };
        pill.SetResourceReference(Border.BackgroundProperty, "SurfaceRaisedBrush");
        pill.SetResourceReference(Border.BorderBrushProperty, "HairlineBrush");
        return pill;
    }

    private void StartHubClock()
    {
        if (_hubClockTimer is null)
        {
            _hubClockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _hubClockTimer.Tick += (_, _) =>
            {
                if (_currentViewKey != "hub" || !IsVisible || WindowState == WindowState.Minimized) return;
                if (_hubClockText is not null) _hubClockText.Text = DateTime.Now.ToString("HH:mm");
                if (_hubDateText is not null) _hubDateText.Text = FormatRussianDate(DateTime.Now);
            };
            _hubClockTimer.Start();
        }
    }

    private async Task RefreshHubLiveDataAsync()
    {
        try
        {
            _hubSnapshot = await HubDataService.RefreshAsync();
            if (_currentViewKey != "hub") return;
            if (_hubWeatherText is not null) _hubWeatherText.Text = _hubSnapshot.WeatherLabel();
            if (_hubRateText is not null) _hubRateText.Text = _hubSnapshot.RateLabel();
        }
        catch { }
    }

    private async Task ToggleHubMediaAsync()
    {
        await _mediaService.TogglePlayPauseAsync();
        await Task.Delay(250);
        await UpdateNowPlaying();
    }

    private async Task UpdateHubPlayerFromMediaAsync()
    {
        try
        {
            var snap = await _mediaService.GetSnapshotAsync();
            ApplyMediaToHubCard(snap);
        }
        catch { }
    }

    private void ApplyMediaToHubCard(MediaService.Snapshot? snap)
    {
        if (_currentViewKey != "hub" || _hubPlayerTitle is null || _hubPlayerArtist is null || _hubPlayerPlayBtn is null)
            return;

        if (snap is { HasSession: true })
        {
            _hubPlayerTitle.Text = snap.Title;
            _hubPlayerArtist.Text = string.IsNullOrWhiteSpace(snap.Artist)
                ? (snap.Source ?? "Играет сейчас")
                : $"{snap.Artist}{(string.IsNullOrWhiteSpace(snap.Source) ? "" : " · " + snap.Source)}";
            _hubPlayerPlayBtn.Content = UiIconFactory.CreateInherit(snap.IsPlaying ? "pause" : "play", 15);

            if (snap.AlbumArt is { Length: > 0 } bytes && _hubPlayerArt is not null && _hubPlayerFallback is not null)
            {
                var bmp = DecodeHubImage(bytes);
                _hubPlayerArt.Source = bmp;
                _hubPlayerArt.Visibility = bmp is not null ? Visibility.Visible : Visibility.Collapsed;
                _hubPlayerFallback.Visibility = bmp is not null ? Visibility.Collapsed : Visibility.Visible;
                if (bmp is not null && _hubPlayerGlow is not null)
                {
                    _hubPlayerGlow.Color = SampleDominantColor(bmp) ?? ThemeService.GlowPrimaryColor(_settings.AccentTheme);
                    _hubPlayerGlow.Opacity = snap.IsPlaying ? 0.42 : 0.22;
                }
            }
        }
        else
        {
            _hubPlayerTitle.Text = "Тишина в эфире";
            _hubPlayerArtist.Text = "Откройте YouTube Music — трек подхватится сам";
            _hubPlayerPlayBtn.Content = UiIconFactory.CreateInherit("play", 15);
            if (_hubPlayerArt is not null) _hubPlayerArt.Visibility = Visibility.Collapsed;
            if (_hubPlayerFallback is not null) _hubPlayerFallback.Visibility = Visibility.Visible;
        }
    }

    private static BitmapImage? DecodeHubImage(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 128;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    private static WpfColor? SampleDominantColor(BitmapSource bmp)
    {
        try
        {
            var scaled = new TransformedBitmap(bmp, new ScaleTransform(8.0 / Math.Max(1, bmp.PixelWidth), 8.0 / Math.Max(1, bmp.PixelHeight)));
            var formatted = new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);
            var pixels = new byte[formatted.PixelWidth * formatted.PixelHeight * 4];
            formatted.CopyPixels(pixels, formatted.PixelWidth * 4, 0);
            long r = 0, g = 0, b = 0, count = 0;
            for (int i = 0; i + 3 < pixels.Length; i += 4)
            {
                byte pb = pixels[i], pg = pixels[i + 1], pr = pixels[i + 2];
                if (pr + pg + pb < 45) continue;
                r += pr; g += pg; b += pb; count++;
            }
            if (count == 0) return null;
            return WpfColor.FromRgb((byte)(r / count), (byte)(g / count), (byte)(b / count));
        }
        catch { return null; }
    }

    private static string FormatRussianDate(DateTime dt)
    {
        var ru = CultureInfo.GetCultureInfo("ru-RU");
        var text = dt.ToString("dddd, d MMMM", ru);
        return text.Length > 0 ? char.ToUpper(text[0], ru) + text[1..] : text;
    }

    private static (string Title, string Chapter) ParseMangaResume(string? url, string? savedTitle)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return ("Манга ещё не открывалась", "Откройте MangaLib — последняя глава сохранится");
        }

        string chapter = "Последняя открытая страница";
        var chMatch = Regex.Match(url, @"(?:/v(?<vol>\d+)/c(?<ch>[\d\.]+)|chapter[-/]?(?<ch2>[\d\.]+))", RegexOptions.IgnoreCase);
        if (chMatch.Success)
        {
            var chVal = chMatch.Groups["ch"].Success ? chMatch.Groups["ch"].Value : chMatch.Groups["ch2"].Value;
            var volVal = chMatch.Groups["vol"].Success ? $"Том {chMatch.Groups["vol"].Value} · " : "";
            chapter = $"{volVal}Глава {chVal}";
        }

        if (!string.IsNullOrWhiteSpace(savedTitle))
        {
            return (savedTitle.Trim(), chapter);
        }

        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            var segs = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var slug = segs.FirstOrDefault(s => s.Length > 3 && !s.Equals("ru", StringComparison.OrdinalIgnoreCase) && !s.Equals("read", StringComparison.OrdinalIgnoreCase) && !s.Equals("manga", StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(slug))
            {
                var clean = Regex.Replace(slug, @"^\d+--", "").Replace('-', ' ').Replace('_', ' ');
                if (clean.Length > 0) clean = char.ToUpper(clean[0]) + clean[1..];
                return (clean, chapter);
            }
        }

        return ("Открыть последнюю главу", chapter);
    }
}
