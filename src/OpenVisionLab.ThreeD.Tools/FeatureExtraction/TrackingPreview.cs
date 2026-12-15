using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.Vision3D.FeatureExtraction;

namespace OpenVisionLab.ThreeD.Tools;

public sealed record TrackingPoint(double X, double Y);
public sealed record TrackingMark(double X, double Y, C3DHeightImageAlignmentPose? Pose, C3DHeightImageAlignmentDiagnostics? Diagnostics, TrackingPreview.TranslationLimits? Limits = null);
public sealed record TrackingAgreement(double ReferenceBaselinePixels, double DetectedBaselinePixels,
    double FirstResidualPixels, double SecondResidualPixels, double AngleDifferenceDegrees,
    double RegionIntersectionOverUnion, double? FirstCoverage, double? SecondCoverage);
public sealed record TrackingPreviewResult(bool Accepted, bool FromRecord, string Failure,
    C3DHeightFieldSnapshot? Reference, C3DHeightFieldSnapshot? Moving, TrackingMark? Primary, TrackingMark? Secondary,
    IReadOnlyList<TrackingPoint> ReferencePoints, IReadOnlyList<TrackingPoint> MovingPoints, double? Radius,
    TrackingAgreement? Agreement, string RoiId, double? RecordedMean);

public static class TrackingPreview
{
    public static TrackingPreviewResult Load(string specPath, string? recordPath = null, string? expectedDigest = null)
    {
        var review = new Session { NewReportOnly = true };
        TrackingPoint[] points = [];
        TrackingMark? anchor = null, check = null;
        TrackingAgreement? agreement = null;
        var fromRecord = recordPath is not null;
        try
        {
            if (fromRecord != (expectedDigest is not null)) throw new InvalidDataException();
            var spec = ReadSpecification(specPath);
            var input = Prepare(spec, review);
            var roi = review.Roi!;
            // The CLI delegates a non-positive radius to the SDK. Never send it to WPF drawing or history.
            if (roi.Circle is { Radius: <= 0 }) throw new InvalidDataException("Invalid ROI radius.");
            points = roi.ReferencePoints().Select(p => new TrackingPoint(p.X, p.Y)).ToArray();
            var first = C3DHeightImageAlignmentAdapter.GetReferenceCenter(input.TemplateSelection);
            var second = C3DHeightImageAlignmentAdapter.GetReferenceCenter(review.Mark!.Selection);
            anchor = new(first.X, first.Y, null, null, review.Limits);
            check = new(second.X, second.Y, null, null, review.Mark.Limits);
            if (fromRecord)
            {
                review.Failure = "정렬 기록 불일치";
                var data = ReadPinnedRecord(spec, recordPath!, expectedDigest!);
                var history = ReadHistory(data, review, input);
                return new(true, true, "", input.Reference, input.Moving,
                    anchor with { Pose = history.First }, check with { Pose = history.Second }, points, history.Points,
                    roi.Circle?.Radius, history.Agreement, roi.Id, history.Mean);
            }
            Evaluate(input, review, preview: true);
            return Result(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or OverflowException or JsonException or InvalidOperationException or KeyNotFoundException
            or FormatException or NotSupportedException)
        {
            return Result(false);
        }

        TrackingPreviewResult Result(bool accepted)
        {
            if (review.Agreement is { Success: true } a)
                agreement = new(a.ReferenceBaselinePixels, a.DetectedBaselinePixels, a.FirstResidualPixels,
                    a.SecondResidualPixels, a.AngleDifferenceDegrees, a.RegionIntersectionOverUnion,
                    review.FirstCoverage, review.SecondCoverage);
            return new(accepted, fromRecord, accepted ? "" : review.Failure, review.Reference, review.Moving,
                anchor is null ? null : anchor with { Pose = review.Primary?.Pose, Diagnostics = review.Primary?.Diagnostics },
                check is null ? null : check with { Pose = review.Secondary?.Pose, Diagnostics = review.Secondary?.Diagnostics },
                points, accepted ? review.Mapping!.TransformedPoints.Select(p => new TrackingPoint(p.X, p.Y)).ToArray() : [],
                points.Length == 0 ? null : review.Roi?.Circle?.Radius, agreement, review.Roi?.Id ?? "", null);
        }
    }

    private static (C3DHeightImageAlignmentPose First, C3DHeightImageAlignmentPose Second, TrackingPoint[] Points,
        TrackingAgreement Agreement, double? Mean) ReadHistory(JsonElement data, Session review, C3DHeightImageAlignmentInput input)
    {
        var roles = data.GetProperty("roles");
        var roi = review.Roi!;
        var moving = review.Moving!;
        var options = new JsonSerializerOptions { RespectRequiredConstructorParameters = true, AllowDuplicateProperties = false };
        var first = data.GetProperty("primary").GetProperty("Pose").Deserialize<C3DHeightImageAlignmentPose>(options);
        var second = data.GetProperty("secondary").GetProperty("Pose").Deserialize<C3DHeightImageAlignmentPose>(options);
        var corners = data.GetProperty("movingCorners").Deserialize<TrackingPoint[]>(options);
        var a = data.GetProperty("agreement").Deserialize<TrackingAgreement>(new JsonSerializerOptions(options) { PropertyNameCaseInsensitive = true });
        var height = data.GetProperty("height");
        var policy = review.Policy!;
        var reference = review.Reference!;
        if (reference.Unit != moving.Unit || reference.FrameId != moving.FrameId
            || reference.ValidCount <= 0 || moving.ValidCount <= 0
            || roles.GetProperty("region").GetString() != roi.Id || roles.GetProperty("check").GetString() != review.Mark!.SelectionId
            || roles.GetProperty("operation").GetString() != (roi.MeasureHeight ? "Height" : "Map")
            || first is null || second is null || corners is null || corners.Length != roi.ReferencePoints().Length
            || corners.Any(p => p is null || !double.IsFinite(p.X) || !double.IsFinite(p.Y)
                || p.X < 0 || p.Y < 0 || p.X > moving.Width || p.Y > moving.Height)
            || a is null || !double.IsFinite(a.ReferenceBaselinePixels) || !double.IsFinite(a.DetectedBaselinePixels)
            || a.ReferenceBaselinePixels < policy.MinBaselinePixels || a.DetectedBaselinePixels < policy.MinBaselinePixels
            || a.FirstResidualPixels < 0 || a.SecondResidualPixels < 0 || a.FirstResidualPixels > policy.MaxResidualPixels
            || a.SecondResidualPixels > policy.MaxResidualPixels || a.AngleDifferenceDegrees < 0
            || a.AngleDifferenceDegrees > policy.MaxAngleDifferenceDegrees || a.RegionIntersectionOverUnion > 1
            || a.RegionIntersectionOverUnion < policy.MinRegionIntersectionOverUnion
            || a.FirstCoverage is not (>= 0 and <= 1) || a.SecondCoverage is not (>= 0 and <= 1)
            || a.FirstCoverage < policy.MinFiniteFraction || a.SecondCoverage < policy.MinFiniteFraction
            || height.ValueKind != (roi.MeasureHeight ? JsonValueKind.Object : JsonValueKind.Null))
            throw new InvalidDataException("Invalid tracking record.");
        ValidatePose(first, review.Limits!.Value, input.TemplateSelection, moving);
        ValidatePose(second, review.Mark.Limits, review.Mark.Selection, moving);

        // Rebuild coordinates from the stored poses only. No search, resampling or height measurement.
        var geometry = CompareMarkGeometry(input, roi, review.Mark, first, second);
        if (!geometry.Success || geometry.ReferenceBaselinePixels != a.ReferenceBaselinePixels
            || geometry.DetectedBaselinePixels != a.DetectedBaselinePixels
            || geometry.FirstResidualPixels != a.FirstResidualPixels || geometry.SecondResidualPixels != a.SecondResidualPixels
            || geometry.AngleDifferenceDegrees != a.AngleDifferenceDegrees
            || geometry.RegionIntersectionOverUnion != a.RegionIntersectionOverUnion)
            throw new InvalidDataException("Recorded agreement differs from the mark poses.");

        if (!IncludesTargetCell(policy, geometry))
            throw new InvalidDataException("Recorded ROI misses expectedTargetCell.");

        var mapping = MapTrackedRoi(roi, input, first);
        if (!JsonElement.DeepEquals(data.GetProperty("movingCorners"), JsonSerializer.SerializeToElement(mapping.TransformedPoints))
            || !JsonElement.DeepEquals(data.GetProperty("inverseCorners"), JsonSerializer.SerializeToElement(mapping.InverseMappedPoints)))
            throw new InvalidDataException("Recorded ROI coordinates disagree with the mark pose.");
        double? mean = null;
        if (roi.MeasureHeight)
        {
            mean = height.GetProperty("Mean").GetDouble();
            var minimum = height.GetProperty("Minimum").GetDouble();
            var maximum = height.GetProperty("Maximum").GetDouble();
            var total = height.GetProperty("TotalCellCount").GetInt64();
            var finite = height.GetProperty("FiniteCellCount").GetInt64();
            var missing = height.GetProperty("MissingCellCount").GetInt64();
            if (!double.IsFinite(mean.Value) || height.GetProperty("Unit").GetString() != moving.Unit
                || finite < roi.MinimumFiniteSamples || finite > total || total > moving.Values.Length || missing != total - finite
                || !double.IsFinite(minimum) || !double.IsFinite(maximum) || mean < minimum || mean > maximum)
                throw new InvalidDataException("Invalid recorded height.");
        }
        return (first, second, corners, a, mean);

        static void ValidatePose(C3DHeightImageAlignmentPose pose, TranslationLimits limits, ToolRecipeGridRectangle selection, C3DHeightFieldSnapshot moving)
        {
            var center = C3DHeightImageAlignmentAdapter.GetReferenceCenter(selection);
            if (pose.Scale != 1 || !double.IsFinite(pose.RotationDegrees)
                || pose.CenterX - center.X != pose.TranslationX || pose.CenterY - center.Y != pose.TranslationY
                || !double.IsFinite(pose.CenterX) || pose.CenterX < 0 || pose.CenterX >= moving.Width
                || !double.IsFinite(pose.CenterY) || pose.CenterY < 0 || pose.CenterY >= moving.Height
                || !double.IsFinite(pose.BoundingX) || !double.IsFinite(pose.BoundingY)
                || !double.IsFinite(pose.BoundingWidth) || pose.BoundingWidth <= 0
                || !double.IsFinite(pose.BoundingHeight) || pose.BoundingHeight <= 0)
                throw new InvalidDataException("Invalid recorded mark pose.");

            RequireTranslationInRange("X", pose.TranslationX, limits.MinX, limits.MaxX);
            RequireTranslationInRange("Y", pose.TranslationY, limits.MinY, limits.MaxY);
        }
    }

    public class Session
    {
        public TrackedRoiSpecification? Roi { get; set; }
        public string[] VerificationLines { get; set; } = [];
        public C3DHeightFieldSnapshot? Reference { get; set; }
        public C3DHeightFieldSnapshot? Moving { get; set; }
        public TranslationLimits? Limits { get; set; }
        public VerificationMark? Mark { get; set; }
        public bool RequireIdenticalTranslation { get; set; }
        public C3DHeightImageAlignmentArtifact? Primary { get; set; }
        public C3DHeightImageAlignmentArtifact? Secondary { get; set; }
        public bool NewReportOnly { get; init; }
        public GridRigidTransformResult? Mapping { get; set; }
        public bool PrimaryAccepted { get; set; }
        public bool SecondaryAccepted { get; set; }
        public PoseAgreementPolicy? Policy { get; set; }
        public GridRigidPoseAgreementResult? Agreement { get; set; }
        public bool AgreementAccepted { get; set; }
        public double? FirstCoverage { get; set; }
        public double? SecondCoverage { get; set; }
        public HeightMapRegionStatisticsResult? Height { get; set; }
        public string Failure { get; set; } = "정렬 설정 오류";
    }

    private static JsonSerializerOptions Options()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            AllowDuplicateProperties = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    public static C3DHeightImageAlignmentRunnerSpecification ReadSpecification(string fullSpecificationPath)
    {
        var options = Options();
        return JsonSerializer.Deserialize<C3DHeightImageAlignmentRunnerSpecification>(
            File.ReadAllText(fullSpecificationPath), options) ?? throw new InvalidDataException("Height-image alignment Runner specification is empty.");
    }

    public static C3DHeightImageAlignmentInput Prepare(C3DHeightImageAlignmentRunnerSpecification specification, Session review)
    {
        var options = Options();
        review.Policy = ReadPoseAgreement(specification, options);
        if (review.NewReportOnly && review.Policy is null)
            throw new InvalidDataException("Tracking records require explicit poseAgreement.");
        var translationLimits = ReadTranslationLimits(specification.TranslationLimits, options);
        var verificationMark = ReadVerificationMark(specification, translationLimits, options);
        var trackedRoi = ReadTrackedRoi(specification, translationLimits, options);
        if (specification.RequireIdenticalTranslation && (verificationMark is null
            || specification.Mode != C3DHeightImageAlignmentMode.BorderTemplate
            || specification.AngleMinimumDegrees != 0 || specification.AngleMaximumDegrees != 0))
        {
            review.Failure = "이동량 비교에는 확인 마크와 0° 템플릿 검색이 필요합니다.";
            throw new InvalidDataException("requireIdenticalTranslation requires verificationMark and BorderTemplate with a 0..0 degree search.");
        }

        review.RequireIdenticalTranslation = specification.RequireIdenticalTranslation;
        review.Limits = translationLimits;
        review.Mark = verificationMark;
        review.Failure = "기준 파일 확인 실패";
        var reference = LoadSource(specification.Reference, "reference");
        review.Failure = "비교 파일 확인 실패";
        var moving = LoadSource(specification.Moving, "moving");
        review.Reference = reference;
        review.Moving = moving;
        if (review.Policy?.ExpectedTargetCell is { } target
            && (target.RoiId != trackedRoi!.Id
                || !string.Equals(target.MovingSha256, specification.Moving.ContentSha256, StringComparison.OrdinalIgnoreCase)
                || target.Row < 0 || target.Row >= moving.Height || target.Column < 0 || target.Column >= moving.Width))
            throw new InvalidDataException("expectedTargetCell must match the ROI, moving file and grid bounds.");
        review.Failure = "마크 티칭 영역 오류";
        var selection = new ToolRecipeGridRectangle(
            specification.TemplateRow,
            specification.TemplateColumn,
            specification.TemplateRowCount,
            specification.TemplateColumnCount);
        if (verificationMark is { } taughtMark)
        {
            ValidateTaughtMarks(selection, taughtMark.Selection, reference.Width, reference.Height);
        }
        review.Roi = trackedRoi;
        return new C3DHeightImageAlignmentInput(
            specification.StepId,
            reference,
            moving,
            specification.SelectionId,
            selection,
            specification.OutputEntityId,
            specification.Mode,
            specification.SearchScoreMinimum,
            specification.AcceptanceScoreMinimumPercent,
            specification.MinimumCandidateMarginPercent,
            specification.AngleMinimumDegrees,
            specification.AngleMaximumDegrees,
            specification.AngleStepDegrees,
            specification.RansacReprojectionThreshold);
    }

    public static void Evaluate(C3DHeightImageAlignmentInput input, Session review, bool preview)
    {
        var reference = input.Reference;
        var moving = input.Moving;
        var translationLimits = review.Limits;
        var verificationMark = review.Mark;
        var trackedRoi = review.Roi;
        review.Failure = reference.Unit != moving.Unit || reference.FrameId != moving.FrameId
            ? "입력 좌표계 또는 단위 불일치"
            : "기준 마크 검출 실패";
        var evaluation = C3DHeightImageAlignmentAdapter.Evaluate(input);
        if (evaluation.Result.Status != ResultStatus.Pass || evaluation.Output is null)
        {
            throw new InvalidDataException($"Height-image alignment Runner failed: {evaluation.Result.Message}");
        }

        var output = evaluation.Output;
        review.Primary = output;
        review.Failure = "기준 마크 이동 범위 초과";
        if (translationLimits is { } limits)
        {
            RequireTranslationInRange("X", output.Pose.TranslationX, limits.MinX, limits.MaxX);
            RequireTranslationInRange("Y", output.Pose.TranslationY, limits.MinY, limits.MaxY);
        }
        review.PrimaryAccepted = true;
        review.VerificationLines = verificationMark is { } mark ? VerifyIndependentMark(input, output, mark, review) : [];
        if (review.Policy is { } policy)
            VerifyPoseAgreement(input, trackedRoi!, output.Pose, review.Secondary!.Pose, policy, review, preview);
        review.Failure = "ROI 좌표 변환 실패";
        if (trackedRoi is not null) review.Mapping = MapTrackedRoi(trackedRoi, input, output.Pose);
    }

    private static PoseAgreementPolicy? ReadPoseAgreement(C3DHeightImageAlignmentRunnerSpecification specification, JsonSerializerOptions options)
    {
        var value = specification.PoseAgreement;
        if (value.ValueKind == JsonValueKind.Undefined) return null;
        if (value.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("poseAgreement must be an object.");
        if (specification.RequireIdenticalTranslation)
            throw new InvalidDataException("poseAgreement cannot be combined with requireIdenticalTranslation.");
        if (specification.VerificationMark.ValueKind != JsonValueKind.Object || specification.TrackedRoi.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("poseAgreement requires verificationMark and trackedRoi.");

        var policy = value.Deserialize<PoseAgreementPolicy>(options)!;
        if (policy.ExpectedTargetCell is null && value.EnumerateObject().Any(p =>
            p.Name.Equals(nameof(policy.ExpectedTargetCell), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("expectedTargetCell must be an object.");
        if (!double.IsFinite(policy.MaxResidualPixels) || policy.MaxResidualPixels < 0
            || !double.IsFinite(policy.MinBaselinePixels) || policy.MinBaselinePixels <= 0
            || policy.MaxAngleDifferenceDegrees is < 0 or >= 180
            || policy.MinRegionIntersectionOverUnion is <= 0 or > 1
            || policy.MinFiniteFraction is <= 0 or > 1)
            throw new InvalidDataException("poseAgreement requires finite maxResidualPixels >= 0, minBaselinePixels > 0, maxAngleDifferenceDegrees in [0,180), minRegionIntersectionOverUnion and minFiniteFraction in (0,1].");
        return policy;
    }

    private static GridRigidPoseAgreementResult CompareMarkGeometry(C3DHeightImageAlignmentInput input,
        TrackedRoiSpecification roi, VerificationMark mark, C3DHeightImageAlignmentPose primary, C3DHeightImageAlignmentPose secondary)
    {
        var first = C3DHeightImageAlignmentAdapter.GetReferenceCenter(input.TemplateSelection);
        var second = C3DHeightImageAlignmentAdapter.GetReferenceCenter(mark.Selection);
        var moving = input.Moving;
        var firstReference = new GridPoint(first.X, first.Y);
        var firstDetected = new GridPoint(primary.CenterX, primary.CenterY);
        var secondReference = new GridPoint(second.X, second.Y);
        var secondDetected = new GridPoint(secondary.CenterX, secondary.CenterY);
        var tool = new GridRigidPoseAgreementTool();
        return roi switch
        {
            { Circle: { } circle } => tool.ExecuteCircle(new GridPoint(circle.X, circle.Y), circle.Radius,
                firstReference, firstDetected, primary.RotationDegrees, secondReference, secondDetected, secondary.RotationDegrees,
                input.Reference.Width, input.Reference.Height, moving.Width, moving.Height),
            { Polygon: not null } => tool.ExecutePolygon(roi.ReferencePoints(),
                firstReference, firstDetected, primary.RotationDegrees, secondReference, secondDetected, secondary.RotationDegrees,
                input.Reference.Width, input.Reference.Height, moving.Width, moving.Height),
            _ => tool.Execute(roi.ReferencePoints(),
                firstReference, firstDetected, primary.RotationDegrees, secondReference, secondDetected, secondary.RotationDegrees,
                input.Reference.Width, input.Reference.Height, moving.Width, moving.Height)
        };
    }

    // The two poses may agree on the wrong repeat. Check an independently identified cell
    // against both SDK masks before reading heights, including on record review.
    private static bool IncludesTargetCell(PoseAgreementPolicy policy, GridRigidPoseAgreementResult result)
    {
        if (policy.ExpectedTargetCell is not { } cell) return true;
        return Contains(result.FirstMask) && Contains(result.SecondMask);

        bool Contains(HeightGridMask? mask) => mask is not null
            && cell.Row < mask.RowCount && cell.Column < mask.ColumnCount
            && mask.Foreground[checked(cell.Row * mask.ColumnCount + cell.Column)];
    }

    private static void VerifyPoseAgreement(C3DHeightImageAlignmentInput input, TrackedRoiSpecification roi,
        C3DHeightImageAlignmentPose primary, C3DHeightImageAlignmentPose secondary, PoseAgreementPolicy policy, Session review, bool preview)
    {
        review.Failure = "마크 배율 불일치";
        if (primary.Scale != 1d || secondary.Scale != 1d)
            throw new InvalidDataException("poseAgreement requires two unit-scale poses.");

        var moving = input.Moving;
        var result = CompareMarkGeometry(input, roi, review.Mark!, primary, secondary);
        review.Agreement = result;
        review.Failure = "두 마크의 ROI 비교 실패";
        if (!result.Success || result.FirstMask is null || result.SecondMask is null)
            throw new InvalidDataException($"poseAgreement failed for '{roi.Id}': {result.Status}.");
        if (!(result.ReferenceBaselinePixels >= policy.MinBaselinePixels && result.DetectedBaselinePixels >= policy.MinBaselinePixels))
            Reject("마크 간 거리 부족", "Mark separation is below minBaselinePixels.");
        if (!(result.AngleDifferenceDegrees <= policy.MaxAngleDifferenceDegrees))
            Reject("마크 회전 차이 초과", "Rotation difference exceeds maxAngleDifferenceDegrees.");
        if (!(result.FirstResidualPixels <= policy.MaxResidualPixels && result.SecondResidualPixels <= policy.MaxResidualPixels))
            Reject("마크 정렬 오차 초과", "Mark alignment error exceeds maxResidualPixels.");
        if (!(result.RegionIntersectionOverUnion >= policy.MinRegionIntersectionOverUnion))
            Reject("ROI 겹침 부족", "ROI overlap is below minRegionIntersectionOverUnion.");

        if (!IncludesTargetCell(policy, result))
            Reject("기준 셀 ROI 이탈", "Both ROI masks must include expectedTargetCell.");

        review.Failure = "ROI Coverage 확인 실패";
        var firstStats = ReadStatistics(roi, moving, result.FirstMask);
        var secondStats = ReadStatistics(roi, moving, result.SecondMask);
        review.FirstCoverage = firstStats.FiniteCoverageRatio;
        review.SecondCoverage = secondStats.FiniteCoverageRatio;
        if (!(review.FirstCoverage >= policy.MinFiniteFraction && review.SecondCoverage >= policy.MinFiniteFraction))
            Reject("ROI Coverage 부족", "Finite coverage is below minFiniteFraction.");
        review.AgreementAccepted = true;
        // The measurement uses the first pose's exact mask, including for non-rectangular regions.
        if (!preview && roi.MeasureHeight) review.Height = firstStats;

        void Reject(string failure, string reason)
        {
            review.Failure = failure;
            throw new InvalidDataException($"poseAgreement rejected '{roi.Id}': {reason}");
        }
    }

    private static TrackedRoiSpecification? ReadTrackedRoi(
        C3DHeightImageAlignmentRunnerSpecification specification, TranslationLimits? limits, JsonSerializerOptions options)
    {
        var value = specification.TrackedRoi;
        if (value.ValueKind == JsonValueKind.Undefined) return null;
        if (value.ValueKind != JsonValueKind.Object) throw new InvalidDataException("trackedRoi must be an object.");
        if (specification.Mode != C3DHeightImageAlignmentMode.BorderTemplate || limits is null
            || !double.IsFinite(specification.MinimumCandidateMarginPercent) || specification.MinimumCandidateMarginPercent <= 0d)
            throw new InvalidDataException("trackedRoi requires BorderTemplate, translationLimits and a positive minimumCandidateMarginPercent.");

        var roi = value.Deserialize<TrackedRoiSpecification>(options)!;
        if (string.IsNullOrWhiteSpace(roi.Id) || roi.Id != roi.Id.Trim() || roi.Id.Any(c => char.IsControl(c) || c is '|' or '='))
            throw new InvalidDataException("trackedRoi requires a nonempty ID without surrounding whitespace, controls, '|' or '='.");
        if (value.EnumerateObject().Any(p => p.Value.ValueKind == JsonValueKind.Null)
            || (roi.Corners, roi.Circle, roi.Polygon) is not ((not null, null, null) or (null, not null, null) or (null, null, not null)))
            throw new InvalidDataException("trackedRoi requires exactly one non-null shape: Corners, Circle or Polygon.");
        if (roi.Corners is null && specification.PoseAgreement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("trackedRoi.circle and trackedRoi.polygon require poseAgreement.");
        if (roi.Corners is { } corners && (corners is not [var tl, var tr, var br, var bl]
            || tl.X >= tr.X || tl.Y >= bl.Y || tl.Y != tr.Y || tr.X != br.X || br.Y != bl.Y || bl.X != tl.X))
            throw new InvalidDataException("trackedRoi.corners must define a rectangle in top-left, top-right, bottom-right, bottom-left order.");
        if (roi.ReferencePoints().Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y))
            || roi.Circle is { } circle && !double.IsFinite(circle.Radius))
            throw new InvalidDataException("Invalid trackedRoi coordinates or radius.");
        if (roi.MinimumFiniteSamples < 1)
            throw new InvalidDataException("trackedRoi.minimumFiniteSamples must be a positive integer.");
        if (!roi.MeasureHeight && value.EnumerateObject().Any(p => p.Name.Equals(nameof(roi.MinimumFiniteSamples), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("trackedRoi.minimumFiniteSamples requires measureHeight=true.");
        return roi;
    }

    private static GridRigidTransformResult MapTrackedRoi(
        TrackedRoiSpecification roi, C3DHeightImageAlignmentInput input, C3DHeightImageAlignmentPose pose)
    {
        if (pose.Scale != 1d) throw new InvalidDataException("trackedRoi requires a unit-scale pose.");
        var center = C3DHeightImageAlignmentAdapter.GetReferenceCenter(input.TemplateSelection);
        var points = roi.ReferencePoints();
        var result = new GridRigidTransformTool().Execute(
            points, new GridPoint(center.X, center.Y), new GridPoint(pose.CenterX, pose.CenterY), pose.RotationDegrees,
            input.Reference.Width, input.Reference.Height, input.Moving.Width, input.Moving.Height);
        if (!result.Success) throw new InvalidDataException($"trackedRoi '{roi.Id}' failed: {result.Status}.");

        return result;
    }

    public static HeightMapRegionStatisticsResult ReadStatistics(TrackedRoiSpecification roi, C3DHeightFieldSnapshot moving, HeightGridMask mask)
    {
        IReadOnlyList<double> values = MemoryMarshal.TryGetArray(moving.Values, out var segment) ? segment : moving.Values.ToArray();
        var statistics = new HeightMapRegionStatisticsTool().ExecuteMasked(moving.Height, moving.Width, values,
            new HeightGridRegion(0, 0, moving.Height, moving.Width), mask);
        if (!statistics.Success)
            throw new InvalidDataException($"trackedRoi '{roi.Id}' height statistics failed: {statistics.Message}");
        return statistics;
    }

    private static VerificationMark? ReadVerificationMark(
        C3DHeightImageAlignmentRunnerSpecification specification, TranslationLimits? primaryLimits, JsonSerializerOptions options)
    {
        var value = specification.VerificationMark;
        if (value.ValueKind == JsonValueKind.Undefined) return null;
        if (value.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("verificationMark must be an object.");
        if (primaryLimits is null)
            throw new InvalidDataException("verificationMark requires primary translationLimits.");
        if (!double.IsFinite(specification.MinimumCandidateMarginPercent) || specification.MinimumCandidateMarginPercent <= 0d)
            throw new InvalidDataException("verificationMark requires a positive minimumCandidateMarginPercent.");

        try
        {
            var mark = value.Deserialize<VerificationMarkSpecification>(options)!;
            if (string.IsNullOrWhiteSpace(mark.SelectionId) || string.IsNullOrWhiteSpace(specification.SelectionId)
                || string.Equals(mark.SelectionId.Trim(), specification.SelectionId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Primary and verification mark selection IDs must be nonempty and distinct.");
            }

            var limits = ReadTranslationLimits(mark.TranslationLimits, options)
                ?? throw new InvalidDataException("translationLimits is required.");
            return new VerificationMark(mark.SelectionId.Trim(),
                new ToolRecipeGridRectangle(mark.TemplateRow, mark.TemplateColumn, mark.TemplateRowCount, mark.TemplateColumnCount), limits);
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException)
        {
            throw new InvalidDataException($"verificationMark is invalid: {exception.Message}", exception);
        }
    }

    private static void ValidateTaughtMarks(ToolRecipeGridRectangle primary, ToolRecipeGridRectangle mark, int width, int height)
    {
        var errors = ToolRecipeGridRectangleGeometry.Validate(primary, width, height);
        if (errors.Count > 0) throw new InvalidDataException($"Primary mark is invalid: {string.Join(", ", errors)}.");
        errors = ToolRecipeGridRectangleGeometry.Validate(mark, width, height);
        if (errors.Count > 0) throw new InvalidDataException($"Verification mark is invalid: {string.Join(", ", errors)}.");
        if (Overlaps((primary.Column, primary.Row, primary.ColumnCount, primary.RowCount),
                (mark.Column, mark.Row, mark.ColumnCount, mark.RowCount)))
        {
            throw new InvalidDataException("Primary and verification mark taught regions overlap.");
        }
    }

    private static string[] VerifyIndependentMark(C3DHeightImageAlignmentInput primary, C3DHeightImageAlignmentArtifact output, VerificationMark mark, Session review)
    {
        review.Failure = "확인 마크 검출 실패";
        var verification = C3DHeightImageAlignmentAdapter.Evaluate(primary with
        {
            TemplateSelection = mark.Selection,
            SelectionId = mark.SelectionId,
            OutputEntityId = primary.OutputEntityId + ".verification-mark"
        });
        var subject = $"Verification mark '{mark.SelectionId}'";
        if (verification.Result.Status != ResultStatus.Pass || verification.Output is not { } marksOutput)
            throw new InvalidDataException($"{subject} failed: {verification.Result.Message}");

        review.Secondary = marksOutput;
        review.Failure = "확인 마크 이동 범위 초과";
        var pose = marksOutput.Pose;
        RequireTranslationInRange("X", pose.TranslationX, mark.Limits.MinX, mark.Limits.MaxX, subject);
        RequireTranslationInRange("Y", pose.TranslationY, mark.Limits.MinY, mark.Limits.MaxY, subject);
        var main = output.Pose;
        if (Overlaps((main.BoundingX, main.BoundingY, main.BoundingWidth, main.BoundingHeight),
                (pose.BoundingX, pose.BoundingY, pose.BoundingWidth, pose.BoundingHeight)))
        {
            review.Failure = "마크 검출 영역 중복";
            throw new InvalidDataException($"{subject} moving detection overlaps the primary mark detection.");
        }
        review.SecondaryAccepted = true;
        if (review.RequireIdenticalTranslation && (pose.TranslationX != main.TranslationX || pose.TranslationY != main.TranslationY
            || main.RotationDegrees != 0d || pose.RotationDegrees != 0d || main.Scale != 1d || pose.Scale != 1d))
        {
            review.Failure = pose.TranslationX != main.TranslationX || pose.TranslationY != main.TranslationY
                ? "X·Y 이동량 불일치"
                : "회전 또는 배율 불일치";
            throw new InvalidDataException(FormattableString.Invariant(
                $"Identical translation required at zero rotation and unit scale. Primary=({main.TranslationX:R},{main.TranslationY:R}) px, verification=({pose.TranslationX:R},{pose.TranslationY:R}) px."));
        }

        var diagnostics = marksOutput.Diagnostics;
        var selection = mark.Selection;
        return [
            FormattableString.Invariant($"VerificationMark|status={verification.Result.Status}|selection={marksOutput.SelectionId}|output={marksOutput.OutputEntityId}|sha256={marksOutput.ContentSha256}|template={selection.Row},{selection.Column},{selection.RowCount},{selection.ColumnCount}"),
            FormattableString.Invariant($"VerificationMarkPose|translation={pose.TranslationX:R},{pose.TranslationY:R}|rotation={pose.RotationDegrees:R}|scale={pose.Scale:R}|center={pose.CenterX:R},{pose.CenterY:R}|bounds={pose.BoundingX:R},{pose.BoundingY:R},{pose.BoundingWidth:R},{pose.BoundingHeight:R}"),
            FormattableString.Invariant($"VerificationMarkDiagnostics|candidates={diagnostics.CandidateCount}|best={diagnostics.BestScorePercent:R}|second={diagnostics.SecondScorePercent:R}|margin={diagnostics.ScoreMarginPercent:R}|marginMinPercent={diagnostics.MinimumCandidateMarginPercent:R}"),
            mark.Limits.FormatReportLine("VerificationMarkTranslationLimits")
        ];
    }

    private static bool Overlaps((double X, double Y, double Width, double Height) first,
        (double X, double Y, double Width, double Height) second) =>
        first.X < second.X + second.Width && second.X < first.X + first.Width
        && first.Y < second.Y + second.Height && second.Y < first.Y + first.Height;

    private static TranslationLimits? ReadTranslationLimits(JsonElement value, JsonSerializerOptions options)
    {
        if (value.ValueKind == JsonValueKind.Undefined) return null;
        if (value.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("translationLimits must be an object with minX, maxX, minY and maxY.");

        var limits = value.Deserialize<TranslationLimits>(options);
        if (!double.IsFinite(limits.MinX) || !double.IsFinite(limits.MaxX)
            || !double.IsFinite(limits.MinY) || !double.IsFinite(limits.MaxY))
        {
            throw new InvalidDataException("translationLimits minX, maxX, minY and maxY must be finite numbers in pixels.");
        }
        if (limits.MinX > limits.MaxX || limits.MinY > limits.MaxY)
            throw new InvalidDataException("translationLimits requires minX <= maxX and minY <= maxY.");

        return limits;
    }

    private static void RequireTranslationInRange(string axis, double value, double minimum, double maximum, string subject = "Alignment")
    {
        if (!double.IsFinite(value) || value < minimum || value > maximum)
        {
            throw new InvalidDataException(FormattableString.Invariant(
                $"{subject} translation {axis}={value:R} px is outside the inclusive limits [{minimum:R}, {maximum:R}] px."));
        }
    }

    public readonly record struct TranslationLimits
    {
        public required double MinX { get; init; }
        public required double MaxX { get; init; }
        public required double MinY { get; init; }
        public required double MaxY { get; init; }

        public string FormatReportLine(string prefix = "TranslationLimits") => FormattableString.Invariant(
            $"{prefix}|unit=px|minX={MinX:R}|maxX={MaxX:R}|minY={MinY:R}|maxY={MaxY:R}");
    }

    public sealed record VerificationMark(string SelectionId, ToolRecipeGridRectangle Selection, TranslationLimits Limits);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed class PoseAgreementPolicy
    {
        public required double MaxResidualPixels { get; init; }
        public required double MaxAngleDifferenceDegrees { get; init; }
        public required double MinBaselinePixels { get; init; }
        public required double MinRegionIntersectionOverUnion { get; init; }
        public required double MinFiniteFraction { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TargetCell? ExpectedTargetCell { get; init; }
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed class TargetCell
    {
        public required string RoiId { get; init; }
        public required string MovingSha256 { get; init; }
        public required int Column { get; init; }
        public required int Row { get; init; }
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed class TrackedRoiSpecification
    {
        public required string Id { get; init; }
        public RoiCorner[]? Corners { get; init; }
        public RoiCorner[]? Polygon { get; init; }
        public RoiCircle? Circle { get; init; }
        public bool MeasureHeight { get; init; }
        public int MinimumFiniteSamples { get; init; } = 1;

        public GridPoint[] ReferencePoints() => Circle is { } c
            ? [new GridPoint(c.X, c.Y)]
            : (Polygon ?? Corners!).Select(p => new GridPoint(p.X, p.Y)).ToArray();
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public readonly record struct RoiCircle
    {
        public required double X { get; init; }
        public required double Y { get; init; }
        public required double Radius { get; init; }
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public readonly record struct RoiCorner
    {
        public required double X { get; init; }
        public required double Y { get; init; }
    }

    private sealed class VerificationMarkSpecification
    {
        public required string? SelectionId { get; init; }
        public required int TemplateRow { get; init; }
        public required int TemplateColumn { get; init; }
        public required int TemplateRowCount { get; init; }
        public required int TemplateColumnCount { get; init; }
        public required JsonElement TranslationLimits { get; init; }
    }

    private static C3DHeightFieldSnapshot LoadSource(
        C3DHeightImageAlignmentRunnerSource? source,
        string label)
    {
        if (source is null || string.IsNullOrWhiteSpace(source.Path) || source.Width <= 0 || source.Height <= 0)
        {
            throw new InvalidDataException($"Height-image alignment {label} source is missing.");
        }

        return C3DHeightFieldSnapshot.LoadVerified(
            source.Path,
            source.EntityId,
            source.Unit,
            source.FrameId,
            source.ByteLength,
            source.ContentSha256,
            source.Width,
            source.Height);
    }

    public const string RecordSchema = "3d-grid-tracking/1";

    // Both sources are independently loaded and verified by the caller before this comparison.
    // Paths are locators. The ordered reference/moving roles and all their identities must agree.
    public static JsonObject Dependencies(C3DHeightImageAlignmentRunnerSpecification spec)
    {
        var data = JsonSerializer.SerializeToNode(spec)!.AsObject();
        data[nameof(spec.Reference)]!.AsObject().Remove(nameof(spec.Reference.Path));
        data[nameof(spec.Moving)]!.AsObject().Remove(nameof(spec.Moving.Path));
        return data;
    }

    public static JsonElement ReadCheckedRecord(C3DHeightImageAlignmentRunnerSpecification spec, string path, string expected)
    {
        var review = new Session { NewReportOnly = true };
        var input = Prepare(spec, review);
        try
        {
            var data = ReadPinnedRecord(spec, path, expected);
            ReadHistory(data, review, input);
            return data;
        }
        catch (Exception error) when (error is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException("Invalid tracking record.", error);
        }
    }

    private static JsonElement ReadPinnedRecord(C3DHeightImageAlignmentRunnerSpecification spec, string path, string expected)
    {
        var bytes = File.ReadAllBytes(path);
        var sha = Convert.ToHexString(SHA256.HashData(bytes));
        if (!string.Equals(sha, expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Tracking record digest mismatch.");

        using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !Matches("schema", RecordSchema) || !Matches("sdk", VisionSdkHeightMapInspection.PackageSourceCommit)
            || !Matches("alignmentVersion", C3DHeightImageAlignmentArtifact.ContractVersion)
            || !root.TryGetProperty("dependencies", out var dependencies)
            || !JsonElement.DeepEquals(dependencies, JsonSerializer.SerializeToElement(Dependencies(spec))))
            throw new InvalidDataException("Tracking dependencies changed. Run alignment explicitly to create a new record.");

        if (!root.TryGetProperty("roles", out var roles) || roles.ValueKind != JsonValueKind.Object
            || !roles.TryGetProperty("anchor", out var anchor) || anchor.ValueKind != JsonValueKind.String
            || anchor.GetString() != spec.SelectionId)
            throw new InvalidDataException("Tracking anchor mismatch.");
        return root.Clone();

        bool Matches(string name, string value) =>
            root.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String && field.GetString() == value;
    }
}

public sealed class C3DHeightImageAlignmentRunnerSpecification
{
    public string StepId { get; set; } = "";
    public string SelectionId { get; set; } = "";
    public string OutputEntityId { get; set; } = "";
    public C3DHeightImageAlignmentMode Mode { get; set; }
    public C3DHeightImageAlignmentRunnerSource Reference { get; set; } = new();
    public C3DHeightImageAlignmentRunnerSource Moving { get; set; } = new();
    public int TemplateRow { get; set; }
    public int TemplateColumn { get; set; }
    public int TemplateRowCount { get; set; }
    public int TemplateColumnCount { get; set; }
    public double SearchScoreMinimum { get; set; }
    public double AcceptanceScoreMinimumPercent { get; set; }
    public double MinimumCandidateMarginPercent { get; set; }
    public int AngleMinimumDegrees { get; set; }
    public int AngleMaximumDegrees { get; set; }
    public double AngleStepDegrees { get; set; }
    public double RansacReprojectionThreshold { get; set; } = 3d;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement TranslationLimits { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement VerificationMark { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement TrackedRoi { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement PoseAgreement { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RequireIdenticalTranslation { get; set; }
}

public sealed class C3DHeightImageAlignmentRunnerSource
{
    public string Path { get; set; } = "";
    public string EntityId { get; set; } = "";
    public string Unit { get; set; } = "";
    public string FrameId { get; set; } = "";
    public long ByteLength { get; set; }
    public string ContentSha256 { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
}
