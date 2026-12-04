using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace TurboDM.Linux.Controls;

public sealed class SpeedSparkline : Control
{
    private readonly Queue<double> _samples = new();
    private const int MaxSamples = 60;

    private static readonly IBrush BgBrush = new SolidColorBrush(Color.FromArgb(40, 15, 23, 42));
    private static readonly IBrush FillBrush = new SolidColorBrush(Color.FromArgb(65, 14, 165, 233));
    private static readonly Pen LinePen = new(new SolidColorBrush(Color.FromRgb(56, 189, 248)), 1.8);

    public void AddSample(double bytesPerSec)
    {
        _samples.Enqueue(Math.Max(0, bytesPerSec));
        while (_samples.Count > MaxSamples)
            _samples.Dequeue();
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        double w = Bounds.Width;
        double h = Bounds.Height;
        if (w <= 4 || h <= 4) return;

        context.DrawRectangle(BgBrush, null, new Rect(0, 0, w, h), 4, 4);
        var pts = _samples.ToArray();
        if (pts.Length < 2) return;

        double max = Math.Max(1024 * 64, pts.Max() * 1.15);
        double stepX = w / (MaxSamples - 1);
        double startX = w - (pts.Length - 1) * stepX;

        var areaGeo = new StreamGeometry();
        using (var ctx = areaGeo.Open())
        {
            ctx.BeginFigure(new Point(startX, h), true);
            for (int i = 0; i < pts.Length; i++)
            {
                double x = startX + i * stepX;
                double y = h - Math.Clamp(pts[i] / max, 0, 1) * (h - 4) - 2;
                ctx.LineTo(new Point(x, y));
            }
            ctx.LineTo(new Point(w, h));
            ctx.EndFigure(true);
        }
        context.DrawGeometry(FillBrush, null, areaGeo);

        var lineGeo = new StreamGeometry();
        using (var ctx = lineGeo.Open())
        {
            for (int i = 0; i < pts.Length; i++)
            {
                double x = startX + i * stepX;
                double y = h - Math.Clamp(pts[i] / max, 0, 1) * (h - 4) - 2;
                if (i == 0) ctx.BeginFigure(new Point(x, y), false);
                else ctx.LineTo(new Point(x, y));
            }
            ctx.EndFigure(false);
        }
        context.DrawGeometry(null, LinePen, lineGeo);
    }
}
