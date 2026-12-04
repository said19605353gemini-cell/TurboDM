using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using TurboDM.Core.Models;

namespace TurboDM.Linux.Controls;

public sealed class SegmentedProgressBar : Control
{
    private List<SegmentInfo> _segments = [];
    private long _totalBytes;
    private bool _isHls;

    private static readonly IBrush TrackBrush = new SolidColorBrush(Color.FromRgb(22, 34, 53));
    private static readonly Pen BorderPen = new(new SolidColorBrush(Color.FromRgb(51, 65, 85)), 1);
    private static readonly IBrush ActiveBrush = new SolidColorBrush(Color.FromRgb(14, 165, 233));
    private static readonly IBrush DoneBrush = new SolidColorBrush(Color.FromRgb(16, 185, 129));
    private static readonly IBrush PausedBrush = new SolidColorBrush(Color.FromRgb(245, 158, 11));
    private static readonly IBrush ErrorBrush = new SolidColorBrush(Color.FromRgb(239, 68, 68));
    private static readonly Pen DividerPen = new(new SolidColorBrush(Color.FromArgb(140, 15, 23, 42)), 1);

    public void UpdateState(IReadOnlyList<SegmentInfo> segments, long totalBytes, bool isHls = false)
    {
        _segments = segments.ToList();
        _totalBytes = totalBytes;
        _isHls = isHls;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        double w = Bounds.Width;
        double h = Bounds.Height;
        if (w <= 2 || h <= 2) return;

        context.DrawRectangle(TrackBrush, BorderPen, new Rect(0, 0, w, h), 5, 5);
        if (_segments.Count == 0) return;

        using (context.PushClip(new Rect(1, 1, Math.Max(0, w - 2), Math.Max(0, h - 2))))
        {
            if (_isHls)
            {
                double segW = (w - 2) / _segments.Count;
                for (int i = 0; i < _segments.Count; i++)
                {
                    var seg = _segments[i];
                    var brush = seg.Status switch
                    {
                        SegmentStatus.Completed => DoneBrush,
                        SegmentStatus.Downloading => ActiveBrush,
                        SegmentStatus.Error => ErrorBrush,
                        _ => null
                    };
                    if (brush is not null)
                        context.FillRectangle(brush, new Rect(1 + i * segW, 1, Math.Max(1, segW - 0.5), h - 2));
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
                    double ratio = seg.TotalLength > 0 ? Math.Clamp((double)seg.DownloadedBytes / seg.TotalLength, 0, 1) : 0;
                    double fillW = segWidth * ratio;

                    if (fillW > 0.3)
                    {
                        var brush = seg.Status switch
                        {
                            SegmentStatus.Completed => DoneBrush,
                            SegmentStatus.Paused => PausedBrush,
                            SegmentStatus.Error => ErrorBrush,
                            _ => ActiveBrush
                        };
                        context.FillRectangle(brush, new Rect(xStart, 1, fillW, h - 2));
                    }

                    if (xStart > 2)
                        context.DrawLine(DividerPen, new Point(xStart, 1), new Point(xStart, h - 1));
                }
            }
            else
            {
                var seg = _segments[0];
                var brush = seg.Status == SegmentStatus.Completed ? DoneBrush : ActiveBrush;
                double pct = seg.Status == SegmentStatus.Completed ? 1.0 : 0.45;
                context.FillRectangle(brush, new Rect(1, 1, (w - 2) * pct, h - 2));
            }
        }
    }
}
