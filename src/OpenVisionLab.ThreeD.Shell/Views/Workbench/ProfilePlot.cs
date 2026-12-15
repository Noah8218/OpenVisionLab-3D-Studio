using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

namespace OpenVisionLab.ThreeD.Shell.Views.Workbench;

public sealed class ProfileSurface : FrameworkElement
{
    private Rect area;
    private ProfileReviewViewModel? Model => DataContext as ProfileReviewViewModel;

    public ProfileSurface()
    {
        ClipToBounds = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle((Brush)FindResource("ThreeD.AppBackgroundBrush"), null, new Rect(RenderSize));
        if (Model is not { Image: { } image } vm || ActualHeight <= 0 || ActualWidth <= 0) return;
        var scale = Math.Min(ActualWidth / image.PixelWidth, ActualHeight / image.PixelHeight);
        var w = scale * image.PixelWidth;
        var h = scale * image.PixelHeight;
        area = new Rect((ActualWidth - w) / 2, (ActualHeight - h) / 2, w, h);
        dc.DrawImage(image, area);
        var grid = vm.Result?.Grid;
        Point Cell(double x, double y) => new(area.X + (x + 0.5) * scale, area.Y + (y + 0.5) * scale);
        Point Axis(double x, double y) => grid is null ? Cell(x, y) :
            Cell((x - grid.OriginX) / grid.ColumnPitch, (y - grid.OriginY) / grid.RowPitch);
        void Mark(Point p, string label)
        {
            dc.DrawEllipse(Brushes.Black, new Pen(Brushes.White, 1.5), p, 4, 4);
            var text = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 12, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            var start = new Point(p.X > ActualWidth - 30 ? p.X - 24 : p.X + 6, p.Y < 24 ? p.Y + 5 : p.Y - 22);
            dc.DrawRoundedRectangle(Brushes.Black, null, new Rect(start, new Size(18, 18)), 3, 3);
            dc.DrawText(text, start + new Vector(5, 1));
        }
        Point a, b;
        if (vm.HasPath)
        {
            if (vm.Result?.Sections is not { Count: > 0 } sections) return;
            var pen = new Pen(Brushes.White, 1);
            foreach (var section in sections)
            {
                var point = Axis(section.X, section.Y);
                dc.DrawEllipse(section.Trace is null ? Brushes.Orange : Brushes.Black, pen, point, 2, 2);
            }
            if (vm.Primary?.Samples is not { Count: > 1 } samples) return;
            a = Axis(samples[0].X, samples[0].Y);
            b = Axis(samples[^1].X, samples[^1].Y);
        }
        else
        {
            if (!int.TryParse(vm.AX, out var x) || !int.TryParse(vm.AY, out var y)) return;
            a = Cell(x, y);
            if (!vm.TryLine(out var line)) { Mark(a, "A"); return; }
            b = Cell(line.SecondColumn, line.SecondRow);
            if (line.Band is { Width: > 0 } band && vm.XYUnit == "px")
            {
                dc.PushOpacity(0.25);
                dc.DrawLine(new Pen(Brushes.White, Math.Min(scale * band.Width, Math.Max(w, h) * 2)), a, b);
                dc.Pop();
            }
        }
        dc.DrawLine(new Pen(Brushes.Black, 4), a, b);
        dc.DrawLine(new Pen(Brushes.White, 1.6), a, b);
        Mark(a, "A");
        Mark(b, "B");
        if (vm.Primary is { Samples.Count: > 0 } trace)
        {
            var s = trace.Samples[vm.SampleIndex];
            var p = Axis(s.X, s.Y);
            dc.DrawEllipse(null, new Pen(Brushes.Black, 4), p, 7, 7);
            dc.DrawEllipse(null, new Pen(Brushes.Yellow, 2), p, 7, 7);
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (Model is not { Source: { } source } vm || !area.Contains(e.GetPosition(this)) || area.Width <= 0 || area.Height <= 0) return;
        var p = e.GetPosition(this) - area.TopLeft;
        vm.Pick(Math.Min(source.Width - 1, (int)(p.X / area.Width * source.Width)),
            Math.Min(source.Height - 1, (int)(p.Y / area.Height * source.Height)));
    }
}

public sealed class ProfilePlot : FrameworkElement
{
    private Rect plot;
    private double? dragStart;
    private double dragEnd;
    private int selectedRange;
    internal int SelectedRange
    {
        get => selectedRange;
        set
        {
            if (selectedRange == value) return;
            CancelInterval();
            selectedRange = value;
            InvalidateVisual();
        }
    }
    private ProfileReviewViewModel? Model => DataContext as ProfileReviewViewModel;

    public ProfilePlot()
    {
        ClipToBounds = true;
        Cursor = Cursors.Cross;
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle((Brush)FindResource("ThreeD.PanelBrush"), null, new Rect(RenderSize));
        if (Model is not { Primary: { Samples.Count: > 1 } trace, Result: { } result } vm
            || ActualWidth < 160 || ActualHeight < 65 || trace.TotalLength <= 0) return;
        var accent = (Brush)FindResource("ThreeD.AccentBrush");
        var other = (Brush)FindResource("ThreeD.InspectionErrorTextBrush");
        var ink = (Brush)FindResource("ThreeD.SecondaryTextBrush");
        var guide = new Pen((Brush)FindResource("ThreeD.DividerBrush"), 1);
        var font = new Typeface("Segoe UI");
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        void Label(string label, double x, double y, bool right = false)
        {
            var text = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, font, 11, ink, dpi);
            dc.DrawText(text, new Point(right ? x - text.Width : x, y));
        }
        var min = result.Level;
        var max = result.Level;
        foreach (var s in trace.Samples.Concat(result.Comparison?.Samples ?? []))
        {
            if (s.Z is not { } z) continue;
            min = Math.Min(min, z);
            max = Math.Max(max, z);
        }
        if (min == max) { min -= 1; max += 1; }
        plot = new Rect(78, 13, ActualWidth - 96, ActualHeight - 40);
        double X(double distance) => plot.Left + distance / trace.TotalLength * plot.Width;
        double Y(double value) => plot.Bottom - (value - min) / (max - min) * plot.Height;
        for (var i = 0; i <= 2; i++)
        {
            var z = min + (max - min) * i / 2;
            dc.DrawLine(guide, new Point(plot.Left, Y(z)), new Point(plot.Right, Y(z)));
            Label($"{z:G5}", plot.Left - 9, Y(z) - 7, true);
        }
        if (dragStart is null) Label("0", plot.Left, plot.Bottom + 6);
        Label($"{trace.TotalLength:G6} {vm.XYUnit}", plot.Right, plot.Bottom + 6, true);
        if (vm.EditingStep || vm.HasStepResult)
        {
            for (var i = 0; i < 3; i++)
            {
                double first, last;
                if (i == selectedRange && dragStart is { } start)
                {
                    first = Math.Min(start, dragEnd) * trace.TotalLength;
                    last = Math.Max(start, dragEnd) * trace.TotalLength;
                    Label($"{first:0.###} – {last:0.###} {vm.XYUnit}", plot.Left + 10, plot.Bottom + 6);
                }
                else if (!vm.Step.TryGetRange(i, out first, out last) || last > trace.TotalLength) continue;
                var brush = (Brush)FindResource(i switch
                {
                    0 => "ThreeD.WarningBrush", 1 => "ThreeD.InfoBrush", _ => "ThreeD.AccentBrush"
                });
                var rect = new Rect(X(first), plot.Top, X(last) - X(first), plot.Height);
                var active = vm.EditingStep && i == selectedRange;
                dc.PushOpacity(active ? 0.26 : 0.13);
                dc.DrawRectangle(brush, null, rect);
                dc.Pop();
                dc.DrawLine(new Pen(brush, active ? 4 : 2), rect.TopLeft, rect.TopRight);
                var edge = new Pen(brush, 1);
                dc.DrawLine(edge, rect.TopLeft, rect.BottomLeft);
                dc.DrawLine(edge, rect.TopRight, rect.BottomRight);
            }
        }
        var baseline = Y(result.Level);
        dc.DrawLine(new Pen(ink, 1) { DashStyle = DashStyles.Dash }, new Point(plot.Left, baseline), new Point(plot.Right, baseline));

        void Curve(ProfileTrace series, Brush brush, bool dashed)
        {
            var path = new StreamGeometry();
            using (var line = path.Open())
            {
                bool open = false;
                for (var i = 0; i < series.Samples.Count; i++)
                {
                    var s = series.Samples[i];
                    if (i > 0 && s.FromPreviousSupported == false)
                    {
                        var previous = X(series.Samples[i - 1].Distance);
                        dc.PushOpacity(0.19);
                        dc.DrawRectangle(brush, null, new Rect(previous, plot.Top, Math.Max(0, X(s.Distance) - previous), plot.Height));
                        dc.Pop();
                        open = false;
                    }
                    if (s.Z is not { } z) { open = false; continue; }
                    var point = new Point(X(s.Distance), Y(z));
                    if (!open) line.BeginFigure(point, false, false);
                    else line.LineTo(point, true, false);
                    open = true;
                }
            }
            dc.DrawGeometry(null, new Pen(brush, 2) { DashStyle = dashed ? DashStyles.Dash : DashStyles.Solid }, path);
            foreach (var c in series.Candidates)
                dc.DrawEllipse(brush, new Pen(Brushes.Black, 1), new Point(X(c.Distance), baseline), 4, 4);
            if (series.Samples[vm.SampleIndex] is { Z: { } value } current)
                dc.DrawEllipse(brush, new Pen(Brushes.White, 1), new Point(X(current.Distance), Y(value)), 4, 4);
        }

        var cursor = X(trace.Samples[vm.SampleIndex].Distance);
        dc.DrawLine(new Pen(ink, 1), new Point(cursor, plot.Top), new Point(cursor, plot.Bottom));
        Curve(trace, accent, false);
        if (result.Comparison is { } second) Curve(second, other, true);
        if (vm.HasStepResult && trace.Feature is { Success: true } measured && double.IsFinite(measured.FirstDistance))
        {
            var crossing = new Point(X(measured.FirstDistance), baseline);
            dc.DrawEllipse(null, new Pen(Brushes.Black, 4), crossing, 7, 7);
            dc.DrawEllipse(null, new Pen((Brush)FindResource("ThreeD.WarningBrush"), 2), crossing, 7, 7);
        }
    }

    private void Seek(Point p)
    {
        if (Model is { Primary.Samples.Count: > 1 } vm && plot.Width > 0)
            vm.SampleIndex = (int)Math.Round(Math.Clamp((p.X - plot.Left) / plot.Width, 0, 1) * (vm.Primary.Samples.Count - 1));
    }
    private double Fraction(Point point) => Math.Clamp((point.X - plot.Left) / plot.Width, 0, 1);

    internal bool SelectInterval(double fromFraction, double toFraction)
    {
        if (Model is not { EditingStep: true, Idle: true, Primary: { TotalLength: > 0 } trace } vm
            || !double.IsFinite(fromFraction) || !double.IsFinite(toFraction)
            || fromFraction == toFraction || selectedRange is < 0 or > 2) return false;
        // Mouse input is coarser than numeric entry. Keep exact endpoints at the plot edges.
        double Position(double fraction)
        {
            if (fraction <= 0) return 0;
            if (fraction >= 1) return trace.TotalLength;
            var position = fraction * trace.TotalLength;
            return vm.XYUnit == "px" ? Math.Min(trace.TotalLength, Math.Round(position, 3)) : position;
        }
        var start = Position(fromFraction);
        var end = Position(toFraction);
        if (start == end) return false;
        vm.Step.SetRange(selectedRange, start, end);
        return true;
    }

    internal void BeginInterval(double fraction)
    {
        dragStart = dragEnd = fraction;
        InvalidateVisual();
    }

    internal bool HandleIntervalKey(Key key)
    {
        if (key != Key.Escape || dragStart is null) return false;
        CancelInterval();
        return true;
    }

    internal void CancelInterval()
    {
        dragStart = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var point = e.GetPosition(this);
        if (Model?.EditingStep == true)
        {
            if (plot.Width <= 0 || !plot.Contains(point) || !CaptureMouse()) return;
            BeginInterval(Fraction(point));
            e.Handled = true;
            return;
        }
        CaptureMouse();
        Seek(point);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!IsMouseCaptured) return;
        if (dragStart is null) Seek(e.GetPosition(this));
        else
        {
            dragEnd = Fraction(e.GetPosition(this));
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (dragStart is { } start && plot.Width > 0)
        {
            var end = Fraction(e.GetPosition(this));
            if (Math.Abs(start - end) * plot.Width >= SystemParameters.MinimumHorizontalDragDistance)
                SelectInterval(start, end);
        }
        CancelInterval();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        dragStart = null;
        InvalidateVisual();
    }
}
