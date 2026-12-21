using System.Windows;

namespace DevCockpit;

public partial class ConnectionEditorWindow : Window
{
    private readonly IReadOnlyList<ProjectProfile> _projects;
    public bool Saved { get; private set; }
    public ConnectionItem Connection { get; private set; }

    public ConnectionEditorWindow(IReadOnlyList<ProjectProfile> projects, ConnectionItem? source = null)
    {
        InitializeComponent();
        _projects = projects;
        Connection = source is null
            ? new ConnectionItem()
            : new ConnectionItem
            {
                Id = source.Id,
                Name = source.Name,
                Type = source.Type,
                Address = source.Address,
                Login = source.Login,
                EncryptedPassword = source.EncryptedPassword,
                Comment = source.Comment,
                WorkspaceId = source.WorkspaceId,
                // Служебные поля не редактируются в окне, но не должны теряться при сохранении.
                Tags = source.Tags,
                CreatedAt = source.CreatedAt,
                IsFavorite = source.IsFavorite,
                LastConnectedAt = source.LastConnectedAt,
                ConnectCount = source.ConnectCount,
                Hotkey = source.Hotkey,
                ShowInDock = source.ShowInDock,
                Group = source.Group
            };
        LoadData();
    }

    private void LoadData()
    {
        TypeBox.ItemsSource = new[] { "AnyDesk", "RDP", "Другое" };
        TypeBox.SelectedItem = string.IsNullOrWhiteSpace(Connection.Type) ? "AnyDesk" : Connection.Type;
        GroupBox.Text = Connection.Group ?? "";
        ShowInDockCheckBox.IsChecked = Connection.ShowInDock;
        NameBox.Text = Connection.Name;
        AddressBox.Text = Connection.Address;
        LoginBox.Text = Connection.Login;
        PasswordBox.Text = SecretService.Unprotect(Connection.EncryptedPassword);
        CommentBox.Text = Connection.Comment;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(NameBox.Text) || string.IsNullOrWhiteSpace(AddressBox.Text))
        {
            System.Windows.MessageBox.Show(this, "Укажите название и адрес/ID.", "WideS");
            return;
        }

        Connection.Name = NameBox.Text.Trim();
        Connection.Type = TypeBox.SelectedItem?.ToString() ?? "AnyDesk";
        Connection.Address = AddressBox.Text.Trim();
        Connection.Login = LoginBox.Text.Trim();
        Connection.EncryptedPassword = SecretService.Protect(PasswordBox.Text);
        Connection.Comment = CommentBox.Text.Trim();
        Connection.Group = GroupBox.Text.Trim();
        Connection.ShowInDock = ShowInDockCheckBox.IsChecked == true;
        Connection.WorkspaceId = null;
        Saved = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    private void TitleBar_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e) =>
        EditorWindowHelper.TitleBar_MouseLeftButtonDown(this, e);
}
