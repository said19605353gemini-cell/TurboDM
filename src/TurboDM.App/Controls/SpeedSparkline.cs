using System.Windows;
using System.Windows.Media;
using MediaColor = System.Windows.Media.Color;
using MediaBrush = System.Windows.Media.Brush;
using MediaPen = System.Windows.Media.Pen;
using MediaPoint = System.Windows.Point;

namespace TurboDM.App.Controls;

public sealed class SpeedSparkline : FrameworkElement
{
    private readonly Queue<double> _samples = new();
    private const int MaxSamples = 60;

    private static readonly MediaBrush BgBrush = FreezeBrush(MediaColor.FromArgb(40, 15, 23, 42));
    private static readonly MediaBrush FillBrush = FreezeBrush(MediaColor.FromArgb(65, 14, 165, 233));
    private static readonly MediaPen LinePen = FreezePen(MediaColor.FromRgb(56, 189, 248), 1.8);

    public void AddSample(double bytesPerSec)
    {
        _samples.Enqueue(Math.Max(0, bytesPerSec));
        while (_samples.Count > MaxSamples)
            _samples.Dequeue();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 4 || h <= 4) return;

        dc.DrawRoundedRectangle(BgBrush, null, new Rect(0, 0, w, h), 4, 4);

        var pts = _samples.ToArray();
        if (pts.Length < 2) return;

        double max = Math.Max(1024 * 64, pts.Max() * 1.15);
        double stepX = w / (MaxSamples - 1);
        double startX = w - (pts.Length - 1) * stepX;

        var areaGeo = new StreamGeometry();
        using (var ctx = areaGeo.Open())
        {
            ctx.BeginFigure(new MediaPoint(startX, h), true, true);
            for (int i = 0; i < pts.Length; i++)
            {
                double x = startX + i * stepX;
                double y = h - Math.Clamp(pts[i] / max, 0, 1) * (h - 4) - 2;
                ctx.LineTo(new MediaPoint(x, y), true, false);
            }
            ctx.LineTo(new MediaPoint(w, h), true, false);
        }
        areaGeo.Freeze();
        dc.DrawGeometry(FillBrush, null, areaGeo);

        var lineGeo = new StreamGeometry();
        using (var ctx = lineGeo.Open())
        {
            for (int i = 0; i < pts.Length; i++)
            {
                double x = startX + i * stepX;
                double y = h - Math.Clamp(pts[i] / max, 0, 1) * (h - 4) - 2;
                if (i == 0) ctx.BeginFigure(new MediaPoint(x, y), false, false);
                else ctx.LineTo(new MediaPoint(x, y), true, false);
            }
        }
        lineGeo.Freeze();
        dc.DrawGeometry(null, LinePen, lineGeo);
    }

    private static MediaBrush FreezeBrush(MediaColor c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static MediaPen FreezePen(MediaColor c, double t)
    {
        var p = new MediaPen(FreezeBrush(c), t);
        p.Freeze();
        return p;
    }
}
