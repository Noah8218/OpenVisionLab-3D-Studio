using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using VisionSdkHeightMapInspection = OpenVisionLab.ThreeD.Tools.VisionSdkHeightMapInspection;
using OpenVisionLab.Vision3D.FeatureExtraction;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

/// <summary>Two independently bound binary STLs, already expressed in the same registered frame.</summary>
public static class MeshCoverageReport
{
    private sealed record Binding(string Role, string Sha256, long ByteLength, string FrameId, string Unit);
    private sealed record Plan(int SchemaVersion, string RegistrationId, Binding Nominal, Binding Actual,
        double MaximumDistance, double MaximumNormalAngleDegrees, double MinimumBoundaryClearance,
        double MinimumCoverageRatio, double UnitLengthTolerance, double MinimumAlignmentCosine);
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };

    public static void Write(string planPath, string nominalPath, string actualPath, string output)
    {
        bool html = output.EndsWith(".html", StringComparison.OrdinalIgnoreCase);
        if ((!html && !output.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) || Path.Exists(output))
            throw new IOException("Expected a new report.");
        if (new FileInfo(planPath).Length > 65536) throw new InvalidDataException("Oversize comparison plan.");
        var bytes = File.ReadAllBytes(planPath);
        var plan = JsonSerializer.Deserialize<Plan>(bytes, Json);
        if (plan is not { SchemaVersion: 1, Nominal.Role: "Nominal", Actual.Role: "Actual" }
            || !RunRecordHistoryAnalysis.ValidId(plan.RegistrationId)
            || !RunRecordHistoryAnalysis.ValidId(plan.Nominal.FrameId) || plan.Nominal.FrameId != plan.Actual.FrameId
            || plan.Nominal.Unit is not ("mm" or "m" or "cm" or "um" or "in") || plan.Nominal.Unit != plan.Actual.Unit
            || plan.MinimumAlignmentCosine is <= 0 or > 1 || plan.UnitLengthTolerance is < 0 or >= 1)
            throw new InvalidDataException("Check mesh roles and common frame.");
        var nominal = Read(nominalPath, plan.Nominal, plan);
        var actual = Read(actualPath, plan.Actual, plan);
        var options = new MeshCoverageOptions
        {
            MaximumDistance = plan.MaximumDistance, MaximumNormalAngleDegrees = plan.MaximumNormalAngleDegrees,
            MinimumBoundaryClearance = plan.MinimumBoundaryClearance, MinimumCoverageRatio = plan.MinimumCoverageRatio
        };
        var result = new MeshCoverageTool().Execute(nominal.Faces, actual.Faces, options);
        if (!result.Success) throw new InvalidDataException($"Mesh comparison failed: {result.Status}.");
        bool normalsAgree = nominal.Quality.State == DeclaredMeshNormalQualityState.Valid
            && actual.Quality.State == DeclaredMeshNormalQualityState.Valid;
        // No sign survives a conflict between a stored facet normal and the computed winding.
        object Direction(MeshCoverageDirection direction) => new
        {
            direction.TotalArea, direction.MatchedArea, direction.UnmatchedArea, direction.BoundaryArea,
            direction.CoverageRatio, direction.MatchedCount, direction.UnmatchedCount, direction.BoundaryCount,
            direction.TooFarArea, direction.NormalMismatchArea, direction.AmbiguousArea,
            unresolvedSignCount = normalsAgree ? direction.UnresolvedSignCount : direction.Probes.Count,
            signResolvedArea = normalsAgree ? direction.SignResolvedArea : 0,
            probes = direction.Probes.Select(p => new
            {
                p.SourceTriangleIndex, p.SampleIndex, p.Position, p.Weight, p.TargetTriangleIndex, p.ClosestPoint,
                p.Distance, signedDistance = normalsAgree ? p.SignedDistance : null, p.NormalAngleDegrees,
                boundaryClearance = double.IsFinite(p.BoundaryClearance) ? (double?)p.BoundaryClearance : null,
                status = p.Status.ToString()
            })
        };
        var report = new
        {
            schemaVersion = 1, diagnosticOnly = true, semantics = MeshCoverageTool.Semantics, sampling = "three-interior-probes-per-face",
            sdk = VisionSdkHeightMapInspection.PackageVersion, planSha256 = Convert.ToHexString(SHA256.HashData(bytes)),
            plan, nominalNormals = nominal.Quality.State.ToString(), actualNormals = actual.Quality.State.ToString(),
            areaUnit = plan.Nominal.Unit + "²", normalsAgree, result.MeetsMinimumCoverage,
            missingArea = result.NominalToActual.GapArea, extraArea = result.ActualToNominal.ExcessArea,
            nominalToActual = Direction(result.NominalToActual), actualToNominal = Direction(result.ActualToNominal)
        };
        InspectionRunRecordReports.WriteAtomically(output, writer => writer.Write(html
            ? Render(result, plan, normalsAgree)
            : JsonSerializer.Serialize(report, Json)), overwrite: false);
    }

    private static string Render(MeshCoverageResult result, Plan plan, bool normalsAgree)
    {
        static string N(double number) => number.ToString("G6", CultureInfo.InvariantCulture);
        static string P(double fraction) => fraction.ToString("0.##%", CultureInfo.InvariantCulture);
        static string Row(string label, MeshCoverageDirection d, bool normals) =>
            $"<tr><th scope=\"row\">{label}</th><td data-name=\"대응률\">{P(d.CoverageRatio)}</td><td data-name=\"전체\">{N(d.TotalArea)}</td>"
            + $"<td data-name=\"대응\">{N(d.MatchedArea)}</td><td data-name=\"거리 초과\">{N(d.TooFarArea)}</td><td data-name=\"경계\">{N(d.BoundaryArea)}</td>"
            + $"<td data-name=\"법선 불일치\">{N(d.NormalMismatchArea)}</td><td data-name=\"후보 중복\">{N(d.AmbiguousArea)}</td><td data-name=\"부호 확인\">{N(normals ? d.SignResolvedArea : 0)}</td></tr>";
        var a = result.NominalToActual;
        var b = result.ActualToNominal;
        var area = plan.Nominal.Unit + "²";
        return $$"""
            <!doctype html><html lang="ko"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'">
            <title>메시 비교</title><style>
            *{box-sizing:border-box}body{max-width:1120px;margin:3em auto;padding:0 1.25em;color:#213543;word-break:keep-all;font:15px/1.55 "Malgun Gothic",sans-serif}
            h1{font-size:1.65em}h2{font-size:1.15em;margin:2em 0 .6em}p{color:#4a6172}strong{color:#075e58}
            .summary{display:flex;flex-wrap:wrap;gap:1em 3em;border-block:1px solid #bdcdd3;padding:1em 0}
            b{font-size:1.36em;display:block;font-variant-numeric:tabular-nums}table{border-collapse:collapse;width:100%;font-variant-numeric:tabular-nums}
            th,td{padding:.65em .4em;text-align:right;border-bottom:1px solid #dce3e6}th:first-child{text-align:left}thead{background:#e9f2f4}
            @media(max-width:900px){body{font-size:14px;margin:1.5em auto}table,tbody{display:block}thead{display:none}tr{display:grid;grid-template-columns:1fr 1fr;gap:0 1em;margin:1em 0}
            th{grid-column:1/-1;background:#e9f2f4}td{display:flex;flex-wrap:wrap;justify-content:space-between;gap:.3em}
            td:before{content:attr(data-name);color:#4a6172} }
            @media(max-width:480px){tr{grid-template-columns:1fr}.summary{gap:1em} }
            </style><main><h1>메시 비교</h1>
            <p>거리 상한 {{N(plan.MaximumDistance)}} {{plan.Nominal.Unit}} · 법선 각도 상한 {{N(plan.MaximumNormalAngleDegrees)}}° · 경계 제외 폭 {{N(plan.MinimumBoundaryClearance)}} {{plan.Nominal.Unit}}</p>
            <div class="summary"><span>누락 면적<b>{{N(a.GapArea)}} {{area}}</b></span><span>초과 면적<b>{{N(b.ExcessArea)}} {{area}}</b></span>
            <span>최소 대응률 {{P(plan.MinimumCoverageRatio)}}<b>{{(result.MeetsMinimumCoverage ? "양방향 충족" : "기준 미달")}}</b></span></div>
            <h2>방향별 면적 ({{area}})</h2>
            <table><thead><tr><th>방향</th><th>대응률</th><th>전체</th><th>대응</th><th>거리 초과</th><th>경계</th><th>법선 불일치</th><th>후보 중복</th><th>부호 확인</th></tr></thead>
            <tbody>{{Row("기준 → 측정", a, normalsAgree)}}{{Row("측정 → 기준", b, normalsAgree)}}</tbody></table>
            <p>삼각형당 3점 기준 · 대응률 분모에 경계 포함</p>
            {{(!normalsAgree ? "<strong>파일 법선 확인 필요 · 거리 부호 제외</strong>" : "")}}
            </main></html>
            """;
    }

    private static (List<MeshTriangle> Faces, DeclaredMeshNormalQualityResult Quality) Read(string path, Binding binding, Plan plan)
    {
        if (binding.ByteLength is < 134 or > 84 + 50 * MeshCoverageTool.MaximumTriangleCount || new FileInfo(path).Length != binding.ByteLength
            || !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(binding.Sha256))
            throw new InvalidDataException("Invalid binary STL identity or size.");
        static ThreeDPoint Point(Vector3 p) => new(p.X, p.Y, p.Z);
        List<MeshTriangle> faces = [];
        List<ThreeDPoint> vertices = [], normals = [];
        var info = BinaryStlInspectionReader.Scan(path, (index, face) =>
        {
            var tri = new MeshTriangle(index, Point(face.A), Point(face.B), Point(face.C));
            faces.Add(tri);
            vertices.AddRange([tri.A, tri.B, tri.C]);
            var normal = Point(face.StoredNormal);
            normals.AddRange([normal, normal, normal]);
        });
        if (!string.Equals(info.SourceSha256, binding.Sha256, StringComparison.OrdinalIgnoreCase)
            || info.SourceByteLength != binding.ByteLength)
            throw new InvalidDataException("Mesh changed.");
        return (faces, new DeclaredMeshNormalQualityTool().Execute(vertices, Enumerable.Range(0, vertices.Count).ToArray(),
            normals, Enumerable.Repeat(true, normals.Count).ToArray(), plan.UnitLengthTolerance, plan.MinimumAlignmentCosine));
    }
}
