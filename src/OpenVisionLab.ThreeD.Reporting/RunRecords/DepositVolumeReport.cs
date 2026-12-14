using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Tools;
using OpenVisionLab.Vision3D.FeatureExtraction;
using OpenVisionLab.Vision3D.Geometry;
using OpenVisionLab.Vision3D.Inspection;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

/// <summary>Measures positive and negative material relative to a saved signed background and explicit pad mask.</summary>
public static class DepositVolumeReport
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        WriteIndented = true
    };

    private sealed record Window(int Row, int Column, int RowCount, int ColumnCount);
    private sealed record Plan(int SchemaVersion, ToolRecipeSignedDeltaSidecarReference Binding, string SidecarSha256,
        string PlanarUnit, double PitchX, double PitchY, Window Window, C3DConnectedRegionArtifactCell[] PadCells,
        double DesignCenterX, double DesignCenterY, double DetectionHeight, double? MaximumOverflowVolume);

    public static void Write(string planPath, string sidecarPath, string output)
    {
        if (!output.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || Path.Exists(output))
            throw new IOException("A new JSON report is required.");
        var bytes = File.ReadAllBytes(planPath);
        using var stream = new MemoryStream(bytes, writable: false);
        var plan = JsonSerializer.Deserialize<Plan>(stream, Options);
        if (plan is not { SchemaVersion: 1 } || plan.PlanarUnit is not ("model" or "px" or "mm" or "µm" or "μm" or "um" or "nm" or "m")
            || plan.PlanarUnit == "px" && (plan.PitchX != 1 || plan.PitchY != 1))
            throw new InvalidDataException("Invalid pad plan or planar unit.");

        var artifact = SignedRegionReport.ReadSidecar(planPath, sidecarPath, plan.Binding, plan.SidecarSha256);
        var selected = new bool[artifact.Values.Count];
        foreach (var cell in plan.PadCells)
        {
            if (cell is null || cell.Row < 0 || cell.Column < 0 || cell.Row >= artifact.Height || cell.Column >= artifact.Width)
                throw new InvalidDataException("Pad cell outside the signed grid.");
            var index = cell.Row * artifact.Width + cell.Column;
            if (selected[index]) throw new InvalidDataException("Duplicate pad cell.");
            selected[index] = true;
        }

        // The SDK applies the declared sample area once. Marker coordinates remain in local pixel-edge space.
        var map = new HeightMap3D(artifact.Height, artifact.Width, 0.5, 0.5, 1, 1, artifact.Values.ToArray(),
            "px", artifact.Unit, artifact.FrameId, artifact.OutputEntityId);
        var roi = new HeightMapRoi(plan.Window.Row, plan.Window.Column, plan.Window.RowCount, plan.Window.ColumnCount);
        var center = new GridPoint(plan.DesignCenterX, plan.DesignCenterY);
        var result = new DepositVolumeTool().Execute(map, roi, new HeightGridMask(map.Rows, map.Columns, selected),
            center, new DepositVolumeOptions
            {
                InputRequirements = new HeightMapInputRequirements("px", plan.Binding.Unit, plan.Binding.FrameId),
                PlanarUnit = plan.PlanarUnit, PitchX = plan.PitchX, PitchY = plan.PitchY,
                DetectionHeight = plan.DetectionHeight, MaximumOverflowVolume = plan.MaximumOverflowVolume
            });
        if (!result.Success) throw new InvalidDataException($"Deposit analysis unavailable: {result.Status}.");

        var report = new
        {
            schemaVersion = 1, diagnosticOnly = true, semantics = DepositVolumeTool.Semantics,
            sdk = VisionSdkHeightMapInspection.PackageVersion, status = result.Status.ToString(),
            planSha256 = Convert.ToHexString(SHA256.HashData(bytes)), plan.SidecarSha256,
            artifact.ContentSha256, artifact.OutputContentSha256, artifact.StepId, artifact.OutputEntityId,
            artifact.CurrentSourceContentSha256, artifact.CurrentRootSourceSha256,
            artifact.BackgroundContentSha256, artifact.BackgroundRootSourceSha256,
            artifact.FrameId, artifact.Width, artifact.Height, artifact.GridOriginColumn, artifact.GridOriginRow,
            artifact.SubtractionPolicy, artifact.ZeroDeltaPolicy,
            coordinateConvention = "local pixel-edge, cell center at (column + 0.5, row + 0.5)",
            centroidUnit = "px", offsetUnit = plan.PlanarUnit, heightUnit = artifact.Unit, plan.PlanarUnit,
            areaUnit = $"{plan.PlanarUnit}²", volumeUnit = $"{plan.PlanarUnit}²·{artifact.Unit}",
            plan.PitchX, plan.PitchY, plan.Window, plan.PadCells, plan.DesignCenterX, plan.DesignCenterY,
            plan.DetectionHeight, plan.MaximumOverflowVolume, connectivity = 4,
            volumeBasis = "all observed signed samples",
            overflowBasis = "outside material at or above detection height connected to qualifying material inside the pad",
            inside = Region(result.Inside), outside = Region(result.Outside),
            overflow = Lobe(result.Overflow), contamination = Lobe(result.Contamination),
            result.CompleteCoverage, result.TouchesBorder, result.OverflowWithinLimit
        };
        InspectionRunRecordReports.WriteAtomically(output, writer => JsonSerializer.Serialize(writer.BaseStream, report, Options), overwrite: false);
    }

    private static object Region(DepositRegionVolume region) => new
    {
        region.TotalCount, region.ZeroCount, region.MissingCount, region.MissingArea, region.NetVolume,
        positive = Lobe(region.Positive), negative = Lobe(region.Negative)
    };

    private static object Lobe(DepositLobe lobe) => new
    {
        lobe.Count, lobe.Area, lobe.SignedVolume,
        centroidX = Number(lobe.Centroid.X), centroidY = Number(lobe.Centroid.Y),
        offsetX = Number(lobe.OffsetX), offsetY = Number(lobe.OffsetY), offsetDistance = Number(lobe.OffsetDistance)
    };

    private static double? Number(double value) => double.IsFinite(value) ? value : null;
}
