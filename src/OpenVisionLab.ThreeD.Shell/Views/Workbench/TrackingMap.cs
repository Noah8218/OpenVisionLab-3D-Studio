using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;
using OpenVisionLab.ThreeD.Tools;

namespace OpenVisionLab.ThreeD.Shell.Views.Workbench;

// Screen transforms only. All tracked positions come from the alignment result.
public sealed class TrackingMap : FrameworkElement
{
    private double zoom = 1;
    private Vector pan;
    private Point drag;

    public TrackingMap()
    {
        ClipToBounds = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
    }

    private TrackingReviewViewModel? Session => DataContext as TrackingReviewViewModel;

    public void Fit()
    {
        zoom = 1;
        pan = default;
        InvalidateVisual();
    }

    public void FocusRegion()
    {
        if (Session?.Image is not { } image || Session.Result is not { } result || ActualWidth <= 0 || ActualHeight <= 0) return;
        var bounds = Rect.Empty;
        foreach (var point in result.ReferencePoints.Concat(result.MovingPoints)) bounds.Union(new Point(point.X, point.Y));
        if (bounds.IsEmpty) return;
        if (result.Radius is { } r) bounds.Inflate(r, r);
        var scale = Math.Min(ActualWidth / image.PixelWidth, ActualHeight / image.PixelHeight);
        zoom = Math.Clamp(0.65 * Math.Min(ActualWidth / Math.Max(1, bounds.Width), ActualHeight / Math.Max(1, bounds.Height)) / scale, 1, 128);
        pan = new Vector(image.PixelWidth / 2d - bounds.X - bounds.Width / 2, image.PixelHeight / 2d - bounds.Y - bounds.Height / 2) * (scale * zoom);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var background = (Brush)FindResource("ThreeD.AppBackgroundBrush");
        dc.DrawRectangle(background, null, new Rect(RenderSize));
        if (Session?.Image is not { } image || Session.Result is not { } result || ActualWidth <= 0 || ActualHeight <= 0) return;
        var scale = Math.Min(ActualWidth / image.PixelWidth, ActualHeight / image.PixelHeight) * zoom;
        var width = image.PixelWidth * scale;
        var height = image.PixelHeight * scale;
        var origin = new Point((ActualWidth - width) / 2, (ActualHeight - height) / 2) + pan;
        dc.DrawImage(image, new Rect(origin, new Size(width, height)));
        var before = (Brush)FindResource("Tracking.Reference");
        var after = (Brush)FindResource("Tracking.Moving");
        var outline = new Pen(Brushes.Black, 4);
        var dashed = new Pen(before, 2) { DashStyle = DashStyles.Dash };
        var solid = new Pen(after, 2);
        Point At(double x, double y) => origin + new Vector(x * scale, y * scale);
        void Region(IReadOnlyList<TrackingPoint> points, Pen pen)
        {
            if (points.Count == 0) return;
            var first = At(points[0].X, points[0].Y);
            if (result.Radius is { } radius)
            {
                dc.DrawEllipse(null, outline, first, radius * scale, radius * scale);
                dc.DrawEllipse(null, pen, first, radius * scale, radius * scale);
                return;
            }
            var path = new StreamGeometry();
            using (var context = path.Open())
            {
                context.BeginFigure(first, false, true);
                foreach (var p in points.Skip(1)) context.LineTo(At(p.X, p.Y), true, false);
            }
            dc.DrawGeometry(null, outline, path);
            dc.DrawGeometry(null, pen, path);
        }
        void Mark(TrackingMark? mark, string name)
        {
            if (mark is null) return;
            var a = At(mark.X, mark.Y);
            var b = mark.Pose is { } pose ? At(pose.CenterX, pose.CenterY) : a;
            dc.DrawLine(outline, a, b);
            dc.DrawLine(new Pen(before, 1), a, b);
            dc.DrawEllipse(null, outline, a, 8, 8);
            dc.DrawEllipse(null, dashed, a, 8, 8);
            if (mark.Pose is not null)
            {
                dc.DrawEllipse(null, outline, b, 5, 5);
                dc.DrawEllipse(null, solid, b, 5, 5);
            }
            var label = new FormattedText(name, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 12, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            var corner = a + new Vector(-10, a.Y < 34 ? 11 : -32);
            dc.DrawRoundedRectangle(background, null, new Rect(corner, new Size(20, 19)), 3, 3);
            dc.DrawText(label, corner + new Vector(6, 1));
        }
        Region(result.ReferencePoints, dashed);
        if (result.Accepted) Region(result.MovingPoints, solid);
        Mark(result.Primary, "A");
        Mark(result.Secondary, "B");
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        var next = Math.Clamp(zoom * (e.Delta > 0 ? 1.25 : 0.8), 1, 128);
        var offset = e.GetPosition(this) - new Point(ActualWidth / 2, ActualHeight / 2);
        pan = next == 1 ? default : offset - (offset - pan) * (next / zoom);
        zoom = next;
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        drag = e.GetPosition(this);
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!IsMouseCaptured) return;
        var point = e.GetPosition(this);
        pan += point - drag;
        drag = point;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();
}
