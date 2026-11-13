using System.Windows;

namespace DevCockpit;

/// <summary>
/// Токены дизайн-системы WideS 2.0 для интерфейса, который собирается в коде.
/// Те же значения лежат в Themes/DesignSystem.xaml (FontSize*, Radius*, Space*, ControlHeight*).
/// Шкала отступов — 4/8/12/16/24, радиусы — 6/8/10, без «случайных» 13 px.
/// </summary>
public static class DesignTokens
{
    public const double Space1 = 4;
    public const double Space2 = 8;
    public const double Space3 = 12;
    public const double Space4 = 16;
    public const double Space6 = 24;

    public const double RadiusSmall = 6;
    public const double RadiusControl = 8;
    public const double RadiusPanel = 10;

    public const double ControlHeight = 34;
    public const double ControlHeightSmall = 28;
    public const double RowHeight = 40;

    public const double FontCaption = 11;
    public const double FontSmall = 12;
    public const double FontBody = 13;
    public const double FontBodyLarge = 14;
    public const double FontTitle = 15;
    public const double FontSection = 17;
    public const double FontPage = 22;

    /// <summary>Внутренний отступ обычных (не веб) разделов.</summary>
    public static Thickness PagePadding => new(Space6, Space4, Space6, Space6);
}
