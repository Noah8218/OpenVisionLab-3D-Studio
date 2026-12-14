using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Tools;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

public static class SurfacePoseReviewReport
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        WriteIndented = true
    };

    private sealed record WorkPoint(string Id, int VertexIndex, string? SelectionId);
    private sealed record Truth(int SchemaVersion, string Origin, string EvidenceId, string Direction, string Mode,
        string ModelFileSha256, string SceneFileSha256, string ExecutionFileSha256,
        string ModelContentSha256, string SceneContentSha256, string ExecutionContentSha256,
        string ModelSourceSha256, string SceneRootSha256, string? RecipeSha256, string? CalibrationId,
        string Unit, string SourceFrameId, string TargetFrameId, double? RetainFraction, double[] Matrix,
        double MaximumTranslation, double MaximumRotationDegrees, double MaximumWorkPointError, WorkPoint[] WorkPoints);

    public static void WriteTruth(string path, string modelPath, string scenePath, string executionPath,
        double? retainFraction, string truthPath, string? recipePath)
    {
        if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || Path.Exists(path))
            throw new IOException("A new comparison report is required.");
        using var input = File.OpenRead(truthPath);
        var truthSha256 = Convert.ToHexString(SHA256.HashData(input));
        input.Position = 0;
        var truth = JsonSerializer.Deserialize<Truth>(input, Options);
        if (truth is not { SchemaVersion: 1, Origin: "synthetic" or "declared", Direction: "model-to-scene" }
            || !RunRecordHistoryAnalysis.ValidId(truth.EvidenceId) || truth.RetainFraction != retainFraction
            || truth.Unit is not ("mm" or "m" or "cm" or "in" or "µm" or "μm" or "um")
            || truth.WorkPoints.Length == 0 || truth.Matrix.Length != 16 || truth.Matrix.Any(v => !double.IsFinite(v))
            || truth.Matrix[12] != 0 || truth.Matrix[13] != 0 || truth.Matrix[14] != 0 || truth.Matrix[15] != 1)
            throw new InvalidDataException("Specify a model-to-scene rigid pose and identified Cartesian work points.");

        var model = LoadPinned(modelPath, truth.ModelFileSha256, SurfaceModelArtifactStore.Load);
        var scene = LoadPinned(scenePath, truth.SceneFileSha256, PreparedSceneArtifactStore.Load);
        var execution = LoadPinned(executionPath, truth.ExecutionFileSha256, SurfaceMatchExecutionArtifactStore.Load);
        if (truth.ModelContentSha256 != model.ContentSha256 || truth.SceneContentSha256 != scene.ContentSha256
            || truth.ExecutionContentSha256 != execution.ContentSha256 || truth.ModelSourceSha256 != model.SourceContentSha256
            || truth.SceneRootSha256 != scene.SourceQuality.Source.RootSourceSha256
            || truth.SourceFrameId != model.FrameId || truth.TargetFrameId != scene.FrameId
            || truth.Unit != model.Unit || truth.Unit != scene.Unit || model.CoordinateConvention != scene.CoordinateConvention)
            throw new InvalidDataException("The reference does not identify this execution, model and scene.");

        var points = ResolveWorkPoints(truth, model, recipePath);
        var m = truth.Matrix;
        var reference = new RigidPose3D(truth.Unit, truth.SourceFrameId, truth.TargetFrameId,
            m[0], m[1], m[2], m[4], m[5], m[6], m[8], m[9], m[10], m[3], m[7], m[11]);
        var review = SurfacePoseReview.Evaluate(model, scene, execution, retainFraction);
        var seed = execution.PoseResult;
        var initial = Compare(seed.Pose!);
        var candidate = Compare(review.Candidate);
        var symmetry = model.Symmetry?.Kind ?? SurfaceModelSymmetryDeclaration.NoneKind;
        var noWorse = candidate.Translation <= initial.Translation && candidate.RotationDegrees <= initial.RotationDegrees
            && candidate.WorkPointErrors.Zip(initial.WorkPointErrors).All(pair => pair.First <= pair.Second);
        var report = new
        {
            schemaVersion = 1, diagnosticOnly = true, automaticApplication = false, sixDofQualified = false,
            sdk = VisionSdkHeightMapInspection.PackageVersion, truthSha256, reference = truth,
            model.SourceEntityId, sceneSourceEntityId = scene.SourceQuality.Source.EntityId,
            model.CoordinateConvention, poseSha256 = seed.ContentSha256,
            symmetry, review.StopReason, review.AcceptedIterations, review.ComparedCandidates,
            review.Ambiguous, review.ReferenceAgrees, review.FullFitImproved, review.CanReviewImprovement,
            review.InitialTrimmedRmse, review.TrimmedRmse, noReferenceErrorIncreased = noWorse,
            eligibleForReview = review.CanReviewImprovement && candidate.WithinReferenceLimits
                && noWorse && symmetry == SurfaceModelSymmetryDeclaration.NoneKind,
            seed = Describe(seed.Pose!, seed.Coverage, initial),
            candidate = Describe(review.Candidate, review.Coverage, candidate)
        };
        InspectionRunRecordReports.WriteAtomically(path, writer => writer.Write(JsonSerializer.Serialize(report, Options)), overwrite: false);

        SurfacePoseError Compare(RigidPose3D pose) => SurfacePoseReview.CompareToReference(reference, pose, points,
            truth.MaximumTranslation, truth.MaximumRotationDegrees, truth.MaximumWorkPointError);

        object Describe(RigidPose3D pose, SurfaceCoverageEvaluation coverage, SurfacePoseError error) => new
        {
            matrix = pose.ToRowMajor4X4(), coverage.InlierRmse, coverage.MatchedModelSampleCount, coverage.ModelSampleCount,
            error.RotationDegrees, error.Translation, error.MaximumWorkPointError, error.WithinReferenceLimits,
            points = truth.WorkPoints.Select((p, i) => new { p.Id, p.VertexIndex, p.SelectionId, position = points[i], error = error.WorkPointErrors[i] })
        };
    }

    private static T LoadPinned<T>(string path, string expected, Func<string, T> load)
    {
        using var stream = File.OpenRead(path);
        if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Pose review file changed.");
        return load(path);
    }

    private static SurfaceModelPoint3[] ResolveWorkPoints(Truth truth, SurfaceModelArtifact model, string? recipePath)
    {
        ToolRecipeDocument? recipe = null;
        if (truth.Mode == "RecipeBoxCenters" && recipePath is not null && model.SourceFormat == "C3D")
        {
            recipe = ToolRecipeDocumentStore.Load(recipePath, out var digest);
            var source = recipe.Source;
            if (truth.RecipeSha256 != digest || source.Format != model.SourceFormat || source.Id != model.SourceEntityId
                || source.ContentSha256 != model.SourceContentSha256 || source.Unit != model.Unit || source.FrameId != model.FrameId
                || source.GridWidth is not > 0 || source.GridHeight is not > 0 || source.ByteLength is not > 0
                || source.MeasurementEvidence is not { State: HeightMeasurementEvidenceState.CalibratedPhysical, ExpiresAtUtc: not null } calibration
                || calibration.CalibrationId != truth.CalibrationId)
                throw new InvalidDataException("A source-bound calibrated recipe in the model frame is required.");
            var path = Path.GetFullPath(source.Path, Path.GetDirectoryName(Path.GetFullPath(recipePath))!);
            C3DHeightFieldSnapshot.LoadVerified(path, source.Id, source.Unit, source.FrameId, source.ByteLength.Value,
                model.SourceContentSha256, source.GridWidth.Value, source.GridHeight.Value);
        }
        else if (truth.Mode != "ModelVertices" || model.SourceFormat != "STL"
            || recipePath is not null || truth.RecipeSha256 is not null || truth.CalibrationId is not null)
            throw new InvalidDataException("Model work points and recipe box centers are distinct bindings.");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var vertices = new HashSet<int>();
        var selections = new HashSet<string>(StringComparer.Ordinal);
        var points = new List<SurfaceModelPoint3>();
        foreach (var point in truth.WorkPoints)
        {
            if (point is null || !RunRecordHistoryAnalysis.ValidId(point.Id) || !ids.Add(point.Id)
                || point.VertexIndex < 0 || point.VertexIndex >= model.Points.Length || !vertices.Add(point.VertexIndex)
                || recipe is null && point.SelectionId is not null)
                throw new InvalidDataException("Invalid work point or vertex identity.");
            var vertex = model.Points[point.VertexIndex];
            if (recipe is not null)
            {
                var selection = recipe.Selections?.SingleOrDefault(s => s.Id == point.SelectionId);
                // The stored center must already be the named model point. Never reinterpret a display grid pick as XYZ.
                if (selection is not { Kind: ToolRecipeSelectionKinds.OrientedBox3D, OrientedBox3D.Center: { } center }
                    || !selections.Add(selection.Id) || selection.RootSourceId != model.SourceEntityId || selection.FrameId != model.FrameId
                    || selection.SourceBinding.Format != model.SourceFormat || selection.SourceBinding.ContentSha256 != model.SourceContentSha256
                    || selection.SourceBinding.GridWidth != recipe.Source.GridWidth || selection.SourceBinding.GridHeight != recipe.Source.GridHeight
                    || center.X != vertex.X || center.Y != vertex.Y || center.Z != vertex.Z)
                    throw new InvalidDataException("Recipe work point does not match the named model vertex.");
            }
            points.Add(vertex);
        }
        return points.ToArray();
    }

    public static void Write(
        string path, SurfaceModelArtifact model, PreparedSceneArtifact scene,
        SurfaceMatchExecutionArtifact execution, double? retainFraction)
    {
        var review = SurfacePoseReview.Evaluate(model, scene, execution, retainFraction);
        var seed = execution.PoseResult;
        var initial = seed.Pose!;
        var unit = model.Unit switch
        {
            "mm" or "m" or "cm" or "in" or "um" or "µm" or "μm" => model.Unit,
            _ => "원본 단위"
        };
        var reason = review.Ambiguous switch
        {
            _ when review.Coverage.InlierRmse > seed.Coverage.InlierRmse => "전체 대응점 RMSE 증가",
            true => "정렬 후보가 여러 개",
            null => "다른 정렬 후보 비교 미완료",
            _ when !review.ReferenceAgrees => "대체 탐색 결과와 불일치",
            _ when review.CanReviewImprovement => "전체 대응점 RMSE 감소",
            _ => "전체 대응점 RMSE 개선 기준 미충족"
        };
        var alternative = review.Ambiguous switch { true => "복수 후보", false => "동등 후보 없음", _ => "비교 미완료" };
        var retained = retainFraction is null ? "절사 없음" : $"절사 후 유지 비율 {F(retainFraction)} · {review.RetainedCount}개";
        var stop = review.StopReason switch
        {
            "NoImprovement" => "추가 개선 없음",
            "AlignmentRejected" => "정합 실패",
            "BoundsRejected" => "탐색 범위 초과",
            "InsufficientCorrespondences" => "대응점 부족",
            "IterationLimit" => "반복 상한 도달",
            _ => "정밀화 중단"
        };
        var selection = model.SurfaceSelection is { } selected
            ? $"원본 삼각형 {selected.SourceTriangleCount}개 중 {selected.RetainedSourceTriangleIndices.Length}개 사용"
            : "별도 선택 기록 없음";
        var html = $$"""
            <!doctype html>
            <html lang="ko"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <title>3D 정렬 보정안 비교</title>
            <style>
            body{max-width:900px;margin:3em auto;padding:0 1.3em;color:#172d39;word-break:keep-all;font:16px/1.6 'Malgun Gothic',sans-serif}
            h1{font-size:1.65em}h2{font-size:1.16em;margin-top:1.7em}strong{color:#00615d}
            table{width:100%;border-collapse:collapse;font-variant-numeric:tabular-nums}td,th{padding:.55em;border-bottom:1px solid #cbd7db;text-align:right;overflow-wrap:anywhere}
            th:first-child{text-align:left;width:33%}thead{background:#edf4f4}code{overflow-wrap:anywhere}summary{cursor:pointer}p,details{margin:.8em 0}
            span[title]{white-space:nowrap} .axis{display:inline-block} .axis+.axis:before{content:", "}
            @media(max-width:640px){body{margin:1.5em auto;padding:0 1em;font-size:14px}th,td{padding:.5em .15em}td{font-size:13px}
            .axis{display:block}.axis+.axis:before{content:""}h1{font-size:1.45em} }
            </style>
            <main><h1>3D 정렬 보정안 비교</h1>
            <strong>{{(review.CanReviewImprovement ? "개선 후보 · 검토 필요" : "초기 자세 유지")}}</strong>
            <p>{{reason}} · 검사 판정 및 ROI 변경 없음</p>
            <table><thead><tr><th>항목</th><th>초기 자세</th><th>정렬 보정안</th></tr></thead><tbody>
            <tr><th>대응점 / 모델 표본</th><td>{{Support(seed.Coverage)}}</td><td>{{Support(review.Coverage)}}</td></tr>
            <tr><th>전체 대응점 RMSE ({{unit}})</th><td>{{F(seed.Coverage.InlierRmse)}}</td><td>{{F(review.Coverage.InlierRmse)}}</td></tr>
            <tr><th>선별한 대응점 RMSE ({{unit}})</th><td>{{F(review.InitialTrimmedRmse)}}</td><td>{{F(review.TrimmedRmse)}}</td></tr>
            <tr><th>이동 X, Y, Z ({{unit}})</th><td>{{Translation(initial)}}</td><td>{{Translation(review.Candidate)}}</td></tr>
            <tr><th>회전각 (°)</th><td>{{F(initial.RotationAngleDegrees)}}</td><td>{{F(review.Candidate.RotationAngleDegrees)}}</td></tr>
            </tbody></table>
            <h2>다른 정렬 후보 검색</h2>
            <p>{{alternative}} · 평가 {{review.ComparedCandidates}}개 · 상한 {{SurfacePoseReview.ComparisonBudget}}개</p>
            <p>저장 범위 내 동일 대응점 수 · RMSE 차이 ≤ {{F(seed.Parameters.MaximumCorrespondenceDistance)}} {{unit}}</p>
            <h2>모델과 장면</h2>
            <p>{{selection}} · 장면 표본 {{scene.Samples.Length}}개<br>저장된 초기 자세와 일치 · 레시피 ROI 정보 없음</p>
            <details><summary>정밀화 조건과 변환 행렬</summary>
            <p>최소 대응점 {{seed.Parameters.MinimumMatchedSampleCount}}개 · {{retained}}<br>
            최소 RMSE 개선량 {{F(SurfacePoseReview.MinimumImprovement)}} {{unit}}<br>
            정밀화 {{review.AcceptedIterations}}회 · {{stop}}<br>Vision3D {{VisionSdkHeightMapInspection.PackageVersion}}</p>
            <p>모델 → 장면 · 행 우선 4 × 4</p><code>{{Matrix(initial)}}</code><hr><code>{{Matrix(review.Candidate)}}</code></details>
            <details><summary>입력과 좌표계 SHA-256</summary>
            <p>모델 원본 <code>{{model.SourceContentSha256}}</code><br>모델 <code>{{model.ContentSha256}}</code><br>
            장면 원본 <code>{{scene.SourceQuality.Source.RootSourceSha256}}</code><br>장면 <code>{{scene.ContentSha256}}</code><br>
            모델 좌표계 <code>{{Hash(model.FrameId)}}</code><br>장면 좌표계 <code>{{Hash(scene.FrameId)}}</code><br>
            초기 자세 <code>{{seed.ContentSha256}}</code><br>실행 <code>{{execution.ContentSha256}}</code></p></details>
            </main></html>
            """;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        InspectionRunRecordReports.WriteAtomically(path, writer => writer.Write(html), overwrite: false);
    }

    private static string F(double? value) => value is null ? "—"
        : FormattableString.Invariant($"<span title=\"{value:R}\">{value:G6}</span>");
    private static string Support(SurfaceCoverageEvaluation c) => $"{c.MatchedModelSampleCount} / {c.ModelSampleCount}";
    private static string Translation(RigidPose3D p) =>
        $"<span class=axis>{F(p.TranslationX)}</span><span class=axis>{F(p.TranslationY)}</span><span class=axis>{F(p.TranslationZ)}</span>";
    private static string Matrix(RigidPose3D p) => string.Join("<br>", p.ToRowMajor4X4().Chunk(4).Select(row => string.Join(" ", row.Select(v => F(v)))));
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
