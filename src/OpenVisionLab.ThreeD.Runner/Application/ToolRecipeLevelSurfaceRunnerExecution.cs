using System.Text.Json;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Tools;

internal static class ToolRecipeLevelSurfaceRunnerExecution
{
    public static int Run(string recipePath, string stepId, string outputC3DPath, string reportPath)
    {
        try
        {
            var fullRecipePath = Path.GetFullPath(recipePath);
            var fullReportPath = Path.GetFullPath(reportPath);
            var document = ToolRecipeDocumentStore.Load(fullRecipePath);
            var evaluation = ToolRecipeLevelSurfaceExecution.Execute(
                document, stepId, Path.GetDirectoryName(fullRecipePath));
            if (evaluation.Result.Status != ResultStatus.Pass
                || evaluation.Output is null
                || evaluation.Transform is null
                || evaluation.LevelFrame is null
                || evaluation.FrameChain is null)
            {
                throw new InvalidDataException($"Runner Level Surface failed: {evaluation.Result.Message}");
            }
            SaveC3DAtomically(evaluation.Output, outputC3DPath);
            var report = new
            {
                schemaVersion = "1.0",
                recipe = new { path = fullRecipePath, document.SchemaVersion, document.Name },
                step = new { id = stepId, toolId = "level-surface", status = evaluation.Result.Status.ToString() },
                output = new
                {
                    id = evaluation.Output.EntityId,
                    path = Path.GetFullPath(outputC3DPath),
                    evaluation.Output.ByteLength,
                    evaluation.Output.ContentSha256,
                    evaluation.Output.RootSourceSha256,
                    evaluation.Output.Width,
                    evaluation.Output.Height,
                    evaluation.Output.ValidCount,
                    evaluation.Output.MissingCount,
                    evaluation.Output.Minimum,
                    evaluation.Output.Maximum,
                    evaluation.Output.Mean,
                    evaluation.Output.Provenance
                },
                transform = new
                {
                    contractVersion = C3DLevelingTransform.ContractVersion,
                    id = evaluation.Transform.OutputEntityId,
                    evaluation.Transform.ContentSha256,
                    evaluation.Transform.RootSourceEntityId,
                    evaluation.Transform.RootSourceSha256,
                    evaluation.Transform.SourceUnit,
                    evaluation.Transform.SourceFrameId,
                    evaluation.Transform.ReferenceSampleCount,
                    evaluation.Transform.ReferenceResidualRms,
                    evaluation.Transform.ReferenceResidualPeakToValley,
                    evaluation.Transform.FittedSlopeX,
                    evaluation.Transform.FittedSlopeZ,
                    evaluation.Transform.FittedIntercept,
                    evaluation.Transform.TargetHeight,
                    matrix = evaluation.Transform.Matrix.Values,
                    referenceRegions = evaluation.Transform.ReferenceRegions
                },
                levelFrame = new
                {
                    contractVersion = C3DLevelFrameArtifact.ContractVersion,
                    id = evaluation.LevelFrame.OutputEntityId,
                    frameId = evaluation.LevelFrame.LevelFrameId,
                    evaluation.LevelFrame.ContentSha256,
                    evaluation.LevelFrame.RootSourceEntityId,
                    evaluation.LevelFrame.RootSourceSha256,
                    evaluation.LevelFrame.SourceUnit,
                    evaluation.LevelFrame.SourceFrameId,
                    evaluation.LevelFrame.LevelingTransformEntityId,
                    evaluation.LevelFrame.LevelingTransformContentSha256,
                    evaluation.LevelFrame.FittedSlopeX,
                    evaluation.LevelFrame.FittedSlopeZ,
                    evaluation.LevelFrame.FittedIntercept,
                    evaluation.LevelFrame.TargetHeight,
                    evaluation.LevelFrame.ReferenceSampleCount,
                    evaluation.LevelFrame.ReferenceResidualRms,
                    evaluation.LevelFrame.ReferenceResidualPeakToValley,
                    origin = new
                    {
                        evaluation.LevelFrame.Origin.X,
                        evaluation.LevelFrame.Origin.Y,
                        evaluation.LevelFrame.Origin.Z
                    },
                    uAxis = new
                    {
                        evaluation.LevelFrame.UAxis.X,
                        evaluation.LevelFrame.UAxis.Y,
                        evaluation.LevelFrame.UAxis.Z
                    },
                    vAxis = new
                    {
                        evaluation.LevelFrame.VAxis.X,
                        evaluation.LevelFrame.VAxis.Y,
                        evaluation.LevelFrame.VAxis.Z
                    },
                    hAxis = new
                    {
                        evaluation.LevelFrame.HAxis.X,
                        evaluation.LevelFrame.HAxis.Y,
                        evaluation.LevelFrame.HAxis.Z
                    },
                    matrix = evaluation.LevelFrame.SourceToFrame.Values,
                    referenceRegions = evaluation.LevelFrame.ReferenceRegions,
                    framePolicy = C3DLevelFrameArtifact.FramePolicy,
                    axisConvention = C3DLevelFrameArtifact.AxisConvention,
                    originPolicy = C3DLevelFrameArtifact.OriginPolicy
                },
                qualityEvidence = evaluation.QualityEvidence,
                frameChain = evaluation.FrameChain,
                result = evaluation.Result,
                outputReferenceSlopeX = evaluation.OutputReferenceSlopeX,
                outputReferenceSlopeZ = evaluation.OutputReferenceSlopeZ
            };
            Directory.CreateDirectory(Path.GetDirectoryName(fullReportPath) ?? Environment.CurrentDirectory);
            WriteReportAtomically(fullReportPath, report, overwrite: true);
            Console.WriteLine($"Leveled output: {Path.GetFullPath(outputC3DPath)}");
            Console.WriteLine($"Output SHA-256: {evaluation.Output.ContentSha256}");
            Console.WriteLine($"Leveling transform SHA-256: {evaluation.Transform.ContentSha256}");
            Console.WriteLine($"Frame chain SHA-256: {evaluation.FrameChain.ContentSha256}");
            return 0;
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or InvalidDataException
            or InvalidOperationException
            or IOException
            or UnauthorizedAccessException
            or JsonException
            or OverflowException)
        {
            Console.Error.WriteLine($"Level Surface Runner failed: {exception.Message}");
            return 1;
        }
    }

    public static int CompareFits(
        string recipePath,
        string stepId,
        double maximumHeightResidual,
        double minimumInlierRatio,
        string reportPath,
        CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fullReportPath = Path.GetFullPath(reportPath);
            if (File.Exists(fullReportPath) || Directory.Exists(fullReportPath))
            {
                throw new IOException($"Comparison report already exists: {fullReportPath}");
            }

            var fullRecipePath = Path.GetFullPath(recipePath);
            var recipeDirectory = Path.GetDirectoryName(fullRecipePath)!;
            // Keep the saved recipe and source read-shared through publication of the diagnostic.
            using var recipeLease = File.OpenRead(fullRecipePath);
            var document = ToolRecipeDocumentStore.Load(fullRecipePath, out var recipeSha256);
            using var sourceLease = File.OpenRead(Path.GetFullPath(document.Source.Path, recipeDirectory));
            if (!ToolRecipeLevelSurfaceExecution.TryPrepare(document, stepId, recipeDirectory, out var input, out var message))
            {
                throw new InvalidDataException(message);
            }

            var fits = C3DLevelSurfaceRule.CompareFits(input!, maximumHeightResidual, minimumInlierRatio, cancellationToken);
            var source = input!.Source;
            var plane = fits.LeastSquares;
            var quality = fits.Quality;
            var report = new
            {
                schemaVersion = "1.0",
                diagnosticOnly = true,
                recipe = new { path = fullRecipePath, sha256 = recipeSha256, document.SchemaVersion, document.Name },
                step = new { id = input.StepId, toolId = "level-surface", primaryStatus = fits.PrimaryStatus.ToString() },
                source = new
                {
                    path = source.SourcePath, source.EntityId, source.ContentSha256, source.ByteLength,
                    source.Width, source.Height, source.FrameId, source.Unit, source.ValidCount, source.MissingCount
                },
                leastSquares = new
                {
                    fitPolicy = C3DLevelingTransform.ReferenceFitPolicy,
                    input.MinimumValidSampleCount, input.MaximumReferenceRmsResidual,
                    plane.FittedSlopeX, plane.FittedSlopeZ, plane.FittedIntercept, plane.ReferenceSampleCount,
                    heightResidualRms = plane.ReferenceResidualRms,
                    heightResidualPeakToValley = plane.ReferenceResidualPeakToValley,
                    transformSha256 = plane.ContentSha256,
                    quality = new
                    {
                        state = quality.State.ToString(), reason = quality.Reason.ToString(),
                        quality.ContentSha256, quality.Policy, quality.MinimumObservedCoverageRatio
                    }
                },
                coverageSemantics = C3DLevelFrameQualityEvidence.CoverageSemantics,
                quality.ReferenceCoverage,
                residualMap = "heightResiduals[i] at referenceGridIndices[i]; zero-based row-major source grid",
                fits.Datum
            };
            Directory.CreateDirectory(Path.GetDirectoryName(fullReportPath)!);
            WriteReportAtomically(fullReportPath, report, overwrite: false, JsonNamingPolicy.CamelCase, cancellationToken);
            Console.WriteLine($"Level fit comparison: {fullReportPath} | Primary: {fits.PrimaryStatus} | Quality: {quality.State}");
            return 0;
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidDataException or InvalidOperationException
            or IOException or UnauthorizedAccessException or JsonException or OverflowException)
        {
            Console.Error.WriteLine($"Level fit comparison failed: {exception.Message}");
            return 1;
        }
    }

    private static void SaveC3DAtomically(C3DHeightFieldSnapshot output, string path)
    {
        var fullPath = Path.GetFullPath(path);
        var temporaryPath = $"{fullPath}.tmp.{Guid.NewGuid():N}";
        try
        {
            output.SaveC3D(temporaryPath);
            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static void WriteReportAtomically<T>(
        string path,
        T report,
        bool overwrite,
        JsonNamingPolicy? namingPolicy = null,
        CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(path);
        var temporaryPath = $"{fullPath}.tmp.{Guid.NewGuid():N}";
        try
        {
            using (var stream = new FileStream(
                       temporaryPath,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None,
                       4096,
                       FileOptions.WriteThrough))
            {
                cancellationToken.ThrowIfCancellationRequested();
                JsonSerializer.Serialize(stream, report, new JsonSerializerOptions
                {
                    PropertyNamingPolicy = namingPolicy,
                    WriteIndented = true
                });
                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, fullPath, overwrite);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }
}
