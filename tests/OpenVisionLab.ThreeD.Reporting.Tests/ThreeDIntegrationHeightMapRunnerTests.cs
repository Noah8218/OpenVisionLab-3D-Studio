using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenVisionLab.Integration.Contracts;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.Integration;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using OpenVisionLab.ThreeD.Tools;
using Xunit;

namespace OpenVisionLab.ThreeD.Reporting.Tests;

public sealed class ThreeDIntegrationHeightMapRunnerTests
{
    private const int RegisteredSize = 9;
    private const double BoundaryPeakMm = 8;
    private const double BoundaryInvalidRatio = 1.0 / 49;
    private static readonly C3DRegisteredHeightRecipe RegisteredRecipe = new(
        "frame-registered-height", 1, 1, BoundaryPeakMm, BoundaryInvalidRatio);

    [Fact]
    public void RunAcceptedHeightMapHandoff_MaterializesC3dAndPreservesPassAndNg()
    {
        using var fixture = new HeightMapExchangeFixture();

        var passHandoff = fixture.CreateHandoff(
            "pass",
            [
                1.00, 1.05, 1.02,
                1.04, 1.01, 1.03,
                1.02, 1.06, 1.01
            ]);
        fixture.Accept(passHandoff);
        var pass = ThreeDIntegrationHeightMapRunner.RunAcceptedHandoff(
            fixture.Root,
            passHandoff.TransactionId,
            HeightMapExchangeFixture.Consumer,
            new ThreeDHeightMapInspectionRequest(0.50),
            TestContext.Current.CancellationToken);

        var ngHandoff = fixture.CreateHandoff(
            "ng",
            [
                1.00, 1.00, 1.00,
                3.00, 3.00, 3.00,
                1.00, 1.00, 1.00
            ]);
        fixture.Accept(ngHandoff);
        var ng = ThreeDIntegrationHeightMapRunner.RunAcceptedHandoff(
            fixture.Root,
            ngHandoff.TransactionId,
            HeightMapExchangeFixture.Consumer,
            new ThreeDHeightMapInspectionRequest(0.50),
            TestContext.Current.CancellationToken);

        Assert.Equal(IntegrationInspectionOutcome.Pass, pass.Outcome);
        Assert.Equal(IntegrationInspectionOutcome.Ng, ng.Outcome);
        Assert.NotNull(pass.RunRecord);
        Assert.NotNull(ng.RunRecord);
        Assert.Equal(IntegrationInspectionInputKind.HeightMap, pass.Correlation.InputKind);
        Assert.Equal(IntegrationInspectionModality.ThreeD, pass.Correlation.Modality);
        Assert.True(File.Exists(
            Path.Combine(
                fixture.TransactionDirectory(passHandoff),
                IntegrationTransactionLayout.ArtifactsDirectoryName,
                "3d-run-record.json")));
        var passResult = ThreeDIntegrationV2Exchange.ReadResult(
            fixture.Root,
            passHandoff.TransactionId);
        var imagePreview = Assert.Single(
            passResult.Evidence,
            evidence => string.Equals(
                evidence.Role,
                IntegrationArtifactRoles.ResultEvidence,
                StringComparison.Ordinal));
        var imagePreviewPath = Path.Combine(
            fixture.TransactionDirectory(passHandoff),
            imagePreview.RelativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(imagePreviewPath));
        Assert.Equal(
            [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A],
            File.ReadAllBytes(imagePreviewPath)[..8]);
        Assert.Equal(
            fixture.SourceWidth,
            System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(
                File.ReadAllBytes(imagePreviewPath).AsSpan(16, 4)));
        Assert.Equal(
            fixture.SourceHeight,
            System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(
                File.ReadAllBytes(imagePreviewPath).AsSpan(20, 4)));
        Assert.Equal(
            IntegrationInspectionOutcome.Ng,
            ThreeDIntegrationV2Exchange.ReadResult(
                fixture.Root,
                ngHandoff.TransactionId).Outcome);
    }

    [Fact]
    public void RunAcceptedHeightMapHandoffFromRecipe_UsesCopiedRecipePolicy()
    {
        using var fixture = new HeightMapExchangeFixture();

        var handoff = fixture.CreateHandoff(
            "recipe-pass",
            [
                1.00, 1.05, 1.02,
                1.04, 1.01, 1.03,
                1.02, 1.06, 1.01
            ],
            writeValidRecipe: true);
        fixture.Accept(handoff);

        var result = ThreeDIntegrationHeightMapRunner.RunAcceptedHandoffFromRecipe(
            fixture.Root,
            handoff.TransactionId,
            HeightMapExchangeFixture.Consumer,
            TestContext.Current.CancellationToken);

        Assert.Equal(IntegrationInspectionOutcome.Pass, result.Outcome);
        Assert.Contains(
            result.Metrics,
            metric => string.Equals(
                metric.Name,
                "metric.0.MaximumPeakToValley",
                StringComparison.Ordinal));
    }

    [Fact]
    public void RunAcceptedHeightMapHandoffFromRecipe_RejectsContextMismatch()
    {
        using var fixture = new HeightMapExchangeFixture();

        var handoff = fixture.CreateHandoff(
            "recipe-mismatch",
            [
                1.00, 1.05, 1.02,
                1.04, 1.01, 1.03,
                1.02, 1.06, 1.01
            ],
            writeValidRecipe: true,
            recipeFrameId: "different-frame");
        fixture.Accept(handoff);

        var exception = Assert.Throws<IntegrationContractException>(() =>
            ThreeDIntegrationHeightMapRunner.RunAcceptedHandoffFromRecipe(
                fixture.Root,
                handoff.TransactionId,
                HeightMapExchangeFixture.Consumer,
                TestContext.Current.CancellationToken));

        Assert.Equal(IntegrationErrorCode.CorrelationMismatch, exception.ErrorCode);
    }

    [Fact]
    public void RunAcceptedHeightMapHandoff_CancellationBeforeStartDoesNotPublishResult()
    {
        using var fixture = new HeightMapExchangeFixture();

        var handoff = fixture.CreateHandoff(
            "cancel-before-start",
            [
                1.00, 1.05, 1.02,
                1.04, 1.01, 1.03,
                1.02, 1.06, 1.01
            ]);
        fixture.Accept(handoff);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            RunCancelledHeightMapHandoff(
                fixture.Root,
                handoff.TransactionId,
                HeightMapExchangeFixture.Consumer,
                new ThreeDHeightMapInspectionRequest(0.50),
                cancellation.Token));
        Assert.False(File.Exists(
            Path.Combine(
                fixture.TransactionDirectory(handoff),
                IntegrationTransactionLayout.ResultFileName)));
    }

    [Fact]
    public void RegisteredHeightMeasure_Accepts65536CellsAndRejects65537()
    {
        var supported = C3DHeightFieldSnapshot.CreateForVerification("supported", 256, 256,
            Enumerable.Repeat(3.0, 65536).ToArray(), "mm", RegisteredRecipe.FrameId);
        var oversized = C3DHeightFieldSnapshot.CreateForVerification("oversized", 65537, 1,
            Enumerable.Repeat(3.0, 65537).ToArray(), "mm", RegisteredRecipe.FrameId);
        var token = TestContext.Current.CancellationToken;

        Assert.Equal(new RegisteredHeightMeasurement(null, 0, 0, "NoTopSurface"), RegisteredRecipe.Measure(supported, token));
        Assert.Throws<InvalidDataException>(() => RegisteredRecipe.Measure(oversized, token));
    }

    [Theory]
    [InlineData("µm", "frame-registered-height")]
    [InlineData("mm", "frame-other")]
    public void RegisteredHeightMeasure_RejectsUnitOrFrameMismatch(string unit, string frameId)
    {
        var snapshot = C3DHeightFieldSnapshot.CreateForVerification("mismatch", RegisteredSize, RegisteredSize,
            RegisteredSurface(), unit, frameId);

        Assert.Throws<InvalidDataException>(() => RegisteredRecipe.Measure(snapshot, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void RegisteredHeightMeasure_OnlyHeightAboveThreeExpandsTheTopSurfaceToTheFrameEdge()
    {
        var values = RegisteredSurface();
        var edge = 4 * RegisteredSize;
        values[edge] = 3;
        var allowed = MeasureRegisteredSurface(values, RegisteredRecipe);

        values[edge] = MathF.BitIncrement(3f);
        var touchesFrame = MeasureRegisteredSurface(values, RegisteredRecipe);

        Assert.Equal(new RegisteredHeightMeasurement(BoundaryPeakMm, 49, 1, "Measured"), allowed);
        Assert.Equal(new RegisteredHeightMeasurement(null, 56, 1, "SurfaceTouchesFrameBoundary"), touchesFrame);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void RegisteredHeightMeasure_UsesOnlyInteriorForFitAndCountsAllMissingCellsInsideBounds(double missing)
    {
        var values = RegisteredSurface();
        values[0] = missing;
        values[2 * RegisteredSize + 2] = missing;
        values[2 * RegisteredSize + 4] = 50;
        values[4 * RegisteredSize + 2] = 50;
        values[4 * RegisteredSize + 6] = 50;
        values[6 * RegisteredSize + 4] = 50;
        var snapshot = CreateRegisteredSnapshot(values);
        var token = TestContext.Current.CancellationToken;
        Assert.True(double.IsNaN(snapshot.Values.Span[2 * RegisteredSize + 2]));

        var allowed = RegisteredRecipe.Measure(snapshot, token);
        var lowerLimit = RegisteredRecipe with { MaxInvalidRatio = Math.BitDecrement(BoundaryInvalidRatio) };
        var refused = lowerLimit.Measure(snapshot, token);

        Assert.Equal(new RegisteredHeightMeasurement(BoundaryPeakMm, 49, 1, "Measured"), allowed);
        Assert.Equal(BoundaryInvalidRatio, allowed.InvalidRatio);
        Assert.Equal(new RegisteredHeightMeasurement(null, 49, 1, "RoiInvalidRatioExceeded"), refused);
    }

    [Fact]
    public void RegisteredHeightMeasure_DoesNotReportAPlaneWhenLargeDerivedOriginCoalescesCoordinates()
    {
        using var fixture = new HeightMapExchangeFixture();
        var raw = CreateRegisteredSnapshot(RegisteredSurface());
        var path = Path.Combine(fixture.Root, "derived-height-source.c3d");
        raw.SaveC3D(path);
        const int origin = 1 << 29;
        var derived = C3DHeightFieldSnapshot.LoadDerivedVerified(path, "derived", raw.Unit, raw.FrameId,
            raw.ByteLength, raw.ContentSha256, raw.RootSourceSha256, raw.Width, raw.Height, origin, origin, "derived-test");

        Assert.Equal(new RegisteredHeightMeasurement(null, 49, 1, "NoMeasuredPlane"),
            RegisteredRecipe.Measure(derived, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(IntegrationInspectionOutcome.Pass, IntegrationInspectionDisposition.Pass, ResultStatus.Pass)]
    [InlineData(IntegrationInspectionOutcome.Ng, IntegrationInspectionDisposition.Fail, ResultStatus.Fail)]
    [InlineData(IntegrationInspectionOutcome.NotMeasured, IntegrationInspectionDisposition.Indeterminate, ResultStatus.Warning)]
    public void RunAcceptedRegisteredHeightHandoff_PersistsExactMeasurementAndDisposition(
        IntegrationInspectionOutcome outcome, IntegrationInspectionDisposition disposition, ResultStatus runStatus)
    {
        using var fixture = new HeightMapExchangeFixture(RegisteredSize, RegisteredSize);
        var recipe = RegisteredRecipe with
        {
            MaxResidualMm = outcome == IntegrationInspectionOutcome.Ng ? Math.BitDecrement(BoundaryPeakMm) : BoundaryPeakMm,
            MaxInvalidRatio = outcome == IntegrationInspectionOutcome.NotMeasured ? Math.BitDecrement(BoundaryInvalidRatio) : BoundaryInvalidRatio
        };
        var handoff = fixture.CreateHandoff($"registered-{outcome}", RegisteredSurface(), registeredRecipe: recipe);
        fixture.Accept(handoff);
        var published = ThreeDIntegrationHeightMapRunner.RunAcceptedHandoffFromRecipe(
            fixture.Root, handoff.TransactionId, HeightMapExchangeFixture.Consumer, TestContext.Current.CancellationToken);
        var persisted = ThreeDIntegrationV2Exchange.ReadResult(fixture.Root, handoff.TransactionId);

        Assert.Equal(outcome, published.Outcome);
        Assert.Equal(outcome, persisted.Outcome);
        Assert.Equal(IntegrationRunCorrelation.FromContext(handoff.Context), persisted.Correlation);
        Assert.Contains(new IntegrationMetric("metric.0.invalidRatio", BoundaryInvalidRatio, "ratio"), persisted.Metrics);
        var notMeasured = outcome == IntegrationInspectionOutcome.NotMeasured;
        if (notMeasured)
        {
            Assert.DoesNotContain(persisted.Metrics, metric => metric.Name.Contains("peakResidualMm", StringComparison.Ordinal));
        }
        else
        {
            Assert.Contains(new IntegrationMetric("metric.1.peakResidualMm", BoundaryPeakMm, "mm"), persisted.Metrics);
        }

        Assert.NotNull(persisted.RunRecord);
        var transactionDirectory = fixture.TransactionDirectory(handoff);
        var recordPath = Path.Combine(transactionDirectory, persisted.RunRecord.RelativePath);
        var runRecord = InspectionRunRecordJson.Read(recordPath);
        Assert.Equal(runStatus, runRecord.Status);
        Assert.Equal(handoff.Context.InputSha256, runRecord.Source.Sha256);
        Assert.Equal(handoff.Context.RecipeSha256, runRecord.Recipe.Sha256);
        Assert.Equal(notMeasured ? 1 : 2, runRecord.Metrics.Count);
        using var projected = ThreeDIntegrationRunRecordPublication.Create(
            recordPath, Path.Combine(fixture.Root, "disposition-projection"), handoff.Context);
        Assert.Equal(disposition, projected.Disposition);

        var evidence = Assert.Single(persisted.Evidence);
        Assert.Equal("calibrated-height-measurement", evidence.Role);
        Assert.Equal("artifacts/calibrated-height-measurement.json", evidence.RelativePath);
        var evidenceBytes = File.ReadAllBytes(Path.Combine(transactionDirectory, evidence.RelativePath));
        Assert.Equal(evidence.ByteLength, evidenceBytes.LongLength);
        Assert.Equal(evidence.Sha256, Convert.ToHexString(SHA256.HashData(evidenceBytes)));
        using var evidenceJson = JsonDocument.Parse(evidenceBytes);
        var data = evidenceJson.RootElement;
        Assert.Equal(C3DRegisteredHeightRecipe.Method, data.GetProperty("method").GetString());
        Assert.Equal(handoff.TransactionId, data.GetProperty("transactionId").GetGuid());
        Assert.Equal(handoff.Context.CameraId, data.GetProperty("cameraId").GetString());
        Assert.Equal(handoff.Context.AcquisitionId, data.GetProperty("acquisitionId").GetString());
        Assert.Equal(handoff.Context.InputSha256, data.GetProperty("inputSha256").GetString());
        Assert.Equal(handoff.Context.RecipeSha256, data.GetProperty("recipeSha256").GetString());
        Assert.Equal("mm", data.GetProperty("unit").GetString());
        Assert.Equal(recipe.PitchXmm, data.GetProperty("pitchXmm").GetDouble());
        Assert.Equal(recipe.PitchYmm, data.GetProperty("pitchYmm").GetDouble());
        Assert.Equal(recipe.MaxResidualMm, data.GetProperty("maxResidualMm").GetDouble());
        Assert.Equal(recipe.MaxInvalidRatio, data.GetProperty("maxInvalidRatio").GetDouble());
        Assert.Equal(BoundaryInvalidRatio, data.GetProperty("invalidRatio").GetDouble());
        Assert.Equal(49, data.GetProperty("roiCount").GetInt32());
        Assert.Equal(1, data.GetProperty("invalidCount").GetInt32());
        Assert.Equal(notMeasured ? "RoiInvalidRatioExceeded" : "Measured", data.GetProperty("reason").GetString());
        Assert.Equal(notMeasured ? (double?)null : BoundaryPeakMm,
            data.GetProperty("peakResidualMm").ValueKind == JsonValueKind.Null ? (double?)null : data.GetProperty("peakResidualMm").GetDouble());
    }

    private static double[] RegisteredSurface()
    {
        var values = Enumerable.Repeat(1.0, RegisteredSize * RegisteredSize).ToArray();
        for (var row = 1; row <= 7; row++)
        for (var column = 1; column <= 7; column++)
        {
            values[row * RegisteredSize + column] = 10;
        }
        // The interior 3x3 has a horizontal least-squares plane at 11 mm and an 8 mm peak residual.
        values[4 * RegisteredSize + 4] = 19;
        values[2 * RegisteredSize + 2] = double.NaN;
        return values;
    }

    private static C3DHeightFieldSnapshot CreateRegisteredSnapshot(double[] values) =>
        C3DHeightFieldSnapshot.CreateForVerification("registered", RegisteredSize, RegisteredSize, values, "mm", RegisteredRecipe.FrameId);

    private static RegisteredHeightMeasurement MeasureRegisteredSurface(double[] values, C3DRegisteredHeightRecipe recipe) =>
        recipe.Measure(CreateRegisteredSnapshot(values), TestContext.Current.CancellationToken);

    private static void RunCancelledHeightMapHandoff(
        string exchangeRoot,
        Guid transactionId,
        IntegrationApplicationIdentity consumerBuild,
        ThreeDHeightMapInspectionRequest request,
        CancellationToken cancellationToken) =>
        ThreeDIntegrationHeightMapRunner.RunAcceptedHandoff(
            exchangeRoot,
            transactionId,
            consumerBuild,
            request,
            cancellationToken);

    private sealed class HeightMapExchangeFixture : IDisposable
    {
        public static IntegrationApplicationIdentity Consumer { get; } = new(
            IntegrationApplicationIds.ThreeDStudio,
            "0.2.0-alpha.1",
            new string('3', 40),
            IntegrationSourceState.Clean);

        public HeightMapExchangeFixture(int sourceWidth = 3, int sourceHeight = 3)
        {
            Root = ReportingTestRoot.Create("integration-heightmap-runner");
            SourceWidth = sourceWidth;
            SourceHeight = sourceHeight;
        }

        public string Root { get; }

        public int SourceWidth { get; }

        public int SourceHeight { get; }

        public IntegrationHandoffV2 CreateHandoff(
            string caseName,
            IReadOnlyList<double> values,
            bool writeValidRecipe = false,
            string? recipeFrameId = null,
            C3DRegisteredHeightRecipe? registeredRecipe = null)
        {
            var transactionId = Guid.NewGuid();
            string transactionDirectory = Path.Combine(
                Root,
                IntegrationTransactionLayout.TransactionsDirectoryName,
                transactionId.ToString("D"));
            string artifactsDirectory = Path.Combine(
                transactionDirectory,
                IntegrationTransactionLayout.ArtifactsDirectoryName);
            Directory.CreateDirectory(artifactsDirectory);

            string sourcePath = Path.Combine(
                artifactsDirectory,
                "inspection-source.c3d");
            string frameId = registeredRecipe?.FrameId ?? $"frame-{caseName}";
            C3DHeightFieldSnapshot.CreateForVerification(
                    $"source-{caseName}",
                    SourceWidth,
                    SourceHeight,
                    values,
                    "mm",
                    frameId)
                .SaveC3D(sourcePath);
            string recipePath = Path.Combine(
                artifactsDirectory,
                "inspection-recipe.json");
            string recipeJson = registeredRecipe is not null
                ? JsonSerializer.Serialize(new
                {
                    recipeType = C3DRegisteredHeightRecipe.RecipeType,
                    source = new { unit = "mm" },
                    step = new { unit = "mm", frameId },
                    registeredHeight = new
                    {
                        method = C3DRegisteredHeightRecipe.Method,
                        pitchXmm = registeredRecipe.PitchXmm,
                        pitchYmm = registeredRecipe.PitchYmm,
                        maxResidualMm = registeredRecipe.MaxResidualMm,
                        maxInvalidRatio = registeredRecipe.MaxInvalidRatio
                    }
                })
                : writeValidRecipe
                ? $$"""
                  {
                    "recipeType": "c3d-warpage",
                    "version": "1.0",
                    "source": {
                      "entityId": "source.{{caseName}}",
                      "name": "Verification source",
                      "path": "source.c3d",
                      "unit": "mm"
                    },
                    "step": {
                      "id": "step.{{caseName}}",
                      "sourceEntityId": "source.{{caseName}}",
                      "referenceId": "reference.{{caseName}}",
                      "referenceMode": "BestFitInspectionRoi",
                      "roi": {
                        "row": 0,
                        "column": 0,
                        "rowCount": 3,
                        "columnCount": 3
                      },
                      "acceptance": {
                        "maximumPeakToValley": 0.5,
                        "maximumRms": null
                      },
                      "unit": "mm",
                      "frameId": "{{recipeFrameId ?? frameId}}",
                      "minimumValidSamples": 3,
                      "enabled": true
                    }
                  }
                  """
                : "{\"tool\":\"warpage\",\"maximumPeakToValley\":0.5}";
            File.WriteAllText(recipePath, recipeJson, new UTF8Encoding(false));
            string projectPath = Path.Combine(
                artifactsDirectory,
                "machine-project.ovmachine");
            File.WriteAllText(
                projectPath,
                "{\"schema\":\"machine-project/1.0\"}",
                new UTF8Encoding(false));

            var source = Artifact(
                IntegrationArtifactRoles.InspectionSource,
                $"source-{caseName}",
                sourcePath,
                "artifacts/inspection-source.c3d");
            var recipe = Artifact(
                IntegrationArtifactRoles.InspectionRecipe,
                $"recipe-{caseName}",
                recipePath,
                "artifacts/inspection-recipe.json");
            var project = Artifact(
                IntegrationArtifactRoles.MachineProject,
                $"project-{caseName}",
                projectPath,
                "artifacts/machine-project.ovmachine");
            var handoff = new IntegrationHandoffV2(
                IntegrationContractSchema.V2,
                IntegrationMessageKind.Handoff,
                Guid.NewGuid(),
                transactionId,
                DateTimeOffset.UtcNow,
                new IntegrationApplicationIdentity(
                    IntegrationApplicationIds.MachineStudio,
                    "1.4.0",
                    new string('4', 40),
                    IntegrationSourceState.Clean),
                new IntegrationInspectionContextV2(
                    "machine-project",
                    "machine-project/1.0",
                    "sequence-001",
                    "inspect-heightmap",
                    "camera-virtual",
                    $"acquisition-{caseName}",
                    frameId,
                    "mm",
                    IntegrationInspectionModality.ThreeD,
                    IntegrationInspectionInputKind.HeightMap,
                    source.Sha256,
                    recipe.Sha256,
                    Consumer,
                    [project, source, recipe]));
            File.WriteAllBytes(
                Path.Combine(
                    transactionDirectory,
                    IntegrationTransactionLayout.HandoffFileName),
                IntegrationContractJson.SerializeCanonical(handoff));
            return handoff;
        }

        public void Accept(IntegrationHandoffV2 handoff) =>
            ThreeDIntegrationV2Exchange.PublishAcknowledgement(
                Root,
                handoff,
                Consumer);

        public string TransactionDirectory(IntegrationHandoffV2 handoff) =>
            Path.Combine(
                Root,
                IntegrationTransactionLayout.TransactionsDirectoryName,
                handoff.TransactionId.ToString("D"));

        public void Dispose()
        {
            ReportingTestRoot.DeleteBestEffort(Root);
        }

        private static IntegrationArtifactReference Artifact(
            string role,
            string id,
            string path,
            string relativePath)
        {
            using var stream = File.OpenRead(path);
            return new(
                role,
                id,
                relativePath,
                stream.Length,
                Convert.ToHexString(SHA256.HashData(stream)));
        }
    }
}
