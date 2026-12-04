using System.Windows;
using System.Windows.Media;
using TurboDM.Core.Models;
using MediaColor = System.Windows.Media.Color;
using MediaBrush = System.Windows.Media.Brush;
using MediaPen = System.Windows.Media.Pen;

namespace TurboDM.App.Controls;

public sealed class SegmentedProgressBar : FrameworkElement
{
    private List<SegmentInfo> _segments = [];
    private long _totalBytes;
    private bool _isHls;

    private static readonly MediaBrush TrackBrush = FreezeBrush(MediaColor.FromRgb(22, 34, 53));
    private static readonly MediaBrush BorderBrush = FreezeBrush(MediaColor.FromRgb(51, 65, 85));
    private static readonly MediaBrush ActiveFillBrush = FreezeBrush(MediaColor.FromRgb(14, 165, 233));
    private static readonly MediaBrush DoneFillBrush = FreezeBrush(MediaColor.FromRgb(16, 185, 129));
    private static readonly MediaBrush PausedFillBrush = FreezeBrush(MediaColor.FromRgb(245, 158, 11));
    private static readonly MediaBrush ErrorFillBrush = FreezeBrush(MediaColor.FromRgb(239, 68, 68));
    private static readonly MediaPen DividerPen = FreezePen(MediaColor.FromArgb(140, 15, 23, 42), 1.0);

    public void UpdateState(IReadOnlyList<SegmentInfo> segments, long totalBytes, bool isHls = false)
    {
        _segments = segments.ToList();
        _totalBytes = totalBytes;
        _isHls = isHls;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 2 || h <= 2) return;

        var fullRect = new Rect(0, 0, w, h);
        dc.DrawRoundedRectangle(TrackBrush, new MediaPen(BorderBrush, 1), fullRect, 5, 5);

        if (_segments.Count == 0)
            return;

        dc.PushClip(new RectangleGeometry(new Rect(1, 1, Math.Max(0, w - 2), Math.Max(0, h - 2)), 4, 4));

        if (_isHls)
        {
            double segW = (w - 2) / _segments.Count;
            for (int i = 0; i < _segments.Count; i++)
            {
                var seg = _segments[i];
                var brush = seg.Status switch
                {
                    SegmentStatus.Completed => DoneFillBrush,
                    SegmentStatus.Downloading => ActiveFillBrush,
                    SegmentStatus.Error => ErrorFillBrush,
                    _ => null
                };
                if (brush is not null)
                    dc.DrawRectangle(brush, null, new Rect(1 + i * segW, 1, Math.Max(1, segW - 0.5), h - 2));
            }
        }
        else if (_totalBytes > 0)
        {
            double innerW = w - 2;
            foreach (var seg in _segments)
            {
                if (seg.EndByte < seg.StartByte) continue;
                double xStart = 1 + ((double)seg.StartByte / _totalBytes) * innerW;
                double segWidth = ((double)seg.TotalLength / _totalBytes) * innerW;
                double filledRatio = seg.TotalLength > 0 ? Math.Clamp((double)seg.DownloadedBytes / seg.TotalLength, 0, 1) : 0;
                double filledWidth = segWidth * filledRatio;

                if (filledWidth > 0.3)
                {
                    var brush = seg.Status switch
                    {
                        SegmentStatus.Completed => DoneFillBrush,
                        SegmentStatus.Paused => PausedFillBrush,
                        SegmentStatus.Error => ErrorFillBrush,
                        _ => ActiveFillBrush
                    };
                    dc.DrawRectangle(brush, null, new Rect(xStart, 1, filledWidth, h - 2));
                }

                if (xStart > 2)
                    dc.DrawLine(DividerPen, new System.Windows.Point(xStart, 1), new System.Windows.Point(xStart, h - 1));
            }
        }
        else
        {
            // Indeterminate / unknown length single stream pulse
            var seg = _segments[0];
            var brush = seg.Status == SegmentStatus.Completed ? DoneFillBrush : ActiveFillBrush;
            double pct = seg.Status == SegmentStatus.Completed ? 1.0 : 0.45;
            dc.DrawRectangle(brush, null, new Rect(1, 1, (w - 2) * pct, h - 2));
        }

        dc.Pop();
    }

    private static MediaBrush FreezeBrush(MediaColor c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static MediaPen FreezePen(MediaColor c, double thickness)
    {
        var p = new MediaPen(FreezeBrush(c), thickness);
        p.Freeze();
        return p;
    }
}
