using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using static RunnerApplication;

internal static class RunnerCommandRouter
{
    private const string CompareLevelFitsUsage = "--compare-level-fits <recipe> --tool-teaching-step <id> --max-height-residual <positive> --min-inlier-ratio <ratio> --report <new.json>  (0.5 < ratio <= 1)";
    private const string EvidenceUsage = "--inspection-evidence <record> [--recipe <recipe>] [--grid-domain <saved.json> [--mask-source-c3d <original.c3d>]] [--section-evidence <saved.json>] --report <new.html>";
    private const string SectionUsage = "--tool-recipe <recipe> [--source <c3d>] --report <new.txt> --run-record <new.json> --section-evidence <new.json> [--html-report <new.html>] [--csv-report <new.csv>]";
    private const string HeightAlignmentUsage = "--height-image-alignment-spec <json> --report <path> [--html-report <new.html>] [--tracking-record <new.json>] | --height-image-alignment-spec <json> --check-tracking-record <saved.json> --tracking-sha256 <digest> --report <new.txt>";

    public static int Run(string[] args)
    {
        if (args.Contains("--warpage-trim", StringComparer.OrdinalIgnoreCase))
            return WarpageTrimExecution.Run(args);

        if (args.Contains("--grid-index", StringComparer.OrdinalIgnoreCase))
            return GridIndexExecution.Run(args);

        if (args.Contains("--die-tilt", StringComparer.OrdinalIgnoreCase))
            return DieTiltExecution.Run(args);

        if (args.Contains("--bump-height", StringComparer.OrdinalIgnoreCase)
            || args.Contains("--bump-contour", StringComparer.OrdinalIgnoreCase))
            return BumpHeightExecution.Run(args);

        if (args.Contains("--seeded-components", StringComparer.OrdinalIgnoreCase))
            return SeededComponentExecution.Run(args);

        if (args.Contains("--signed-regions", StringComparer.OrdinalIgnoreCase))
            return SignedRegionExecution.Run(args);

        if (args.Contains("--profile-features", StringComparer.OrdinalIgnoreCase))
            return ProfileFeatureExecution.Run(args);

        if (args.Contains("--aperture", StringComparer.OrdinalIgnoreCase))
            return ApertureExecution.Run(args);

        if (args.Contains("--deposit-volume", StringComparer.OrdinalIgnoreCase))
            return DepositVolumeExecution.Run(args);

        if (args.Contains("--path-sections", StringComparer.OrdinalIgnoreCase))
            return PathSectionExecution.Run(args);

        if (args.Contains("--reference-stack", StringComparer.OrdinalIgnoreCase))
            return ReferenceStackExecution.Run(args);

        if (args.Contains("--plane-zone", StringComparer.OrdinalIgnoreCase))
            return PlaneZoneExecution.Run(args);

        if (args.Contains("--deviation-morphology", StringComparer.OrdinalIgnoreCase))
            return DeviationMorphologyExecution.Run(args);

        if (args.Contains("--round-fit", StringComparer.OrdinalIgnoreCase))
            return RoundFeatureFitExecution.Run(args);

        if (args.Contains("--mesh-coverage", StringComparer.OrdinalIgnoreCase))
            return MeshCoverageExecution.Run(args);

        if (args.Contains("--paired-thickness", StringComparer.OrdinalIgnoreCase))
            return PairedThicknessExecution.Run(args);

        if (args.Contains("--line-profile", StringComparer.OrdinalIgnoreCase))
            return LineProfileExecution.Run(args);

        if (args.Contains("--history-quantile-tail", StringComparer.OrdinalIgnoreCase)
            && !args.Contains("--run-record-history", StringComparer.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("--history-quantile-tail requires --run-record-history.");
            return 2;
        }

        if (args.Any(arg => arg.ToLowerInvariant() is "--height-image-alignment-spec" or "--tracking-record"
            or "--check-tracking-record" or "--tracking-sha256"))
        {
            var specification = ReadOption(args, "--height-image-alignment-spec");
            var report = ReadOption(args, "--report");
            var html = ReadOption(args, "--html-report");
            var save = ReadOption(args, "--tracking-record");
            var check = ReadOption(args, "--check-tracking-record");
            var digest = ReadOption(args, "--tracking-sha256");
            if (specification is null || report is null
                || (check is null) != (digest is null)
                || check is not null && (html is not null || save is not null)
                || args.Length != 4 + 2 * new[] { html, save, check, digest }.Count(value => value is not null)
                || args.Where((_, index) => index % 2 == 1)
                    .Any(value => string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal)))
            {
                Console.Error.WriteLine($"Usage: OpenVisionLab.ThreeD.Runner {HeightAlignmentUsage}");
                return 2;
            }

            return C3DHeightImageAlignmentRunnerExecution.Run(specification, report, html, save, check, digest);
        }

        if (args.Contains("--freeze-calibration-plan", StringComparer.OrdinalIgnoreCase)
            || args.Contains("--review-calibration-plan", StringComparer.OrdinalIgnoreCase)
            || args.Contains("--lock-sha256", StringComparer.OrdinalIgnoreCase)
            || args.Contains("--plan", StringComparer.OrdinalIgnoreCase))
        {
            return CalibrationReviewExecution.Run(args);
        }

        if (args.Contains("--msa-plan", StringComparer.OrdinalIgnoreCase)
            || args.Contains("--msa-review", StringComparer.OrdinalIgnoreCase))
        {
            return CrossedStudyExecution.Run(args);
        }

        if (args.Contains("--inspection-outcomes", StringComparer.OrdinalIgnoreCase)
            || args.Contains("--object-label-template", StringComparer.OrdinalIgnoreCase)
            || args.Contains("--object-validation", StringComparer.OrdinalIgnoreCase))
        {
            return ObjectValidationExecution.Run(args);
        }

        if (args.Contains("--compare-filter-results", StringComparer.OrdinalIgnoreCase)
            || args.Contains("--filter-pair-template", StringComparer.OrdinalIgnoreCase)
            || args.Contains("--locate-filter-source", StringComparer.OrdinalIgnoreCase))
        {
            return FilterPairExecution.Run(args);
        }

        if (args.Contains("--process-baseline", StringComparer.OrdinalIgnoreCase)
            || args.Contains("--process-review", StringComparer.OrdinalIgnoreCase))
        {
            return ProcessReviewExecution.Run(args);
        }

        if (args.Contains("--calibration-template", StringComparer.OrdinalIgnoreCase)
            || args.Contains("--review-calibration", StringComparer.OrdinalIgnoreCase))
        {
            return CalibrationReviewExecution.Run(args);
        }

        if (args.Contains("--history-html", StringComparer.OrdinalIgnoreCase))
        {
            return RunHistoryHtml(args);
        }

        if (args.Contains("--review-surface-pose", StringComparer.OrdinalIgnoreCase)
            || args.Contains("--retain-fraction", StringComparer.OrdinalIgnoreCase))
        {
            return SurfacePoseReviewExecution.Run(args);
        }

        if (args.Contains("--create-metric-plan", StringComparer.OrdinalIgnoreCase)
            || args.Contains("--review-metric-plan", StringComparer.OrdinalIgnoreCase)
            || args.Contains("--embed-metric-plan", StringComparer.OrdinalIgnoreCase)
            || args.Contains("--detach-metric-plan", StringComparer.OrdinalIgnoreCase)
            || args.Contains("--review-embedded-metrics", StringComparer.OrdinalIgnoreCase))
        {
            return MetricPlanExecution.Run(args);
        }

        if (args.Contains("--defect-map", StringComparer.OrdinalIgnoreCase)
            || args.Contains("--defect-map-template", StringComparer.OrdinalIgnoreCase))
        {
            return DefectMapExecution.Run(args);
        }

        if (args.Contains("--export-chain", StringComparer.OrdinalIgnoreCase)
            || args.Contains("--import-chain", StringComparer.OrdinalIgnoreCase)
            || args.Contains("--review-unit", StringComparer.OrdinalIgnoreCase)
            || args.Contains("--review-roi", StringComparer.OrdinalIgnoreCase))
        {
            return RunRecipeChain(args);
        }

        if (args.Contains("--inspection-evidence", StringComparer.OrdinalIgnoreCase)
            || args.Contains("--grid-domain", StringComparer.OrdinalIgnoreCase)
            || args.Contains("--mask-source-c3d", StringComparer.OrdinalIgnoreCase))
        {
            var input = ReadOption(args, "--inspection-evidence");
            var recipe = ReadOption(args, "--recipe");
            var domain = ReadOption(args, "--grid-domain");
            var maskSource = ReadOption(args, "--mask-source-c3d");
            var section = ReadOption(args, "--section-evidence");
            var report = ReadOption(args, "--report");
            if (input is null || report is null || maskSource is not null && domain is null
                || args.Length != 4 + 2 * new[] { recipe, domain, maskSource, section }.Count(value => value is not null)
                || args.Where((_, index) => index % 2 == 1)
                    .Any(value => string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal)))
            {
                Console.Error.WriteLine($"Usage: OpenVisionLab.ThreeD.Runner {EvidenceUsage}");
                return 2;
            }

            try
            {
                var record = InspectionRunRecordJson.ReadEvidence(input);
                string? recipeSha256 = null;
                var document = recipe is null ? null : ToolRecipeDocumentStore.Load(recipe, out recipeSha256);
                var mask = domain is null ? null : ReadEvidenceDomain(domain);
                var exclusions = maskSource is null ? null : InspectionMaskEvidence.Read(maskSource, record, mask!);
                var sections = section is null ? null : InspectionSectionEvidence.Read(section);
                InspectionRunRecordReports.WriteInspectionEvidence(report, record, document, recipeSha256, mask, exclusions, sections);
                Console.WriteLine("검사 판정 근거 보고서 저장 완료");
                return 0;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException
                or ArgumentException or NotSupportedException or JsonException)
            {
                Console.Error.WriteLine(section is not null ? "검사 기록·Profile·마스크·레시피 오류 또는 HTML 저장 실패" : domain is null
                    ? "검사 기록과 레시피가 일치하는지 확인하고 새 HTML 파일을 지정하세요."
                    : "검사 기록·마스크·레시피 오류 또는 HTML 저장 실패");
                return 1;
            }
        }

        if (args.Contains("--section-evidence", StringComparer.OrdinalIgnoreCase) && !IsSectionExport(args))
        {
            Console.Error.WriteLine($"Usage: OpenVisionLab.ThreeD.Runner {SectionUsage}");
            return 2;
        }

        if (args.Contains("--add-inspection-to-validation", StringComparer.OrdinalIgnoreCase))
        {
            return InspectionValidationTransferExecution.Run(args);
        }

        if (args.Where((_, index) => index % 2 == 0).Contains("--validation-note", StringComparer.OrdinalIgnoreCase))
        {
            return ValidationSampleChangeNoteExecution.Run(args);
        }

        if (args.Contains("--compare-recipes", StringComparer.OrdinalIgnoreCase)
            || args.Contains("--against", StringComparer.OrdinalIgnoreCase))
        {
            return RecipeComparisonExecution.Run(args);
        }

        if (args.Contains("--warpage-profile", StringComparer.OrdinalIgnoreCase)
            || args.Contains("--zones", StringComparer.OrdinalIgnoreCase))
        {
            return WarpageProfileExecution.Run(args);
        }

        if (args.Contains("--help", StringComparer.OrdinalIgnoreCase))
        {
            WriteUsage(Console.Out);
            return 0;
        }

        if (args.Contains("--threshold-sensitivity", StringComparer.OrdinalIgnoreCase))
        {
            var input = ReadOption(args, "--threshold-sensitivity");
            var output = ReadOption(args, "--report");
            if (args.Length != 4 || string.IsNullOrWhiteSpace(input) || string.IsNullOrWhiteSpace(output)
                || input.StartsWith("--", StringComparison.Ordinal) || output.StartsWith("--", StringComparison.Ordinal))
            {
                Console.Error.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --threshold-sensitivity <correction.json> --report <new.html>");
                return 2;
            }

            return ThresholdSensitivityReport.Run(input, output);
        }

        if (args.Contains("--reference-trend", StringComparer.OrdinalIgnoreCase))
        {
            var manifest = ReadOption(args, "--reference-trend");
            var destination = ReadOption(args, "--report");
            if (args.Length != 4 || string.IsNullOrWhiteSpace(manifest) || string.IsNullOrWhiteSpace(destination)
                || manifest.StartsWith("--", StringComparison.Ordinal) || destination.StartsWith("--", StringComparison.Ordinal))
            {
                Console.Error.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --reference-trend <manifest.json> --report <new.html>");
                return 2;
            }

            return RunRecordHistoryExecution.RunReferenceTrend(manifest, destination);
        }

        if (args.Contains("--compare-level-fits", StringComparer.OrdinalIgnoreCase))
        {
            var recipe = ReadOption(args, "--compare-level-fits");
            var step = ReadOption(args, "--tool-teaching-step");
            var destination = ReadOption(args, "--report");
            if (args.Length != 10 || args.Where((_, index) => index % 2 == 1)
                    .Any(value => string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal))
                || recipe is null || step is null || destination is null
                || !string.Equals(Path.GetExtension(destination), ".json", StringComparison.OrdinalIgnoreCase)
                || !double.TryParse(ReadOption(args, "--max-height-residual"), NumberStyles.Float, CultureInfo.InvariantCulture, out var residual)
                || !double.IsFinite(residual) || residual <= 0
                || !double.TryParse(ReadOption(args, "--min-inlier-ratio"), NumberStyles.Float, CultureInfo.InvariantCulture, out var ratio)
                || !double.IsFinite(ratio) || ratio is <= 0.5 or > 1)
            {
                Console.Error.WriteLine($"Usage: OpenVisionLab.ThreeD.Runner {CompareLevelFitsUsage}");
                return 2;
            }

            return ToolRecipeLevelSurfaceRunnerExecution.CompareFits(recipe, step, residual, ratio, destination);
        }

        var lazProbePath = ReadOption(args, "--laz-probe");
        var lazLoadPlanPath = ReadOption(args, "--laz-load-plan");
        var stlStreamProbePath = ReadOption(args, "--stl-stream-probe");
        var meshDeviationParityPath = ReadOption(args, "--mesh-deviation-parity");
        var meshDeviationNominalPath = ReadOption(args, "--nominal-stl");
        var meshDeviationUnsignedPath = ReadOption(args, "--cloudcompare-unsigned");
        var meshDeviationSignedPath = ReadOption(args, "--cloudcompare-signed");
        var stanfordTransformPath = ReadOption(args, "--stanford-transform-parity");
        var stanfordTransformReferencePath = ReadOption(args, "--transform-reference");
        var stlStreamProbeUnit = ReadOption(args, "--unit");
        var sourceQualityC3DPath = ReadOption(args, "--source-quality-c3d");
        var sourceQualityEntityId = ReadOption(args, "--entity-id");
        var sourceQualityFrameId = ReadOption(args, "--frame");
        var heightImageC3DPath = ReadOption(args, "--height-image-c3d");
        var rigidPointPairAlignmentSpecificationPath = ReadOption(args, "--rigid-point-pair-alignment-spec");
        var constrainedBestFitRigidAlignmentSpecificationPath = ReadOption(args, "--constrained-best-fit-rigid-alignment-spec");
        var heightThresholdBackgroundRemovalSpecificationPath = ReadOption(args, "--height-threshold-background-removal-spec");
        var heightBackgroundSubtractionSpecificationPath = ReadOption(args, "--height-background-subtraction-spec");
        var pointCloudBackgroundFilterSpecificationPath = ReadOption(args, "--point-cloud-background-filter-spec");
        var pointCloudVoxelDownsampleSpecificationPath = ReadOption(args, "--point-cloud-voxel-downsample-spec");
        var heightMapNormalPreparationSpecificationPath = ReadOption(args, "--height-map-normal-preparation-spec");
        var regionGrowingComponentSpecificationPath = ReadOption(args, "--region-growing-component-spec");
        var c3DMapProbePath = ReadOption(args, "--c3d-map-probe");
        var c3DMapPlyPath = ReadOption(args, "--ply");
        var recipePath = ReadOption(args, "--recipe");
        var toolRecipePath = ReadOption(args, "--tool-recipe");
        var labeledValidationRecipePath =
            ReadOption(args, "--labeled-validation-recipe");
        var thresholdCorrectionRecipePath =
            ReadOption(args, "--threshold-correction-recipe");
        var thresholdCandidateId =
            ReadOption(args, "--threshold-candidate-id");
        var thresholdManualValues =
            ReadOption(args, "--threshold-manual-values");
        var surfaceMatchModelPath =
            ReadOption(args, "--surface-match-model");
        var surfaceMatchScenePath =
            ReadOption(args, "--surface-match-scene");
        var surfaceMatchExecutionPath =
            ReadOption(args, "--surface-match-execution");
        var surfaceMatchScorePath =
            ReadOption(args, "--surface-match-score");
        var surfaceMatchAssessmentPath =
            ReadOption(args, "--surface-match-assessment");
        var surfaceMatchRuntimePath =
            ReadOption(args, "--surface-match-runtime");
        var toolRecipeSourcePath = ReadOption(args, "--source");
        var toolTeachingFilterPath = ReadOption(args, "--tool-teaching-filter");
        var toolTeachingHeightThresholdBackgroundRemovalPath =
            ReadOption(args, "--tool-teaching-height-threshold-background-removal");
        var toolTeachingRemoveOutliersPath =
            ReadOption(args, "--tool-teaching-remove-outliers");
        var toolTeachingLevelSurfacePath =
            ReadOption(args, "--tool-teaching-level-surface");
        var toolTeachingEdgePath = ReadOption(args, "--tool-teaching-edge");
        var toolTeachingLineFitPath = ReadOption(args, "--tool-teaching-line-fit");
        var toolTeachingTwoPointLinePath = ReadOption(args, "--tool-teaching-two-point-line");
        var toolTeachingThreePointPlanePath = ReadOption(args, "--tool-teaching-three-point-plane");
        var toolTeachingDatumPlaneDeviationPath = ReadOption(args, "--tool-teaching-datum-plane-deviation");
        var toolTeachingLineIntersectionPath = ReadOption(args, "--tool-teaching-line-intersection");
        var toolTeachingLandmarkCorrespondencePath = ReadOption(args, "--tool-teaching-landmark-correspondence");
        var toolTeachingStepId = ReadOption(args, "--tool-teaching-step");
        var outputC3DPath = ReadOption(args, "--output-c3d");
        var alignedPointRepeatabilityStudyPath = ReadOption(args, "--aligned-point-repeatability-study");
        var syntheticAffinePackagePath = ReadOption(args, "--synthetic-affine-package");
        var runRecordHistoryRootPath = ReadOption(args, "--run-record-history");
        var runRecordHistoryStatus = ReadOption(args, "--history-status");
        var runRecordHistoryTool = ReadOption(args, "--history-tool");
        var runRecordHistoryFromUtc = ReadOption(args, "--history-from-utc");
        var runRecordHistoryToUtc = ReadOption(args, "--history-to-utc");
        var runRecordHistoryCsvPath = ReadOption(args, "--history-csv");
        var runRecordHistoryJsonPath = ReadOption(args, "--history-json");
        var reportPath = ReadOption(args, "--report");
        var expectedStatus = ReadOption(args, "--expect-status");
        var compareContractPath = ReadOption(args, "--compare-contract");
        var runArtifacts = new RunArtifactOptions(
            ReadOption(args, "--run-record"),
            ReadOption(args, "--html-report"),
            ReadOption(args, "--csv-report"),
            ReadOption(args, "--viewer-screenshot"),
            SectionEvidencePath: ReadOption(args, "--section-evidence"));

        var c3DMapPointOnly = args.Contains("--point-only", StringComparer.OrdinalIgnoreCase);

        if (runRecordHistoryRootPath is not null)
        {
            if (reportPath is null)
            {
                Console.Error.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --run-record-history <directory> --report <path>");
                return 2;
            }

            if (!TryCreateRunRecordHistoryOptions(
                    args,
                    runRecordHistoryStatus,
                    runRecordHistoryTool,
                    runRecordHistoryFromUtc,
                    runRecordHistoryToUtc,
                    out var historyOptions,
                    out var historyFilterError))
            {
                Console.Error.WriteLine($"Invalid Run Record history filter: {historyFilterError}");
                return 2;
            }

            return RunRecordHistoryExecution.Run(
                runRecordHistoryRootPath,
                reportPath,
                historyOptions,
                runRecordHistoryCsvPath,
                runRecordHistoryJsonPath);
        }

        if (sourceQualityC3DPath is not null)
        {
            if (sourceQualityEntityId is null
                || string.IsNullOrWhiteSpace(stlStreamProbeUnit)
                || sourceQualityFrameId is null
                || reportPath is null)
            {
                Console.Error.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --source-quality-c3d <path> --entity-id <id> --unit <unit> --frame <frame> --report <json>");
                return 2;
            }

            return SourceQualityReportExecution.Run(
                sourceQualityC3DPath,
                sourceQualityEntityId,
                stlStreamProbeUnit,
                sourceQualityFrameId,
                reportPath);
        }

        if (heightImageC3DPath is not null)
        {
            if (sourceQualityEntityId is null
                || string.IsNullOrWhiteSpace(stlStreamProbeUnit)
                || sourceQualityFrameId is null
                || reportPath is null)
            {
                Console.Error.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --height-image-c3d <path> --entity-id <id> --unit <unit> --frame <frame> --report <path>");
                return 2;
            }

            return C3DHeightImageVerification.RunProbe(
                heightImageC3DPath,
                sourceQualityEntityId,
                stlStreamProbeUnit,
                sourceQualityFrameId,
                reportPath);
        }

        if (rigidPointPairAlignmentSpecificationPath is not null)
        {
            if (reportPath is null)
            {
                Console.Error.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --rigid-point-pair-alignment-spec <json> --report <path>");
                return 2;
            }

            return C3DRigidPointPairAlignmentRunnerExecution.Run(
                rigidPointPairAlignmentSpecificationPath,
                reportPath);
        }

        if (constrainedBestFitRigidAlignmentSpecificationPath is not null)
        {
            if (reportPath is null)
            {
                Console.Error.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --constrained-best-fit-rigid-alignment-spec <json> --report <path>");
                return 2;
            }

            return C3DConstrainedBestFitRigidAlignmentRunnerExecution.Run(
                constrainedBestFitRigidAlignmentSpecificationPath,
                reportPath);
        }

        if (heightThresholdBackgroundRemovalSpecificationPath is not null)
        {
            if (reportPath is null)
            {
                Console.Error.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --height-threshold-background-removal-spec <json> --report <path>");
                return 2;
            }

            return C3DHeightThresholdBackgroundRemovalRunnerExecution.Run(
                heightThresholdBackgroundRemovalSpecificationPath,
                reportPath);
        }

        if (heightBackgroundSubtractionSpecificationPath is not null)
        {
            if (reportPath is null)
            {
                Console.Error.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --height-background-subtraction-spec <json> --report <path>");
                return 2;
            }

            return C3DHeightBackgroundSubtractionRunnerExecution.Run(
                heightBackgroundSubtractionSpecificationPath,
                reportPath);
        }

        if (pointCloudBackgroundFilterSpecificationPath is not null)
        {
            if (reportPath is null)
            {
                Console.Error.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --point-cloud-background-filter-spec <json> --report <path>");
                return 2;
            }

            return C3DPointCloudBackgroundFilterRunnerExecution.Run(
                pointCloudBackgroundFilterSpecificationPath,
                reportPath);
        }

        if (pointCloudVoxelDownsampleSpecificationPath is not null)
        {
            if (reportPath is null)
            {
                Console.Error.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --point-cloud-voxel-downsample-spec <json> --report <path>");
                return 2;
            }

            return C3DPointCloudVoxelDownsampleRunnerExecution.Run(
                pointCloudVoxelDownsampleSpecificationPath,
                reportPath);
        }

        if (heightMapNormalPreparationSpecificationPath is not null)
        {
            if (reportPath is null)
            {
                Console.Error.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --height-map-normal-preparation-spec <json> --report <path>");
                return 2;
            }

            return C3DHeightMapNormalPreparationRunnerExecution.Run(
                heightMapNormalPreparationSpecificationPath,
                reportPath);
        }

        if (regionGrowingComponentSpecificationPath is not null)
        {
            if (reportPath is null)
            {
                Console.Error.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --region-growing-component-spec <json> --report <path>");
                return 2;
            }

            return C3DRegionGrowingComponentRunnerExecution.Run(
                regionGrowingComponentSpecificationPath,
                reportPath);
        }

        if (labeledValidationRecipePath is not null)
        {
            if (reportPath is null)
            {
                Console.Error.WriteLine(
                    "Usage: OpenVisionLab.ThreeD.Runner --labeled-validation-recipe <recipe> --report <json>");
                return 2;
            }

            return ToolRecipeLabeledValidationRunnerExecution.Run(
                labeledValidationRecipePath,
                reportPath);
        }

        if (thresholdCorrectionRecipePath is not null)
        {
            if (string.IsNullOrWhiteSpace(thresholdCandidateId)
                || reportPath is null)
            {
                Console.Error.WriteLine(
                    "Usage: OpenVisionLab.ThreeD.Runner --threshold-correction-recipe <recipe> --threshold-candidate-id <id> [--threshold-manual-values <Name=Value;...>] --report <json>");
                return 2;
            }

            return ToolRecipeThresholdCorrectionRunnerExecution.Run(
                thresholdCorrectionRecipePath,
                thresholdCandidateId,
                reportPath,
                thresholdManualValues);
        }

        if (surfaceMatchExecutionPath is not null
            || surfaceMatchModelPath is not null
            || surfaceMatchScenePath is not null
            || surfaceMatchScorePath is not null
            || surfaceMatchAssessmentPath is not null
            || surfaceMatchRuntimePath is not null)
        {
            if (toolRecipePath is null
                || surfaceMatchModelPath is null
                || surfaceMatchScenePath is null
                || surfaceMatchExecutionPath is null
                || reportPath is null
                || !runArtifacts.Requested
                || (surfaceMatchScorePath is null)
                    != (surfaceMatchAssessmentPath is null)
                || (surfaceMatchRuntimePath is not null
                    && surfaceMatchAssessmentPath is null))
            {
                Console.Error.WriteLine(
                    "Usage: OpenVisionLab.ThreeD.Runner --tool-recipe <recipe> --surface-match-model <json> --surface-match-scene <json> --surface-match-execution <json> [--surface-match-score <json> --surface-match-assessment <json>] [--surface-match-runtime <json>] --report <txt> [--run-record <json> --html-report <html> --csv-report <csv>]");
                return 2;
            }

            return SurfaceMatchRunRecordExportExecution.Run(
                toolRecipePath,
                surfaceMatchModelPath,
                surfaceMatchScenePath,
                surfaceMatchExecutionPath,
                surfaceMatchScorePath,
                surfaceMatchAssessmentPath,
                surfaceMatchRuntimePath,
                reportPath,
                runArtifacts);
        }

        if (toolRecipePath is not null)
        {
            if (reportPath is null)
            {
                Console.Error.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --tool-recipe <path> [--source <c3d>] --report <path> [--expect-status Pass|Fail|Warning|Error] [--status-exit-codes] [--run-record <json> --html-report <html> --csv-report <csv>]");
                return 2;
            }
            return RunToolRecipe(
                toolRecipePath,
                toolRecipeSourcePath,
                reportPath,
                expectedStatus,
                runArtifacts,
                args.Contains("--status-exit-codes", StringComparer.OrdinalIgnoreCase));
        }

        if (toolTeachingFilterPath is not null)
        {
            if (toolTeachingStepId is null || outputC3DPath is null || reportPath is null)
            {
                Console.Error.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --tool-teaching-filter <recipe> --tool-teaching-step <id> --output-c3d <path> --report <path>");
                return 2;
            }

            return ToolRecipeFilterRunnerExecution.Run(toolTeachingFilterPath, toolTeachingStepId, outputC3DPath, reportPath);
        }

        if (toolTeachingHeightThresholdBackgroundRemovalPath is not null)
        {
            if (toolTeachingStepId is null || outputC3DPath is null || reportPath is null)
            {
                Console.Error.WriteLine(
                    "Usage: OpenVisionLab.ThreeD.Runner --tool-teaching-height-threshold-background-removal <recipe> --tool-teaching-step <id> --output-c3d <path> --report <path>");
                return 2;
            }

            return ToolRecipeHeightThresholdBackgroundRemovalRunnerExecution.Run(
                toolTeachingHeightThresholdBackgroundRemovalPath,
                toolTeachingStepId,
                outputC3DPath,
                reportPath);
        }

        if (toolTeachingRemoveOutliersPath is not null)
        {
            if (toolTeachingStepId is null
                || outputC3DPath is null
                || reportPath is null)
            {
                Console.Error.WriteLine(
                    "Usage: OpenVisionLab.ThreeD.Runner --tool-teaching-remove-outliers <recipe> --tool-teaching-step <id> --output-c3d <path> --report <path>");
                return 2;
            }

            return ToolRecipeRemoveOutlierPixelsRunnerExecution.Run(
                toolTeachingRemoveOutliersPath,
                toolTeachingStepId,
                outputC3DPath,
                reportPath);
        }

        if (toolTeachingLevelSurfacePath is not null)
        {
            if (toolTeachingStepId is null
                || outputC3DPath is null
                || reportPath is null)
            {
                Console.Error.WriteLine(
                    "Usage: OpenVisionLab.ThreeD.Runner --tool-teaching-level-surface <recipe> --tool-teaching-step <id> --output-c3d <path> --report <path>");
                return 2;
            }

            return ToolRecipeLevelSurfaceRunnerExecution.Run(
                toolTeachingLevelSurfacePath,
                toolTeachingStepId,
                outputC3DPath,
                reportPath);
        }

        if (toolTeachingEdgePath is not null)
        {
            if (toolTeachingStepId is null || reportPath is null)
            {
                Console.Error.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --tool-teaching-edge <recipe> --tool-teaching-step <id> --report <path>");
                return 2;
            }

            return ToolRecipeHeightDifferenceEdgeRunnerExecution.Run(toolTeachingEdgePath, toolTeachingStepId, reportPath);
        }

        if (toolTeachingLineFitPath is not null)
        {
            if (toolTeachingStepId is null || reportPath is null)
            {
                Console.Error.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --tool-teaching-line-fit <recipe> --tool-teaching-step <id> --report <path>");
                return 2;
            }

            return ToolRecipeLineFitRunnerExecution.Run(toolTeachingLineFitPath, toolTeachingStepId, reportPath);
        }

        if (toolTeachingTwoPointLinePath is not null)
        {
            if (toolTeachingStepId is null || reportPath is null)
            {
                Console.Error.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --tool-teaching-two-point-line <recipe> --tool-teaching-step <id> --report <path>");
                return 2;
            }

            return ToolRecipeTwoPointLineRunnerExecution.Run(toolTeachingTwoPointLinePath, toolTeachingStepId, reportPath);
        }

        if (toolTeachingThreePointPlanePath is not null)
        {
            if (toolTeachingStepId is null || reportPath is null)
            {
                Console.Error.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --tool-teaching-three-point-plane <recipe> --tool-teaching-step <id> --report <path>");
                return 2;
            }

            return ToolRecipeThreePointPlaneRunnerExecution.Run(toolTeachingThreePointPlanePath, toolTeachingStepId, reportPath);
        }

        if (toolTeachingDatumPlaneDeviationPath is not null)
        {
            if (toolTeachingStepId is null || reportPath is null)
            {
                Console.Error.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --tool-teaching-datum-plane-deviation <recipe> --tool-teaching-step <id> --report <path>");
                return 2;
            }

            return ToolRecipeDatumPlaneDeviationRunnerExecution.Run(toolTeachingDatumPlaneDeviationPath, toolTeachingStepId, reportPath);
        }

        if (toolTeachingLineIntersectionPath is not null)
        {
            if (toolTeachingStepId is null || reportPath is null)
            {
                Console.Error.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --tool-teaching-line-intersection <recipe> --tool-teaching-step <id> --report <path>");
                return 2;
            }

            return ToolRecipeLineIntersectionRunnerExecution.Run(toolTeachingLineIntersectionPath, toolTeachingStepId, reportPath);
        }

        if (toolTeachingLandmarkCorrespondencePath is not null)
        {
            if (toolTeachingStepId is null || reportPath is null)
            {
                Console.Error.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --tool-teaching-landmark-correspondence <recipe> --tool-teaching-step <id> --report <path>");
                return 2;
            }

            return ToolRecipeLandmarkCorrespondenceRunnerExecution.Run(toolTeachingLandmarkCorrespondencePath, toolTeachingStepId, reportPath);
        }

        var preparationExitCode = TryRunVerification(args, reportPath,
        [
            new("--verify-c3d-filter", C3DMedianFilterGoldenVerification.Run),
            new("--verify-c3d-remove-outliers", C3DRemoveOutlierPixelsGoldenVerification.Run),
            new("--verify-c3d-level-surface", C3DLevelSurfaceGoldenVerification.Run),
            new("--verify-c3d-roi-crop", C3DRoiCropGoldenVerification.Run),
            new("--verify-c3d-crop-axis-grid-roundtrip", C3DCropAxisGridRoundTripVerification.Run),
            new("--verify-c3d-domain-mask", C3DDomainMaskGoldenVerification.Run),
            new("--verify-c3d-grid-polygon-domain", C3DGridPolygonDomainGoldenVerification.Run),
            new("--verify-oriented-box-3d", RunSelectionContract, UsageOption: "--verify-grid-polygon"),
            new("--verify-grid-circle", RunSelectionContract, UsageOption: "--verify-grid-polygon"),
            new("--verify-grid-polygon", RunSelectionContract, UsageOption: "--verify-grid-polygon"),
            new("--verify-c3d-completeness-grid", C3DCompletenessGridGoldenVerification.Run),
            new("--verify-c3d-connected-region-gate", C3DConnectedRegionGateGoldenVerification.Run),
            new("--verify-labeled-validation-runner", ToolRecipeLabeledValidationRunnerVerification.Run),
            new("--verify-threshold-correction-runner", ToolRecipeThresholdCorrectionRunnerVerification.Run),
            new("--verify-c3d-region-completeness-output-state", C3DRegionCompletenessOutputStateVerification.Run),
            new("--verify-artifact-owned-roi-runner", report => ArtifactOwnedRoiRunnerVerification.Run(report, runArtifacts)),
            new("--verify-synthetic-affine-inspection-plate",
                report => SyntheticAffineInspectionPlateVerification.Run(syntheticAffinePackagePath!, report, runArtifacts),
                "--synthetic-affine-package <directory>",
                syntheticAffinePackagePath is not null),
            new("--verify-c3d-edge", C3DHeightDifferenceEdgeGoldenVerification.Run),
            new("--verify-c3d-line-fit", C3DLineFitGoldenVerification.Run),
            new("--verify-c3d-two-point-line", C3DTwoPointLineGoldenVerification.Run),
            new("--verify-c3d-three-point-plane", C3DThreePointPlaneGoldenVerification.Run),
            new("--verify-c3d-datum-plane-deviation", C3DDatumPlaneDeviationGoldenVerification.Run),
            new("--verify-c3d-line-intersection", C3DLineIntersectionGoldenVerification.Run),
            new("--verify-c3d-landmark-correspondence", C3DLandmarkCorrespondenceGoldenVerification.Run),
            new("--verify-c3d-affine-solve", C3DAffineSolveGoldenVerification.Run),
            new("--verify-c3d-affine-apply", C3DAffineApplyGoldenVerification.Run),
            new("--verify-c3d-coordinate-transform", C3DCoordinateTransformGoldenVerification.Run),
            new("--verify-c3d-regrid-height-field", C3DRegridHeightFieldGoldenVerification.Run),
            new("--verify-source-quality-report", SourceQualityReportVerification.Run),
            new("--verify-laz-load-plan", LazPointCloudLoadPlanVerification.Run),
            new("--verify-c3d-height-image", C3DHeightImageVerification.Run),
            new("--verify-c3d-height-image-alignment", C3DHeightImageAlignmentGoldenVerification.Run),
            new("--verify-c3d-rigid-point-pair-alignment", C3DRigidPointPairAlignmentGoldenVerification.Run),
            new("--verify-c3d-constrained-best-fit-rigid-alignment", C3DConstrainedBestFitRigidAlignmentGoldenVerification.Run),
            new("--verify-c3d-height-threshold-background-removal", C3DHeightThresholdBackgroundRemovalGoldenVerification.Run),
            new("--verify-c3d-height-background-subtraction", C3DHeightBackgroundSubtractionGoldenVerification.Run),
            new("--verify-c3d-signed-delta-background-subtraction", C3DSignedDeltaBackgroundSubtractionGoldenVerification.Run),
            new("--verify-c3d-point-cloud-background-filter", C3DPointCloudBackgroundFilterGoldenVerification.Run),
            new("--verify-c3d-point-cloud-voxel-downsample", C3DPointCloudVoxelDownsampleGoldenVerification.Run),
            new("--verify-c3d-height-map-normal-preparation", C3DHeightMapNormalPreparationGoldenVerification.Run),
            new("--verify-c3d-region-growing-component", C3DRegionGrowingComponentGoldenVerification.Run),
            new("--verify-c3d-region-transform-propagation", C3DRegionTransformPropagationGoldenVerification.Run),
            new("--verify-c3d-invalid-cell-map", C3DInvalidCellMapVerification.Run),
        ]);
        if (preparationExitCode.HasValue)
        {
            return preparationExitCode.Value;
        }

        if (stanfordTransformPath is not null)
        {
            if (stanfordTransformReferencePath is null || reportPath is null)
            {
                Console.Error.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --stanford-transform-parity <conf> --transform-reference <json> --report <path>");
                return 2;
            }

            return StanfordTransformParityVerification.Run(stanfordTransformPath, stanfordTransformReferencePath, reportPath);
        }

        if (alignedPointRepeatabilityStudyPath is not null)
        {
            if (reportPath is null)
            {
                Console.Error.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --aligned-point-repeatability-study <json> --report <path>");
                return 2;
            }

            return AlignedPointRepeatabilityStudyExecution.Run(alignedPointRepeatabilityStudyPath, reportPath);
        }

        var inspectionExitCode = TryRunVerification(args, reportPath,
        [
            new("--verify-run-record-reports", RunRecordReportVerification.Run),
            new("--verify-run-record-history-query", RunRecordHistoryQueryVerification.Run),
            new("--verify-nominal-actual-comparison", NominalActualComparisonVerification.Run),
            new("--verify-surface-model-foundation", SurfaceModelFoundationVerification.Run),
            new("--verify-surface-model-surface-selection", SurfaceModelSurfaceSelectionVerification.Run),
            new("--verify-surface-pose-truth", SurfacePoseTruthVerification.Run),
            new("--verify-model-key-points", ModelKeyPointArtifactVerification.Run),
            new("--verify-surface-matching-foundation", SurfaceMatchingFoundationVerification.Run),
            new("--verify-surface-match-run-record-export", SurfaceMatchRunRecordExportVerification.Run),
            new("--verify-surface-match-acceptance", SurfaceMatchAcceptanceGoldenVerification.Run),
            new("--verify-surface-match-performance-budget", SurfaceMatchPerformanceBudgetVerification.Run),
            new("--verify-multiple-surface-match", MultipleSurfaceMatchVerification.Run),
            new("--verify-surface-match-pose-equivalence", SurfaceMatchPoseEquivalenceVerification.Run),
            new("--verify-surface-edge-matching", SurfaceEdgeMatchingVerification.Run),
            new("--verify-surface-edge-diagnostic-review", SurfaceEdgeDiagnosticReviewVerification.Run),
            new("--verify-surface-edge-acquisition-direction", SurfaceEdgeAcquisitionDirectionVerification.Run),
            new("--verify-registration-acceptance", RegistrationAcceptanceGoldenVerification.Run),
            new("--verify-thickness-repeatability", ThicknessRepeatabilityGoldenVerification.Run),
            new("--verify-thickness-repeatability-study", ThicknessRepeatabilityStudyLoaderVerification.Run),
            new("--verify-aligned-point-repeatability", AlignedPointRepeatabilityGoldenVerification.Run),
            new("--verify-aligned-point-repeatability-study", AlignedPointRepeatabilityStudyLoaderVerification.Run),
            new("--verify-vision-sdk-3d", VisionSdkThreeDPackageVerification.Run),
            new("--verify-mesh-deviation", MeshDeviationGoldenVerification.Run),
            new("--verify-c3d-map-fidelity", C3DMapFidelityVerification.RunGolden),
            new("--verify-point-pair-dimensions", PointPairDimensionsGoldenVerification.Run),
            new("--verify-c3d-thickness", C3DThicknessGoldenVerification.Run),
            new("--verify-c3d-thickness-h-axis", C3DThicknessAxisGoldenVerification.Run),
            new("--verify-c3d-warpage", C3DWarpageGoldenVerification.Run),
            new("--verify-recipe-comparison", RecipeComparisonVerification.Run),
            new("--verify-gap-flush", GapFlushGoldenVerification.Run),
            new("--verify-physical-edge-gap-flush", PhysicalEdgeGapFlushExperimentVerification.Run),
            new("--verify-volume", VolumeGoldenVerification.Run),
            new("--verify-cross-section", CrossSectionDimensionsGoldenVerification.Run),
            new("--verify-plane-flatness", PlaneFlatnessGoldenVerification.Run),
        ]);
        if (inspectionExitCode.HasValue)
        {
            return inspectionExitCode.Value;
        }

        if (lazLoadPlanPath is not null)
        {
            if (reportPath is null)
            {
                Console.Error.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --laz-load-plan <path> --report <path> [--max-sampled-points <count>]");
                return 2;
            }

            int maxSampledPoints;
            try
            {
                maxSampledPoints = ReadIntOption(args, "--max-sampled-points") ?? 50000;
            }
            catch (InvalidDataException ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 2;
            }

            return RunLazLoadPlan(lazLoadPlanPath, reportPath, maxSampledPoints);
        }

        if (lazProbePath is not null)
        {
            if (reportPath is null)
            {
                Console.Error.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --laz-probe <path> --report <path> [--max-sampled-points <count>]");
                return 2;
            }

            int maxSampledPoints;
            try
            {
                maxSampledPoints = ReadIntOption(args, "--max-sampled-points") ?? 50000;
            }
            catch (InvalidDataException ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 2;
            }

            return RunLazProbe(lazProbePath, reportPath, maxSampledPoints);
        }

        if (stlStreamProbePath is not null)
        {
            if (reportPath is null || string.IsNullOrWhiteSpace(stlStreamProbeUnit))
            {
                Console.Error.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --stl-stream-probe <path> --unit <unit> --report <path>");
                return 2;
            }

            return RunStlStreamProbe(stlStreamProbePath, stlStreamProbeUnit, reportPath);
        }

        if (meshDeviationParityPath is not null)
        {
            if (reportPath is null
                || string.IsNullOrWhiteSpace(stlStreamProbeUnit)
                || meshDeviationNominalPath is null
                || meshDeviationUnsignedPath is null
                || meshDeviationSignedPath is null)
            {
                Console.Error.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --mesh-deviation-parity <measured.ply> --nominal-stl <nominal.stl> --cloudcompare-unsigned <unsigned.ply> --cloudcompare-signed <signed.ply> --unit <unit> --report <path> [--max-points <count>]");
                return 2;
            }

            int? maxPoints;
            try
            {
                maxPoints = ReadIntOption(args, "--max-points");
            }
            catch (InvalidDataException ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 2;
            }

            return RunMeshDeviationParity(
                meshDeviationNominalPath,
                meshDeviationParityPath,
                meshDeviationUnsignedPath,
                meshDeviationSignedPath,
                stlStreamProbeUnit,
                reportPath,
                maxPoints);
        }

        if (c3DMapProbePath is not null)
        {
            if (reportPath is null || c3DMapPlyPath is null)
            {
                Console.Error.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --c3d-map-probe <path> --ply <path> --report <path> [--max-sampled-points <count>] [--point-only]");
                return 2;
            }

            int maxSampledPoints;
            try
            {
                maxSampledPoints = ReadIntOption(args, "--max-sampled-points") ?? 140000;
            }
            catch (InvalidDataException ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 2;
            }

            return C3DMapFidelityVerification.RunProbe(c3DMapProbePath, c3DMapPlyPath, reportPath, maxSampledPoints, includeFaces: !c3DMapPointOnly);
        }

        if (recipePath is null || reportPath is null)
        {
            WriteUsage(Console.Error);
            return 2;
        }

        return RunRecipe(recipePath, reportPath, expectedStatus, compareContractPath, runArtifacts);

    }

    private static int RunRecipeChain(string[] args)
    {
        var export = ReadOption(args, "--export-chain");
        var steps = ReadOption(args, "--steps");
        var import = ReadOption(args, "--import-chain");
        var target = ReadOption(args, "--recipe");
        var unit = ReadOption(args, "--review-unit");
        var roi = ReadOption(args, "--review-roi");
        var output = ReadOption(args, "--output");
        if (output is null || args.Where((_, index) => index % 2 != 0)
                .Any(value => string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal))
            || !(args.Length == 6 && export is not null && steps is not null
                || args.Length == 10 && import is not null && target is not null && unit is not null && roi is not null))
        {
            WriteChainUsage(Console.Error);
            return 2;
        }

        try
        {
            if (export is not null)
            {
                ToolRecipeChainStore.Export(export, steps!.Split(',', StringSplitOptions.TrimEntries), output);
            }
            else
            {
                var reviewed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (roi != "none")
                {
                    foreach (var pair in roi!.Split(','))
                    {
                        var ids = pair.Split('=', StringSplitOptions.TrimEntries);
                        if (ids.Length != 2 || ids.Any(string.IsNullOrEmpty) || !reviewed.TryAdd(ids[0], ids[1]))
                        {
                            WriteChainUsage(Console.Error);
                            return 2;
                        }
                    }
                }
                ToolRecipeChainStore.Import(import!, target!, unit!, reviewed, output);
            }
            Console.WriteLine($"Saved {output}");
            return 0;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or InvalidOperationException or JsonException or NotSupportedException or OverflowException)
        {
            Console.Error.WriteLine($"Recipe chain: {exception.Message}");
            return 4;
        }
    }

    private static void WriteChainUsage(TextWriter writer)
    {
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --export-chain <recipe> --steps <id,id,...> --output <new.json>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --import-chain <chain.json> --recipe <target> --review-unit <unit> --review-roi <port=targetId,...|none> --output <new-recipe.json in target folder>");
    }

    private sealed record VerificationCommand(
        string Option,
        Func<string, int> Execute,
        string? AdditionalUsage = null,
        bool HasAdditionalArguments = true,
        string? UsageOption = null);

    private static bool IsSectionExport(string[] args)
    {
        var recipe = ReadOption(args, "--tool-recipe");
        var source = ReadOption(args, "--source");
        var record = ReadOption(args, "--run-record");
        var section = ReadOption(args, "--section-evidence");
        var report = ReadOption(args, "--report");
        var csv = ReadOption(args, "--csv-report");
        var html = ReadOption(args, "--html-report");
        if (recipe is null || record is null || report is null || section is null
            || args.Length != 8 + 2 * new[] { source, csv, html }.Count(value => value is not null)
            || args.Where((_, index) => index % 2 == 1)
                .Any(value => string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal))
            || !string.Equals(Path.GetExtension(section), ".json", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(recipe) };
            if (source is not null) paths.Add(Path.GetFullPath(source));
            return new[] { report, record, section, csv, html }.OfType<string>().Select(Path.GetFullPath)
                .All(path => paths.Add(path) && !Path.Exists(path));
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static C3DGridDomainArtifact ReadEvidenceDomain(string path)
    {
        // Require explicit coordinates (including zero) and bound the file before the
        // report checks grid size, content hashes and the recorded producer/consumer.
        using var stream = File.OpenRead(path);
        if (stream.Length > 64 * 1024 * 1024)
        {
            throw new InvalidDataException("The saved domain exceeds 64 MiB.");
        }

        return JsonSerializer.Deserialize<C3DGridDomainArtifact>(stream, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            RespectRequiredConstructorParameters = true,
            RespectNullableAnnotations = true,
            AllowDuplicateProperties = false
        }) ?? throw new InvalidDataException("Missing grid domain.");
    }

    // Keep the two registration groups at their existing product-command precedence.
    // Verifiers retain their own integer exit codes; only argument admission is shared here.
    private static int? TryRunVerification(string[] args, string? reportPath, VerificationCommand[] commands)
    {
        foreach (var command in commands)
        {
            if (!args.Contains(command.Option, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            if (reportPath is null || !command.HasAdditionalArguments)
            {
                var additionalUsage = command.AdditionalUsage is null ? string.Empty : $"{command.AdditionalUsage} ";
                Console.Error.WriteLine($"Usage: OpenVisionLab.ThreeD.Runner {command.UsageOption ?? command.Option} {additionalUsage}--report <path>");
                return 2;
            }

            return command.Execute(reportPath);
        }

        return null;
    }

    private static int RunSelectionContract(string reportPath)
    {
        var succeeded = ToolRecipeSelectionContractVerification.Verify(reportPath, out var summary);
        Console.WriteLine(summary);
        return succeeded ? 0 : 5;
    }

    private static int RunHistoryHtml(string[] args)
    {
        var root = ReadOption(args, "--run-record-history");
        var html = ReadOption(args, "--history-html");
        if (root is null || html is null || ReadOption(args, "--history-step") is null
            || ReadOption(args, "--history-metric") is null
            || args.Where((_, i) => i % 2 == 1).Any(string.IsNullOrWhiteSpace))
        {
            Console.Error.WriteLine("Usage: --run-record-history <directory> --history-step <id> --history-metric <name> --history-html <new.html>");
            return 2;
        }

        if (!TryCreateRunRecordHistoryOptions(args, ReadOption(args, "--history-status"), ReadOption(args, "--history-tool"),
                ReadOption(args, "--history-from-utc"), ReadOption(args, "--history-to-utc"), out var options, out var error))
        {
            Console.Error.WriteLine($"Invalid Run Record history filter: {error}");
            return 2;
        }

        return RunRecordHistoryExecution.Run(root, ReadOption(args, "--report"), options,
            ReadOption(args, "--history-csv"), ReadOption(args, "--history-json"), html);
    }

    private static bool TryCreateRunRecordHistoryOptions(
        string[] args,
        string? statusText,
        string? toolName,
        string? fromUtcText,
        string? toUtcText,
        out RunRecordHistoryQueryOptions options,
        out string error)
    {
        ResultStatus? status = null;
        if (statusText is not null
            && (!Enum.TryParse<ResultStatus>(statusText, ignoreCase: true, out var parsedStatus)
                || !Enum.IsDefined(parsedStatus)))
        {
            options = new RunRecordHistoryQueryOptions();
            error = $"unknown status '{statusText}'";
            return false;
        }

        if (statusText is not null)
        {
            status = Enum.Parse<ResultStatus>(statusText, ignoreCase: true);
        }

        if (!TryParseHistoryDate(fromUtcText, "--history-from-utc", out var fromUtc, out error)
            || !TryParseHistoryDate(toUtcText, "--history-to-utc", out var toUtc, out error))
        {
            options = new RunRecordHistoryQueryOptions();
            return false;
        }

        var tailText = ReadOption(args, "--history-quantile-tail");
        double? tail = null;
        if (tailText is not null)
        {
            if (!double.TryParse(tailText, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedTail)
                || !double.IsFinite(parsedTail) || parsedTail is < 0 or >= 0.5)
            {
                error = "--history-quantile-tail must be in [0, 0.5).";
                options = new RunRecordHistoryQueryOptions();
                return false;
            }
            tail = parsedTail;
        }

        options = new RunRecordHistoryQueryOptions(status, toolName, fromUtc, toUtc)
        {
            LotsPath = ReadOption(args, "--history-lots"),
            LotId = ReadOption(args, "--history-lot"),
            RecipeSha256 = ReadOption(args, "--history-recipe-sha256"),
            StepId = ReadOption(args, "--history-step"),
            MetricName = ReadOption(args, "--history-metric"),
            QuantileTailFraction = tail
        };
        if (args.Any(arg => arg.StartsWith("--history-", StringComparison.OrdinalIgnoreCase))
            && (args.Length != 2 + 2 * new[] { ReadOption(args, "--report"), ReadOption(args, "--history-html"),
                statusText, toolName, fromUtcText, toUtcText,
                ReadOption(args, "--history-csv"), ReadOption(args, "--history-json"), options.LotsPath,
                options.LotId, options.RecipeSha256, options.StepId, options.MetricName, tailText }.Count(value => value is not null)
                || args.Where((_, index) => index % 2 == 1).Any(value => value.StartsWith("--", StringComparison.Ordinal))))
        {
            error = "Use one value per history option without duplicates.";
            return false;
        }
        try
        {
            options.Validate();
            error = string.Empty;
            return true;
        }
        catch (ArgumentException exception)
        {
            error = exception.Message;
            return false;
        }
    }

    private static bool TryParseHistoryDate(
        string? value,
        string optionName,
        out DateTimeOffset? parsed,
        out string error)
    {
        if (value is null)
        {
            parsed = null;
            error = string.Empty;
            return true;
        }

        if (DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.RoundtripKind,
                out var timestamp))
        {
            parsed = timestamp;
            error = string.Empty;
            return true;
        }

        parsed = null;
        error = $"{optionName} requires an ISO-8601 timestamp.";
        return false;
    }

    private static void WriteUsage(TextWriter writer)
    {
        writer.WriteLine("Usage: OpenVisionLab.ThreeD.Runner --recipe <path> --report <path> [--expect-status Pass|Fail|Warning|Error] [--compare-contract <path>] [--run-record <json> --html-report <html> --csv-report <csv> --viewer-screenshot <png>]");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --laz-load-plan <path> --report <path> [--max-sampled-points <count>]");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --laz-probe <path> --report <path> [--max-sampled-points <count>]");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-laz-load-plan --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --stl-stream-probe <path> --unit <unit> --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --mesh-deviation-parity <measured.ply> --nominal-stl <nominal.stl> --cloudcompare-unsigned <unsigned.ply> --cloudcompare-signed <signed.ply> --unit <unit> --report <path> [--max-points <count>]");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --stanford-transform-parity <conf> --transform-reference <json> --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --c3d-map-probe <path> --ply <path> --report <path> [--max-sampled-points <count>] [--point-only]");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --source-quality-c3d <path> --entity-id <id> --unit <unit> --frame <frame> --report <json>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --run-record-history <directory> --report <path> [--history-csv <path>] [--history-json <path>] [--history-status Pass|Fail|Warning|Error|NotRun] [--history-tool <exact-name>] [--history-from-utc <ISO-8601>] [--history-to-utc <ISO-8601>] [--history-recipe-sha256 <hash>] [--history-lots <manifest.json> [--history-lot <id>]] [--history-step <id> --history-metric <name> [--history-quantile-tail <fraction>]]");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --run-record-history <directory> --history-step <id> --history-metric <name> --history-html <new.html> [--history-quantile-tail <fraction>] [history filters] [--report <new.txt>] [--history-csv <new.csv>] [--history-json <new.json>]");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {HeightAlignmentUsage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {GridIndexExecution.Usage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {DieTiltExecution.Usage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {BumpHeightExecution.Usage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {BumpHeightExecution.ContourUsage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {SeededComponentExecution.Usage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {SignedRegionExecution.Usage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {ProfileFeatureExecution.Usage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {ApertureExecution.Usage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {DepositVolumeExecution.Usage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {PathSectionExecution.Usage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {ReferenceStackExecution.Usage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {PlaneZoneExecution.Usage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {DeviationMorphologyExecution.Usage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {RoundFeatureFitExecution.Usage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {MeshCoverageExecution.Usage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {PairedThicknessExecution.Usage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {LineProfileExecution.Usage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {WarpageTrimExecution.Usage}");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --rigid-point-pair-alignment-spec <json> --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --constrained-best-fit-rigid-alignment-spec <json> --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --height-threshold-background-removal-spec <json> --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --height-background-subtraction-spec <json> --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --point-cloud-background-filter-spec <json> --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --point-cloud-voxel-downsample-spec <json> --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --height-map-normal-preparation-spec <json> --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --region-growing-component-spec <json> --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --aligned-point-repeatability-study <json> --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-plane-flatness --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-c3d-thickness --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-c3d-warpage --report <path>");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {WarpageProfileExecution.Usage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {RecipeComparisonExecution.Usage}");
        WriteChainUsage(writer);
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {CalibrationReviewExecution.TemplateUsage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {CalibrationReviewExecution.Usage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {CalibrationReviewExecution.FreezeUsage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {CalibrationReviewExecution.PlanUsage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {ProcessReviewExecution.BaselineUsage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {ProcessReviewExecution.Usage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {FilterPairExecution.TemplateUsage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {FilterPairExecution.Usage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {ObjectValidationExecution.TemplateUsage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {ObjectValidationExecution.Usage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {ObjectValidationExecution.OutcomesUsage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {CrossedStudyExecution.CreateUsage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {CrossedStudyExecution.ReviewUsage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {SurfacePoseReviewExecution.Usage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {MetricPlanExecution.CreateUsage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {MetricPlanExecution.ReviewUsage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {MetricPlanExecution.EmbedUsage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {MetricPlanExecution.DetachUsage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {MetricPlanExecution.EmbeddedUsage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {DefectMapExecution.TemplateUsage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {DefectMapExecution.Usage}");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-recipe-comparison --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-oriented-box-3d --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-grid-circle --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-grid-polygon --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-artifact-owned-roi-runner --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-c3d-edge --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-c3d-remove-outliers --report <path>");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {CompareLevelFitsUsage}");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-c3d-level-surface --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-c3d-roi-crop --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-c3d-crop-axis-grid-roundtrip --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-c3d-domain-mask --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-c3d-grid-polygon-domain --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-c3d-connected-region-gate --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-c3d-line-fit --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-point-pair-dimensions --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-gap-flush --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-volume --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-cross-section --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-c3d-map-fidelity --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-source-quality-report --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-c3d-invalid-cell-map --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-c3d-height-image-alignment --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-c3d-rigid-point-pair-alignment --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-c3d-constrained-best-fit-rigid-alignment --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-c3d-height-threshold-background-removal --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-c3d-height-background-subtraction --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-c3d-signed-delta-background-subtraction --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-c3d-point-cloud-background-filter --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-c3d-point-cloud-voxel-downsample --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-c3d-height-map-normal-preparation --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-c3d-region-growing-component --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-mesh-deviation --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-nominal-actual-comparison --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-surface-model-foundation --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-surface-model-surface-selection --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-surface-pose-truth --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-model-key-points --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-surface-matching-foundation --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-run-record-reports --report <path>");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {EvidenceUsage}");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {SectionUsage}");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --reference-trend <manifest.json> --report <new.html>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --threshold-sensitivity <correction.json> --report <new.html>");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {ValidationSampleChangeNoteExecution.Usage}");
        writer.WriteLine("       Manifest: stepId, metricName, records [{referenceId, runId, sourceSha256, path}]. Paths are relative to the manifest.");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-run-record-history-query --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-surface-match-run-record-export --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-surface-match-acceptance --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-surface-match-performance-budget --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-multiple-surface-match --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-registration-acceptance --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --verify-vision-sdk-3d --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --tool-recipe <path> [--source <c3d>] --report <path> [--status-exit-codes] [--run-record <json> --html-report <html> --csv-report <csv>]");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --tool-teaching-height-threshold-background-removal <recipe> --tool-teaching-step <id> --output-c3d <path> --report <path>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --tool-recipe <recipe> --surface-match-model <json> --surface-match-scene <json> --surface-match-execution <json> [--surface-match-score <json> --surface-match-assessment <json>] [--surface-match-runtime <json>] --report <txt> [--run-record <json> --html-report <html> --csv-report <csv>]");
        writer.WriteLine($"   or: OpenVisionLab.ThreeD.Runner {InspectionValidationTransferExecution.Usage}");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --labeled-validation-recipe <recipe> --report <json>");
        writer.WriteLine("   or: OpenVisionLab.ThreeD.Runner --threshold-correction-recipe <recipe> --threshold-candidate-id <id> [--threshold-manual-values <Name=Value;...>] --report <json>");
    }
}
