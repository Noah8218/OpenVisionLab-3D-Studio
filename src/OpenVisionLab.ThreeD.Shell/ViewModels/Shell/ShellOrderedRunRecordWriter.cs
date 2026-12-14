using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using OpenVisionLab.ThreeD.Tools;

namespace OpenVisionLab.ThreeD.Shell;

internal sealed record ShellOrderedRunRecordArtifact(
    InspectionRunRecord Record,
    string JsonPath,
    string ReportPath);

internal static class ShellOrderedRunRecordWriter
{
    internal const string EvidenceState = "SameOrderedGraphEngine";

    public static ShellOrderedRunRecordArtifact Write(
        string recipePath,
        ToolRecipeDocument document,
        string sourcePath,
        ToolRecipeOrderedGraphExecutionResult execution,
        string? outputRoot = null)
    {
        var artifact = Prepare(recipePath, document, sourcePath, execution, outputRoot);
        Save(artifact, execution);
        return artifact;
    }

    public static ShellOrderedRunRecordArtifact Prepare(
        string recipePath,
        ToolRecipeDocument document,
        string sourcePath,
        ToolRecipeOrderedGraphExecutionResult execution,
        string? outputRoot = null,
        OrderedRunRecordIdentity? capturedIdentity = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipePath);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentNullException.ThrowIfNull(execution);

        var identity = capturedIdentity ?? OrderedRunRecordIdentity.Create(recipePath, sourcePath);
        var root = ResolveRoot(outputRoot);

        var baseRunId = identity.RunId;
        var runId = baseRunId;
        var runDirectory = Path.Combine(root, runId);
        for (var suffix = 2; Directory.Exists(runDirectory); suffix++)
        {
            runId = $"{baseRunId}-{suffix}";
            runDirectory = Path.Combine(root, runId);
        }

        var jsonPath = Path.Combine(runDirectory, "run-record.json");
        var reportPath = Path.Combine(runDirectory, "ordered-run.txt");
        identity = identity with { RunId = runId };
        var record = OrderedRunRecordFactory.Create(
            identity,
            document,
            execution,
            EvidenceState,
            new InspectionRunArtifacts(
                reportPath,
                null,
                null,
                jsonPath,
                null,
                null));

        return new ShellOrderedRunRecordArtifact(record, jsonPath, reportPath);
    }

    public static ShellOrderedRunRecordArtifact WriteValidationSample(ToolRecipeValidationSampleResult sample, string? outputRoot = null)
    {
        var execution = sample.Execution ?? throw new InvalidDataException("No completed execution evidence is available for this sample.");
        var document = execution.ReboundDocument;
        if (!sample.HasConfirmedSourceIdentity
            || !string.Equals(sample.SourceContentSha256, execution.SourceContentSha256, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(sample.SourceContentSha256, document.Source.ContentSha256, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetFullPath(sample.SourcePath), Path.GetFullPath(document.Source.Path), StringComparison.OrdinalIgnoreCase)
            || document.Source.ByteLength != execution.SourceQuality!.Source.ByteLength)
            throw new InvalidDataException("The validation input does not match the verified execution and recipe snapshot.");
        var sourceLength = document.Source.ByteLength ?? throw new InvalidDataException("The validation input length was not captured.");
        var root = ResolveRoot(outputRoot);
        Directory.CreateDirectory(root);
        var snapshotPath = Path.Combine(root, $"recipe.tmp.{Guid.NewGuid():N}.json");
        try
        {
            // Persist the executed draft, never the currently open or saved recipe.
            ToolRecipeDocumentStore.SaveNew(snapshotPath, document);
            var recordedAt = DateTimeOffset.UtcNow;
            var recipeSha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(snapshotPath)));
            var identity = new OrderedRunRecordIdentity(recordedAt, $"validation-{recordedAt:yyyyMMddTHHmmssfffZ}-{recipeSha[..12].ToLowerInvariant()}",
                snapshotPath, recipeSha, Path.GetFullPath(sample.SourcePath), execution.SourceContentSha256, sourceLength);
            var prepared = Prepare(snapshotPath, document, sample.SourcePath, execution, root, identity);
            var snapshotTarget = Path.Combine(Path.GetDirectoryName(prepared.JsonPath)!, "recipe.ov3d-recipe.json");
            var artifact = prepared with
            {
                Record = prepared.Record with
                {
                    WorkflowKind = RunRecordWorkflowKind.Validation,
                    Recipe = prepared.Record.Recipe with { Path = snapshotTarget },
                    Message = $"{sample.Message} | Expected: {sample.EffectiveExpectation} | Usage: {sample.EffectiveUsage}"
                }
            };
            var sampleSnapshot = ValidationSampleRunSnapshotStore.Capture(
                artifact.Record, sample.Order, sample.Role, sample.EffectiveExpectation, sample.EffectiveUsage,
                sample.ExpectedSourceSha256, sample.Lineage, sample.Status);
            SaveCore(artifact, execution, snapshotPath, sampleSnapshot);
            return artifact;
        }
        finally
        {
            if (File.Exists(snapshotPath)) File.Delete(snapshotPath);
        }
    }

    internal static string ResolveRoot(string? outputRoot) => Path.GetFullPath(outputRoot ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenVisionLab", "ThreeDStudio", "Runs"));

    public static void Save(ShellOrderedRunRecordArtifact artifact, ToolRecipeOrderedGraphExecutionResult execution, string? recipeSnapshotPath = null) =>
        SaveCore(artifact, execution, recipeSnapshotPath, validationSample: null);

    private static void SaveCore(
        ShellOrderedRunRecordArtifact artifact, ToolRecipeOrderedGraphExecutionResult execution,
        string? recipeSnapshotPath, ValidationSampleRunSnapshot? validationSample)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        ArgumentNullException.ThrowIfNull(execution);
        var runDirectory = Path.GetDirectoryName(artifact.JsonPath)!;
        Directory.CreateDirectory(Path.GetDirectoryName(runDirectory)!);
        var stagingDirectory = $"{runDirectory}.staging.{Guid.NewGuid():N}";
        Directory.CreateDirectory(stagingDirectory);
        var stagedJsonPath = Path.Combine(stagingDirectory, "run-record.json");
        var stagedReportPath = Path.Combine(stagingDirectory, "ordered-run.txt");
        var stagedRecipePath = Path.Combine(stagingDirectory, "recipe.ov3d-recipe.json");
        try
        {
            if (recipeSnapshotPath is not null)
                File.Copy(recipeSnapshotPath, stagedRecipePath);
            File.WriteAllText(
                stagedReportPath,
                CreateReport(artifact.Record, execution),
                new UTF8Encoding(false));
            InspectionRunRecordJson.Write(stagedJsonPath, artifact.Record);

            var persistedRecord = InspectionRunRecordJson.Read(stagedJsonPath);
            if (!string.Equals(persistedRecord.RunId, artifact.Record.RunId, StringComparison.Ordinal)
                || !File.Exists(stagedReportPath))
            {
                throw new InvalidDataException("Ordered Run Record staging validation failed.");
            }
            if (validationSample is not null)
            {
                ValidationSampleRunSnapshotStore.WriteStaged(stagingDirectory, validationSample, persistedRecord, stagedRecipePath);
            }

            Directory.Move(stagingDirectory, runDirectory);
        }
        finally
        {
            if (Directory.Exists(stagingDirectory))
            {
                Directory.Delete(stagingDirectory, recursive: true);
            }
        }
    }

    private static string CreateReport(
        InspectionRunRecord record,
        ToolRecipeOrderedGraphExecutionResult execution)
    {
        var lines = new List<string>
        {
            "OpenVisionLab 3D Studio ordered recipe Run",
            $"RunId|{record.RunId}",
            $"RecordedAtUtc|{record.RecordedAtUtc:O}",
            $"Recipe|{record.Recipe.Path}|sha256={record.Recipe.Sha256}",
            $"Source|{record.Source.Path}|sha256={record.Source.Sha256}|frame={record.Source.FrameId ?? "(none)"}",
            $"SourceQuality|{FormatSourceQuality(record.SourceQualityEvidence)}",
            $"ToolResult|{record.ToolName}|{record.Status}|{record.Message}",
            $"ElapsedMilliseconds|{record.ElapsedMilliseconds.ToString("F3", CultureInfo.InvariantCulture)}"
        };
        foreach (var step in execution.Steps)
        {
            var recordedStep = record.Steps![step.Order - 1];
            lines.Add(
                $"Step|order={step.Order}|id={step.StepId}|tool={step.ToolId}|status={step.Result.Status}|output={step.OutputEntityId}|sha256={step.OutputContentSha256 ?? "(none)"}|elapsedMs={recordedStep.ElapsedMilliseconds.ToString("F3", CultureInfo.InvariantCulture)}|stages={FormatStages(recordedStep.Timing)}");
            lines[^1] += $"|levelFrameSha256={step.LevelFrameContentSha256 ?? "(none)"}|levelFrameQualitySha256={step.LevelFrameQualityContentSha256 ?? "(none)"}|frameChainSha256={step.FrameChainContentSha256 ?? "(none)"}|semanticFingerprint={recordedStep.SemanticFingerprint ?? "(none)"}|algorithmDefinition={recordedStep.AlgorithmEvidence?.AlgorithmDefinitionVersion ?? "(none)"}|sdkPackage={recordedStep.AlgorithmEvidence?.SdkPackageId ?? "(none)"}|sdkVersion={recordedStep.AlgorithmEvidence?.SdkPackageVersion ?? "(none)"}";
            lines.Add($"Evidence|order={step.Order}|{step.Evidence}");
            lines.AddRange(step.Result.Metrics
                .Where(metric => double.IsFinite(metric.Value))
                .Select(metric =>
                    $"Metric|order={step.Order}|name={metric.Name}|kind={metric.Kind}|value={metric.Value.ToString("G17", CultureInfo.InvariantCulture)}|unit={metric.Unit}|status={metric.Status?.ToString() ?? "(none)"}"));
        }

        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }

    private static string FormatStages(InspectionRunTiming? timing) =>
        timing is not { State: InspectionRunTimingState.Available }
            ? "Unavailable"
            : string.Join(
                ';',
                timing.Stages.Select(stage =>
                    $"{stage.StageId}:{stage.ElapsedMilliseconds.ToString("F3", CultureInfo.InvariantCulture)}"));

    private static string FormatSourceQuality(
        InspectionRunSourceQualityEvidence? evidence) =>
        evidence?.Report is not { } report
            ? $"state={evidence?.State.ToString() ?? "Unavailable"}|message={evidence?.Message ?? "Legacy Run Record"}"
            : string.Create(
                CultureInfo.InvariantCulture,
                $"state={evidence.State}|sha256={evidence.SourceQualitySha256}|grid={report.Grid.Width}x{report.Grid.Height}|valid={report.Coverage.ValidSampleCount}|missing={report.Coverage.MissingSampleCount}|validRatio={report.Coverage.ValidRatio:R}|missingRatio={report.Coverage.MissingRatio:R}|maskSha256={report.Coverage.InvalidCellMask.Sha256}|frame={report.Coordinates.FrameId}|unit={report.Coordinates.Unit}|provenance={report.Provenance}|channels={string.Join(";", report.Channels.Select(channel => $"{channel.Channel}:{channel.State}:{channel.Evidence}"))}|gridDiagnostics={FormatSourceQualityGridDiagnostics(report)}");

    private static string FormatSourceQualityGridDiagnostics(
        SourceQualityReport report) =>
        report.GridDiagnostics is { } diagnostics
            ? JsonSerializer.Serialize(diagnostics)
            : string.Empty;

}
