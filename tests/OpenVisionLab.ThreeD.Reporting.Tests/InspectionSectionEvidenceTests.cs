using System.Text.Json;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using Xunit;

namespace OpenVisionLab.ThreeD.Reporting.Tests;

public sealed class InspectionSectionEvidenceTests : IDisposable
{
    private const string Secret = @"C:\private\input.c3d";
    private static readonly string InputHash = new('B', 64);
    private static readonly string OutputHash = new('C', 64);
    private readonly string _root = ReportingTestRoot.Create(nameof(InspectionSectionEvidenceTests));

    public void Dispose() => ReportingTestRoot.DeleteBestEffort(_root);

    [Fact]
    public void SavedProfileRendersOnlyForItsRunAndNeverJoinsMissingColumns()
    {
        var (record, section) = Fixture();
        var path = Path.Combine(_root, "section.json");
        InspectionSectionEvidence.Write(path, record, null, [section]);
        var original = File.ReadAllText(path);
        Assert.DoesNotContain("private", original);
        Assert.Throws<IOException>(() => InspectionSectionEvidence.Write(path, record, null, [section]));
        Assert.Equal(original, File.ReadAllText(path));
        var evidence = InspectionSectionEvidence.Read(path);
        var report = Path.Combine(_root, "report.html");
        InspectionRunRecordReports.WriteInspectionEvidence(report, record, sectionEvidence: evidence);
        var html = File.ReadAllText(report);
        Assert.DoesNotContain("private", html);
        Assert.Contains("측정 Profile", html);
        Assert.Contains("M24.00,178.00h0M", html);
        Assert.Contains("U 1–9 mm", html);

        var steps = record.Steps!;
        foreach (var mismatch in new[]
        {
            record with { RunId = "other" },
            record with { Recipe = record.Recipe with { Sha256 = InputHash } },
            record with { Source = record.Source with { Sha256 = InputHash } },
            record with { Steps = [steps[0] with { OutputContentSha256 = OutputHash }, steps[1]] },
            record with { Steps = [steps[0], steps[1] with { Id = "other" }] },
            record with { Steps = [steps[0], steps[1] with { Metrics = [] }] },
            record with { Steps = [steps[0]] }
        })
        {
            Assert.Throws<InvalidDataException>(() => evidence.Validate(mismatch, null));
        }

        var altered = Path.Combine(_root, "changed.json");
        File.WriteAllText(altered, original.Replace("\"height\":5", "\"height\":6"));
        Assert.Throws<InvalidDataException>(() => InspectionSectionEvidence.Read(altered).Validate(record, null));
        File.WriteAllText(altered, original.Replace(",\"height\":5", ""));
        Assert.Throws<JsonException>(() => InspectionSectionEvidence.Read(altered));
    }

    [Fact]
    public void ExportRejectsMissingUnorderedAndMismatchedSamplesBeforeWriting()
    {
        var (record, section) = Fixture();
        var path = Path.Combine(_root, "section.json");
        Assert.Throws<InvalidDataException>(() => InspectionSectionEvidence.Write(path, record, null, []));
        foreach (var invalid in new[]
        {
            section with { Samples = [] },
            section with { Samples = [new(0, 1, 1), new(2, 7, 5), new(4, 9, 9)] },
            section with { Samples = [new(0, 1, 1), new(3, 7, 5), new(3, 9, 9)] },
            section with { Samples = [new(0, 1, 1), new(2, 1, 5), new(3, 9, 9)] },
            section with { Samples = [new(0, 1, 1), new(2, 7, 5), new(3, 9, 8)] }
        })
        {
            Assert.Throws<InvalidDataException>(() => InspectionSectionEvidence.Write(path, record, null, [invalid]));
        }
        Assert.False(File.Exists(path));
    }

    internal static (InspectionRunRecord, InspectionSection) Fixture()
    {
        var sourceHash = new string('A', 64);
        var producer = new InspectionRunStepResult(0, "regrid", "re-grid-height-map", Secret, ["cloud"], "field",
            ResultStatus.Pass, Secret, 0, [], []) { OutputContentSha256 = InputHash };
        var step = new InspectionRunStepResult(1, "section", "cross-section-dimensions", Secret, ["field", "roi"], "result",
            ResultStatus.Fail, Secret, 0,
            [
                new("Section width", MetricKind.Length, 8, "mm", ResultStatus.Pass),
                new("H minimum", MetricKind.Number, 1, "mm", null),
                new("H maximum", MetricKind.Number, 9, "mm", null),
                new("H range", MetricKind.Deviation, 8, "mm", ResultStatus.Fail),
                new("Valid section samples", MetricKind.Count, 3, "count", null)
            ], []) { OutputContentSha256 = OutputHash };
        var record = new InspectionRunRecord(InspectionRunRecord.CurrentSchemaVersion, "run", DateTimeOffset.UnixEpoch,
            new("tool-recipe", "1.5", Secret, sourceHash), new("source", Secret, sourceHash, 42, "raw-height"),
            Secret, ResultStatus.Fail, Secret, 0, [], [], "NotCompared", new(Secret, null, null, null, null, null))
            { WorkflowKind = RunRecordWorkflowKind.Inspection, Steps = [producer, step] };
        return (record, new(1, "section", "field", InputHash, "roi", OutputHash, new(8, 0, 1, 4), "mm", "frame",
            [new(0, 1, 1), new(2, 7, 5), new(3, 9, 9)]));
    }
}
