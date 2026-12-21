namespace DevCockpit;

public sealed class ProjectProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string ProjectFolder { get; set; } = "";
    public string EditorPath { get; set; } = "";
    public string WorkspacePath { get; set; } = "";
    public string ReleasesFolder { get; set; } = "";
    public string Comment { get; set; } = "";
    public string Tags { get; set; } = "";
    public string Status { get; set; } = "Active";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? LastOpenedAt { get; set; }

    public override string ToString() => string.IsNullOrWhiteSpace(Name) ? "(без названия)" : Name;
}

public sealed class ProjectStoreData
{
    public List<ProjectProfile> Projects { get; set; } = [];
}

public sealed class NoteItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public string Category { get; set; } = "Общее";
    public string Tags { get; set; } = "";
    public string SourcePath { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
    public bool IsImportant { get; set; }
    public Guid? WorkspaceId { get; set; }

    /// <summary>3.0: группа / бывший проект для фильтрации и сортировки.</summary>
    public string Group { get; set; } = "";

    /// <summary>3.0: путь к прикреплённому скриншоту из Мгновенного Инбокса (Ctrl+V).</summary>
    public string ImagePath { get; set; } = "";

    public override string ToString() => string.IsNullOrWhiteSpace(Title) ? "(без заголовка)" : Title;
}

public sealed class NotesStoreData
{
    public List<NoteItem> Notes { get; set; } = [];
}

public sealed class ConnectionItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Type { get; set; } = "AnyDesk";
    public string Address { get; set; } = "";
    public string Login { get; set; } = "";
    public string EncryptedPassword { get; set; } = "";
    public string Comment { get; set; } = "";
    public string Tags { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public Guid? WorkspaceId { get; set; }

    /// <summary>Избранное: наверху списка, в меню трея, на значке панели задач и в Floating Dock.</summary>
    public bool IsFavorite { get; set; }
    public DateTime? LastConnectedAt { get; set; }
    public int ConnectCount { get; set; }

    /// <summary>Глобальная горячая клавиша подключения, например «Ctrl+Alt+2». Пусто — нет.</summary>
    public string Hotkey { get; set; } = "";

    /// <summary>3.0: показывать ли подключение в радиальном/плавающем Dock.</summary>
    public bool ShowInDock { get; set; }

    /// <summary>3.0: группа / бывший проект для фильтрации и сортировки.</summary>
    public string Group { get; set; } = "";

    public override string ToString() => string.IsNullOrWhiteSpace(Name) ? "(без названия)" : Name;
}

public sealed class ConnectionsStoreData
{
    public List<ConnectionItem> Connections { get; set; } = [];
}

public sealed class AppSettingsData
{
    public string AnyDeskPath { get; set; } = "";
    public string UserName { get; set; } = "Олег";
    /// <summary>Устаревшее: пароль входа, зашифрованный DPAPI. Переводится в LoginPasswordHash при входе.</summary>
    public string LoginPasswordEncrypted { get; set; } = "";

    /// <summary>Хэш пароля входа (PBKDF2-SHA256 с солью), см. SecretService.HashPassword.</summary>
    public string LoginPasswordHash { get; set; } = "";
    public bool DisableLogin { get; set; }

    /// <summary>2.1.1: свои сочетания клавиш (id → «Ctrl+Alt+Space»; пусто — отключено). См. AppHotkeys.</summary>
    public Dictionary<string, string> Hotkeys { get; set; } = new();
    public bool IsFirstRunConfigured { get; set; }
    public string DockPosition { get; set; } = "Center";
    public bool DockAutoHide { get; set; }
    public bool RunAtStartup { get; set; }
    public string AccentTheme { get; set; } = "Dark";
    public bool CompactSidebar { get; set; }
    public string WorkMode { get; set; } = "Work";
    public bool TelegramEnabled { get; set; }
    public string TelegramSource { get; set; } = "DesktopExport";
    public string TelegramDesktopExportPath { get; set; } = "";
    public string TelegramBotTokenEncrypted { get; set; } = "";
    public long TelegramLastUpdateId { get; set; }
    public long TelegramBotId { get; set; } = 778912409;
    public bool ToastNotificationsEnabled { get; set; } = true;

    /// <summary>Загружать WhatsApp и Telegram в фоне при запуске — для счётчиков непрочитанных и уведомлений.</summary>
    public bool PreloadMessengers { get; set; } = true;

    /// <summary>
    /// Режим «как на телефоне» для WhatsApp/Telegram: список или чат на всю ширину. 2.3.5: выключен по умолчанию —
    /// список чатов всегда виден сбоку, чат открывается рядом. Новое имя настройки, чтобы прежнее «включено» не перенеслось.
    /// </summary>
    public bool MessengerPhoneLayout { get; set; }

    /// <summary>Ширина области мессенджеров (DIP), до которой включается компактный режим.</summary>
    public int MessengerCompactWidth { get; set; } = 1000;

    /// <summary>Уведомления Windows о новых сообщениях, пока раздел мессенджеров не на экране.</summary>
    public bool MessengerNotifications { get; set; } = true;

    /// <summary>Сортировка подключений: frequent — частые, recent — недавние, name — по имени.</summary>
    public string ConnectionsSort { get; set; } = "frequent";

    /// <summary>Масштаб встроенных веб-страниц в процентах. 0 — подобрать по масштабу Windows.</summary>
    public int WebAppZoomPercent { get; set; }

    /// <summary>Режим производительности: Auto, Quality или Economy (см. PerformanceProfile).</summary>
    public string PerformanceMode { get; set; } = "Auto";

    /// <summary>Последняя открытая страница MangaLib (продолжить чтение с того же места).</summary>
    public string MangaLibLastUrl { get; set; } = "";

    /// <summary>Масштаб читалки MangaLib отдельно от остальных веб-приложений. 0 — по масштабу Windows.</summary>
    public int MangaLibZoomPercent { get; set; }

    /// <summary>Положение главного окна (обычный прямоугольник в пикселях, монитор, развернуто ли).</summary>
    public string MainWindowPlacement { get; set; } = "";

    /// <summary>2.3.0: адрес сайта раздела «Манга» (по умолчанию MangaLib).</summary>
    public string MangaSiteUrl { get; set; } = "https://mangalib.me/ru";

    /// <summary>2.3.0: показывать разделы. Выключенный раздел скрыт из меню и Dock, его браузер не создаётся.</summary>
    public bool ShowMessengersSection { get; set; } = true;
    public bool ShowMusicSection { get; set; } = true;
    public bool ShowTikTokSection { get; set; } = true;
    public bool ShowMangaSection { get; set; } = true;

    /// <summary>2.3.0: вид Dock — Radial (круговое меню у курсора) или Bar (панель внизу, как раньше).</summary>
    public string DockStyle { get; set; } = "Radial";

    /// <summary>2.3.0: папка для «Сохранить» в редакторе скриншота. Пусто — «Изображения\WideS».</summary>
    public string ScreenshotFolder { get; set; } = "";

    /// <summary>2.3.1: WhatsApp и Telegram выключаются по отдельности (вместе с ShowMessengersSection).</summary>
    public bool ShowWhatsAppSection { get; set; } = true;
    public bool ShowTelegramSection { get; set; } = true;

    /// <summary>2.3.1: Dock одной кнопкой: «XButton1» (боковая «Назад»), «XButton2», «VK:0x..» или пусто — выключено.</summary>
    public string? DockTrigger { get; set; }

    /// <summary>2.3.1: история буфера обмена; сохранение между запусками — зашифровано, по желанию.</summary>
    public bool ClipboardHistoryEnabled { get; set; } = true;
    public bool ClipboardHistorySave { get; set; }

    /// <summary>3.0: выполнена ли автоматическая миграция заметок, задач и подключений из «Проектов».</summary>
    public bool MigratedFromProjectsV3 { get; set; }

    /// <summary>3.0: выставлены ли начальные галочки «Показывать в Dock» для подключений.</summary>
    public bool ShowInDockInitializedV3 { get; set; }

    /// <summary>3.0: показывать стеклянную пилюлю Dynamic Island сверху экрана.</summary>
    public bool DynamicIslandEnabled { get; set; } = true;

    /// <summary>3.0: показывать личный раздел «Медиа и хотелки».</summary>
    public bool ShowMediaShelfSection { get; set; } = true;

    /// <summary>3.0: сортировка заметок (recent, title, group) и задач (status, date, title, group).</summary>
    public string NotesSort { get; set; } = "recent";
    public string TasksSort { get; set; } = "status";

    /// <summary>3.0: заголовок последней открытой манги для карточки «Продолжить» в Личном Хабе.</summary>
    public string MangaLastTitle { get; set; } = "";
}

public sealed record SelectOption(string Label, string Value)
{
    public override string ToString() => Label;
}

public sealed class TaskItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Status { get; set; } = "Новая";
    public DateTime StartAt { get; set; } = DateTime.Now;
    public DateTime EndAt { get; set; } = DateTime.Now.AddHours(1);
    public string Importance { get; set; } = "Green";
    public Guid? WorkspaceId { get; set; }
    public bool IsDone { get; set; }
    public DateTime? ReminderAt { get; set; } = DateTime.Now;
    public DateTime? LastNotifiedAt { get; set; }
    public string Recurrence { get; set; } = "None";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public string TelegramKey { get; set; } = "";
    public string TelegramExternalId { get; set; } = "";
    public DateTime? WorkStartedAt { get; set; }

    /// <summary>3.0: группа / бывший проект для фильтрации и сортировки.</summary>
    public string Group { get; set; } = "";
}

public sealed class TasksStoreData
{
    public List<TaskItem> Tasks { get; set; } = [];
}

public sealed class ActivityEntry
{
    public DateTime At { get; set; } = DateTime.Now;
    public string Status { get; set; } = "";
    public string Message { get; set; } = "";
    public Guid? WorkspaceId { get; set; }
}

public sealed class ActivityStoreData
{
    public List<ActivityEntry> Entries { get; set; } = [];
}

public sealed class ProjectTemplateItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public List<string> Folders { get; set; } = [];
    public List<string> NoteTitles { get; set; } = [];
    public List<string> TaskTitles { get; set; } = [];
}

public sealed class ProjectTemplatesStoreData
{
    public List<ProjectTemplateItem> Templates { get; set; } = [];
}

public sealed class TextFileInfo
{
    public string Name { get; init; } = "";
    public string FullPath { get; init; } = "";
    public string RelativePath { get; init; } = "";
    public DateTime Modified { get; init; }
    public long Size { get; init; }
    public bool IsSuspicious { get; init; }
}

public sealed class XmlFolderInfo
{
    public string FullPath { get; init; } = "";
    public string RelativePath { get; init; } = "";
    public int Count { get; init; }
    public DateTime LastModified { get; init; }
}

public sealed class ScanResult
{
    public List<TextFileInfo> TextFiles { get; } = [];
    public List<string> Workspaces { get; } = [];
    public List<XmlFolderInfo> XmlFolders { get; } = [];
    public List<string> ResultFiles { get; } = [];
}

/// <summary>3.0: элемент личной полки «Медиа и хотелки» (игры, фильмы, манга, гаджеты).</summary>
public sealed class MediaShelfItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    /// <summary>Игры | Фильмы и сериалы | Манга | Гаджеты</summary>
    public string Category { get; set; } = "Игры";
    /// <summary>Хочу | В процессе | Готово</summary>
    public string Status { get; set; } = "Хочу";
    public string Url { get; set; } = "";
    public string CoverUrl { get; set; } = "";
    public string CoverLocalPath { get; set; } = "";
    public int Rating { get; set; }
    public string Note { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;

    public string StatusDisplayLabel() => Status switch
    {
        "В процессе" => Category switch
        {
            "Игры" => "Играю",
            "Фильмы и сериалы" => "Смотрю",
            "Манга" => "Читаю",
            "Гаджеты" => "Выбираю",
            _ => "В процессе"
        },
        "Готово" => Category == "Гаджеты" ? "Куплено" : "Готово",
        _ => "Хочу"
    };
}

public sealed class MediaShelfStoreData
{
    public List<MediaShelfItem> Items { get; set; } = [];
}
