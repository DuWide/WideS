namespace DevCockpit;

/// <summary>Место одного узла луча: точка крепления (конец луча), левый край и ширина, отведённая узлу.</summary>
public readonly record struct RayPlace(double AnchorX, double AnchorY, double Left, double Width, double Top, double Height);

public sealed record RayLayoutResult(int Side, IReadOnlyList<RayPlace> Places, double Spacing);

/// <summary>
/// 2.3.4: раскладка лучей Dock без обрезки. Чистая геометрия (без WPF), проверяется отдельно.
/// Сторона веера выбирается по месту с учётом настоящей ширины подписей; если места всё равно мало,
/// узел придвигается к кольцу, и только потом подпись сокращается многоточием — за край экрана не выходит.
/// По вертикали узлы — с равным шагом в пределах рабочей области монитора.
/// </summary>
public static class RayLayout
{
    public const double Margin = 10;
    public const double MaxSpacing = 40;

    /// <param name="cx">Центр кольца.</param>
    /// <param name="left">Границы, в которых должны остаться узлы (рабочая область монитора ∩ окно меню).</param>
    /// <param name="ownerY">Иконка, из которой растут лучи (веер центрируется напротив неё).</param>
    /// <param name="preferredSide">1 — вправо, −1 — влево (со стороны иконки).</param>
    /// <param name="widths">Полная ширина каждого узла (значок + имя + номер), с запасом на полужирное.</param>
    public static RayLayoutResult Compute(double cx, double cy, double left, double top, double right, double bottom,
        double ownerY, int preferredSide, IReadOnlyList<double> widths, double nodeHeight, double ringR, double rayR)
    {
        var n = widths.Count;
        var minDx = ringR + 40;
        var maxW = n == 0 ? 0 : widths.Max();
        double Room(int s) => s > 0 ? right - Margin - cx : cx - left - Margin;
        bool Fits(int s) => Room(s) >= rayR + maxW;

        var side = preferredSide >= 0 ? 1 : -1;
        if (!Fits(side) && (Fits(-side) || Room(-side) > Room(side))) side = -side;
        var room = Room(side);

        var half = nodeHeight / 2;
        var vTop = top + Margin + half - cy;
        var vBottom = bottom - Margin - half - cy;
        if (vBottom < vTop) vBottom = vTop;
        var spacing = n > 1 ? Math.Min(MaxSpacing, (vBottom - vTop) / (n - 1)) : 0;
        var span = spacing * Math.Max(0, n - 1);
        var ownerDy = (ownerY - cy) * 0.6;
        var y0 = n == 1
            ? Math.Clamp(ownerDy, vTop, vBottom)
            : Math.Clamp(ownerDy - span / 2, vTop, Math.Max(vTop, vBottom - span));

        var places = new List<RayPlace>(n);
        for (var i = 0; i < n; i++)
        {
            var dy = y0 + i * spacing;
            var dx = Math.Max(Math.Sqrt(Math.Max(0, rayR * rayR - dy * dy)), minDx);
            // Не помещается — придвинуть к кольцу, затем сократить подпись.
            if (dx + widths[i] > room) dx = Math.Max(minDx, room - widths[i]);
            var width = Math.Max(0, Math.Min(widths[i], room - dx));
            var anchorX = cx + side * dx;
            var anchorY = cy + dy;
            var nodeLeft = side > 0 ? anchorX : anchorX - width;
            places.Add(new RayPlace(anchorX, anchorY, nodeLeft, width, anchorY - half, nodeHeight));
        }

        return new RayLayoutResult(side, places, spacing);
    }
}
