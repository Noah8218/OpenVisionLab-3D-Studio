using System.Text;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Tools;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

/// <summary>
/// Verifies the stored mask against explicit C3D bytes without replaying the recipe.
/// Keep only the two missing-cell maps and their recorded identities for the report.
/// </summary>
public sealed class InspectionMaskEvidence
{
    private readonly string runId;
    private readonly string domainHash;
    private readonly string outputHash;
    private readonly IReadOnlyList<Metric> counts;
    private readonly C3DInvalidCellMap before;
    private readonly C3DInvalidCellMap after;

    private InspectionMaskEvidence(string runId, string domainHash, int recipeIndex,
        C3DHeightFieldSnapshot source, C3DHeightFieldSnapshot output, IReadOnlyList<Metric> counts)
    {
        this.runId = runId;
        this.domainHash = domainHash;
        RecipeIndex = recipeIndex;
        outputHash = output.ContentSha256;
        this.counts = counts;
        before = C3DInvalidCellMap.Create(source);
        after = C3DInvalidCellMap.Create(output);
    }

    internal int RecipeIndex { get; }

    public static InspectionMaskEvidence Read(string path, InspectionRunRecord record, C3DGridDomainArtifact domain)
    {
        var source = record.Source;
        var steps = (record.Steps ?? []).Where(step => !string.IsNullOrWhiteSpace(step.OutputEntityId))
            .ToDictionary(step => step.OutputEntityId);
        var producer = InspectionRunRecordReports.ValidateEvidenceDomain(record, domain, steps, null);
        if (domain.SourceEntityId != source.EntityId || source.FrameId is null
            || steps.Values.Where(step => InspectionRunRecordReports.IsDomainConsumer(step, producer)).ToArray() is not [var consumer])
        {
            throw new InvalidDataException("A single applied mask on the original C3D grid is required.");
        }

        // LoadVerified hashes the exact bytes it parses. Only the SDK's same-grid
        // preparation is needed to recover the output identified in this record.
        var input = C3DHeightFieldSnapshot.LoadVerified(path, source.EntityId, source.Unit, source.FrameId,
            source.ByteLength, source.Sha256, domain.GridWidth, domain.GridHeight);
        var mask = C3DDomainMaskRule.Evaluate(new C3DGridDomainMaskInput(consumer.Id, input, domain, consumer.OutputEntityId));
        if (mask.Result.Status != ResultStatus.Pass || mask.Output is not { } output
            || !output.ContentSha256.Equals(consumer.OutputContentSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The masked grid differs from the recorded output.");
        }

        return new(record.RunId, domain.ContentSha256, consumer.RecipeIndex, input, output, mask.Result.Metrics);
    }

    internal void Validate(InspectionRunRecord record, C3DGridDomainArtifact? domain)
    {
        if (record.RunId != runId || domain?.ContentSha256 != domainHash || domain.SourceEntityId != record.Source.EntityId
            || record.Steps?.SingleOrDefault(step => step.RecipeIndex == RecipeIndex) is not { ToolId: "domain-mask", Status: ResultStatus.Pass } step
            || step.InputEntityIds is not [var source, var input] || source != domain.SourceEntityId || input != domain.ArtifactId
            || !outputHash.Equals(step.OutputContentSha256, StringComparison.OrdinalIgnoreCase)
            || record.SourceQualityEvidence?.Report is { } quality && (quality.Grid.Width != before.Width || quality.Grid.Height != before.Height
                || quality.Coverage.MissingSampleCount != before.MissingCellCount
                || !before.Sha256.Equals(quality.Coverage.InvalidCellMask.Sha256, StringComparison.OrdinalIgnoreCase))
            || counts.Any(expected => step.Metrics.Where(metric => metric.Name == expected.Name).ToArray() is not [var actual]
                || actual.Kind != expected.Kind || actual.Unit != expected.Unit || actual.Value != expected.Value))
        {
            throw new InvalidDataException("The mask evidence does not match the recorded inspection.");
        }
    }

    internal void AppendMap(StringBuilder html)
    {
        html.Append($"<p><span style=\"color:#b53b13\">■</span> 마스크 제외 {after.MissingCellCount - before.MissingCellCount}셀 · "
            + $"<span style=\"color:#354758\">■</span> 원본 값 없음 {before.MissingCellCount}셀</p>");
        html.Append($"<svg role=\"img\" aria-label=\"마스크로 제외한 위치와 원본에 값이 없는 위치\" viewBox=\"0 0 {before.Width} {before.Height}\">"
            + "<rect width=\"100%\" height=\"100%\" fill=\"#e0edf2\"/>");
        var runs = 0;
        foreach (var original in new[] { false, true })
        {
            html.Append(original ? "<path fill=\"#354758\" aria-label=\"원본 값 없음\" d=\"" : "<path fill=\"#b53b13\" aria-label=\"마스크 제외\" d=\"");
            for (var row = 0; row < before.Height; row++)
            {
                for (var x = 0; x < before.Width; x++)
                {
                    if (!InLayer(x, row, original)) continue;
                    var first = x;
                    while (x + 1 < before.Width && InLayer(x + 1, row, original)) x++;
                    if (++runs > 1_048_576)
                    {
                        throw new InvalidDataException("Too many runs for the mask image.");
                    }
                    html.Append($"M{first} {row}H{x + 1}v1H{first}Z");
                }
            }
            html.Append("\"/>");
        }
        html.Append("</svg>");

        bool InLayer(int x, int y, bool original) =>
            before.TryIsMissing(x, y, out var missing) && missing == original
            && (original || after.TryIsMissing(x, y, out var reduced) && reduced);
    }
}
