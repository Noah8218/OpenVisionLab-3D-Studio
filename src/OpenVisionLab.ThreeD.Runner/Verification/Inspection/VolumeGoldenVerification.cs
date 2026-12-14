using System.Globalization;
using System.Numerics;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Tools;

internal static class VolumeGoldenVerification
{
    private static readonly HeightFieldPlaneSample[] Reference =
    [
        Sample(-1, 0, -1), Sample(1, 0, -1), Sample(-1, 0, 1), Sample(1, 0, 1)
    ];

    public static int Run(string reportPath)
    {
        var fullReportPath = Path.GetFullPath(reportPath);
        var balanced = new[] { Sample(0, 1, 0), Sample(1, 2, 0), Sample(2, -1, 0), Sample(3, -2, 0) };
        var cases = new[]
        {
            Check("known-balanced-pass", () => Verify(Evaluate(Reference, balanced, 0.5, 0.0, 1e-6), ResultStatus.Pass, 1.5, 1.5, 0.0)),
            Check("net-tolerance-fail", () => Verify(Evaluate(Reference, balanced, 0.5, 1.0, 0.1), ResultStatus.Fail, 1.5, 1.5, 0.0)),
            Check("signed-positive-net", () => Verify(Evaluate(Reference, [Sample(0, 3, 0), Sample(1, -1, 0)], 2.0, 4.0, 1e-6), ResultStatus.Pass, 6.0, 2.0, 4.0)),
            Check("pad-and-adjacent-roi-anisotropic-pitch", VerifyVolumeRois),
            Check("insufficient-reference-error", () => VerifyError(Evaluate(Reference[..2], balanced, 1.0, 0.0, 1.0), "at least three")),
            Check("empty-measurement-error", () => VerifyError(Evaluate(Reference, [], 1.0, 0.0, 1.0), "at least one")),
            Check("invalid-area-error", () => VerifyError(Evaluate(Reference, balanced, 0.0, 0.0, 1.0), "area positive")),
            Check("nonfinite-measurement-error", () => VerifyError(Evaluate(Reference, [Sample(0, double.NaN, 0)], 1.0, 0.0, 1.0), "non-finite")),
            Check("invalid-tolerance-error", () => VerifyError(Evaluate(Reference, balanced, 1.0, 0.0, -1.0), "non-negative")),
            Check("missing-unit-error", () => VerifyError(Evaluate(Reference, balanced, 1.0, 0.0, 1.0, string.Empty), "required"))
        };

        var passed = cases.Count(item => item.Passed);
        var status = passed == cases.Length ? "Pass" : "Fail";
        var lines = new List<string>
        {
            $"VolumeGoldenVerification|{status}|cases={cases.Length}|passed={passed}|failed={cases.Length - passed}",
            "Definition|reference=least-squares-height-field-plane|above=sum(max(verticalDelta,0)*sampleArea)|below=sum(max(-verticalDelta,0)*sampleArea)|net=above-below"
        };
        lines.AddRange(cases.Select(item => $"Case|{item.Name}|{(item.Passed ? "Pass" : "Fail")}|{Clean(item.Evidence)}"));
        Directory.CreateDirectory(Path.GetDirectoryName(fullReportPath)!);
        File.WriteAllLines(fullReportPath, lines);
        Console.WriteLine($"Volume golden verification: {status} ({passed}/{cases.Length})");
        return passed == cases.Length ? 0 : 5;
    }

    private static (bool Passed, string Evidence) VerifyVolumeRois()
    {
        // Declared Y is height for Plane Flatness. U=X, V=-Z, H=Y.
        // Grid heights by row: [10,10,8,18], [10,10,missing,missing]. Left 2x2 is the reference.
        var cloud = C3DRegridHeightFieldGoldenVerification.CreateCloud(
        [
            new(0, 0, 1, 0.25, 10, -0.75), new(0, 1, 4, 0.75, 10, -0.75), new(0, 2, 2, 1.25, 8, -0.75),
            new(1, 0, 3, 0.25, 10, -2.25), new(1, 1, 5, 0.75, 10, -2.25), new(1, 2, 6, 1.75, 18, -0.75)
        ]);
        var profile = C3DReferenceGridProfile.Create(
            cloud.ReferenceFrameId, cloud.ReferenceUnit, cloud.ReferenceProvenance, cloud.ReferenceRevision,
            new(0, 0, 0), new(1, 0, 0), new(0, 0, -1), new(0, 1, 0), 0.5, 1.5, 2, 4, 0.75);
        var setup = ArtifactOwnedRoiRunnerVerification.CreateDocument(cloud, profile, null, includeMeasurement: false);
        var field = ToolRecipeRegridHeightFieldExecution.Execute(setup, "step.regrid", cloud).Output
            ?? throw new InvalidDataException("Volume fixture failed to regrid.");
        var reference = new ToolRecipeSelection("selection.transformed.reference-roi", "Reference", ToolRecipeSelectionKinds.GridRectangle,
            cloud.RootSourceEntityId, field.ReferenceFrameId, ToolRecipeSelectionSourceBindingVerifier.FromTransformedHeightField(field),
            new ToolRecipeGridRectangle(0, 0, 2, 2), null, null);
        ToolRecipeHeightMeasurementEvaluation Measure(ToolRecipeGridRectangle roi, string tool = "volume")
        {
            var measurement = reference with { Id = "selection.transformed.roi", Name = "Measurement", GridRectangle = roi };
            var document = ArtifactOwnedRoiRunnerVerification.CreateDocument(cloud, profile, [reference, measurement],
                includeMeasurement: false, includePlaneFlatness: tool == "plane-flatness", includeVolume: tool == "volume");
            return ToolRecipeHeightMeasurementExecution.Execute(document, "step." + tool, field);
        }
        var pad = Measure(new(0, 2, 1, 1));
        var adjacent = Measure(new(0, 3, 1, 1));
        var both = Measure(new(0, 2, 1, 2));
        var missing = Measure(new(0, 2, 2, 1));
        var plane = Measure(new(0, 0, 2, 2), "plane-flatness");
        static bool Matches(ToolRecipeHeightMeasurementEvaluation measurement, double above, double below, double net) =>
            measurement.Result.Status == ResultStatus.Fail
            && Approximately(measurement.Result.Metrics.Single(x => x.Name == "Above-plane volume").Value, above)
            && Approximately(measurement.Result.Metrics.Single(x => x.Name == "Below-plane volume").Value, below)
            && Approximately(measurement.Result.Metrics.Single(x => x.Name == "Signed net volume").Value, net);
        static string[] Describe(ToolRecipeHeightMeasurementEvaluation measurement, string tool) =>
            MeasurementMethodReport.Describe(new ToolRecipeOrderedGraphStepResult(
                4, "step." + tool, tool, tool, "result." + tool, measurement.Output?.ContentSha256, measurement.Result, "")
                { RuntimeOutput = measurement.Output }).ToArray();
        var volumeLines = Describe(both, "volume");
        var planeLines = Describe(plane, "plane-flatness");
        var passed = field.MissingCellCount == 2 && Matches(pad, 0, 1.5, -1.5)
            && Matches(adjacent, 6, 0, 6) && Matches(both, 6, 1.5, 4.5)
            && missing.Result.Status == ResultStatus.Error && missing.Result.Metrics.Count == 0
            && missing.Result.Message.Contains("Measurement ROI contains a missing", StringComparison.Ordinal)
            && Describe(missing, "volume").Length == 0 && volumeLines.Length == 4
            && volumeLines[0].Contains("sampleArea=pitchU*pitchV", StringComparison.Ordinal)
            && volumeLines.Any(line => line.Contains("name=Signed net volume|value=4.5|unit=fixture-unit^3", StringComparison.Ordinal))
            && planeLines.Length == 4 && planeLines[0].Contains("fit=least-squares-reference-plane", StringComparison.Ordinal)
            && planeLines[0].Contains("minimumZone=not-computed", StringComparison.Ordinal);
        return (passed, $"pitch=0.5x1.5,pad={pad.Output?.EvidenceSummary},adjacent={adjacent.Output?.EvidenceSummary},both={both.Output?.EvidenceSummary},missing={missing.Result.Message},plane={plane.Result.Message},methodLines={volumeLines.Length}/{planeLines.Length}");
    }

    private static VolumeEvaluation Evaluate(
        IReadOnlyList<HeightFieldPlaneSample> reference,
        IReadOnlyList<HeightFieldPlaneSample> measurement,
        double area,
        double expected,
        double tolerance,
        string unit = "model^3") =>
        VolumeRule.Evaluate(new VolumeRuleInput("source.synthetic-volume", reference, measurement, area, expected, tolerance, unit));

    private static (bool Passed, string Evidence) Verify(
        VolumeEvaluation evaluation,
        ResultStatus status,
        double above,
        double below,
        double net) =>
        (evaluation.Result.Status == status
            && Approximately(evaluation.AboveVolume, above)
            && Approximately(evaluation.BelowVolume, below)
            && Approximately(evaluation.NetVolume, net),
        $"status={evaluation.Result.Status},above={Format(evaluation.AboveVolume)},below={Format(evaluation.BelowVolume)},net={Format(evaluation.NetVolume)}");

    private static (bool Passed, string Evidence) VerifyError(VolumeEvaluation evaluation, string fragment) =>
        (evaluation.Result.Status == ResultStatus.Error
            && evaluation.Result.Message.Contains(fragment, StringComparison.OrdinalIgnoreCase),
        $"status={evaluation.Result.Status},message={evaluation.Result.Message}");

    private static HeightFieldPlaneSample Sample(double x, double y, double z) =>
        new(new Vector3((float)x, (float)y, (float)z), y);

    private static VerificationCase Check(string name, Func<(bool Passed, string Evidence)> verify)
    {
        try
        {
            var result = verify();
            return new VerificationCase(name, result.Passed, result.Evidence);
        }
        catch (Exception exception)
        {
            return new VerificationCase(name, false, $"unexpected {exception.GetType().Name}: {exception.Message}");
        }
    }

    private static bool Approximately(double actual, double expected) =>
        double.IsFinite(actual) && Math.Abs(actual - expected) <= 1e-6;

    private static string Format(double value) => value.ToString("F6", CultureInfo.InvariantCulture);
    private static string Clean(string value) => value.Replace('|', '/').Replace('\r', ' ').Replace('\n', ' ');
    private sealed record VerificationCase(string Name, bool Passed, string Evidence);
}
