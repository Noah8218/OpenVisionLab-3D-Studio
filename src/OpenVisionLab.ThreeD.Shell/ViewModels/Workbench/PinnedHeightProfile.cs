using System.Globalization;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.Vision3D.FeatureExtraction;

namespace OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

/// <summary>One unresampled row or column from the loaded image. Missing cells keep their native indices.</summary>
public sealed class PinnedHeightProfile
{
    internal PinnedHeightProfile(C3DHeightImageFrame frame, C3DHeightImageCell cell, string axis)
    {
        SourcePath = frame.SourcePath;
        SourceEntityId = frame.SourceEntityId;
        Point = new(SharedHeightCursorOrigin.HeightImage, frame.SourceContentSha256, cell.Row, cell.Column, cell.RawHeight, true);
        Axis = axis;
        var values = new double[IsX ? frame.Width : frame.Height];
        var source = frame.DisplayValues.Span;
        if (IsX) source.Slice(cell.Row * frame.Width, frame.Width).CopyTo(values);
        else
            for (var row = 0; row < frame.Height; row++) values[row] = source[row * frame.Width + cell.Column];

        Values = Array.AsReadOnly(values);
        var range = new HeightDistributionStatisticsTool().Execute(values,
            new HeightDistributionStatisticsOptions { BinCount = 1, ZeroIsMissing = false });
        Minimum = range.Minimum;
        Maximum = range.Maximum;
    }

    public string SourcePath { get; }
    public string SourceEntityId { get; }
    public SharedHeightCursorSnapshot Point { get; }
    public string Axis { get; }
    public bool IsX => Axis == "X";
    public bool IsY => Axis == "Y";
    public IReadOnlyList<double> Values { get; }
    public double Minimum { get; }
    public double Maximum { get; }
    public string AxisRange => string.Create(CultureInfo.InvariantCulture, $"{Axis}  0 – {Values.Count - 1}");

    internal bool Matches(C3DHeightImageFrame? frame) => frame is not null
        && string.Equals(frame.SourcePath, SourcePath, StringComparison.OrdinalIgnoreCase)
        && frame.SourceEntityId == SourceEntityId
        && string.Equals(frame.SourceContentSha256, Point.SourceContentSha256, StringComparison.OrdinalIgnoreCase);
}
