using System.Text.Json;
using OpenVisionLab.Integration.Contracts;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using OpenVisionLab.ThreeD.Tools;

namespace OpenVisionLab.ThreeD.Reporting.Integration;

internal sealed class ThreeDRegisteredHeightInspection : IDisposable
{
    internal const string EvidenceRole = "calibrated-height-measurement";

    private ThreeDRegisteredHeightInspection(string record, ThreeDIntegrationEvidenceArtifact evidence, bool notMeasured)
        => (RecordPath, Evidence, NotMeasured) = (record, evidence, notMeasured);

    internal string RecordPath { get; }
    internal ThreeDIntegrationEvidenceArtifact Evidence { get; }
    internal bool NotMeasured { get; }

    internal static ThreeDRegisteredHeightInspection Prepare(string transactionDirectory, IntegrationHandoffV2 handoff,
        IntegrationArtifactReference recipeArtifact, IntegrationArtifactReference input, string inputPath,
        C3DRegisteredHeightRecipe recipe, CancellationToken token)
    {
        var context = handoff.Context;
        if (context.Unit != "mm" || context.FrameId != recipe.FrameId)
            throw new IntegrationContractException(IntegrationErrorCode.CorrelationMismatch, "Registered recipe unit and frame do not match the Handoff.");
        var source = C3DHeightFieldSnapshot.LoadIdentified(inputPath, input.ArtifactId, context.Unit, context.FrameId);
        if (source.ByteLength != input.ByteLength || source.ContentSha256 != context.InputSha256)
            throw new IntegrationContractException(IntegrationErrorCode.ArtifactHashMismatch, "Registered height source changed after admission.");
        token.ThrowIfCancellationRequested();
        var measured = recipe.Measure(source, token);
        var status = measured.PeakResidualMm is not { } peak ? ResultStatus.Warning
            : peak > recipe.MaxResidualMm ? ResultStatus.Fail : ResultStatus.Pass;
        var metrics = new List<InspectionRunMetric> { new("invalidRatio", MetricKind.Number, measured.InvalidRatio, "ratio", status) };
        if (measured.PeakResidualMm is { } residual)
            metrics.Add(new("peakResidualMm", MetricKind.Deviation, residual, "mm", status));
        string runId = $"registered-height/{handoff.TransactionId:D}";
        var record = new InspectionRunRecord(InspectionRunRecord.CurrentSchemaVersion, runId, DateTimeOffset.UtcNow,
            new(C3DRegisteredHeightRecipe.RecipeType, "1.0", recipeArtifact.RelativePath, recipeArtifact.Sha256),
            new(input.ArtifactId, input.RelativePath, input.Sha256, input.ByteLength, context.Unit) { FrameId = context.FrameId },
            C3DRegisteredHeightRecipe.Method, status, measured.Reason, 0, metrics, [],
            "integration-adapter", new("Registered height inspection", null, null, runId, null, null))
        {
            Step = new(context.StepId, input.ArtifactId, [], [])
        };
        var recordPath = Path.Combine(transactionDirectory, $".registered-height-record-{Guid.NewGuid():N}.json");
        var evidencePath = Path.Combine(transactionDirectory, $".registered-height-evidence-{Guid.NewGuid():N}.json");
        var evidence = new ThreeDIntegrationEvidenceArtifact(EvidenceRole, EvidenceRole, evidencePath,
            "artifacts/calibrated-height-measurement.json");
        try
        {
            InspectionRunRecordJson.Write(recordPath, record);
            File.WriteAllBytes(evidencePath, JsonSerializer.SerializeToUtf8Bytes(new
            {
                method = C3DRegisteredHeightRecipe.Method,
                transactionId = handoff.TransactionId, cameraId = context.CameraId, acquisitionId = context.AcquisitionId,
                inputSha256 = context.InputSha256, recipeSha256 = context.RecipeSha256, unit = context.Unit,
                pitchXmm = recipe.PitchXmm, pitchYmm = recipe.PitchYmm,
                maxResidualMm = recipe.MaxResidualMm, maxInvalidRatio = recipe.MaxInvalidRatio,
                peakResidualMm = measured.PeakResidualMm, invalidRatio = measured.InvalidRatio,
                roiCount = measured.RoiCount, invalidCount = measured.InvalidCount, reason = measured.Reason
            }));
            return new(recordPath, evidence, status == ResultStatus.Warning);
        }
        catch
        {
            Delete(recordPath);
            Delete(evidencePath);
            throw;
        }
    }

    public void Dispose()
    {
        Delete(RecordPath);
        Delete(Evidence.SourcePath);
    }

    private static void Delete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

