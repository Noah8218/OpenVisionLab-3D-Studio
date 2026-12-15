using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Core;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

// Optional companion to a Run Record. The digest detects mismatched or damaged evidence,
// not malicious replacement. No path from either document is followed.
public sealed record InspectionSectionEvidence(
    string Version, string RunId, DateTimeOffset RecordedAtUtc, string SourceSha256, string RecipeSha256,
    InspectionSection[] Sections, string ContentSha256)
{
    public const int MaximumSamples = 200_000;
    private const int MaximumBytes = 16 * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false
    };

    public static InspectionSectionEvidence Read(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > MaximumBytes)
            throw new InvalidDataException("Section evidence exceeds 16 MiB.");

        return JsonSerializer.Deserialize<InspectionSectionEvidence>(stream, Options)
            ?? throw new InvalidDataException("Missing section evidence.");
    }

    public static void Write(string path, InspectionRunRecord record, ToolRecipeDocument? recipe, InspectionSection[] sections)
    {
        var value = new InspectionSectionEvidence(
            "1", record.RunId, record.RecordedAtUtc, record.Source.Sha256, record.Recipe.Sha256, sections, "");
        value = value with { ContentSha256 = value.CalculateSha256(record) };
        value.Validate(record, recipe);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, Options);
        if (bytes.Length > MaximumBytes)
            throw new InvalidDataException("Section evidence exceeds 16 MiB.");

        var fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var temporary = $"{fullPath}.tmp.{Guid.NewGuid():N}";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.Write(bytes);
            File.Move(temporary, fullPath);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public void Validate(InspectionRunRecord record, ToolRecipeDocument? recipe)
    {
        if (Version != "1" || record.WorkflowKind != RunRecordWorkflowKind.Inspection
            || record.Recipe.RecipeType != "tool-recipe" || record.Steps is not { Count: > 0 } steps
            || RunId != record.RunId || RecordedAtUtc != record.RecordedAtUtc
            || SourceSha256 != record.Source.Sha256 || RecipeSha256 != record.Recipe.Sha256
            || !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(SourceSha256)
            || !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(RecipeSha256)
            || Sections.Length == 0 || Sections.Length > steps.Count
            || Sections.Any(s => s is null || s.Samples.Length < 2)
            || Sections.Sum(s => (long)s.Samples.Length) > MaximumSamples
            || !Sections.Select(s => s.RecipeIndex).SequenceEqual(steps.Where(IsMeasuredSection).Select(s => s.RecipeIndex)))
        {
            throw new InvalidDataException("Section evidence does not match the recorded run.");
        }

        foreach (var section in Sections)
        {
            var step = steps.Single(s => s.RecipeIndex == section.RecipeIndex);
            var producer = steps.FirstOrDefault(s => s.OutputEntityId == section.InputEntityId);
            if (step.Id != section.StepId || step.OutputContentSha256 != section.OutputSha256
                || !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(section.OutputSha256)
                || !step.InputEntityIds.SequenceEqual([section.InputEntityId, section.SelectionId])
                || producer is not { ToolId: "re-grid-height-map", Status: ResultStatus.Pass or ResultStatus.Warning }
                || producer.RecipeIndex >= step.RecipeIndex || producer.OutputContentSha256 != section.InputSha256
                || !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(section.InputSha256)
                || recipe is not null && !section.MatchesRecipe(recipe))
            {
                throw new InvalidDataException("Section evidence does not match the recorded measurement input.");
            }
            section.ValidateSamples(step);
        }

        if (ContentSha256 != CalculateSha256(record))
            throw new InvalidDataException("Section evidence content mismatch.");
    }

    private static bool IsMeasuredSection(InspectionRunStepResult step) =>
        step.ToolId == "cross-section-dimensions" && step.OutputContentSha256 is not null
        && step.Status is ResultStatus.Pass or ResultStatus.Fail or ResultStatus.Warning;

    private string CalculateSha256(InspectionRunRecord record) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Evidence = this with { ContentSha256 = "" },
            record.Source.EntityId, record.Source.FrameId, record.Source.Unit,
            Steps = record.Steps?.Where(IsMeasuredSection).Select(step => new
            {
                step.OutputEntityId, step.Status, step.SemanticFingerprint, step.Metrics
            })
        }, Options)));
}

[method: JsonConstructor]
public readonly record struct InspectionSectionPoint(int Column, double U, double Height);

public sealed record InspectionSection(
    int RecipeIndex, string StepId, string InputEntityId, string InputSha256, string SelectionId, string OutputSha256,
    ToolRecipeGridRectangle Rectangle, string Unit, string FrameId, InspectionSectionPoint[] Samples)
{
    internal bool MatchesRecipe(ToolRecipeDocument recipe)
    {
        var selection = recipe.Selections?.FirstOrDefault(s => s.Id == SelectionId);
        return selection?.GridRectangle == Rectangle && selection.FrameId == FrameId
            && selection.SourceBinding.OwnerEntityId == InputEntityId && selection.SourceBinding.Unit == Unit
            && Rectangle.Row < selection.SourceBinding.GridHeight
            && (long)Rectangle.Column + Rectangle.ColumnCount <= selection.SourceBinding.GridWidth;
    }

    internal void ValidateSamples(InspectionRunStepResult step)
    {
        if (Rectangle is not { Row: >= 0, RowCount: 1, Column: >= 0 } || Rectangle.ColumnCount < Samples.Length
            || string.IsNullOrWhiteSpace(FrameId) || string.IsNullOrWhiteSpace(Unit))
            throw new InvalidDataException("Invalid section coordinates.");

        for (var i = 0; i < Samples.Length; i++)
        {
            var sample = Samples[i];
            if (!double.IsFinite(sample.U) || !double.IsFinite(sample.Height)
                || sample.Column < Rectangle.Column || sample.Column >= (long)Rectangle.Column + Rectangle.ColumnCount
                || i > 0 && (sample.Column <= Samples[i - 1].Column || sample.U <= Samples[i - 1].U))
                throw new InvalidDataException("Invalid section sample.");
        }

        var metrics = step.Metrics.ToDictionary(m => m.Name);
        bool Matches(string name, MetricKind kind, double value, string unit) =>
            metrics.TryGetValue(name, out var metric) && metric.Kind == kind
            && metric.Unit == unit && double.IsFinite(value) && metric.Value == value;

        var minimum = Samples.Min(s => s.Height);
        var maximum = Samples.Max(s => s.Height);
        if (!Matches("Valid section samples", MetricKind.Count, Samples.Length, "count")
            || !Matches("Section width", MetricKind.Length, Samples[^1].U - Samples[0].U, Unit)
            || !Matches("H minimum", MetricKind.Number, minimum, Unit)
            || !Matches("H maximum", MetricKind.Number, maximum, Unit)
            || !Matches("H range", MetricKind.Deviation, maximum - minimum, Unit))
            throw new InvalidDataException("Section samples differ from the recorded dimensions.");
    }

    internal string ToSvg()
    {
        var minimum = Samples.Min(s => s.Height);
        var maximum = Samples.Max(s => s.Height);
        var curve = new StringBuilder();
        for (var i = 0; i < Samples.Length; i++)
        {
            var sample = Samples[i];
            var x = 24 + (sample.U - Samples[0].U) / (Samples[^1].U - Samples[0].U) * 632;
            var y = maximum == minimum ? 99 : 178 - (sample.Height - minimum) / (maximum - minimum) * 158;
            // Move across missing cells. A round cap keeps an isolated sample visible.
            var start = i == 0 || sample.Column - Samples[i - 1].Column != 1;
            curve.Append(FormattableString.Invariant($"{(start ? 'M' : 'L')}{x:F2},{y:F2}"));
            if (start) curve.Append("h0");
        }

        var unit = InspectionRunRecordReports.EvidenceUnit(Unit);
        if (unit.Length == 0) unit = "단위 미확인";
        return FormattableString.Invariant($"""
            <figure><figcaption>측정 Profile · X 열 {Rectangle.Column}–{(long)Rectangle.Column + Rectangle.ColumnCount - 1} · Y 행 {Rectangle.Row} · {Samples.Length}개</figcaption>
            <svg viewBox="0 0 680 200" role="img" aria-label="측정 Profile · U축 위치와 H축 높이" style="width:100%">
            <path d="M24 14V184H656" fill="none" stroke="#718596"/>
            <path d="{curve}" fill="none" stroke="#006d78" stroke-width="2.5" stroke-linecap="round" stroke-linejoin="round"/>
            <text x="4" y="20">H</text><text x="662" y="190">U</text></svg>
            <p>U {Samples[0].U:G9}–{Samples[^1].U:G9} {unit} · H {minimum:G9}–{maximum:G9} {unit}</p></figure>
            """);
    }
}
