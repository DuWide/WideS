using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;
using WpfPath = System.Windows.Shapes.Path;
using Viewbox = System.Windows.Controls.Viewbox;

namespace DevCockpit;

public static class UiIconFactory
{
    private const double Canvas = 24;
    private const double RenderedStroke = 1.5;

    private sealed record IconShape(string Data, bool Filled = false);

    // Единый набор WideS 2.1: сетка 24×24, линия 1.8, скруглённые концы и углы (геометрия в духе Lucide).
    // Заливка — только у «плеера», звезды избранного и «⋮», где контур читается хуже.
    private static readonly Dictionary<string, IconShape> Icons = new(StringComparer.OrdinalIgnoreCase)
    {
        ["close"] = new("M 18 6 L 6 18 M 6 6 l 12 12"),
        ["minus"] = new("M 5 12 h 14"),
        ["plus"] = new("M 5 12 h 14 M 12 5 v 14"),
        ["maximize"] = new("M 6.5 6.5 h 11 v 11 h -11 z"),
        ["restore"] = new("M 9 9 h 9 v 9 H 9 z M 6 15 V 7 a 1 1 0 0 1 1 -1 h 8"),
        ["back"] = new("M 15 18 L 9 12 L 15 6"),
        ["forward"] = new("M 9 18 L 15 12 L 9 6"),
        ["chevron-up"] = new("M 18 15 L 12 9 L 6 15"),
        ["chevron-down"] = new("M 6 9 l 6 6 l 6 -6"),
        ["search"] = new("M 11 3 a 8 8 0 1 0 0 16 a 8 8 0 1 0 0 -16 z M 21 21 l -4.3 -4.3"),
        ["reload"] = new("M 21 12 a 9 9 0 1 1 -9 -9 c 2.52 0 4.93 1 6.74 2.74 L 21 8 M 21 3 v 5 h -5"),
        ["copy"] = new("M 10 8 h 10 a 2 2 0 0 1 2 2 v 10 a 2 2 0 0 1 -2 2 H 10 a 2 2 0 0 1 -2 -2 V 10 a 2 2 0 0 1 2 -2 z M 4 16 c -1.1 0 -2 -0.9 -2 -2 V 4 c 0 -1.1 0.9 -2 2 -2 h 10 c 1.1 0 2 0.9 2 2"),
        ["edit"] = new("M 21.174 6.812 a 1 1 0 0 0 -3.986 -3.987 L 3.842 16.174 a 2 2 0 0 0 -0.5 0.83 l -1.321 4.352 a 0.5 0.5 0 0 0 0.623 0.622 l 4.353 -1.32 a 2 2 0 0 0 0.83 -0.497 z M 15 5 l 4 4"),
        ["delete"] = new("M 3 6 h 18 M 19 6 v 14 c 0 1 -1 2 -2 2 H 7 c -1 0 -2 -1 -2 -2 V 6 M 8 6 V 4 c 0 -1 1 -2 2 -2 h 4 c 1 0 2 1 2 2 v 2 M 10 11 v 6 M 14 11 v 6"),
        ["more"] = new("M 12 3.4 a 1.6 1.6 0 1 0 0 3.2 a 1.6 1.6 0 1 0 0 -3.2 z M 12 10.4 a 1.6 1.6 0 1 0 0 3.2 a 1.6 1.6 0 1 0 0 -3.2 z M 12 17.4 a 1.6 1.6 0 1 0 0 3.2 a 1.6 1.6 0 1 0 0 -3.2 z", Filled: true),
        ["grid"] = new("M 4 3 h 5 a 1 1 0 0 1 1 1 v 5 a 1 1 0 0 1 -1 1 H 4 a 1 1 0 0 1 -1 -1 V 4 a 1 1 0 0 1 1 -1 z M 15 3 h 5 a 1 1 0 0 1 1 1 v 5 a 1 1 0 0 1 -1 1 h -5 a 1 1 0 0 1 -1 -1 V 4 a 1 1 0 0 1 1 -1 z M 15 14 h 5 a 1 1 0 0 1 1 1 v 5 a 1 1 0 0 1 -1 1 h -5 a 1 1 0 0 1 -1 -1 v -5 a 1 1 0 0 1 1 -1 z M 4 14 h 5 a 1 1 0 0 1 1 1 v 5 a 1 1 0 0 1 -1 1 H 4 a 1 1 0 0 1 -1 -1 v -5 a 1 1 0 0 1 1 -1 z"),
        ["list"] = new("M 8 6 h 13 M 8 12 h 13 M 8 18 h 13 M 3 6 h 0.01 M 3 12 h 0.01 M 3 18 h 0.01"),
        ["table"] = new("M 5 3 h 14 a 2 2 0 0 1 2 2 v 14 a 2 2 0 0 1 -2 2 H 5 a 2 2 0 0 1 -2 -2 V 5 a 2 2 0 0 1 2 -2 z M 3 9 h 18 M 3 15 h 18 M 12 3 v 18"),
        ["star"] = new("M 12 2 l 3.09 6.26 L 22 9.27 l -5 4.87 l 1.18 6.88 L 12 17.77 l -6.18 3.25 L 7 14.14 L 2 9.27 l 6.91 -1.01 L 12 2 z"),
        ["star-filled"] = new("M 12 2 l 3.09 6.26 L 22 9.27 l -5 4.87 l 1.18 6.88 L 12 17.77 l -6.18 3.25 L 7 14.14 L 2 9.27 l 6.91 -1.01 L 12 2 z", Filled: true),
        ["server"] = new("M 4 2 h 16 a 2 2 0 0 1 2 2 v 4 a 2 2 0 0 1 -2 2 H 4 a 2 2 0 0 1 -2 -2 V 4 a 2 2 0 0 1 2 -2 z M 4 14 h 16 a 2 2 0 0 1 2 2 v 4 a 2 2 0 0 1 -2 2 H 4 a 2 2 0 0 1 -2 -2 v -4 a 2 2 0 0 1 2 -2 z M 6 6 h 0.01 M 6 18 h 0.01"),
        ["play"] = new("M 7 4.5 v 15 a 1 1 0 0 0 1.5 0.86 l 12.5 -7.5 a 1 1 0 0 0 0 -1.72 L 8.5 3.64 A 1 1 0 0 0 7 4.5 z", Filled: true),
        ["pause"] = new("M 7 4 h 3 a 1 1 0 0 1 1 1 v 14 a 1 1 0 0 1 -1 1 H 7 a 1 1 0 0 1 -1 -1 V 5 a 1 1 0 0 1 1 -1 z M 14 4 h 3 a 1 1 0 0 1 1 1 v 14 a 1 1 0 0 1 -1 1 h -3 a 1 1 0 0 1 -1 -1 V 5 a 1 1 0 0 1 1 -1 z", Filled: true),
        ["prev"] = new("M 18 5.2 v 13.6 a 1 1 0 0 1 -1.6 0.8 L 8 13 a 1.2 1.2 0 0 1 0 -2 l 8.4 -6.6 a 1 1 0 0 1 1.6 0.8 z M 5 4 h 2 v 16 H 5 z", Filled: true),
        ["next"] = new("M 6 5.2 v 13.6 a 1 1 0 0 0 1.6 0.8 L 16 13 a 1.2 1.2 0 0 0 0 -2 L 7.6 4.4 A 1 1 0 0 0 6 5.2 z M 17 4 h 2 v 16 h -2 z", Filled: true),
        ["music"] = new("M 9 18 V 5 l 12 -2 v 13 M 6 15 a 3 3 0 1 0 0 6 a 3 3 0 1 0 0 -6 z M 18 13 a 3 3 0 1 0 0 6 a 3 3 0 1 0 0 -6 z"),
        ["home"] = new("M 3 10 l 9 -7 l 9 7 v 10 a 2 2 0 0 1 -2 2 H 5 a 2 2 0 0 1 -2 -2 z M 9 22 V 12 h 6 v 10"),
        ["nav-projects"] = new("M 20 20 a 2 2 0 0 0 2 -2 V 8 a 2 2 0 0 0 -2 -2 h -7.9 a 2 2 0 0 1 -1.69 -0.9 L 9.6 3.9 A 2 2 0 0 0 7.93 3 H 4 a 2 2 0 0 0 -2 2 v 13 a 2 2 0 0 0 2 2 z"),
        ["nav-notes"] = new("M 15 2 H 6 a 2 2 0 0 0 -2 2 v 16 a 2 2 0 0 0 2 2 h 12 a 2 2 0 0 0 2 -2 V 7 z M 14 2 v 4 a 2 2 0 0 0 2 2 h 4 M 16 13 H 8 M 16 17 H 8 M 10 9 H 8"),
        ["nav-connections"] = new("M 4 3 h 16 a 2 2 0 0 1 2 2 v 10 a 2 2 0 0 1 -2 2 H 4 a 2 2 0 0 1 -2 -2 V 5 a 2 2 0 0 1 2 -2 z M 8 21 h 8 M 12 17 v 4"),
        ["nav-tasks"] = new("M 3 17 l 2 2 l 4 -4 M 3 7 l 2 2 l 4 -4 M 13 6 h 8 M 13 12 h 8 M 13 18 h 8"),
        ["nav-messengers"] = new("M 7.9 20 A 9 9 0 1 0 4 16.1 L 2 22 z"),
        ["nav-tiktok"] = new("M 9 12 a 4 4 0 1 0 4 4 V 2 a 5 5 0 0 0 5 5"),
        ["nav-manga"] = new("M 12 7 v 14 M 3 18 a 1 1 0 0 1 -1 -1 V 4 a 1 1 0 0 1 1 -1 h 5 a 4 4 0 0 1 4 4 a 4 4 0 0 1 4 -4 h 5 a 1 1 0 0 1 1 1 v 13 a 1 1 0 0 1 -1 1 h -6 a 3 3 0 0 0 -3 3 a 3 3 0 0 0 -3 -3 z"),
        ["nav-settings"] = new("M 12.22 2 h -0.44 a 2 2 0 0 0 -2 2 v 0.18 a 2 2 0 0 1 -1 1.73 l -0.43 0.25 a 2 2 0 0 1 -2 0 l -0.15 -0.08 a 2 2 0 0 0 -2.73 0.73 l -0.22 0.38 a 2 2 0 0 0 0.73 2.73 l 0.15 0.1 a 2 2 0 0 1 1 1.72 v 0.51 a 2 2 0 0 1 -1 1.74 l -0.15 0.09 a 2 2 0 0 0 -0.73 2.73 l 0.22 0.38 a 2 2 0 0 0 2.73 0.73 l 0.15 -0.08 a 2 2 0 0 1 2 0 l 0.43 0.25 a 2 2 0 0 1 1 1.73 V 20 a 2 2 0 0 0 2 2 h 0.44 a 2 2 0 0 0 2 -2 v -0.18 a 2 2 0 0 1 1 -1.73 l 0.43 -0.25 a 2 2 0 0 1 2 0 l 0.15 0.08 a 2 2 0 0 0 2.73 -0.73 l 0.22 -0.39 a 2 2 0 0 0 -0.73 -2.73 l -0.15 -0.08 a 2 2 0 0 1 -1 -1.74 v -0.5 a 2 2 0 0 1 1 -1.74 l 0.15 -0.09 a 2 2 0 0 0 0.73 -2.73 l -0.22 -0.38 a 2 2 0 0 0 -2.73 -0.73 l -0.15 0.08 a 2 2 0 0 1 -2 0 l -0.43 -0.25 a 2 2 0 0 1 -1 -1.73 V 4 a 2 2 0 0 0 -2 -2 z M 12 9 a 3 3 0 1 0 0 6 a 3 3 0 1 0 0 -6 z"),
        ["fullscreen"] = new("M 15 3 h 6 v 6 M 9 21 H 3 v -6 M 21 3 l -7 7 M 3 21 l 7 -7"),
        ["fullscreen-exit"] = new("M 4 14 h 6 v 6 M 20 10 h -6 V 4 M 14 10 l 7 -7 M 3 21 l 7 -7"),
        ["dock"] = new("M 5 3 h 14 a 2 2 0 0 1 2 2 v 14 a 2 2 0 0 1 -2 2 H 5 a 2 2 0 0 1 -2 -2 V 5 a 2 2 0 0 1 2 -2 z M 3 15 h 18 M 8 18 h 0.01 M 12 18 h 0.01 M 16 18 h 0.01"),
        ["journal"] = new("M 3 12 a 9 9 0 1 0 9 -9 a 9.75 9.75 0 0 0 -6.74 2.74 L 3 8 M 3 3 v 5 h 5 M 12 7 v 5 l 4 2"),
        ["open"] = new("M 15 3 h 6 v 6 M 10 14 L 21 3 M 18 13 v 6 a 2 2 0 0 1 -2 2 H 5 a 2 2 0 0 1 -2 -2 V 8 a 2 2 0 0 1 2 -2 h 6"),
        ["eye"] = new("M 2.06 12.35 a 1 1 0 0 1 0 -0.7 a 10.75 10.75 0 0 1 19.88 0 a 1 1 0 0 1 0 0.7 a 10.75 10.75 0 0 1 -19.88 0 M 12 9 a 3 3 0 1 0 0 6 a 3 3 0 1 0 0 -6 z"),
        ["key"] = new("M 2.586 17.414 A 2 2 0 0 0 2 18.828 V 21 a 1 1 0 0 0 1 1 h 3 a 1 1 0 0 0 1 -1 v -1 a 1 1 0 0 1 1 -1 h 1 a 1 1 0 0 0 1 -1 v -1 a 1 1 0 0 1 1 -1 h 0.172 a 2 2 0 0 0 1.414 -0.586 l 0.814 -0.814 a 6.5 6.5 0 1 0 -4 -4 z M 16.5 6.5 a 1 1 0 1 0 0 2 a 1 1 0 1 0 0 -2 z"),
        ["keyboard"] = new("M 4 4 h 16 a 2 2 0 0 1 2 2 v 12 a 2 2 0 0 1 -2 2 H 4 a 2 2 0 0 1 -2 -2 V 6 a 2 2 0 0 1 2 -2 z M 6 8 h 0.01 M 10 8 h 0.01 M 14 8 h 0.01 M 18 8 h 0.01 M 8 12 h 0.01 M 12 12 h 0.01 M 16 12 h 0.01 M 7 16 h 10"),
        ["user"] = new("M 19 21 v -2 a 4 4 0 0 0 -4 -4 H 9 a 4 4 0 0 0 -4 4 v 2 M 12 3 a 4 4 0 1 0 0 8 a 4 4 0 1 0 0 -8 z"),
        ["bell"] = new("M 10.268 21 a 2 2 0 0 0 3.464 0 M 3.262 15.326 A 1 1 0 0 0 4 17 h 16 a 1 1 0 0 0 0.74 -1.673 C 19.41 13.956 18 12.499 18 8 A 6 6 0 0 0 6 8 c 0 4.499 -1.411 5.956 -2.738 7.326"),
        ["power"] = new("M 12 2 v 10 M 18.4 6.6 a 9 9 0 1 1 -12.77 0.04"),
        ["layout"] = new("M 5 3 h 14 a 2 2 0 0 1 2 2 v 14 a 2 2 0 0 1 -2 2 H 5 a 2 2 0 0 1 -2 -2 V 5 a 2 2 0 0 1 2 -2 z M 3 9 h 18 M 9 21 V 9"),
        ["send"] = new("M 14.536 21.686 a 0.5 0.5 0 0 0 0.937 -0.024 l 6.5 -19 a 0.496 0.496 0 0 0 -0.635 -0.635 l -19 6.5 a 0.5 0.5 0 0 0 -0.024 0.937 l 7.93 3.18 a 2 2 0 0 1 1.112 1.11 z M 21.854 2.147 l -10.94 10.939"),
        ["database"] = new("M 3 5 a 9 3 0 1 0 18 0 a 9 3 0 1 0 -18 0 M 3 5 v 14 a 9 3 0 0 0 18 0 V 5 M 3 12 a 9 3 0 0 0 18 0"),
        ["check"] = new("M 20 6 L 9 17 l -5 -5"),
        ["circle"] = new("M 12 2 a 10 10 0 1 0 0 20 a 10 10 0 1 0 0 -20 z"),
        ["circle-check"] = new("M 12 2 a 10 10 0 1 0 0 20 a 10 10 0 1 0 0 -20 z M 9 12 l 2 2 l 4 -4"),
        ["clock"] = new("M 12 2 a 10 10 0 1 0 0 20 a 10 10 0 1 0 0 -20 z M 12 6 v 6 l 4 2"),
        ["calendar"] = new("M 8 2 v 4 M 16 2 v 4 M 5 4 h 14 a 2 2 0 0 1 2 2 v 14 a 2 2 0 0 1 -2 2 H 5 a 2 2 0 0 1 -2 -2 V 6 a 2 2 0 0 1 2 -2 z M 3 10 h 18"),
        ["pin"] = new("M 12 17 v 5 M 9 10.76 a 2 2 0 0 1 -1.11 1.79 l -1.78 0.9 A 2 2 0 0 0 5 15.24 V 16 a 1 1 0 0 0 1 1 h 12 a 1 1 0 0 0 1 -1 v -0.76 a 2 2 0 0 0 -1.11 -1.79 l -1.78 -0.9 A 2 2 0 0 1 15 10.76 V 7 a 1 1 0 0 1 1 -1 a 2 2 0 0 0 0 -4 H 8 a 2 2 0 0 0 0 4 a 1 1 0 0 1 1 1 z"),
        ["zap"] = new("M 4 14 a 1 1 0 0 1 -0.78 -1.63 l 9.9 -10.2 a 0.5 0.5 0 0 1 0.86 0.46 l -1.92 6.02 A 1 1 0 0 0 13 10 h 7 a 1 1 0 0 1 0.78 1.63 l -9.9 10.2 a 0.5 0.5 0 0 1 -0.86 -0.46 l 1.92 -6.02 A 1 1 0 0 0 11 14 z"),
        ["connect"] = new("M 5 12 h 14 M 12 5 l 7 7 l -7 7"),
        ["upload"] = new("M 21 15 v 4 a 2 2 0 0 1 -2 2 H 5 a 2 2 0 0 1 -2 -2 v -4 M 17 8 l -5 -5 l -5 5 M 12 3 v 12"),
        ["download"] = new("M 21 15 v 4 a 2 2 0 0 1 -2 2 H 5 a 2 2 0 0 1 -2 -2 v -4 M 7 10 l 5 5 l 5 -5 M 12 15 V 3"),
        ["code"] = new("M 16 18 l 6 -6 l -6 -6 M 8 6 l -6 6 l 6 6"),
        ["archive"] = new("M 3 3 h 18 v 5 H 3 z M 5 8 v 11 a 2 2 0 0 0 2 2 h 10 a 2 2 0 0 0 2 -2 V 8 M 10 12 h 4"),
        ["alert"] = new("M 21.73 18 l -8 -14 a 2 2 0 0 0 -3.48 0 l -8 14 A 2 2 0 0 0 4 21 h 16 a 2 2 0 0 0 1.73 -3 M 12 9 v 4 M 12 17 h 0.01"),
        ["info"] = new("M 12 2 a 10 10 0 1 0 0 20 a 10 10 0 1 0 0 -20 z M 12 16 v -4 M 12 8 h 0.01"),
        ["folder-open"] = new("M 6 14 l 1.5 -2.9 A 2 2 0 0 1 9.24 10 H 20 a 2 2 0 0 1 1.94 2.5 l -1.54 6 a 2 2 0 0 1 -1.95 1.5 H 4 a 2 2 0 0 1 -2 -2 V 5 a 2 2 0 0 1 2 -2 h 3.9 a 2 2 0 0 1 1.69 0.9 l 0.81 1.2 a 2 2 0 0 0 1.67 0.9 H 18 a 2 2 0 0 1 2 2 v 2"),
        ["rocket"] = new("M 4.5 16.5 c -1.5 1.26 -2 5 -2 5 s 3.74 -0.5 5 -2 c 0.71 -0.84 0.7 -2.13 -0.09 -2.91 a 2.18 2.18 0 0 0 -2.91 -0.09 z M 12 15 l -3 -3 a 22 22 0 0 1 2 -3.95 A 12.88 12.88 0 0 1 22 2 c 0 2.72 -0.78 7.5 -6 11 a 22.35 22.35 0 0 1 -4 2 z M 9 12 H 4 s 0.55 -3.03 2 -4 c 1.62 -1.08 5 0 5 0 M 12 15 v 5 s 3.03 -0.55 4 -2 c 1.08 -1.62 0 -5 0 -5"),
        ["sparkles"] = new("M 9.937 15.5 A 2 2 0 0 0 8.5 14.063 l -6.135 -1.582 a 0.5 0.5 0 0 1 0 -0.962 L 8.5 9.936 A 2 2 0 0 0 9.937 8.5 l 1.582 -6.135 a 0.5 0.5 0 0 1 0.963 0 L 14.063 8.5 A 2 2 0 0 0 15.5 9.937 l 6.135 1.581 a 0.5 0.5 0 0 1 0 0.964 L 15.5 14.063 a 2 2 0 0 0 -1.437 1.437 l -1.582 6.135 a 0.5 0.5 0 0 1 -0.963 0 z"),
        ["file-text"] = new("M 15 2 H 6 a 2 2 0 0 0 -2 2 v 16 a 2 2 0 0 0 2 2 h 12 a 2 2 0 0 0 2 -2 V 7 z M 14 2 v 4 a 2 2 0 0 0 2 2 h 4 M 16 13 H 8 M 16 17 H 8"),
        ["panel-collapse"] = new("M 5 3 h 14 a 2 2 0 0 1 2 2 v 14 a 2 2 0 0 1 -2 2 H 5 a 2 2 0 0 1 -2 -2 V 5 a 2 2 0 0 1 2 -2 z M 3 9 h 18 M 9 15 l 3 -3 l 3 3"),
        ["panel-expand"] = new("M 5 3 h 14 a 2 2 0 0 1 2 2 v 14 a 2 2 0 0 1 -2 2 H 5 a 2 2 0 0 1 -2 -2 V 5 a 2 2 0 0 1 2 -2 z M 3 9 h 18 M 15 13 l -3 3 l -3 -3"),
        ["whatsapp"] = new("M 7.9 20 A 9 9 0 1 0 4 16.1 L 2 22 z M 9.2 8.6 c 0.3 -0.5 1.1 -0.6 1.4 0 l 0.6 1.3 c 0.1 0.3 0 0.6 -0.2 0.8 l -0.5 0.5 c 0.5 1.1 1.4 2 2.5 2.5 l 0.5 -0.5 c 0.2 -0.2 0.5 -0.3 0.8 -0.2 l 1.3 0.6 c 0.6 0.3 0.5 1.1 0 1.4 c -0.8 0.6 -1.9 0.7 -2.9 0.3 a 8 8 0 0 1 -4 -4 c -0.4 -1 -0.3 -2.1 0.3 -2.9 z"),
        ["sidebar"] = new("M 5 3 h 14 a 2 2 0 0 1 2 2 v 14 a 2 2 0 0 1 -2 2 H 5 a 2 2 0 0 1 -2 -2 V 5 a 2 2 0 0 1 2 -2 z M 9 3 v 18"),
        ["logout"] = new("M 9 21 H 5 a 2 2 0 0 1 -2 -2 V 5 a 2 2 0 0 1 2 -2 h 4 M 16 17 l 5 -5 l -5 -5 M 21 12 H 9"),
        ["filter"] = new("M 22 3 H 2 l 8 9.46 V 19 l 4 2 v -8.54 z"),
        ["hash"] = new("M 4 9 h 16 M 4 15 h 16 M 10 3 L 8 21 M 16 3 l -2 18"),
        ["globe"] = new("M 12 2 a 10 10 0 1 0 0 20 a 10 10 0 1 0 0 -20 z M 12 2 a 14.5 14.5 0 0 0 0 20 a 14.5 14.5 0 0 0 0 -20 M 2 12 h 20"),
        ["wifi"] = new("M 12 20 h 0.01 M 2 8.82 a 15 15 0 0 1 20 0 M 5 12.86 a 10 10 0 0 1 14 0 M 8.5 16.43 a 5 5 0 0 1 7 0"),
        ["eye-off"] = new("M 10.733 5.076 a 10.744 10.744 0 0 1 11.205 6.575 a 1 1 0 0 1 0 0.696 a 10.747 10.747 0 0 1 -1.444 2.49 M 14.084 14.158 a 3 3 0 0 1 -4.242 -4.242 M 17.479 17.499 a 10.75 10.75 0 0 1 -15.417 -5.151 a 1 1 0 0 1 0 -0.696 a 10.75 10.75 0 0 1 4.446 -5.143 M 2 2 l 20 20"),
        ["lock"] = new("M 5 11 h 14 a 2 2 0 0 1 2 2 v 7 a 2 2 0 0 1 -2 2 H 5 a 2 2 0 0 1 -2 -2 v -7 a 2 2 0 0 1 2 -2 z M 7 11 V 7 a 5 5 0 0 1 10 0 v 4"),
        ["terminal"] = new("M 4 17 l 6 -6 l -6 -6 M 12 19 h 8"),
        ["external"] = new("M 15 3 h 6 v 6 M 10 14 L 21 3 M 18 13 v 6 a 2 2 0 0 1 -2 2 H 5 a 2 2 0 0 1 -2 -2 V 8 a 2 2 0 0 1 2 -2 h 6"),
        ["link"] = new("M 10 13 a 5 5 0 0 0 7.54 0.54 l 3 -3 a 5 5 0 0 0 -7.07 -7.07 l -1.72 1.71 M 14 11 a 5 5 0 0 0 -7.54 -0.54 l -3 3 a 5 5 0 0 0 7.07 7.07 l 1.71 -1.71"),
        ["chevron-right"] = new("M 9 18 l 6 -6 l -6 -6"),
        ["chevron-left"] = new("M 15 18 l -6 -6 l 6 -6"),
        ["command"] = new("M 15 6 v 12 a 3 3 0 1 0 3 -3 H 6 a 3 3 0 1 0 3 3 V 6 a 3 3 0 1 0 -3 3 h 12 a 3 3 0 1 0 -3 -3"),
        ["inbox"] = new("M 22 12 h -6 l -2 3 h -4 l -2 -3 H 2 M 5.45 5.11 L 2 12 v 6 a 2 2 0 0 0 2 2 h 16 a 2 2 0 0 0 2 -2 v -6 l -3.45 -6.89 A 2 2 0 0 0 16.76 4 H 7.24 a 2 2 0 0 0 -1.79 1.11 z"),
        ["tag"] = new("M 12.586 2.586 A 2 2 0 0 0 11.172 2 H 4 a 2 2 0 0 0 -2 2 v 7.172 a 2 2 0 0 0 0.586 1.414 l 8.704 8.704 a 2.426 2.426 0 0 0 3.42 0 l 6.58 -6.58 a 2.426 2.426 0 0 0 0 -3.42 z M 7.5 7 a 0.5 0.5 0 1 0 0 1 a 0.5 0.5 0 1 0 0 -1 z"),
        ["activity"] = new("M 22 12 h -2.48 a 2 2 0 0 0 -1.93 1.46 l -2.35 8.36 a 0.25 0.25 0 0 1 -0.48 0 L 9.24 2.18 a 0.25 0.25 0 0 0 -0.48 0 l -2.35 8.36 A 2 2 0 0 1 4.49 12 H 2"),
        ["layers"] = new("M 12.83 2.18 a 2 2 0 0 0 -1.66 0 L 2.6 6.08 a 1 1 0 0 0 0 1.83 l 8.58 3.91 a 2 2 0 0 0 1.66 0 l 8.58 -3.9 a 1 1 0 0 0 0 -1.83 z M 2 12 a 1 1 0 0 0 0.58 0.91 l 8.6 3.91 a 2 2 0 0 0 1.65 0 l 8.58 -3.9 A 1 1 0 0 0 22 12 M 2 17 a 1 1 0 0 0 0.58 0.91 l 8.6 3.91 a 2 2 0 0 0 1.65 0 l 8.58 -3.9 A 1 1 0 0 0 22 17"),
        ["monitor-check"] = new("M 4 3 h 16 a 2 2 0 0 1 2 2 v 10 a 2 2 0 0 1 -2 2 H 4 a 2 2 0 0 1 -2 -2 V 5 a 2 2 0 0 1 2 -2 z M 8 21 h 8 M 12 17 v 4 M 9 10 l 2 2 l 4 -4"),
        ["square"] = new("M 5 3 h 14 a 2 2 0 0 1 2 2 v 14 a 2 2 0 0 1 -2 2 H 5 a 2 2 0 0 1 -2 -2 V 5 a 2 2 0 0 1 2 -2 z"),
        ["message"] = new("M 7.9 20 A 9 9 0 1 0 4 16.1 L 2 22 z"),
        // 2.3.0: скриншот и инструменты редактора.
        ["crop"] = new("M 6 2 v 14 a 2 2 0 0 0 2 2 h 14 M 18 22 V 8 a 2 2 0 0 0 -2 -2 H 2"),
        ["arrow"] = new("M 5 19 L 19 5 M 9 5 h 10 v 10"),
        // 2.3.1: буфер обмена.
        ["clipboard"] = new("M 9 2 h 6 a 1 1 0 0 1 1 1 v 2 a 1 1 0 0 1 -1 1 H 9 a 1 1 0 0 1 -1 -1 V 3 a 1 1 0 0 1 1 -1 z M 16 4 h 2 a 2 2 0 0 1 2 2 v 14 a 2 2 0 0 1 -2 2 H 6 a 2 2 0 0 1 -2 -2 V 6 a 2 2 0 0 1 2 -2 h 2 M 9 12 h 6 M 9 16 h 4"),
        ["image"] = new("M 5 3 h 14 a 2 2 0 0 1 2 2 v 14 a 2 2 0 0 1 -2 2 H 5 a 2 2 0 0 1 -2 -2 V 5 a 2 2 0 0 1 2 -2 z M 9 7 a 2 2 0 1 0 0 4 a 2 2 0 1 0 0 -4 z M 21 15 l -3.086 -3.086 a 2 2 0 0 0 -2.828 0 L 6 21"),
        ["pen"] = new("M 12 20 h 9 M 16.5 3.5 a 2.12 2.12 0 0 1 3 3 L 7 19 l -4 1 l 1 -4 z"),
        ["highlighter"] = new("M 9 11 l -6 6 v 3 h 9 l 3 -3 M 22 12 l -4.6 4.6 a 2 2 0 0 1 -2.8 0 l -5.2 -5.2 a 2 2 0 0 1 0 -2.8 L 14 4"),
        ["text"] = new("M 4 7 V 4 h 16 v 3 M 9 20 h 6 M 12 4 v 16"),
        ["undo"] = new("M 3 7 v 6 h 6 M 21 17 a 9 9 0 0 0 -15 -6.7 L 3 13"),
        ["counter"] = new("M 12 2 a 10 10 0 1 0 0 20 a 10 10 0 1 0 0 -20 z M 10 9 l 2 -1.5 V 16"),
        ["pixelate"] = new("M 3 3 h 6 v 6 H 3 z M 15 3 h 6 v 6 h -6 z M 9 9 h 6 v 6 H 9 z M 3 15 h 6 v 6 H 3 z M 15 15 h 6 v 6 h -6 z"),
    };

    // Разобранные и замороженные геометрии: иконки пересоздаются часто (мини-плеер, навигация),
    // а Geometry.Parse на каждый вызов — лишняя работа и выделения памяти на UI-потоке.
    private static readonly Dictionary<string, Geometry> GeometryCache = new(StringComparer.Ordinal);

    private static Geometry GetGeometry(string data)
    {
        if (!GeometryCache.TryGetValue(data, out var geometry))
        {
            geometry = Geometry.Parse(data);
            geometry.Freeze();
            GeometryCache[data] = geometry;
        }

        return geometry;
    }

    public static FrameworkElement Create(string iconName, double size) => Create(iconName, size, "IconBrush");

    /// <summary>Иконка с кистью из ресурсов (например, AccentBrush для активной звезды избранного).</summary>
    public static FrameworkElement Create(string iconName, double size, string brushKey) =>
        Build(iconName, size, path => path.SetResourceReference(Resolve(iconName).Filled ? Shape.FillProperty : Shape.StrokeProperty, brushKey));

    /// <summary>
    /// Иконка цвета текста своей кнопки: наследует Foreground (TextElement.Foreground),
    /// поэтому hover / active / disabled кнопки сразу меняют и иконку.
    /// </summary>
    public static FrameworkElement CreateInherit(string iconName, double size) =>
        Build(iconName, size, path =>
        {
            var binding = new System.Windows.Data.Binding
            {
                Path = new PropertyPath(System.Windows.Documents.TextElement.ForegroundProperty),
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.Self)
            };
            path.SetBinding(Resolve(iconName).Filled ? Shape.FillProperty : Shape.StrokeProperty, binding);
        });

    /// <summary>
    /// Толщина линии компенсирует масштаб Viewbox: на экране контур всегда ≈1.5 px
    /// при любом размере иконки — один вес линии во всём интерфейсе.
    /// </summary>
    private static double StrokeFor(double size) => Math.Clamp(RenderedStroke * Canvas / Math.Max(size, 1), 1.5, 2.6);

    private static FrameworkElement Build(string iconName, double size, Action<WpfPath> paint)
    {
        var shape = Resolve(iconName);
        var path = new WpfPath
        {
            Data = GetGeometry(shape.Data),
            Width = Canvas,
            Height = Canvas,
            Stretch = Stretch.None,
            SnapsToDevicePixels = true
        };

        if (!shape.Filled)
        {
            path.StrokeThickness = StrokeFor(size);
            path.StrokeStartLineCap = PenLineCap.Round;
            path.StrokeEndLineCap = PenLineCap.Round;
            path.StrokeLineJoin = PenLineJoin.Round;
        }

        paint(path);
        return new Viewbox
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            Child = path,
            IsHitTestVisible = false
        };
    }

    private static IconShape Resolve(string iconName)
    {
        if (Icons.TryGetValue(iconName, out var shape))
        {
            return shape;
        }

        var alias = iconName switch
        {
            "task" => "nav-tasks",
            "note" => "nav-notes",
            "connection" => "nav-connections",
            "settings" => "nav-settings",
            "projects" => "nav-projects",
            "messengers" => "nav-messengers",
            "tiktok" => "nav-tiktok",
            "manga" => "nav-manga",
            "telegram" => "send",
            "project" => "nav-projects",
            "folder" => "nav-projects",
            _ => "nav-projects"
        };

        return Icons[alias];
    }
}
