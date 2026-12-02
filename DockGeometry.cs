using System.Globalization;
using System.Windows;
using System.Windows.Media;
using WpfPoint = System.Windows.Point;

namespace DevCockpit;

/// <summary>Прямоугольник содержимого дольки: центр и размер (в координатах окна Dock).</summary>
public readonly record struct DockBox(double Cx, double Cy, double Width, double Height);

/// <summary>Как разместить подпись в дольке: в одну или две строки, ширина и сокращена ли она многоточием.</summary>
public readonly record struct DockLabelFit(int Lines, double MaxWidth, bool Trimmed);

/// <summary>
/// 2.4.0: геометрия колеса Dock — чистая математика, проверяется отдельно от окна.
/// Углы в градусах, экранные координаты (y вниз): 0° — вправо, −90° — вверх, рост угла — по часовой.
/// Основное колесо — равные дольки вокруг центрального круга; внешнее кольцо — веер долек по 45°,
/// симметрично вокруг угла родительской дольки (8 штук — полное кольцо).
/// </summary>
public static class DockGeometry
{
    public const double Size = 680;          // окно Dock (DIP)
    public const double C = Size / 2;
    public const double CenterR = 56;        // центральный круг
    public const double InnerR = 66;         // дольки основного колеса: от…
    public const double OuterR = 166;        // …до
    public const double DiscR = 172;         // тёмный диск-подложка
    public const double SubInnerR = 182;     // внешнее кольцо: зазор 10 от диска
    public const double SubOuterR = 318;
    public const double Boundary = (DiscR + SubInnerR) / 2; // дальше — зона внешнего кольца
    public const double Gap = 4;             // зазор между дольками
    public const double Corner = 7;          // скругление углов дольки
    public const int PerPage = 8;            // долек на странице (и основного колеса, и внешнего кольца)
    public const double SubStep = 360.0 / PerPage;
    public const double Pad = 5;             // отступ содержимого от края дольки

    /// <summary>Сколько держать края экрана: всё внешнее кольцо плюс тень.</summary>
    public const double Keep = SubOuterR + 8;

    public static readonly System.Windows.Media.FontFamily DockFont = new("Segoe UI Variable Text, Segoe UI");

    // ---------- Углы ----------

    public static double Step(int n) => 360.0 / Math.Max(1, n);

    /// <summary>Середина дольки i из n; первая — вверху.</summary>
    public static double MainMid(int n, int i) => -90 + i * Step(n);

    public static double Normalize(double angle)
    {
        angle %= 360;
        return angle < 0 ? angle + 360 : angle;
    }

    public static double AngleOf(WpfPoint p) => Math.Atan2(p.Y - C, p.X - C) * 180 / Math.PI;

    public static double RadiusOf(WpfPoint p) => Math.Sqrt((p.X - C) * (p.X - C) + (p.Y - C) * (p.Y - C));

    /// <summary>Долька основного колеса по углу (весь сектор, без учёта зазоров — по Фиттсу).</summary>
    public static int MainIndexAt(int n, double angle)
    {
        if (n <= 0) return -1;
        var step = Step(n);
        var rel = Normalize(angle + 90 + step / 2);
        return Math.Min(n - 1, (int)(rel / step));
    }

    /// <summary>Начало веера внешнего кольца из count долек вокруг родителя.</summary>
    public static double SubStart(double parentAngle, int count) =>
        count >= PerPage ? parentAngle - SubStep / 2 : parentAngle - count * SubStep / 2; // полный круг: 1-я долька над родителем, дальше по часовой

    public static double SubMid(double parentAngle, int count, int k) => SubStart(parentAngle, count) + SubStep * (k + 0.5);

    /// <summary>Долька внешнего кольца по углу; вне веера — −1.</summary>
    public static int SubIndexAt(double parentAngle, int count, double angle)
    {
        if (count <= 0) return -1;
        count = Math.Min(count, PerPage);
        var rel = Normalize(angle - SubStart(parentAngle, count));
        var k = (int)(rel / SubStep);
        return k < count ? k : -1;
    }

    public static WpfPoint Polar(double angleDeg, double r)
    {
        var a = angleDeg * Math.PI / 180;
        return new WpfPoint(C + r * Math.Cos(a), C + r * Math.Sin(a));
    }

    // ---------- Форма дольки ----------

    /// <summary>
    /// Долька кольца r0…r1, a0…a1 с зазором постоянной ширины до соседей и скруглёнными углами:
    /// сектор, уменьшенный на радиус скругления, обведённый круглым пером той же толщины.
    /// </summary>
    public static Geometry Sector(double r0, double r1, double a0, double a1, double gap = Gap, double corner = Corner)
    {
        var core = SharpSector(r0 + corner, r1 - corner, a0, a1, gap / 2 + corner);
        var pen = new System.Windows.Media.Pen(System.Windows.Media.Brushes.Black, corner * 2) { LineJoin = PenLineJoin.Round };
        var rounded = Geometry.Combine(core, core.GetWidenedPathGeometry(pen, 0.05, ToleranceType.Absolute), GeometryCombineMode.Union, null, 0.05, ToleranceType.Absolute);
        rounded.Freeze();
        return rounded;
    }

    /// <summary>Сектор без скруглений; боковые края — прямые, отступающие от радиуса на <paramref name="offset"/>.</summary>
    private static Geometry SharpSector(double r0, double r1, double a0, double a1, double offset)
    {
        double Edge(double r, double a, int sign) => a + sign * Math.Asin(Math.Min(1, offset / r)) * 180 / Math.PI;
        var i0 = Edge(r0, a0, 1);
        var o0 = Edge(r1, a0, 1);
        var o1 = Edge(r1, a1, -1);
        var i1 = Edge(r0, a1, -1);
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(Polar(i0, r0), true, true);
            ctx.LineTo(Polar(o0, r1), true, true);
            ctx.ArcTo(Polar(o1, r1), new System.Windows.Size(r1, r1), 0, o1 - o0 > 180, SweepDirection.Clockwise, true, true);
            ctx.LineTo(Polar(i1, r0), true, true);
            ctx.ArcTo(Polar(i0, r0), new System.Windows.Size(r0, r0), 0, i1 - i0 > 180, SweepDirection.Counterclockwise, true, true);
        }

        g.Freeze();
        return g;
    }

    // ---------- Место под содержимое ----------

    /// <summary>Лежит ли точка внутри дольки с отступом <paramref name="pad"/> от всех краёв (и зазора).</summary>
    public static bool InsideSector(double x, double y, double r0, double r1, double a0, double a1, double pad)
    {
        var dx = x - C;
        var dy = y - C;
        var r = Math.Sqrt(dx * dx + dy * dy);
        if (r < r0 + pad || r > r1 - pad) return false;
        var d = Gap / 2 + pad;
        double Cross(double a) => Math.Cos(a * Math.PI / 180) * dy - Math.Sin(a * Math.PI / 180) * dx;
        if (Cross(a0) < d || -Cross(a1) < d) return false;
        // Половинные плоскости задают клин только вместе с направлением на середину дольки.
        var mid = (a0 + a1) / 2 * Math.PI / 180;
        return dx * Math.Cos(mid) + dy * Math.Sin(mid) > 0;
    }

    private static bool BoxInside(double cx, double cy, double halfW, double halfH, double r0, double r1, double a0, double a1, double pad)
    {
        const int steps = 8;
        for (var i = 0; i <= steps; i++)
        {
            var t = -1 + 2.0 * i / steps;
            if (!InsideSector(cx + t * halfW, cy - halfH, r0, r1, a0, a1, pad) ||
                !InsideSector(cx + t * halfW, cy + halfH, r0, r1, a0, a1, pad) ||
                !InsideSector(cx - halfW, cy + t * halfH, r0, r1, a0, a1, pad) ||
                !InsideSector(cx + halfW, cy + t * halfH, r0, r1, a0, a1, pad))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Самый широкий прямоугольник высоты <paramref name="height"/>, вписанный в дольку по её оси.</summary>
    public static DockBox FitBox(double r0, double r1, double a0, double a1, double height, double pad = Pad)
    {
        var mid = (a0 + a1) / 2;
        var best = new DockBox(Polar(mid, (r0 + r1) / 2).X, Polar(mid, (r0 + r1) / 2).Y, 0, height);
        for (var rc = r0; rc <= r1; rc += 1.5)
        {
            var c = Polar(mid, rc);
            if (!BoxInside(c.X, c.Y, 0.5, height / 2, r0, r1, a0, a1, pad)) continue;
            double lo = 0.5, hi = r1 * 2;
            for (var it = 0; it < 18; it++)
            {
                var w = (lo + hi) / 2;
                if (BoxInside(c.X, c.Y, w, height / 2, r0, r1, a0, a1, pad)) lo = w;
                else hi = w;
            }

            if (lo * 2 > best.Width + 0.01) best = new DockBox(c.X, c.Y, lo * 2, height);
        }

        return best;
    }

    // ---------- Подписи ----------

    public static double TextWidth(string text, double size, FontWeight weight, double pixelsPerDip = 1)
    {
        var ft = new FormattedText(text, CultureInfo.GetCultureInfo("ru-RU"), System.Windows.FlowDirection.LeftToRight,
            new Typeface(DockFont, FontStyles.Normal, weight, FontStretches.Normal), size, System.Windows.Media.Brushes.White, pixelsPerDip);
        return ft.WidthIncludingTrailingWhitespace;
    }

    /// <summary>Сколько строк займёт подпись шириной не больше <paramref name="maxWidth"/> (перенос по словам), не больше 2.</summary>
    public static DockLabelFit FitLabel(string text, double size, FontWeight weight, double oneLineWidth, double twoLineWidth, double pixelsPerDip = 1)
    {
        var single = TextWidth(text, size, weight, pixelsPerDip);
        if (single <= oneLineWidth) return new DockLabelFit(1, oneLineWidth, false);
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // Две строки: лучшая точка переноса по словам; если слово одно — сокращаем.
        for (var split = 1; split < words.Length; split++)
        {
            var a = TextWidth(string.Join(' ', words[..split]), size, weight, pixelsPerDip);
            var b = TextWidth(string.Join(' ', words[split..]), size, weight, pixelsPerDip);
            if (a <= twoLineWidth && b <= twoLineWidth) return new DockLabelFit(2, twoLineWidth, false);
        }

        return words.Length > 1 ? new DockLabelFit(2, twoLineWidth, true) : new DockLabelFit(1, oneLineWidth, true);
    }

    // ---------- Положение на экране ----------

    /// <summary>
    /// Центр колеса (в пикселях экрана): у курсора, но так, чтобы внешнее кольцо целиком было в рабочей
    /// области монитора. <paramref name="scale"/> — масштаб монитора (1.25 для 125%).
    /// </summary>
    public static (int X, int Y) ClampCenter(int cursorX, int cursorY, int left, int top, int right, int bottom, double scale)
    {
        var keep = (int)Math.Ceiling(Keep * scale);
        static int Clamp(int v, int lo, int hi, int keep) =>
            hi - lo >= keep * 2 ? Math.Clamp(v, lo + keep, hi - keep) : (lo + hi) / 2;
        return (Clamp(cursorX, left, right, keep), Clamp(cursorY, top, bottom, keep));
    }
}
