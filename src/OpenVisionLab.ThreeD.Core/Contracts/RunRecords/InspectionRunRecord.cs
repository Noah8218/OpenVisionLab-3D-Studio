using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenVisionLab.ThreeD.Core;

public sealed record InspectionRunRecord(
    string SchemaVersion,
    string RunId,
    DateTimeOffset RecordedAtUtc,
    InspectionRunRecipe Recipe,
    InspectionRunSource Source,
    string ToolName,
    ResultStatus Status,
    string Message,
    double ElapsedMilliseconds,
    IReadOnlyList<InspectionRunMetric> Metrics,
    IReadOnlyList<InspectionRunOverlay> Overlays,
    string ViewerRunnerMatchState,
    InspectionRunArtifacts Artifacts)
{
    public const string CurrentSchemaVersion = "1.11";

    public static bool SupportsSchemaVersion(string? schemaVersion) =>
        schemaVersion is "1.0"
            or "1.1"
            or "1.2"
            or "1.3"
            or "1.4"
            or "1.5"
            or "1.6"
            or "1.7"
            or "1.8"
            or "1.9"
            or "1.10"
            or "1.11";

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public RunRecordWorkflowKind WorkflowKind { get; init; }

    public InspectionRunEnvironment? ExecutionEnvironment { get; init; }
    public InspectionRunStep? Step { get; init; }
    public IReadOnlyList<InspectionRunStepResult>? Steps { get; init; }
    public InspectionRunTiming? Timing { get; init; }
    public InspectionRunSourceQualityEvidence? SourceQualityEvidence
    {
        get;
        init;
    }
    public InspectionRunThresholdCorrectionEvidence? ThresholdCorrectionEvidence
    {
        get;
        init;
    }
    public InspectionRunSurfaceMatchEvidence? SurfaceMatchEvidence
    {
        get;
        init;
    }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NominalActualAlignmentEvidence? NominalActualAlignmentEvidence
    {
        get;
        init;
    }
}

public enum RunRecordWorkflowKind
{
    Unknown,
    Inspection,
    Validation
}

public enum InspectionRunSourceQualityEvidenceState
{
    Available,
    Unavailable
}

/// <summary>
/// Read-only snapshot of source quality observed for the exact Run Record
/// source. Reporting never reloads the source or recalculates this report.
/// </summary>
public sealed record InspectionRunSourceQualityEvidence(
    string SchemaVersion,
    InspectionRunSourceQualityEvidenceState State,
    string Message,
    string SourceQualitySha256,
    SourceQualityReport? Report)
{
    public const string CurrentSchemaVersion = "1.0";

    public static InspectionRunSourceQualityEvidence Available(
        InspectionRunSource source,
        SourceQualityReport report)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(report);
        var evidence = new InspectionRunSourceQualityEvidence(
            CurrentSchemaVersion,
            InspectionRunSourceQualityEvidenceState.Available,
            "Source Quality was captured from the exact source used by this run.",
            SourceQualityReportContentIdentity.CalculateSha256(report),
            report);
        if (!evidence.TryValidate(source, out var message))
        {
            throw new InvalidDataException(
                $"Run Record Source Quality is incompatible: {message}");
        }

        return evidence;
    }

    public static InspectionRunSourceQualityEvidence Unavailable(
        string message) => new(
            CurrentSchemaVersion,
            InspectionRunSourceQualityEvidenceState.Unavailable,
            message,
            string.Empty,
            null);

    public bool TryValidate(
        InspectionRunSource source,
        out string validationMessage)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (SchemaVersion != CurrentSchemaVersion)
        {
            validationMessage =
                $"Unsupported Source Quality evidence schema '{SchemaVersion}'.";
            return false;
        }

        if (State == InspectionRunSourceQualityEvidenceState.Unavailable)
        {
            var valid = Report is null
                && string.IsNullOrEmpty(SourceQualitySha256)
                && !string.IsNullOrWhiteSpace(Message);
            validationMessage = valid
                ? "Source Quality is explicitly unavailable."
                : "Unavailable Source Quality must contain only a reason.";
            return valid;
        }

        if (Report is null
            || !Report.TryValidateGridDiagnostics(out _)
            || string.IsNullOrWhiteSpace(Message)
            || !string.Equals(
                SourceQualitySha256,
                SourceQualityReportContentIdentity.CalculateSha256(Report),
                StringComparison.OrdinalIgnoreCase)
            || !string.Equals(
                source.EntityId,
                Report.Source.EntityId,
                StringComparison.OrdinalIgnoreCase)
            || source.ByteLength != Report.Source.ByteLength
            || !string.Equals(
                source.Sha256,
                Report.Source.RootSourceSha256,
                StringComparison.OrdinalIgnoreCase)
            || !string.Equals(
                source.Unit,
                Report.Coordinates.Unit,
                StringComparison.Ordinal)
            || (source.FrameId is not null
                && !string.Equals(
                    source.FrameId,
                    Report.Coordinates.FrameId,
                    StringComparison.Ordinal))
            || !string.Equals(
                source.SensorId ?? string.Empty,
                Report.EffectiveMeasurementEvidence.SensorId ?? string.Empty,
                StringComparison.Ordinal)
            || source.EffectiveMeasurementEvidence != Report.EffectiveMeasurementEvidence)
        {
            validationMessage =
                "Source entity, byte length, SHA-256, unit, or report identity does not match.";
            return false;
        }

        validationMessage =
            $"Source Quality contains {Report.Coverage.ValidSampleCount} valid and {Report.Coverage.MissingSampleCount} missing sample(s).";
        return true;
    }
}

/// <summary>
/// Read-only projection of already identified Surface Match artifacts. The
/// reporting layer retains their exact identities and never executes pose
/// search, scoring, or acceptance evaluation.
/// </summary>
public sealed record InspectionRunSurfaceMatchEvidence(
    string SchemaVersion,
    string Semantics,
    string ModelArtifactId,
    string ModelContentSha256,
    string SceneArtifactId,
    string SceneContentSha256,
    SurfaceMatchExecutionArtifact Execution,
    SurfaceAndEdgeMatchScoreArtifact? Score,
    SurfaceAndEdgeMatchAssessmentArtifact? Assessment)
{
    public const string CurrentSchemaVersion = "1.0";
    public const string CurrentSemantics =
        "identified-pose-separate-surface-edge-score-assessment-export-v1";
}

public enum InspectionRunThresholdCorrectionEvidenceState
{
    Unavailable,
    Available,
    Stale,
    Mismatch,
    Invalid
}

/// <summary>
/// Read-only snapshot of the recipe-side threshold-correction sidecar at Run
/// Record creation time. The reporting layer never creates, applies, or
/// replays threshold evidence.
/// </summary>
public sealed record InspectionRunThresholdCorrectionEvidence(
    InspectionRunThresholdCorrectionEvidenceState State,
    string Message,
    string SidecarPath,
    string? SidecarSha256,
    ToolRecipeThresholdCorrectionEvidence? Evidence);

public sealed record InspectionRunEnvironment(
    string ApplicationName,
    string ApplicationVersion,
    string ViewerHostApiVersion,
    string GitCommit,
    string GitWorkingTree,
    string DotNetRuntime,
    string OperatingSystem,
    string ProcessArchitecture);

public sealed record InspectionRunRecipe(
    string RecipeType,
    string Version,
    string Path,
    string Sha256);

public sealed record InspectionRunSource(
    string EntityId,
    string Path,
    string Sha256,
    long ByteLength,
    string Unit)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FrameId { get; init; }
    public string? SensorId { get; init; }
    public HeightMeasurementEvidence? MeasurementEvidence { get; init; }

    [JsonIgnore]
    public HeightMeasurementEvidence EffectiveMeasurementEvidence =>
        HeightMeasurementEvidence.Normalize(MeasurementEvidence);
}

public sealed record InspectionRunStep(
    string Id,
    string SourceEntityId,
    IReadOnlyList<string> ReferenceIds,
    IReadOnlyList<string> MeasurementIds);

/// <summary>Fixed measurement rectangle actually sampled on a direct C3D input, in source grid coordinates.</summary>
public sealed record InspectionAppliedMeasurementRoi(
    string SourceSha256, string SourceEntityId, string FrameId, string Unit, int GridWidth, int GridHeight,
    string SelectionId, ToolRecipeGridRectangle Rectangle, string EvidenceSha256)
{
    // A consistency check across the recorded fields, not an authenticity signature.
    public string ComputeDigest(string stepId, string toolId, string outputId, string fingerprint) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            contract = "direct-c3d-measurement-roi-v1", stepId, toolId, outputId, fingerprint,
            SourceSha256, SourceEntityId, FrameId, Unit, GridWidth, GridHeight, SelectionId,
            Rectangle.Row, Rectangle.Column, Rectangle.RowCount, Rectangle.ColumnCount
        })));

    public bool Matches(InspectionRunStepResult step, InspectionRunSource source)
    {
        return step.ToolId is "thickness" or "warpage"
            && step.InputEntityIds.Count == (step.ToolId == "thickness" ? 3 : 2)
            && step.InputEntityIds[0] == SourceEntityId && step.InputEntityIds[^1] == SelectionId
            && !string.IsNullOrWhiteSpace(SelectionId) && !string.IsNullOrWhiteSpace(FrameId)
            && !string.IsNullOrWhiteSpace(Unit) && ToolRecipeValidationSampleDefinition.IsValidSourceSha256(SourceSha256)
            && SourceEntityId == source.EntityId && FrameId == source.FrameId && Unit == source.Unit
            && SourceSha256.Equals(source.Sha256, StringComparison.OrdinalIgnoreCase)
            && GridWidth > 0 && GridHeight > 0 && (long)GridWidth * GridHeight <= int.MaxValue
            && source.ByteLength == 8L + 4L * GridWidth * GridHeight
            && Rectangle is { Row: >= 0, Column: >= 0, RowCount: > 0, ColumnCount: > 0 }
            && (long)Rectangle.Row + Rectangle.RowCount <= GridHeight
            && (long)Rectangle.Column + Rectangle.ColumnCount <= GridWidth
            && step.AlgorithmEvidence is not null && step.SemanticFingerprint is { Length: 64 } fingerprint
            && EvidenceSha256 == ComputeDigest(step.Id, step.ToolId, step.OutputEntityId, fingerprint);
    }
}

public sealed record InspectionRunStepResult(
    int RecipeIndex,
    string Id,
    string ToolId,
    string ToolName,
    IReadOnlyList<string> InputEntityIds,
    string OutputEntityId,
    ResultStatus Status,
    string Message,
    double ElapsedMilliseconds,
    IReadOnlyList<InspectionRunMetric> Metrics,
    IReadOnlyList<InspectionRunOverlay> Overlays)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SemanticFingerprint { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InspectionAppliedMeasurementRoi? AppliedMeasurementRoi { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InspectionRunAlgorithmEvidence? AlgorithmEvidence { get; init; }
    public string? OutputContentSha256 { get; init; }
    public string? LevelFrameContentSha256 { get; init; }
    public string? LevelFrameQualityContentSha256 { get; init; }
    public string? FrameChainContentSha256 { get; init; }
    public InspectionRunTiming? Timing { get; init; }
    public C3DCompletenessGridMetricOutput? CompletenessGrid { get; init; }
    public C3DConnectedRegionGateOutput? ConnectedRegionGate { get; init; }
    public C3DSignedHeightDeltaArtifact? SignedDeltaBackgroundSubtraction { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ToolRecipeSignedDeltaSidecarReference? SignedDeltaSidecar { get; init; }

    public bool TryValidateEvidence(out string validationMessage)
    {
        if (SemanticFingerprint is not null
            && (SemanticFingerprint.Length != 64
                || SemanticFingerprint.Any(character => !Uri.IsHexDigit(character))))
        {
            validationMessage = "Semantic fingerprint must be a 64-character hexadecimal SHA-256 value.";
            return false;
        }

        if (AlgorithmEvidence is not null && !AlgorithmEvidence.TryValidate(out validationMessage))
        {
            return false;
        }

        if (SignedDeltaBackgroundSubtraction is { } signedDeltaArtifact
            && !signedDeltaArtifact.TryValidate(out validationMessage))
        {
            return false;
        }

        if (SignedDeltaSidecar is { } signedDeltaSidecar
            && !signedDeltaSidecar.TryValidateContract(
                Id,
                ToolId,
                OutputEntityId,
                SignedDeltaBackgroundSubtraction,
                out validationMessage))
        {
            return false;
        }

        if (SemanticFingerprint is null && AlgorithmEvidence is not null)
        {
            validationMessage = "Algorithm evidence requires a semantic fingerprint.";
            return false;
        }

        validationMessage = "Run step evidence is valid.";
        return true;
    }
}

public sealed record InspectionRunAlgorithmEvidence(
    string AlgorithmDefinitionVersion,
    string SdkPackageId,
    string SdkPackageVersion)
{
    public bool TryValidate(out string validationMessage)
    {
        var valid = !string.IsNullOrWhiteSpace(AlgorithmDefinitionVersion)
            && !string.IsNullOrWhiteSpace(SdkPackageId)
            && !string.IsNullOrWhiteSpace(SdkPackageVersion);
        validationMessage = valid
            ? "Algorithm and SDK evidence is valid."
            : "Algorithm and SDK evidence requires definition, package, and version values.";
        return valid;
    }
}

public enum InspectionRunTimingState
{
    Available,
    Unavailable
}

/// <summary>
/// Observational execution timing. It is report evidence only and must never
/// participate in deterministic artifact identity or acceptance decisions.
/// </summary>
public sealed record InspectionRunTiming(
    string SchemaVersion,
    InspectionRunTimingState State,
    string Clock,
    string Message,
    double? TotalElapsedMilliseconds,
    IReadOnlyList<InspectionRunStageTiming> Stages)
{
    public const string CurrentSchemaVersion = "1.0";
    public const string StopwatchClock = "System.Diagnostics.Stopwatch";
    public const string ToolExecutionStage = "tool-execution";

    public static InspectionRunTiming Available(
        string clock,
        double totalElapsedMilliseconds,
        IEnumerable<InspectionRunStageTiming> stages,
        string message)
    {
        var timing = new InspectionRunTiming(
            CurrentSchemaVersion,
            InspectionRunTimingState.Available,
            clock,
            message,
            totalElapsedMilliseconds,
            stages.ToArray());
        if (!timing.TryValidate(out var validationMessage))
        {
            throw new InvalidDataException(
                $"Run timing is invalid: {validationMessage}");
        }

        return timing;
    }

    public static InspectionRunTiming Unavailable(string message) => new(
        CurrentSchemaVersion,
        InspectionRunTimingState.Unavailable,
        string.Empty,
        message,
        null,
        []);

    public bool TryValidate(out string validationMessage)
    {
        if (SchemaVersion != CurrentSchemaVersion)
        {
            validationMessage = $"Unsupported timing schema '{SchemaVersion}'.";
            return false;
        }

        if (State == InspectionRunTimingState.Unavailable)
        {
            var valid = string.IsNullOrEmpty(Clock)
                && TotalElapsedMilliseconds is null
                && Stages is { Count: 0 }
                && !string.IsNullOrWhiteSpace(Message);
            validationMessage = valid
                ? "Timing is explicitly unavailable."
                : "Unavailable timing must contain only a reason.";
            return valid;
        }

        var stages = Stages ?? [];
        var stageIds = stages.Select(stage => stage.StageId).ToArray();
        var total = TotalElapsedMilliseconds;
        if (string.IsNullOrWhiteSpace(Clock)
            || string.IsNullOrWhiteSpace(Message)
            || total is null
            || !double.IsFinite(total.Value)
            || total.Value < 0.0
            || stages.Count == 0
            || stageIds.Any(string.IsNullOrWhiteSpace)
            || stageIds.Distinct(StringComparer.Ordinal).Count() != stageIds.Length
            || stages.Any(stage => !double.IsFinite(stage.ElapsedMilliseconds)
                                   || stage.ElapsedMilliseconds < 0.0))
        {
            validationMessage = "Available timing fields are missing or invalid.";
            return false;
        }

        var stageTotal = stages.Sum(stage => stage.ElapsedMilliseconds);
        var tolerance = Math.Max(1e-6, total.Value * 1e-9);
        var totalsMatch = Math.Abs(stageTotal - total.Value) <= tolerance;
        validationMessage = totalsMatch
            ? $"Timing contains {stages.Count} stage(s)."
            : $"Stage total {stageTotal:R} does not match observed total {total.Value:R}.";
        return totalsMatch;
    }
}

public sealed record InspectionRunStageTiming(
    string StageId,
    double ElapsedMilliseconds);

public sealed record InspectionRunMetric(
    string Name,
    MetricKind Kind,
    double Value,
    string Unit,
    ResultStatus? Status);

public sealed record InspectionRunOverlay(
    string Id,
    OverlayKind Kind,
    string Label,
    ResultStatus? Status,
    string? SourceEntityId);

public sealed record InspectionRunArtifacts(
    string RunnerTextReport,
    string? ViewerContract,
    string? ViewerScreenshot,
    string? RunRecordJson,
    string? HtmlReport,
    string? CsvReport);
