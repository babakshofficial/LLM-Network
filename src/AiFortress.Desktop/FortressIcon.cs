using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace AiFortress;

/// <summary>The fortress mark in a status colour, drawn from the same shape as the Windows tray icon.</summary>
internal static class FortressIcon
{
    // The Windows palette (Theme.cs), so both trays show the same colours.
    public static Color ColorOf(StatusTone tone) => tone switch
    {
        StatusTone.Green => Color.FromRgb(127, 229, 178),
        StatusTone.Amber => Color.FromRgb(255, 204, 131),
        StatusTone.Red => Color.FromRgb(255, 150, 167),
        _ => Color.FromRgb(160, 176, 205)
    };

    public static readonly Color Accent = Color.FromRgb(152, 174, 255);

    /// <summary>The outline on a 32-unit grid, with the gate cut out (even-odd fill).</summary>
    public static Geometry Shape()
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.SetFillRule(FillRule.EvenOdd);
            Figure(context, [(3, 5), (9, 5), (9, 10), (13, 10), (13, 5), (19, 5), (19, 10), (23, 10), (23, 5), (29, 5),
                (29, 22), (16, 30), (3, 22)]);
            Figure(context, [(12, 24), (12, 17), (16, 14), (20, 17), (20, 24), (16, 27)]);
        }
        return geometry;

        static void Figure(StreamGeometryContext context, (double X, double Y)[] points)
        {
            context.BeginFigure(new Point(points[0].X, points[0].Y), isFilled: true);
            foreach (var (x, y) in points.Skip(1))
                context.LineTo(new Point(x, y));
            context.EndFigure(isClosed: true);
        }
    }

    public static WindowIcon Create(Color color, int size = 64)
    {
        var bitmap = new RenderTargetBitmap(new PixelSize(size, size), new Vector(96, 96));
        using (var context = bitmap.CreateDrawingContext())
        using (context.PushTransform(Matrix.CreateScale(size / 32.0, size / 32.0)))
            context.DrawGeometry(new SolidColorBrush(color), null, Shape());
        return new WindowIcon(bitmap);
    }
}
