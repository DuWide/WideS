using System.Windows;

namespace DevCockpit;

public partial class BridgeClientEditorWindow : Window
{
    private readonly Func<BridgeClientItem, Task<IReadOnlyList<string>>>? _loadExtensions;
    public bool Saved { get; private set; }
    public BridgeClientItem Client { get; }

    /// <param name="loadExtensions">Загрузка имён расширений через агента (null — агент не подключён).</param>
    public BridgeClientEditorWindow(BridgeClientItem? source, Func<BridgeClientItem, Task<IReadOnlyList<string>>>? loadExtensions)
    {
        InitializeComponent();
        _loadExtensions = loadExtensions;
        Client = source?.Clone() ?? new BridgeClientItem();
        KindBox.ItemsSource = new[] { new SelectOption("Файловая", "File"), new SelectOption("Серверная", "Server") };
        KindBox.SelectedIndex = Client.IsServerBase ? 1 : 0;
        NameBox.Text = Client.Name;
        FilePathBox.Text = Client.FilePath;
        ServerBox.Text = Client.Server;
        RefBox.Text = Client.BaseRef;
        LoginBox.Text = Client.Login;
        PasswordInput.Password = SecretService.Unprotect(Client.EncryptedPassword);
        ExtensionBox.Text = Client.ExtensionName;
        DumpFolderBox.Text = Client.ConfigDumpFolder;
        DumpInfoText.Text = (string.IsNullOrWhiteSpace(Client.MetadataDumpFolder)
                ? "Ещё не выгружалась. "
                : $"Последняя выгрузка: {Client.MetadataConfigName} {Client.MetadataConfigVersion}, {Client.MetadataDumpedAt:dd.MM.yyyy HH:mm}\n{Client.MetadataDumpFolder}\n") +
            $"Выгрузка хранится в {BridgeExtensionService.ConfigCacheRoot}\\<клиент>\\<конфигурация>_<версия>; та же версия повторно не скачивается. " +
            "Запуск — кнопкой «Выгрузить конфигурацию» / «Обновить выгрузку» у клиента в разделе «1С-мост» или из Cursor (dump_base_config).";
        if (Client.MetadataFromBase) SourceDumpRadio.IsChecked = true; else SourceFolderRadio.IsChecked = true;
        ExtensionFolderBox.Text = Client.ExtensionFolder;
        CommentBox.Text = Client.Comment;
        if (_loadExtensions is null)
        {
            LoadExtensionsButton.IsEnabled = false;
            LoadExtensionsButton.ToolTip = "Агент не подключён: запустите агента на сервере клиента и нажмите «Подключиться»";
        }
    }

    private void Source_Changed(object sender, RoutedEventArgs e)
    {
        if (DumpFolderPanel is null || DumpInfoText is null) return;
        var fromBase = SourceDumpRadio.IsChecked == true;
        DumpFolderPanel.Visibility = fromBase ? Visibility.Collapsed : Visibility.Visible;
        DumpInfoText.Visibility = fromBase ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool IsServer => (KindBox.SelectedItem as SelectOption)?.Value == "Server";

    private void KindBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (FilePanel is null || ServerPanel is null) return;
        FilePanel.Visibility = IsServer ? Visibility.Collapsed : Visibility.Visible;
        ServerPanel.Visibility = IsServer ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyFields(BridgeClientItem target)
    {
        target.Name = NameBox.Text.Trim();
        target.BaseKind = IsServer ? "Server" : "File";
        target.FilePath = FilePathBox.Text.Trim();
        target.Server = ServerBox.Text.Trim();
        target.BaseRef = RefBox.Text.Trim();
        target.Login = LoginBox.Text.Trim();
        target.EncryptedPassword = SecretService.Protect(PasswordInput.Password);
        target.ExtensionName = ExtensionBox.Text.Trim();
        target.ConfigDumpFolder = DumpFolderBox.Text.Trim();
        target.MetadataSource = SourceDumpRadio.IsChecked == true ? "Dump" : "Folder";
        target.ExtensionFolder = ExtensionFolderBox.Text.Trim();
        target.Comment = CommentBox.Text.Trim();
    }

    private async void LoadExtensions_Click(object sender, RoutedEventArgs e)
    {
        if (_loadExtensions is null) return;
        var draft = Client.Clone();
        ApplyFields(draft);
        LoadExtensionsButton.IsEnabled = false;
        LoadExtensionsButton.Content = "Загружаю…";
        try
        {
            var names = await _loadExtensions(draft);
            var current = ExtensionBox.Text;
            ExtensionBox.ItemsSource = names;
            ExtensionBox.Text = string.IsNullOrWhiteSpace(current) && names.Count == 1 ? names[0] : current;
            if (names.Count == 0) System.Windows.MessageBox.Show(this, "В базе нет расширений.", "WideS");
            else ExtensionBox.IsDropDownOpen = true;
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, "Не удалось получить список расширений:\n" + ex.Message, "WideS");
        }
        finally
        {
            LoadExtensionsButton.IsEnabled = true;
            LoadExtensionsButton.Content = "Загрузить из базы";
        }
    }

    private void BrowseDump_Click(object sender, RoutedEventArgs e) => Browse(DumpFolderBox, "Папка выгрузки конфигурации базы");
    private void BrowseExtension_Click(object sender, RoutedEventArgs e) => Browse(ExtensionFolderBox, "Локальная рабочая папка расширения");

    private static void Browse(System.Windows.Controls.TextBox box, string description)
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog { Description = description, UseDescriptionForTitle = true, ShowNewFolderButton = true };
        if (!string.IsNullOrWhiteSpace(box.Text) && Directory.Exists(box.Text)) dialog.SelectedPath = box.Text;
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) box.Text = dialog.SelectedPath;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var missingBase = IsServer
            ? string.IsNullOrWhiteSpace(ServerBox.Text) || string.IsNullOrWhiteSpace(RefBox.Text)
            : string.IsNullOrWhiteSpace(FilePathBox.Text);
        if (string.IsNullOrWhiteSpace(NameBox.Text) || missingBase)
        {
            System.Windows.MessageBox.Show(this, "Укажите название и базу (путь к файловой базе или сервер и имя базы).", "WideS");
            return;
        }

        ApplyFields(Client);
        Saved = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    private void TitleBar_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e) =>
        EditorWindowHelper.TitleBar_MouseLeftButtonDown(this, e);
}
