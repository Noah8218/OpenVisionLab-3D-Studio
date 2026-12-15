using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Tools;
using OpenVisionLab.Vision3D.FeatureExtraction;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

public sealed record CalibrationReviewFiles(string Recipe, IReadOnlyList<string> Records,
    string? Certificate = null, string? Reference = null, string? Budget = null);

/// <summary>Cross-checks declared calibration evidence without converting heights or changing saved decisions.</summary>
public static class CalibrationReview
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true
    };

    public sealed record Certificate(int SchemaVersion, string Origin, string SensorId, string CalibrationId,
        string FrameId, string Unit, DateTimeOffset ValidFromUtc, DateTimeOffset ExpiresAtUtc,
        double PitchX, double PitchY, double ScaleZ, int SignX, int SignY, int SignZ,
        double OriginX, double OriginY, double OriginZ, double MinimumThickness, double MaximumThickness);

    private sealed record Acquisition(string SourceSha256, string SourceQualitySha256, string Position);

    private sealed record Reference(int SchemaVersion, string CertificateSha256, string RecipeSha256,
        string StepId, string Unit, DateTimeOffset ValidFromUtc, DateTimeOffset ExpiresAtUtc,
        double Thickness, double StandardUncertainty, Acquisition[] Acquisitions);

    private sealed record Components(double Pitch, double Calibration, double Datum, double Repeatability);
    private sealed record Covariance(double PitchCalibration, double PitchDatum, double PitchRepeatability,
        double CalibrationDatum, double CalibrationRepeatability, double DatumRepeatability);

    private sealed record Budget(int SchemaVersion, string ReferenceSha256, string Unit,
        DateTimeOffset ApprovedAtUtc, DateTimeOffset ExpiresAtUtc, double LowerLimit, double UpperLimit,
        double MaxReferenceUncertainty, double CoverageFactor, Components StandardUncertainties,
        string Correlation, Covariance? Covariances, Components? Sensitivities = null, string? ReferenceTreatment = null);

    private sealed record Pin(string RecordSha256, string SourceSha256, string SourceQualitySha256);
    private sealed record Manifest(int SchemaVersion, string RecipeSha256, string StepId,
        string? CertificateSha256, string? ReferenceSha256, string? BudgetSha256, Pin[] Records);

    private sealed record PlanLock(int SchemaVersion, string PlanSha256, DateTimeOffset FrozenAtUtc);
    private sealed record Plan(int SchemaVersion, string RecipeSha256, string CertificateSha256, string StepId,
        string Unit, DateTimeOffset ValidFromUtc, DateTimeOffset ExpiresAtUtc, double LowerLimit, double UpperLimit,
        double MaxReferenceUncertainty, Point[] Points, ExpectedCalibration? ExpectedCalibration = null);
    private sealed record ExpectedCalibration(string EvidenceId, string SensorId, string CalibrationId, string FrameId,
        string Unit, double PitchX, double PitchY, double ScaleZ, int SignX, int SignY, int SignZ,
        double OriginX, double OriginY, double OriginZ);
    private sealed record Point(string Level, string Position, double Thickness, double? StandardUncertainty,
        double MinimumAccepted, double MaximumAccepted, string[] SourceFiles, double? CriticalMultiplier = null);

    private sealed record Reading(Pin Pin, DateTimeOffset Recorded, ResultStatus Overall, ResultStatus Step,
        double Mean, double Minimum, double Maximum, double Lower, double Upper, string? Position, string? PlannedFile,
        UncertaintyPropagationResult? Interval);

    private sealed record Study(Manifest Manifest, DateTimeOffset ReviewedAtUtc, string Unit, int StepNumber, HeightMeasurementEvidence Evidence,
        Certificate? Certificate, Reference? Reference, Budget? Budget, Reading[] Readings, string FrameId, string? SensorId);

    public sealed record Result(DateTimeOffset ReviewedAtUtc, string Unit, string FrameId, string? SensorId,
        string StepId, int StepNumber, HeightMeasurementEvidence Evidence, Certificate? Certificate,
        DateTimeOffset? FrozenAtUtc, IReadOnlyList<Row> Rows, IReadOnlyList<Period> Periods, IReadOnlyList<StudyPoint> Points);

    public sealed record Row(DateTimeOffset RecordedAtUtc, ResultStatus Overall, ResultStatus Step, double Mean,
        double Minimum, double Maximum, double Lower, double Upper, string? Position, string? Level,
        bool? InRange, UncertaintyPropagationResult? Interval, bool? CertificateInRange);

    public sealed record Period(string Kind, DateTimeOffset? FromUtc, DateTimeOffset? ExpiresAtUtc,
        bool? AtInspection, bool? AtReview);

    public sealed record StudyPoint(string? Level, string Position, double Thickness, double? StandardUncertainty,
        int Recorded, int Expected, double? StandardDeviation, double? MeanBias, double? MaximumAbsoluteError,
        double? LowerBound, double? UpperBound, string? Hold, double? MinimumAccepted, double? MaximumAccepted,
        double? StandardError, double? CriticalMultiplier);

    public static Result Load(string manifestPath, CalibrationReviewFiles files) =>
        Project(ReadManifest(manifestPath, files));

    public static Result LoadPlan(string lockPath, string lockSha256, string planPath, CalibrationReviewFiles files)
    {
        var (study, plan, frozen) = ReadLocked(lockPath, lockSha256, planPath, files);
        return Project(study, plan, frozen);
    }

    public static void WriteTemplate(string stepId, CalibrationReviewFiles files, string output)
    {
        var study = Read(stepId, files);
        WriteNew(output, ".json", JsonSerializer.Serialize(study.Manifest, Options));
    }

    public static void Write(string manifestPath, CalibrationReviewFiles files, string output)
        => WriteNew(output, ".html", Render(ReadManifest(manifestPath, files)));

    private static Study ReadManifest(string manifestPath, CalibrationReviewFiles files)
    {
        var saved = ReadFile<Manifest>(manifestPath, out _)
            ?? throw new InvalidDataException("Empty review manifest.");
        var study = Read(saved.StepId, files, reviewingManifest: true);
        var current = study.Manifest;
        if (saved with { Records = current.Records } != current || !saved.Records.SequenceEqual(current.Records))
            throw new InvalidDataException("The original evidence has changed.");
        return study;
    }

    public static string FreezePlan(string planPath, CalibrationReviewFiles files, string output)
    {
        if (files.Records.Count != 0 || files.Reference is not null || files.Budget is not null)
            throw new InvalidDataException("Freeze before recording acquisitions.");
        var plan = ReadFile<Plan>(planPath, out var hash) ?? throw new InvalidDataException("Missing plan.");
        var recipe = ToolRecipeDocumentStore.Load(files.Recipe, out var recipeHash);
        var (definition, _, certificate, certificateHash) = ReadMeasurement(recipe, plan.StepId, files.Certificate);
        var now = DateTimeOffset.UtcNow;
        ValidatePlan(plan, now, recipe, recipeHash, definition, certificate, certificateHash);
        var content = JsonSerializer.Serialize(new PlanLock(1, hash!, now), Options);
        WriteNew(output, ".json", content);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
    }

    public static void WritePlanReview(string lockPath, string lockSha256, string planPath, CalibrationReviewFiles files, string output)
    {
        var (study, plan, frozen) = ReadLocked(lockPath, lockSha256, planPath, files);
        WriteNew(output, ".html", Render(study, plan, frozen));
    }

    private static (Study Study, Plan Plan, DateTimeOffset Frozen) ReadLocked(
        string lockPath, string lockSha256, string planPath, CalibrationReviewFiles files)
    {
        var receipt = ReadFile<PlanLock>(lockPath, out var digest);
        var plan = ReadFile<Plan>(planPath, out var planHash);
        if (receipt is not { SchemaVersion: 1 } || !SameHash(lockSha256, digest)
            || plan is null || !SameHash(receipt.PlanSha256, planHash) || files.Reference is not null || files.Budget is not null)
            throw new InvalidDataException("The frozen plan has changed.");

        var study = Read(plan.StepId, files, plan, receipt.FrozenAtUtc);
        return (study, plan, receipt.FrozenAtUtc);
    }

    private static void ValidatePlan(Plan plan, DateTimeOffset frozen, ToolRecipeDocument recipe, string recipeHash,
        ToolRecipeStep definition, Certificate? certificate, string? certificateHash)
    {
        if (plan.SchemaVersion != 1 || certificate is null || !SameHash(plan.RecipeSha256, recipeHash)
            || !SameHash(plan.CertificateSha256, certificateHash) || plan.Unit != certificate.Unit
            || recipe.Source.MeasurementEvidence?.ExpiresAtUtc is null || frozen.Offset != TimeSpan.Zero
            || !Covers(plan.ValidFromUtc, plan.ExpiresAtUtc, frozen)
            || !Covers(certificate.ValidFromUtc, certificate.ExpiresAtUtc, frozen)
            || !Finite(plan.LowerLimit, plan.UpperLimit, plan.MaxReferenceUncertainty)
            || plan.MaxReferenceUncertainty <= 0 || plan.LowerLimit >= plan.UpperLimit
            || !MatchesLimit(definition, "MinimumThickness", plan.LowerLimit)
            || !MatchesLimit(definition, "MaximumThickness", plan.UpperLimit) || plan.Points.Length < 2)
            throw new InvalidDataException("Incompatible calibration plan.");

        // Only an independently supplied plan can challenge a valid but unintended certificate before freezing.
        if (plan.ExpectedCalibration is { } expected
            && (!RunRecordHistoryAnalysis.ValidId(expected.EvidenceId)
                || expected.EvidenceId.Equals(certificate.CalibrationId, StringComparison.OrdinalIgnoreCase)
                || expected.SensorId != certificate.SensorId || expected.CalibrationId != certificate.CalibrationId
                || expected.FrameId != certificate.FrameId || expected.Unit != certificate.Unit
                || expected.PitchX != certificate.PitchX || expected.PitchY != certificate.PitchY || expected.ScaleZ != certificate.ScaleZ
                || expected.SignX != certificate.SignX || expected.SignY != certificate.SignY || expected.SignZ != certificate.SignZ
                || expected.OriginX != certificate.OriginX || expected.OriginY != certificate.OriginY || expected.OriginZ != certificate.OriginZ))
            throw new InvalidDataException("The certificate differs from the independent calibration specification.");

        var levels = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
        var positions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var point in plan.Points)
        {
            if (point is null || !ValidLabel(point.Level) || !ValidLabel(point.Position)
                || !positions.Add($"{point.Level}/{point.Position}")
                || !Finite(point.Thickness, point.MinimumAccepted, point.MaximumAccepted)
                || point.StandardUncertainty is { } u && (!double.IsFinite(u) || u <= 0)
                || point.CriticalMultiplier is { } multiplier && (!double.IsFinite(multiplier) || multiplier <= 0)
                || point.MinimumAccepted < certificate.MinimumThickness || point.MaximumAccepted > certificate.MaximumThickness
                || point.MinimumAccepted >= point.MaximumAccepted
                || point.Thickness < point.MinimumAccepted || point.Thickness > point.MaximumAccepted
                || point.SourceFiles.Length < 2
                || levels.TryGetValue(point.Level, out var prior) && (prior.Thickness != point.Thickness
                    || prior.StandardUncertainty != point.StandardUncertainty))
                throw new InvalidDataException("Invalid reference level or position.");

            levels.TryAdd(point.Level, point);
            foreach (var name in point.SourceFiles)
            {
                if (name is null || !name.EndsWith(".C3D", StringComparison.OrdinalIgnoreCase)
                    || !ValidLabel(name[..^4]) || !names.Add(name))
                    throw new InvalidDataException("Invalid or duplicate acquisition name.");
            }
        }

        static bool ValidLabel(string label) => label.Length is >= 1 and <= 32
            && label.All(c => char.IsLetterOrDigit(c) || c is '-' or '_');
    }

    private static (ToolRecipeStep Definition, ToolRecipeSelection[] Rois, Certificate? Certificate, string? CertificateHash)
        ReadMeasurement(ToolRecipeDocument recipe, string stepId, string? certificatePath)
    {
        var source = recipe.Source;
        var evidence = HeightMeasurementEvidence.Normalize(source.MeasurementEvidence);
        var definition = recipe.Steps.SingleOrDefault(s => s.Id == stepId);
        if (source.Format != "C3D" || source.Unit is not ("raw-height" or "mm" or "µm" or "μm" or "um")
            || !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(source.ContentSha256)
            || definition is not { ToolId: "thickness", OutputEnabled: true, AcceptanceLimitsConfigured: not false, Parameters: not null }
            || definition.InputEntityIds.Count != 3 || definition.InputEntityIds[0] != source.Id
            || evidence.State == HeightMeasurementEvidenceState.CalibratedPhysical && source.Unit == "raw-height")
            throw new InvalidDataException("Unsupported measurement or calibration.");

        var rois = definition.InputEntityIds.Skip(1).Select(id => recipe.Selections?.SingleOrDefault(s => s.Id == id)
            ?? throw new InvalidDataException("Missing Thickness ROI.")).ToArray();
        if (rois.Any(s => s.RootSourceId != source.Id || s.FrameId != source.FrameId
            || s.Kind != ToolRecipeSelectionKinds.GridRectangle || s.GridRectangle is null
            || !SameHash(s.SourceBinding.ContentSha256, source.ContentSha256)
            || s.SourceBinding.GridWidth != source.GridWidth || s.SourceBinding.GridHeight != source.GridHeight))
            throw new InvalidDataException("Stale ROI binding.");

        var certificate = ReadFile<Certificate>(certificatePath, out var certificateHash);
        if (certificate is not null && (certificate.SchemaVersion != 1 || certificate.Origin is not ("synthetic" or "declared")
            || evidence.State != HeightMeasurementEvidenceState.CalibratedPhysical
            || certificate.SensorId != evidence.SensorId || certificate.FrameId != evidence.CalibrationFrameId
            || certificate.CalibrationId != evidence.CalibrationId || certificate.Unit != source.Unit
            || evidence.ExpiresAtUtc.HasValue && certificate.ExpiresAtUtc != evidence.ExpiresAtUtc
            || !Finite(certificate.PitchX, certificate.PitchY, certificate.ScaleZ, certificate.OriginX, certificate.OriginY,
                certificate.OriginZ, certificate.MinimumThickness, certificate.MaximumThickness)
            || certificate.PitchX <= 0 || certificate.PitchY <= 0 || certificate.ScaleZ <= 0
            || certificate.SignX is not (-1 or 1) || certificate.SignY is not (-1 or 1) || certificate.SignZ is not (-1 or 1)
            || certificate.MinimumThickness >= certificate.MaximumThickness))
            throw new InvalidDataException("Incompatible calibration certificate.");

        return (definition, rois, certificate, certificateHash);
    }

    private static Study Read(string stepId, CalibrationReviewFiles files, Plan? plan = null, DateTimeOffset frozen = default,
        bool reviewingManifest = false)
    {
        if (files.Records.Count == 0) throw new InvalidDataException("Missing inspection record.");
        var now = DateTimeOffset.UtcNow;
        var record = InspectionRunRecordJson.ReadEvidence(files.Records[0], out var hash);
        var recipe = ToolRecipeDocumentStore.LoadForInspectionReview(files.Recipe, record, out var recipeHash);
        var source = recipe.Source;
        var evidence = HeightMeasurementEvidence.Normalize(source.MeasurementEvidence);
        var (definition, rois, certificate, certificateHash) = ReadMeasurement(recipe, stepId, files.Certificate);
        if (plan is not null) ValidatePlan(plan, frozen, recipe, recipeHash, definition, certificate, certificateHash);
        var slots = plan?.Points.SelectMany(p => p.SourceFiles).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var reference = ReadFile<Reference>(files.Reference, out var referenceHash);
        var budget = ReadFile<Budget>(files.Budget, out var budgetHash);
        if (reference is not null && (certificate is null || reference.SchemaVersion != 1
            || !SameHash(reference.CertificateSha256, certificateHash) || !SameHash(reference.RecipeSha256, recipeHash)
            || reference.StepId != definition.Id || reference.Unit != source.Unit
            || !Finite(reference.StandardUncertainty, reference.Thickness)
            || reference.StandardUncertainty <= 0 || reference.Thickness < certificate.MinimumThickness
            || reference.Thickness > certificate.MaximumThickness || reference.Acquisitions.Length != files.Records.Count
            || reference.Acquisitions.Any(a => a is null || a.Position.Length is < 1 or > 32
                || !a.Position.All(c => char.IsLetterOrDigit(c) || c is '-' or '_'))))
            throw new InvalidDataException("Incompatible reference measurements.");

        if (budget is not null && (reference is null || !SameHash(budget.ReferenceSha256, referenceHash)
            || (budget.SchemaVersion, budget.Sensitivities, budget.ReferenceTreatment)
                is not ((1, null, null) or (2, not null, "eligibility-only"))
            || budget.Unit != source.Unit
            || budget.MaxReferenceUncertainty <= 0 || budget.CoverageFactor <= 0 || budget.LowerLimit >= budget.UpperLimit
            || budget.StandardUncertainties is not { Pitch: >= 0, Calibration: >= 0, Datum: >= 0, Repeatability: >= 0 } u
            || !Finite(budget.MaxReferenceUncertainty, budget.CoverageFactor, budget.LowerLimit, budget.UpperLimit,
                u.Pitch, u.Calibration, u.Datum, u.Repeatability)
            || budget.Covariances is { } cov && !Finite(cov.PitchCalibration, cov.PitchDatum, cov.PitchRepeatability,
                cov.CalibrationDatum, cov.CalibrationRepeatability, cov.DatumRepeatability)
            || (budget.Correlation, budget.Covariances) is not (("independent", null) or ("correlated", not null))))
            throw new InvalidDataException("Incompatible uncertainty budget.");

        // Only a saved manifest pins the complete record set. New templates and plans require the installed SDK.
        string? studySdk = null;
        var readings = new List<Reading>();
        var runs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var inputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var acquisitions = reference?.Acquisitions.ToDictionary(a => a.SourceSha256, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < files.Records.Count; i++)
        {
            if (i > 0) record = InspectionRunRecordJson.ReadEvidence(files.Records[i], out hash);
            var steps = InspectionRunRecordReports.ValidateInspectionEvidence(record, recipe, recipeHash);
            var step = steps.SingleOrDefault(s => s.Id == stepId);
            var actual = record.Source;
            if (!runs.Add(record.RunId) || !inputs.Add(actual.Sha256) || record.RecordedAtUtc > now
                || record.WorkflowKind != RunRecordWorkflowKind.Inspection || record.Status is not (ResultStatus.Pass or ResultStatus.Fail)
                || step is not { Status: ResultStatus.Pass or ResultStatus.Fail }
                || !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(actual.Sha256)
                || actual.ByteLength <= 0 || actual.SensorId != source.SensorId || actual.EffectiveMeasurementEvidence != evidence
                || !evidence.TryValidate(actual.Unit, source.FrameId, actual.SensorId, record.RecordedAtUtc, out _)
                || record.SourceQualityEvidence is not { State: InspectionRunSourceQualityEvidenceState.Available, Report: { } quality }
                || quality.IsDerived || quality.Source.Format != "C3D" || !SameHash(actual.Sha256, quality.Source.ContentSha256)
                || quality.Grid.Width != source.GridWidth || quality.Grid.Height != source.GridHeight
                || step.AlgorithmEvidence is not { AlgorithmDefinitionVersion: ToolRecipeHeightMeasurementExecution.SemanticFingerprintAlgorithmVersion,
                    SdkPackageId: VisionSdkHeightMapInspection.PackageId, SdkPackageVersion: { } recordedSdk }
                || (recordedSdk != VisionSdkHeightMapInspection.PackageVersion
                    && !(reviewingManifest && recordedSdk == "3.6.0-dev.29"))
                || (studySdk is not null && recordedSdk != studySdk)
                || !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(step.OutputContentSha256)
                || step.SemanticFingerprint != ToolRecipeHeightMeasurementExecution.CalculateSemanticFingerprint(
                    definition, actual.Sha256, actual.Unit, source.FrameId, rois, sdkVersion: recordedSdk))
                throw new InvalidDataException("Missing or incompatible inspection measurement.");

            studySdk ??= recordedSdk;
            var pin = new Pin(hash, actual.Sha256, record.SourceQualityEvidence.SourceQualitySha256);
            string? position = null;
            string? plannedFile = null;
            if (plan is not null)
            {
                // The file name identifies the declared slot. It cannot prove sensor time or physical position.
                plannedFile = Path.GetFileName(actual.Path);
                if (record.RecordedAtUtc <= frozen || !Covers(plan.ValidFromUtc, plan.ExpiresAtUtc, record.RecordedAtUtc)
                    || SameHash(actual.Sha256, source.ContentSha256) || !slots!.Remove(plannedFile))
                    throw new InvalidDataException("Unexpected, pre-plan or replayed measurement.");
            }
            else if (acquisitions is not null)
            {
                if (!acquisitions.Remove(actual.Sha256, out var match) || !SameHash(pin.SourceQualitySha256, match.SourceQualitySha256))
                    throw new InvalidDataException("The reference does not identify this acquisition.");
                position = match.Position;
            }
            else if (evidence.State == HeightMeasurementEvidenceState.CalibratedPhysical && !SameHash(actual.Sha256, source.ContentSha256))
                throw new InvalidDataException("A new acquisition requires independent reference evidence.");

            var mean = Metric(step, "Mean", source.Unit, step.Status);
            var minimum = Metric(step, "Minimum", source.Unit);
            var maximum = Metric(step, "Maximum", source.Unit);
            var lower = Metric(step, "LowerLimit", source.Unit);
            var upper = Metric(step, "UpperLimit", source.Unit);
            if (minimum > mean || mean > maximum || lower > upper
                || !MatchesLimit(definition, "MinimumThickness", lower) || !MatchesLimit(definition, "MaximumThickness", upper)
                || certificate is not null && !Covers(certificate.ValidFromUtc, certificate.ExpiresAtUtc, record.RecordedAtUtc)
                || reference is not null && !Covers(reference.ValidFromUtc, reference.ExpiresAtUtc, record.RecordedAtUtc)
                || budget is not null && (!Covers(budget.ApprovedAtUtc, budget.ExpiresAtUtc, record.RecordedAtUtc)
                    || lower != budget.LowerLimit || upper != budget.UpperLimit))
                throw new InvalidDataException("The evidence does not cover the recorded measurement.");
            var interval = budget?.Sensitivities is { } coefficients ? Propagate(budget, coefficients, mean) : null;
            readings.Add(new(pin, record.RecordedAtUtc, record.Status, step.Status, mean, minimum, maximum, lower, upper,
                position, plannedFile, interval));
        }

        var ordered = readings.OrderBy(item => item.Recorded).ThenBy(item => item.Pin.RecordSha256, StringComparer.Ordinal).ToArray();
        var manifest = new Manifest(1, recipeHash, definition.Id, certificateHash, referenceHash, budgetHash, ordered.Select(r => r.Pin).ToArray());
        return new(manifest, now, source.Unit, recipe.Steps.ToList().IndexOf(definition) + 1, evidence, certificate, reference, budget, ordered, source.FrameId, source.SensorId);
    }

    private static Result Project(Study study, Plan? plan = null, DateTimeOffset? frozen = null)
    {
        var periods = new List<Period>();
        // Read already checked every supplied period at each recorded acquisition.
        void Add(string kind, DateTimeOffset? from, DateTimeOffset? until) =>
            periods.Add(new(kind, from, until, until.HasValue ? true : null,
                until.HasValue ? study.ReviewedAtUtc < until.Value : null));

        if (study.Evidence.State == HeightMeasurementEvidenceState.CalibratedPhysical)
            Add("Calibration", null, study.Evidence.ExpiresAtUtc);
        if (study.Certificate is { } cert) Add("Certificate", cert.ValidFromUtc, cert.ExpiresAtUtc);
        if (study.Reference is { } reference) Add("Reference", reference.ValidFromUtc, reference.ExpiresAtUtc);
        if (study.Budget is { } budget) Add("Budget", budget.ApprovedAtUtc, budget.ExpiresAtUtc);
        if (plan is not null) Add("Plan", plan.ValidFromUtc, plan.ExpiresAtUtc);

        var points = new List<StudyPoint>();
        var slots = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
        if (plan is not null)
        {
            var byFile = study.Readings.ToDictionary(r => r.PlannedFile!, StringComparer.OrdinalIgnoreCase);
            foreach (var point in plan.Points)
            {
                foreach (var file in point.SourceFiles) slots.Add(file, point);
                var samples = point.SourceFiles.Where(byFile.ContainsKey).Select(name => byFile[name]).ToArray();
                var values = samples.Select(r => r.Mean).ToArray();
                var complete = samples.Length == point.SourceFiles.Length;
                var outside = samples.Any(r => Outside(r, study.Certificate!));
                var hold = UncertaintyHold(point, plan) ?? (!complete ? "Incomplete" : outside ? "OutsideCertificate" : null);
                var spread = complete && !outside ? Deviation(values) : null;
                var bias = hold is null && point.CriticalMultiplier is { } m ? CalculateBias(values, point.Thickness, m) : null;
                if (hold is null && (spread is null || point.CriticalMultiplier.HasValue && bias is null)) hold = "CalculationFailed";
                points.Add(new(point.Level, point.Position, point.Thickness, point.StandardUncertainty, samples.Length,
                    point.SourceFiles.Length, spread, bias?.MeanBias, bias?.MaximumAbsoluteError, bias?.LowerBound,
                    bias?.UpperBound, hold, point.MinimumAccepted, point.MaximumAccepted, bias?.StandardError, point.CriticalMultiplier));
            }
        }
        else if (study.Reference is { } specimen)
        {
            foreach (var group in study.Readings.GroupBy(r => r.Position!))
            {
                var values = group.Select(r => r.Mean).ToArray();
                var spread = Deviation(values);
                string? hold = specimen.StandardUncertainty > study.Budget?.MaxReferenceUncertainty ? "UncertaintyExceeded"
                    : values.Length < 2 ? "Incomplete" : spread is null ? "CalculationFailed" : null;
                points.Add(new(null, group.Key, specimen.Thickness, specimen.StandardUncertainty, values.Length, values.Length,
                    spread, null, null, null, null, hold, null, null, null, null));
            }
        }

        var showIntervals = AllowIntervals(study);
        var rows = study.Readings.Select(r =>
        {
            var point = r.PlannedFile is null ? null : slots[r.PlannedFile];
            bool? covered = study.Certificate is null ? null : !Outside(r, study.Certificate);
            bool? accepted = point is not null && covered == true && UncertaintyHold(point, plan!) is null
                ? r.Mean >= point.MinimumAccepted && r.Mean <= point.MaximumAccepted : null;
            return new Row(r.Recorded, r.Overall, r.Step, r.Mean, r.Minimum, r.Maximum, r.Lower, r.Upper,
                point?.Position ?? r.Position, point?.Level, accepted, showIntervals ? r.Interval : null, covered);
        }).ToArray();
        return new(study.ReviewedAtUtc, study.Unit, study.FrameId, study.SensorId, study.Manifest.StepId, study.StepNumber,
            study.Evidence, study.Certificate, frozen, Array.AsReadOnly(rows), periods.AsReadOnly(), points.AsReadOnly());
    }

    private static bool Outside(Reading reading, Certificate certificate) =>
        reading.Minimum < certificate.MinimumThickness || reading.Maximum > certificate.MaximumThickness;

    private static bool AllowIntervals(Study study) =>
        study.Evidence.State == HeightMeasurementEvidenceState.CalibratedPhysical && study.Evidence.ExpiresAtUtc.HasValue
        && study.Certificate is { } certificate && !study.Readings.Any(r => Outside(r, certificate))
        && study.Reference?.StandardUncertainty <= study.Budget?.MaxReferenceUncertainty;

    private static string? UncertaintyHold(Point point, Plan plan) =>
        point.StandardUncertainty is null ? "MissingUncertainty"
        : point.StandardUncertainty > plan.MaxReferenceUncertainty ? "UncertaintyExceeded" : null;

    private static double? Deviation(double[] values)
    {
        if (values.Length < 2) return null;
        var result = new RepeatabilityStatisticsTool().Execute(values, RepeatabilityNegativeVariancePolicy.ClampAnyNegative);
        return result is { Success: true } && result.Count == values.Length && double.IsFinite(result.SampleStandardDeviation)
            ? result.SampleStandardDeviation : null;
    }

    private static ReferenceBiasResult? CalculateBias(double[] values, double referenceValue, double multiplier)
    {
        // All planned readings contribute, including measurements outside product or study limits.
        var result = new ReferenceBiasTool().Execute(values, referenceValue, multiplier);
        return result.Success && Finite(result.MeanBias, result.MaximumAbsoluteError, result.StandardError, result.LowerBound, result.UpperBound)
            ? result : null;
    }

    private static UncertaintyPropagationResult Propagate(Budget budget, Components coefficients, double mean)
    {
        // Only the four declared contributions enter the model. The reference is checked separately.
        var u = budget.StandardUncertainties;
        double[] covariance = budget.Covariances is { } c
            ? [c.PitchCalibration, c.PitchDatum, c.PitchRepeatability, c.CalibrationDatum, c.CalibrationRepeatability, c.DatumRepeatability]
            : [];
        var result = new UncertaintyPropagationTool().Execute(
            [u.Pitch, u.Calibration, u.Datum, u.Repeatability],
            [coefficients.Pitch, coefficients.Calibration, coefficients.Datum, coefficients.Repeatability],
            covariance, budget.CoverageFactor, mean);
        if (!result.Success)
            throw new InvalidDataException($"Invalid uncertainty propagation: {result.Status}.");
        return result;
    }

    private static double Metric(InspectionRunStepResult step, string name, string unit, ResultStatus? expected = null)
    {
        if (step.Metrics.Where(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)).ToArray() is not [var metric]
            || metric.Name != name || metric.Kind != MetricKind.Deviation || metric.Unit != unit || !double.IsFinite(metric.Value)
            || metric.Status is ResultStatus.NotRun or ResultStatus.Error or ResultStatus.Warning
            || expected.HasValue && metric.Status != expected)
            throw new InvalidDataException("Invalid recorded Thickness metric.");
        return metric.Value;
    }

    private static bool SameHash(string hash, string? expected) =>
        ToolRecipeValidationSampleDefinition.IsValidSourceSha256(hash) && hash.Equals(expected, StringComparison.OrdinalIgnoreCase);

    private static bool MatchesLimit(ToolRecipeStep step, string name, double value) =>
        double.TryParse(step.Parameters.SingleOrDefault(p => p.Name == name)?.Value, NumberStyles.Float,
            CultureInfo.InvariantCulture, out var configured) && configured == value;

    private static bool Finite(params double[] values) => values.All(double.IsFinite);

    private static bool Covers(DateTimeOffset from, DateTimeOffset until, DateTimeOffset recorded) =>
        from != default && from.Offset == TimeSpan.Zero && until.Offset == TimeSpan.Zero && from <= recorded && recorded < until;

    private static T? ReadFile<T>(string? path, out string? hash) where T : class
    {
        hash = null;
        if (path is null) return null;
        var bytes = File.ReadAllBytes(path);
        hash = Convert.ToHexString(SHA256.HashData(bytes));
        using var stream = new MemoryStream(bytes, writable: false);
        return JsonSerializer.Deserialize<T>(stream, Options) ?? throw new InvalidDataException("Empty evidence file.");
    }

    private static void WriteNew(string path, string extension, string content)
    {
        if (!Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase) || File.Exists(path) || Directory.Exists(path))
            throw new IOException("A new output is required.");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        InspectionRunRecordReports.WriteAtomically(path, writer => writer.Write(content), overwrite: false);
    }

    private static string Render(Study study, Plan? plan = null, DateTimeOffset frozen = default)
    {
        var certificate = study.Certificate;
        var reference = study.Reference;
        var budget = study.Budget;
        var raw = study.Unit == "raw-height";
        var calibrated = study.Evidence.State == HeightMeasurementEvidenceState.CalibratedPhysical;
        var missingExpiry = study.Evidence.ExpiresAtUtc is null;
        var outOfRange = certificate is not null && study.Readings.Any(r =>
            r.Minimum < certificate.MinimumThickness || r.Maximum > certificate.MaximumThickness);
        var source = raw ? "원본 높이값 · Calibration 미적용" : !calibrated ? "단위만 기록" : certificate?.Origin == "synthetic"
            ? "합성 시험 자료" : "Calibration 기록 있음";
        var next = raw ? "높이값을 실제 단위로 환산할 정보 없음" : !calibrated ? "Calibration 기록 필요"
            : certificate is null ? "Calibration 성적서 필요" : missingExpiry ? "검사 당시 Calibration 만료일 미기록"
            : outOfRange ? "측정값이 Calibration 범위를 벗어남" : plan is not null ? "시험 계획과 저장 기록만 대조"
            : reference is null ? "기준 시편별 측정 근거 필요"
            : budget is null ? "사전 확정한 불확도 예산 필요"
            : reference.StandardUncertainty > budget.MaxReferenceUncertainty ? "기준 시편의 불확도 상한 초과"
            : "기록 일치 · 측정 정확도와 공차 경계의 판정은 별도 확인 필요";

        var html = new StringBuilder($$$"""
            <!doctype html><html lang="ko"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'">
            <title>두께 측정 · Calibration</title><style>
            *{box-sizing:border-box}body{margin:auto;max-width:72rem;background:#f5f8fa;color:#183348;padding:clamp(.9rem,3vw,2rem);
            font:1rem/1.55 'Malgun Gothic',system-ui,sans-serif;word-break:keep-all;overflow-wrap:anywhere;font-variant-numeric:tabular-nums}
            time{display:inline-block;max-width:100%}time span{white-space:nowrap}header{border-top:4px solid #066966;padding-top:.8rem}h1{font-size:1.6rem}h2{font-size:1.15rem;margin:1.5rem 0 .45rem}
            h1,p{margin:.35rem 0}.note{color:#4d606c;font-size:.92rem}strong{color:#913808}
            table{width:100%;border-collapse:collapse;background:white}td,th{padding:.55rem;text-align:right;border-bottom:1px solid #c8d6de}
            thead th{background:#e1eaef}tr>:first-child,tbody th{text-align:left}tbody th{color:#35556a}
            @media(max-width:48rem){.runs,.runs tbody{display:block}.runs thead{position:absolute;clip-path:inset(50%);width:1px;height:1px;overflow:hidden}
            .runs tr{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));border-top:2px solid #8fa7b4}
            .runs tr>:first-child{grid-column:1/-1}.runs td{text-align:left}.runs td::before{display:block;content:attr(data-label);font-size:.85rem;color:#476172}
            td,th{padding:.45rem;font-size:.92rem}}
            </style></head><body><header><h1>두께 측정 · Calibration</h1>
            <p>{{{source}}} · 단계 {{{study.StepNumber}}} · 기록 {{{study.Readings.Length}}}건 · 단위 {{{study.Unit}}}</p>
            <p><strong>실측 공차 판정 보류</strong> · {{{next}}}</p></header>
            """);
        if (plan is not null)
        {
            var byFile = study.Readings.ToDictionary(r => r.PlannedFile!, StringComparer.OrdinalIgnoreCase);
            html.Append($"<h2>기준 시편 시험 계획 · 기록 {byFile.Count} / {plan.Points.Sum(p => p.SourceFiles.Length)}건</h2>"
                + $"<p>시험 계획 확정 시각 (UTC) {Stamp(frozen)} · 적용 종료 {Stamp(plan.ExpiresAtUtc)}</p>"
                + $"<p>기준 시편 표준불확도 상한 {Exact(plan.MaxReferenceUncertainty)} {study.Unit} · 검사 공차 {Exact(plan.LowerLimit)} ~ {Exact(plan.UpperLimit)} {study.Unit}</p>"
                + "<p class=\"note\">파일명으로 계획과 연결 · 실제 취득 시각과 위치는 별도 확인 필요</p>");
            foreach (var point in plan.Points)
            {
                var hold = point.StandardUncertainty is null ? "기준 불확도 미기록"
                    : point.StandardUncertainty > plan.MaxReferenceUncertainty ? "기준 불확도 상한 초과" : null;
                var uncertainty = point.StandardUncertainty is { } u ? $"{Exact(u)} {study.Unit}" : "—";
                var samples = point.SourceFiles.Where(byFile.ContainsKey).Select(name => byFile[name]).ToArray();
                var complete = samples.Length == point.SourceFiles.Length;
                var outsideCertificate = samples.Any(r => Outside(r, certificate!));
                var values = samples.Select(r => r.Mean).ToArray();
                var spread = !complete ? "반복 측정 필요" : outsideCertificate ? "표준편차 계산 보류" : Spread(values);
                html.Append($"<h2>{WebUtility.HtmlEncode(point.Level)} · 위치 {WebUtility.HtmlEncode(point.Position)}</h2>"
                    + $"<p>기준 두께 {Exact(point.Thickness)} {study.Unit} · 허용 범위 {Exact(point.MinimumAccepted)} ~ {Exact(point.MaximumAccepted)} {study.Unit}"
                    + $" · 표준불확도 {uncertainty}</p><p>기록 {samples.Length} / {point.SourceFiles.Length}건 · {spread}</p>");
                if (hold is not null) html.Append($"<p><strong>대조 보류 · {hold}</strong></p>");
                if (point.CriticalMultiplier is { } multiplier)
                {
                    var reason = hold ?? (!complete ? "반복 측정 필요" : outsideCertificate ? "Calibration 범위 밖" : null);
                    html.Append(reason is null
                        ? Bias(values, point.Thickness, multiplier)
                        : $"<p>편향 계산 보류 · {reason}</p>");
                }
                html.Append("<table class=\"runs\"><thead><tr><th>회차</th><th>검사 시각 (UTC)</th><th>평균 두께</th>"
                    + "<th>허용 범위 내 여부</th><th>단계 판정</th><th>전체 판정</th></tr></thead><tbody>");
                for (var i = 0; i < point.SourceFiles.Length; i++)
                {
                    byFile.TryGetValue(point.SourceFiles[i], out var reading);
                    var comparison = reading is null ? "<strong>기록 없음</strong>"
                        : hold is not null ? "보류"
                        : Outside(reading, certificate!)
                            ? "<strong>Calibration 범위 밖</strong>"
                        : reading.Mean < point.MinimumAccepted || reading.Mean > point.MaximumAccepted
                            ? "<strong>범위 밖</strong>" : "범위 내";
                    html.Append($"<tr><th>{i + 1}회</th><td data-label=\"검사 시각 (UTC)\">{(reading is null ? "—" : Stamp(reading.Recorded))}</td>"
                        + $"<td data-label=\"평균 두께\">{(reading is null ? "—" : Exact(reading.Mean))}</td>"
                        + $"<td data-label=\"허용 범위 내 여부\">{comparison}</td>"
                        + $"<td data-label=\"단계 판정\">{(reading is null ? "—" : Verdict(reading.Step))}</td>"
                        + $"<td data-label=\"전체 판정\">{(reading is null ? "—" : Verdict(reading.Overall))}</td></tr>");
                }
                html.Append("</tbody></table>");
            }
            return html.Append(plan.Points.Any(p => p.CriticalMultiplier.HasValue)
                ? "<p class=\"note\">저장된 판정 유지 · 편향 구간은 반복 측정 산포만 반영 · 기준 시편 불확도 미포함 · 신뢰수준과 물리 정확도는 별도 확인 필요</p></body></html>"
                : "<p class=\"note\">저장된 판정 유지 · 편향·신뢰구간과 물리 정확도는 별도 검증 필요</p></body></html>").ToString();
        }

        html.Append("""
            <h2>저장된 검사 결과</h2><table class="runs"><thead><tr><th>검사 시각</th><th>위치</th><th>평균 두께</th><th>최소 ~ 최대</th>
            <th>하한 ~ 상한</th><th>단계 판정</th><th>전체 판정</th></tr></thead><tbody>
            """);
        foreach (var reading in study.Readings)
        {
            html.Append($"<tr><th>{Stamp(reading.Recorded)} UTC</th>"
                + $"<td data-label=\"위치\">{WebUtility.HtmlEncode(reading.Position ?? "—")}</td>"
                + $"<td data-label=\"평균 두께\">{F(reading.Mean)}</td>"
                + $"<td data-label=\"최소 ~ 최대\">{F(reading.Minimum)} ~ {F(reading.Maximum)}</td>"
                + $"<td data-label=\"하한 ~ 상한\">{F(reading.Lower)} ~ {F(reading.Upper)}</td>"
                + $"<td data-label=\"단계 판정\">{Verdict(reading.Step)}</td><td data-label=\"전체 판정\">{Verdict(reading.Overall)}</td></tr>");
        }
        html.Append("</tbody></table>");
        if (raw) return html.Append("<p class=\"note\">원본 높이값 유지 · 실제 치수 공차 미적용</p></body></html>").ToString();

        if (calibrated)
        {
            html.Append($"<h2>자료 적용 기간</h2><p>검토 시각 (UTC) {Stamp(study.ReviewedAtUtc)} · 과거 기록 검토 전용</p>"
                + "<table><thead><tr><th>자료</th><th>검사 당시</th><th>검토 시점</th></tr></thead><tbody>");
            if (study.Evidence.ExpiresAtUtc is { } recordedExpiry) Period("Calibration 기록", recordedExpiry, "만료 전");
            if (certificate is not null) Period("Calibration 성적서", certificate.ExpiresAtUtc);
            if (reference is not null) Period("기준 시편", reference.ExpiresAtUtc);
            if (budget is not null) Period("불확도 예산", budget.ExpiresAtUtc);
            if (missingExpiry && certificate is null) html.Append("<tr><th>Calibration 기록</th><td>만료일 미기록</td><td>—</td></tr>");
            html.Append("</tbody></table>");
        }

        html.Append("<h2>Calibration 기록</h2><table><tbody>");
        Row("기록 대조", calibrated ? "센서·좌표계·Calibration 기록 일치" : "Calibration 기록 없음");
        Row("기록된 만료일 (UTC)", study.Evidence.ExpiresAtUtc is { } expiry ? Stamp(expiry) : "—");
        if (certificate is { } cert)
        {
            Row("성적서 적용 기간 (UTC)", $"{Stamp(cert.ValidFromUtc)} ~ {Stamp(cert.ExpiresAtUtc)}");
            Row("X / Y 피치", $"{F(cert.PitchX)} / {F(cert.PitchY)} {study.Unit}");
            Row("Z 환산 계수", $"{F(cert.ScaleZ)} {study.Unit} / 원본 높이 단위");
            Row("축 방향 (X, Y, Z)", $"{Sign(cert.SignX)}, {Sign(cert.SignY)}, {Sign(cert.SignZ)}");
            Row("원점 (X, Y, Z)", $"{F(cert.OriginX)}, {F(cert.OriginY)}, {F(cert.OriginZ)} {study.Unit}");
            Row("두께 적용 범위", $"{F(cert.MinimumThickness)} ~ {F(cert.MaximumThickness)} {study.Unit}");
        }
        html.Append("</tbody></table>");
        if (reference is not null)
        {
            html.Append("<h2>기준 시편</h2><table><tbody>");
            Row("기준 두께", $"{F(reference.Thickness)} {study.Unit}");
            Row("표준불확도", $"{F(reference.StandardUncertainty)} {study.Unit}");
            Row("적용 기간 (UTC)", $"{Stamp(reference.ValidFromUtc)} ~ {Stamp(reference.ExpiresAtUtc)}");
            foreach (var group in study.Readings.GroupBy(r => r.Position))
            {
                var values = group.Select(r => r.Mean).ToArray();
                Row($"위치 {WebUtility.HtmlEncode(group.Key)}", $"{values.Length}건 · {Spread(values)}");
            }
            html.Append("</tbody></table>");
        }
        if (budget is { } b)
        {
            var u = b.StandardUncertainties;
            html.Append("<h2>제공된 불확도 예산</h2><table><tbody>");
            Row("적용 기간 (UTC)", $"{Stamp(b.ApprovedAtUtc)} ~ {Stamp(b.ExpiresAtUtc)}");
            Row("기준 시편 불확도 상한", $"{F(b.MaxReferenceUncertainty)} {study.Unit}");
            Row("피치 / Calibration", $"{F(u.Pitch)} / {F(u.Calibration)} {study.Unit}");
            Row("기준면 / 반복 측정", $"{F(u.Datum)} / {F(u.Repeatability)} {study.Unit}");
            Row("포함인자", F(b.CoverageFactor));
            Row("불확도 항목 간 상관관계", b.Covariances is null ? "독립" : $"상관 · 공분산 단위 {study.Unit}²");
            if (b.Covariances is { } c)
            {
                Row("피치와 Calibration / 기준면 / 반복 측정", $"{F(c.PitchCalibration)} / {F(c.PitchDatum)} / {F(c.PitchRepeatability)}");
                Row("Calibration과 기준면 / 반복 측정", $"{F(c.CalibrationDatum)} / {F(c.CalibrationRepeatability)}");
                Row("기준면과 반복 측정", F(c.DatumRepeatability));
            }
            if (b.Sensitivities is { } s)
            {
                Row("감도계수 · 피치 / Calibration", $"{Exact(s.Pitch)} / {Exact(s.Calibration)}");
                Row("감도계수 · 기준면 / 반복 측정", $"{Exact(s.Datum)} / {Exact(s.Repeatability)}");
            }
            html.Append("</tbody></table>");
            if (b.SchemaVersion == 2)
            {
                html.Append("<h2>평균 두께의 불확도</h2>"
                    + "<p class=\"note\">기준 시편의 표준불확도는 상한과 대조하며 합성 계산에 따로 더하지 않습니다.</p>");
                if (!AllowIntervals(study))
                    html.Append($"<p><strong>불확도 검토 보류 · {next}</strong></p>");
                else
                {
                    var interval = study.Readings[0].Interval!;
                    html.Append($"<p>합성 표준불확도 {F(interval.CombinedStandardUncertainty)} {study.Unit}"
                        + $" · 확장불확도 ±{F(interval.ExpandedUncertainty)} {study.Unit} · 포함인자 {Exact(b.CoverageFactor)}</p>"
                        + $"<p>하한 {Exact(b.LowerLimit)} · 상한 {Exact(b.UpperLimit)} {study.Unit}</p>"
                        + "<table class=\"runs\"><thead><tr><th>검사 시각</th><th>위치</th><th>평균 두께</th>"
                        + "<th>확장불확도 구간</th><th>공차 경계</th><th>저장된 단계 판정</th></tr></thead><tbody>");
                    foreach (var reading in study.Readings)
                    {
                        var bounds = reading.Interval!;
                        html.Append($"<tr><th>{Stamp(reading.Recorded)} UTC</th>"
                            + $"<td data-label=\"위치\">{WebUtility.HtmlEncode(reading.Position ?? "—")}</td>"
                            + $"<td data-label=\"평균 두께\">{F(reading.Mean)}</td>"
                            + $"<td data-label=\"확장불확도 구간\">{Exact(bounds.LowerBound)} ~ {Exact(bounds.UpperBound)}</td>"
                            + $"<td data-label=\"공차 경계\">{Boundary(bounds, b)}</td>"
                            + $"<td data-label=\"저장된 단계 판정\">{Verdict(reading.Step)}</td></tr>");
                    }
                    html.Append("</tbody></table>");
                }
            }
        }

        html.Append("<p class=\"note\">파일 내용만 대조함. 성적서 진위와 측정 정확도는 별도 확인 필요.</p>");
        html.Append(budget?.SchemaVersion == 2
            ? "<p class=\"note\">평균 두께의 경계 검토용 · 단위 환산·판정 변경 없음</p>"
            : "<p class=\"note\">단위 환산·불확도 전파·판정 변경 없음</p>");
        return html.Append("</body></html>").ToString();

        static string Boundary(UncertaintyPropagationResult interval, Budget b)
        {
            if (interval.UpperBound < b.LowerLimit) return "구간 전체가 하한 미만";
            if (interval.LowerBound > b.UpperLimit) return "구간 전체가 상한 초과";
            if (interval.LowerBound <= b.LowerLimit) return interval.UpperBound >= b.UpperLimit ? "하한·상한 포함" : "하한 포함";
            return interval.UpperBound >= b.UpperLimit ? "상한 포함" : "두 한계 사이";
        }

        void Row(string label, string value) => html.Append($"<tr><th>{label}</th><td>{value}</td></tr>");
        void Period(string label, DateTimeOffset until, string atInspection = "적용 기간 내") =>
            html.Append($"<tr><th>{label}</th><td>{atInspection}</td><td>{(study.ReviewedAtUtc < until ? atInspection : "<strong>만료</strong>")}</td></tr>");
        string Bias(double[] values, double referenceValue, double multiplier)
        {
            var result = CalculateBias(values, referenceValue, multiplier);
            if (result is null)
                return "<p><strong>편향 계산 불가 · 측정값과 배수 확인 필요</strong></p>";
            return $"<p>평균 편향 {F(result.MeanBias)} {study.Unit} · 최대 절대오차 {F(result.MaximumAbsoluteError)} {study.Unit}"
                + $" · 표준오차 {F(result.StandardError)} {study.Unit}</p>"
                + $"<p>평균 편향 구간 {F(result.LowerBound)} ~ {F(result.UpperBound)} {study.Unit} · 표준오차 배수 {Exact(multiplier)}</p>";
        }

        string Spread(double[] values)
        {
            if (values.Length < 2) return "반복 측정 필요";
            return Deviation(values) is { } deviation
                ? $"표본 표준편차 {F(deviation)} {study.Unit}" : "표준편차 계산 불가";
        }

        static string Sign(int value) => value > 0 ? "+" : "−";
        static string Stamp(DateTimeOffset value) => FormattableString.Invariant(
            $"<time><span>{value.UtcDateTime:yyyy-MM-dd}</span> {value.UtcDateTime:HH:mm:ss.FFFFFFF}</time>");
        static string Verdict(ResultStatus status) => status == ResultStatus.Pass ? "OK" : "<strong>NG</strong>";
        static string Exact(double value) => value.ToString("R", CultureInfo.InvariantCulture);
        static string F(double value)
        {
            var exact = Exact(value);
            var text = value.ToString("G7", CultureInfo.InvariantCulture);
            return exact == text ? text : $"<span title=\"{exact}\">{text}</span>";
        }
    }
}
