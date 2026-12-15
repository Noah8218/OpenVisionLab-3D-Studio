using System.Windows;
using System.Windows.Media;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;

namespace OpenVisionLab.ThreeD.Shell.Views.Workbench;

/// <summary>Draw the recorded cell boundaries in the same pixel space as the verified height image.</summary>
public sealed class FailureRegionView : FrameworkElement
{
    public static readonly DependencyProperty FrameProperty = Register(nameof(Frame), typeof(C3DHeightImageDisplayFrame));
    public static readonly DependencyProperty RoiProperty = Register(nameof(Roi), typeof(InspectionAppliedMeasurementRoi));
    public static readonly DependencyProperty OverviewProperty = Register(nameof(Overview), typeof(bool));

    public C3DHeightImageDisplayFrame? Frame { get => (C3DHeightImageDisplayFrame?)GetValue(FrameProperty); set => SetValue(FrameProperty, value); }
    public InspectionAppliedMeasurementRoi? Roi { get => (InspectionAppliedMeasurementRoi?)GetValue(RoiProperty); set => SetValue(RoiProperty, value); }
    public bool Overview { get => (bool)GetValue(OverviewProperty); set => SetValue(OverviewProperty, value); }

    private static DependencyProperty Register(string name, Type type) =>
        DependencyProperty.Register(name, type, typeof(FailureRegionView), new FrameworkPropertyMetadata(type == typeof(bool) ? false : null, FrameworkPropertyMetadataOptions.AffectsRender));

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (Frame is not { } frame || Roi is not { } roi || frame.Width != roi.GridWidth || frame.Height != roi.GridHeight
            || ActualWidth <= 16 || ActualHeight <= 16) return;

        var r = roi.Rectangle;
        var width = ActualWidth - 16;
        var height = ActualHeight - 16;
        var scale = Math.Min(width / frame.Width, height / frame.Height);
        if (!Overview) scale = Math.Max(scale, Math.Min(width / r.ColumnCount, height / r.RowCount) / 2);
        double Origin(double extent, int length, double center)
        {
            var space = extent - length * scale;
            return 8 + (space >= 0 ? space / 2 : Math.Clamp(extent / 2 - center * scale, space, 0));
        }

        var x = Origin(width, frame.Width, r.Column + r.ColumnCount / 2d);
        var y = Origin(height, frame.Height, r.Row + r.RowCount / 2d);
        var region = new Rect(x + r.Column * scale, y + r.Row * scale, r.ColumnCount * scale, r.RowCount * scale);
        dc.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        dc.DrawImage(HeightImageFrameConverter.CreateBitmap(frame), new Rect(x, y, frame.Width * scale, frame.Height * scale));
        dc.DrawRectangle(null, new Pen(Brushes.Black, 4), region);
        dc.DrawRectangle(null, new Pen(Brushes.White, 2), region);
        dc.Pop();
    }
}