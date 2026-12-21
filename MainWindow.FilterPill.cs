using System.Windows;
using System.Windows.Controls;
using WpfButton = System.Windows.Controls.Button;

namespace DevCockpit;

public partial class MainWindow
{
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
