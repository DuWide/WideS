using System.Windows;
using System.Windows.Input;
using WpfClipboard = System.Windows.Clipboard;

namespace DevCockpit;

/// <summary>
/// Окно заметки 2.1: в шапке — «свернуть в полоску» (остаётся только заголовок, удобно держать
/// заметку под рукой поверх работы), «свернуть» на панель задач и «закрыть».
/// Текст и просмотр — одна область с переключателем; Ctrl+S — сохранить.
/// </summary>
public partial class NoteViewWindow : Window
{
    public bool Saved { get; private set; }
    public Guid NoteId => _note.Id;
    private readonly NoteItem _note;
    private readonly string _originalText;

    public NoteViewWindow(NoteItem note)
    {
        InitializeComponent();
        _note = note;
        _originalText = note.Text ?? "";
        var title = string.IsNullOrWhiteSpace(note.Title) ? "(без заголовка)" : note.Title;
        Title = title;
        HeaderTitle.Text = title;
        HeaderMeta.Text = $"Изменена {note.UpdatedAt:dd.MM.yyyy HH:mm}";
        BodyText.Text = _originalText;
        BodyText.TextChanged += (_, _) => UpdateDirty();
        PreviewKeyDown += OnPreviewKeyDown;
        SaveHintText.Text = $"{AppHotkeys.Text("note.save")} — сохранить";
        Loaded += (_, _) =>
        {
            BodyText.Focus();
            BodyText.CaretIndex = BodyText.Text.Length;
        };
        UpdateDirty();
    }

    private bool IsDirty => !string.Equals(BodyText.Text ?? "", _originalText, StringComparison.Ordinal);

    private void UpdateDirty()
    {
        DirtyText.Text = IsDirty ? "● Есть несохранённые изменения" : "Без изменений";
        DirtyText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, IsDirty ? "AccentBrush" : "SubtleBrush");
        SaveButton.IsEnabled = IsDirty;
    }

    private void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (AppHotkeys.Matches("note.save", e))
        {
            e.Handled = true;
            if (IsDirty && TrySave()) Close();
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && EditorWindowHelper.IsRolledUp(this))
        {
            RollUp_Click(sender, e);
            e.Handled = true;
            return;
        }

        EditorWindowHelper.TitleBar_MouseLeftButtonDown(this, e);
    }

    private void RollUp_Click(object sender, RoutedEventArgs e)
    {
        var rolled = EditorWindowHelper.ToggleRollUp(this, BodyRow, FooterRow, BodyArea, FooterBar);
        RollUpGlyph.Data = (System.Windows.Media.Geometry)FindResource(rolled ? "ExpandIconGeometry" : "CollapseIconGeometry");
        RollUpButton.ToolTip = rolled ? "Развернуть заметку" : "Свернуть в полоску (оставить только заголовок)";
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => EditorWindowHelper.MinimizeWindow(this);

    private void TextMode_Click(object sender, RoutedEventArgs e) => SetPreviewMode(false);

    private void PreviewMode_Click(object sender, RoutedEventArgs e) => SetPreviewMode(true);

    private void SetPreviewMode(bool preview)
    {
        if (preview) UiHelpers.BuildNotePreview(PreviewPanel, BodyText.Text ?? "");
        PreviewArea.Visibility = preview ? Visibility.Visible : Visibility.Collapsed;
        BodyText.Visibility = preview ? Visibility.Collapsed : Visibility.Visible;
        TextModeButton.Style = (Style)FindResource(preview ? "SegmentButton" : "SegmentButtonActive");
        PreviewModeButton.Style = (Style)FindResource(preview ? "SegmentButtonActive" : "SegmentButton");
    }

    private void Copy_Click(object sender, RoutedEventArgs e) => WpfClipboard.SetText(BodyText.Text ?? "");

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (TrySave()) Close();
    }

    private bool TrySave()
    {
        _note.Text = BodyText.Text ?? "";
        _note.UpdatedAt = DateTime.Now;
        Saved = true;
        return true;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
