using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.Vision3D.FeatureExtraction;

namespace OpenVisionLab.ThreeD.Tools;

public sealed record PhysicalEdgeGapFlushDiagnostics(
    string SourceSha256,
    string OutputEntityId,
    string? OutputContentSha256,
    string? ComparisonAxis,
    string? SectionId,
    string? FirstEdgeEntityId,
    string? FirstEdgeContentSha256,
    string? FirstLineEntityId,
    string? FirstLineContentSha256,
    string? SecondEdgeEntityId,
    string? SecondEdgeContentSha256,
    string? SecondLineEntityId,
    string? SecondLineContentSha256,
    string? FirstSurfaceSide,
    string? SecondSurfaceSide,
    string? MeasurementState,
    string? ToleranceState,
    string FailureReason,
    int? ValidPairCount,
    double? CoverageRatio,
    IReadOnlyList<PhysicalEdgeGapFlushScanline> Rows)
{
    internal const string ToolId = "physical-edge-gap-flush";

    public string SchemaVersion => "1.0";
    public bool DiagnosticOnly => true;

    internal static PhysicalEdgeGapFlushDiagnostics Create(
        string sourceSha256,
        ToolRecipeOrderedGraphStepResult step,
        IReadOnlyDictionary<string, ToolRecipeOrderedGraphStepResult> artifacts)
    {
        var output = step.RuntimeOutput as C3DPhysicalEdgeGapFlushResult;
        var rows = output is null || output.MeasurementState == C3DPhysicalEdgeGapFlushMeasurementState.Invalid
            ? [] : CreateRows(output, artifacts);
        return new(
            sourceSha256, step.OutputEntityId, output?.ContentSha256,
            output?.ComparisonAxis.ToString(), output?.SectionId,
            output?.FirstEdgePointSetEntityId, output?.FirstEdgeContentSha256,
            output?.FirstLineEntityId, output?.FirstLineContentSha256,
            output?.SecondEdgePointSetEntityId, output?.SecondEdgeContentSha256,
            output?.SecondLineEntityId, output?.SecondLineContentSha256,
            output?.FirstSurfaceSide.ToString(), output?.SecondSurfaceSide.ToString(),
            output?.MeasurementState.ToString(), output?.ToleranceState.ToString(),
            output?.FailureReason ?? step.Result.Message,
            output?.ValidPairCount, FiniteOrNull(output?.CoverageRatio), rows);
    }

    private static PhysicalEdgeGapFlushScanline[] CreateRows(
        C3DPhysicalEdgeGapFlushResult output,
        IReadOnlyDictionary<string, ToolRecipeOrderedGraphStepResult> artifacts)
    {
        var first = GetRole(artifacts, output.FirstEdgePointSetEntityId, output.FirstEdgeContentSha256,
            output.FirstLineEntityId, output.FirstLineContentSha256, output.FirstSurfaceSide);
        var second = GetRole(artifacts, output.SecondEdgePointSetEntityId, output.SecondEdgeContentSha256,
            output.SecondLineEntityId, output.SecondLineContentSha256, output.SecondSurfaceSide);
        return first.Scanlines.Keys.Union(second.Scanlines.Keys).Order()
            .Select(index =>
            {
                var paired = first.Support.ContainsKey(index) && second.Support.ContainsKey(index);
                return new PhysicalEdgeGapFlushScanline(index, ReadSide(first, index, paired), ReadSide(second, index, paired), paired);
            })
            .ToArray();
    }

    private static RoleEvidence GetRole(
        IReadOnlyDictionary<string, ToolRecipeOrderedGraphStepResult> artifacts,
        string edgeId,
        string edgeSha256,
        string lineId,
        string lineSha256,
        C3DPhysicalEdgeSurfaceSide side)
    {
        if (artifacts.GetValueOrDefault(edgeId) is not { RuntimeOutput: C3DHeightDifferenceEdgePointSet edge } edgeStep
            || !string.Equals(edge.ContentSha256, edgeSha256, StringComparison.OrdinalIgnoreCase)
            || artifacts.GetValueOrDefault(lineId)?.RuntimeOutput is not C3DLineFeature line
            || !string.Equals(line.ContentSha256, lineSha256, StringComparison.OrdinalIgnoreCase))
        {
            return new(null, new(), new(), new());
        }

        return new(
            edge,
            edgeStep.Scanlines?.ToDictionary(row => row.ScanlineIndex) ?? new(),
            line.PointDiagnostics.ToDictionary(point => point.ScanlineIndex),
            PhysicalEdgeGapFlushRule.GetInlierSurfacePoints(line, edge, side));
    }

    private static PhysicalEdgeGapFlushScanlineSide ReadSide(RoleEvidence role, int index, bool paired)
    {
        var row = role.Scanlines.GetValueOrDefault(index);
        var point = role.LinePoints.GetValueOrDefault(index);
        var hasSupport = role.Support.TryGetValue(index, out var height);
        var reason = row switch
        {
            null => IsOutsideSelection(role.Edge, index) ? "OutsideSelection" : "DiagnosticUnavailable",
            { SearchComplete: false } => "SearchIncomplete",
            { EligibleCandidateCount: 0 } => "NoEligibleCandidate",
            _ when point is { IsInlier: false } => "LineOutlier",
            _ when !hasSupport => "DiagnosticUnavailable",
            _ => paired ? "PairedSupport" : "NoMatchingPartner"
        };
        return new(
            row?.SearchComplete, row?.EligibleCandidateCount,
            Candidate(row?.TopCandidate), Candidate(row?.SecondCandidate),
            row is { HasNumericScoreDifference: true } ? FiniteOrNull(row.ScoreDifference) : null,
            point?.InputPointIndex, point?.IsInlier, FiniteOrNull(point?.OrthogonalResidual),
            hasSupport ? FiniteOrNull(height) : null, reason);
    }

    private static bool IsOutsideSelection(C3DHeightDifferenceEdgePointSet? edge, int index) => edge?.ComparisonAxis switch
    {
        C3DHeightDifferenceComparisonAxis.AcrossColumns => index < edge.Selection.Row || index - edge.Selection.Row >= edge.Selection.RowCount,
        C3DHeightDifferenceComparisonAxis.AcrossRows => index < edge.Selection.Column || index - edge.Selection.Column >= edge.Selection.ColumnCount,
        _ => false
    };

    private static PhysicalEdgeGapFlushCandidate? Candidate(HeightDifferenceEdgeCandidate? candidate) => candidate is null
        ? null
        : new(candidate.PairStartIndex, candidate.FirstRow, candidate.FirstColumn, candidate.FirstHeight,
            candidate.SecondRow, candidate.SecondColumn, candidate.SecondHeight, candidate.SignedDelta, candidate.Magnitude);

    private static double? FiniteOrNull(double? value) => value is { } number && double.IsFinite(number) ? number : null;

    private sealed record RoleEvidence(
        C3DHeightDifferenceEdgePointSet? Edge,
        Dictionary<int, HeightDifferenceEdgeScanlineDiagnostics> Scanlines,
        Dictionary<int, C3DLineFeaturePointDiagnostic> LinePoints,
        Dictionary<int, double> Support);
}

public sealed record PhysicalEdgeGapFlushScanline(
    int ScanlineIndex,
    PhysicalEdgeGapFlushScanlineSide First,
    PhysicalEdgeGapFlushScanlineSide Second,
    bool Paired);

public sealed record PhysicalEdgeGapFlushScanlineSide(
    bool? SearchComplete,
    int? EligibleCandidateCount,
    PhysicalEdgeGapFlushCandidate? TopCandidate,
    PhysicalEdgeGapFlushCandidate? SecondCandidate,
    double? ScoreDifference,
    int? InputPointIndex,
    bool? IsInlier,
    double? OrthogonalResidual,
    double? SupportHeight,
    string Reason);

public sealed record PhysicalEdgeGapFlushCandidate(
    int PairStartIndex,
    int FirstRow,
    int FirstColumn,
    double FirstHeight,
    int SecondRow,
    int SecondColumn,
    double SecondHeight,
    double SignedDelta,
    double Magnitude);
