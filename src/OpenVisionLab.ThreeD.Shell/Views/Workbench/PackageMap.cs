using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

namespace OpenVisionLab.ThreeD.Shell.Views.Workbench;

/// <summary>Top view in the source's pixel-edge coordinates. No inspection is performed here.</summary>
public sealed class PackageMap : FrameworkElement
{
    private readonly List<(Rect Hit, PackageReviewViewModel.Entry Entry)> hits = [];
    private double zoom = 1;
    private Vector pan;
    private Point origin;
    private Point drag;
    private PackageReviewViewModel? Model => DataContext as PackageReviewViewModel;

    public PackageMap() => ClipToBounds = true;

    public void Fit()
    {
        pan = default;
        zoom = 1;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        hits.Clear();
        var background = (Brush)FindResource("ThreeD.AppBackgroundBrush");
        dc.DrawRectangle(background, null, new Rect(RenderSize));
        if (Model is not { Snapshot: { } snapshot } model || ActualWidth < 32 || ActualHeight < 32) return;
        double scale = Math.Min((ActualWidth - 28) / snapshot.Width, (ActualHeight - 28) / snapshot.Height) * zoom;
        var size = new Size(snapshot.Width * scale, snapshot.Height * scale);
        var corner = new Point((ActualWidth - size.Width) / 2, (ActualHeight - size.Height) / 2) + pan;
        Point At(PackageReviewViewModel.Entry entry) => corner + new Vector(entry.Row.X * scale, entry.Row.Y * scale);
        var normal = (Brush)FindResource("ThreeD.MutedTextBrush");
        var alert = (Brush)FindResource("ThreeD.InspectionErrorTextBrush");
        var active = (Brush)FindResource("ThreeD.AccentBrush");
        var outline = new Pen((Brush)FindResource("ThreeD.DividerBrush"), 1);
        var warning = new Pen(alert, 2);
        var focus = new Pen(active, 2.5);
        var marker = Math.Clamp(snapshot.Radius * scale * 0.55, 2, 11);
        dc.DrawRectangle((Brush)FindResource("ThreeD.PanelBrush"), outline, new Rect(corner, size));
        // Masks are stored as source-grid indices. Draw runs, never fill holes between rows.
        foreach (var item in model.All)
        {
            if (item.Row.Indices.Count == 0) continue;
            var cells = item.Row.Indices;
            var brush = item == model.Selected ? active : item.Issue ? alert : normal;
            dc.PushOpacity(item == model.Selected ? 0.72 : 0.42);
            for (var i = 0; i < cells.Count; i++)
            {
                var first = cells[i];
                var y = first / snapshot.Width;
                while (i + 1 < cells.Count && cells[i + 1] == cells[i] + 1 && cells[i + 1] / snapshot.Width == y) i++;
                dc.DrawRectangle(brush, null, new Rect(corner.X + first % snapshot.Width * scale,
                    corner.Y + y * scale, (cells[i] - first + 1) * scale, scale));
            }
            dc.Pop();
        }
        var bridges = new Dictionary<string, Point>();
        foreach (var item in model.All)
        {
            var p = At(item);
            if (item.Bridge && item.Row.WindowId is { } id && !bridges.TryAdd(id, p))
                dc.DrawLine(warning, bridges[id], p);
        }
        foreach (var item in model.All)
        {
            var p = At(item);
            var bounds = new Rect(p.X - marker, p.Y - marker, marker * 2, marker * 2);
            if (!bounds.IntersectsWith(new Rect(RenderSize))) continue;
            bounds.Inflate(3, 3);
            hits.Add((bounds, item));
            if (item.Row.Status is "Missing" or "NoData")
            {
                dc.DrawLine(warning, p - new Vector(marker, marker), p + new Vector(marker, marker));
                dc.DrawLine(warning, p - new Vector(marker, -marker), p + new Vector(marker, -marker));
            }
            else if (item.Row.Status is "Ambiguous" or "Extra")
                dc.DrawRectangle(null, warning, new Rect(p.X - marker, p.Y - marker, marker * 2, marker * 2));
            else
                dc.DrawEllipse(item.Row.Status == "Omitted" ? null : item.Issue ? alert : normal, outline, p, marker, marker);
        }
        var labels = new List<Rect>();
        var occupied = new HashSet<string>();
        foreach (var item in model.All.Count > 120 ? model.All.Where(e => e == model.Selected) : model.All.OrderByDescending(e => e == model.Selected))
        {
            if (labels.Count >= 100 || !occupied.Add(item.Id)) continue;
            var p = At(item);
            var text = new FormattedText(item.Id, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface((FontFamily)GetValue(System.Windows.Controls.TextBlock.FontFamilyProperty), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), 12,
                item == model.Selected ? active : item.Issue ? alert : (Brush)FindResource("ThreeD.TextBrush"),
                VisualTreeHelper.GetDpi(this).PixelsPerDip) { MaxTextWidth = 110, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
            var box = new Rect(p.X - text.Width / 2 - 4, p.Y + Math.Max(marker + 8, Math.Min(26, 7.5 * scale)),
                text.Width + 8, text.Height + 2);
            if (box.Bottom > ActualHeight) box.Y = p.Y - marker - 10 - box.Height;
            if (!new Rect(RenderSize).Contains(box) || labels.Any(b => b.IntersectsWith(box))
                || hits.Any(h => h.Hit.IntersectsWith(box))) continue;
            labels.Add(box);
            if (item.Row.Status != "Ambiguous") hits.Add((box, item));
            dc.DrawRoundedRectangle(background, null, box, 3, 3);
            dc.DrawText(text, box.TopLeft + new Vector(4, 1));
        }
        if (model.Selected is not { } selected) return;
        var center = At(selected);
        if (model.Link is { } link)
        {
            dc.DrawLine(new Pen(active, 1.5) { DashStyle = DashStyles.Dash }, center, At(link));
            dc.DrawEllipse(null, new Pen(active, 1), At(link), marker + 3, marker + 3);
        }
        dc.DrawEllipse(null, focus, center, marker + 5, marker + 5);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        origin = drag = e.GetPosition(this);
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!IsMouseCaptured) return;
        var point = e.GetPosition(this);
        if ((point - origin).Length < SystemParameters.MinimumHorizontalDragDistance) return;
        pan += point - drag;
        drag = point;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured) return;
        ReleaseMouseCapture();
        var point = e.GetPosition(this);
        if ((point - origin).Length >= SystemParameters.MinimumHorizontalDragDistance || Model is not { } model) return;
        var hit = hits.Where(h => h.Hit.Contains(point))
            .MinBy(h => (h.Hit.TopLeft + new Vector(h.Hit.Width / 2, h.Hit.Height / 2) - point).LengthSquared);
        if (hit.Entry is null) return;
        if (!model.Rows.Contains(hit.Entry)) model.Query = "";
        model.Selected = hit.Entry;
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
}
