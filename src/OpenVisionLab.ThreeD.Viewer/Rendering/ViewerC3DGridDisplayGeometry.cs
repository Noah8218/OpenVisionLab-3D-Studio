using System.Numerics;
using OpenVisionLab.ThreeD.Core;

namespace OpenVisionLab.ThreeD.Viewer.Rendering;

/// <summary>
/// Builds the Viewer display-frame position for a C3D raw-height sample.
/// </summary>
internal static class ViewerC3DGridDisplayGeometry
{
    internal static bool InHeightSlice((double Minimum, double Maximum)? slice, double rawHeight) =>
        slice is not { } limits || rawHeight >= limits.Minimum && rawHeight <= limits.Maximum;

    // Match the two rounding steps in C3DHeightGrid.CreatePoint and C3DRenderPositionCache.
    // Clipping happens in this unposed display frame, independently of the camera.
    internal static (float Lower, float Upper) GetSliceBounds(
        (double Minimum, double Maximum) slice, double mean, float heightScale, int emphasis) =>
        ((float)((slice.Minimum - mean) * heightScale) * emphasis,
         (float)((slice.Maximum - mean) * heightScale) * emphasis);

    internal static float[] GetColumnMajorPose(ModelTransform pose)
    {
        var linear = pose with { TranslateX = 0, TranslateY = 0, TranslateZ = 0 };
        var x = linear.Apply(Vector3.UnitX);
        var y = linear.Apply(Vector3.UnitY);
        var z = linear.Apply(Vector3.UnitZ);
        var origin = pose.Apply(Vector3.Zero);
        return [x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, origin.X, origin.Y, origin.Z, 1];
    }

    public static Vector3 CreatePosition(
        int width,
        int height,
        float horizontalScale,
        float heightScale,
        double mean,
        double row,
        double column,
        double rawHeight,
        ModelTransform modelTransform)
    {
        var centerColumn = (width - 1) / 2.0f;
        var centerRow = (height - 1) / 2.0f;
        var position = new Vector3(
            (float)((column - centerColumn) * horizontalScale),
            (float)((rawHeight - mean) * heightScale),
            (float)((row - centerRow) * horizontalScale));
        return modelTransform.Apply(position);
    }
}
