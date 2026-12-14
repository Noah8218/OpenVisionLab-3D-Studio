using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.Vision3D.FeatureExtraction;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

/// <summary>Checks supplied observations against a declared grid on the verified recipe source. No detection or inspection.</summary>
public static class GridIndexReport
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    internal sealed record Plan(int SchemaVersion, string RecipeSha256, string SourceSha256, string FrameId,
        string ObservationsSha256, string ObservationKind, string CoordinateConvention, int Rows, int Columns,
        double OriginX, double OriginY, double PitchX, double PitchY, double AngleDegrees, double Radius,
        Site[] Sites, string[] NoDataIds);
    internal sealed record Site(string Id, int Row, int Column, bool Omitted);
    internal sealed record Binding(Plan Plan, string PlanHash, C3DHeightFieldSnapshot Source,
        GridPositionIndexResult Result, IReadOnlyDictionary<(int Row, int Column), Site> Sites,
        IReadOnlySet<string> NoData, int ObservationCount);
    private sealed record Observations(int SchemaVersion, string SourceSha256, string FrameId, string CoordinateConvention, Point[] Points);
    private sealed record Point(string Id, double X, double Y);

    internal static Binding Bind(string planPath, string recipePath, string observationPath)
    {
        var bytes = File.ReadAllBytes(planPath);
        var plan = JsonSerializer.Deserialize<Plan>(bytes, Options) ?? throw new InvalidDataException("Missing grid plan.");
        var source = ToolRecipeDocumentStore.Load(recipePath, out var recipeHash).Source;
        if (plan.SchemaVersion != 1 || plan.CoordinateConvention != "pixel-edge" || plan.RecipeSha256 != recipeHash
            || source.Format != "C3D" || source.GridWidth is not > 0 || source.GridHeight is not > 0 || source.ByteLength is not > 0
            || source.FrameId != plan.FrameId || source.ContentSha256 != plan.SourceSha256)
            throw new InvalidDataException("Grid plan, recipe, source or frame mismatch.");

        var sites = new Dictionary<(int Row, int Column), Site>();
        var active = new HashSet<string>(StringComparer.Ordinal);
        var identifiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (plan.Rows < 1 || plan.Columns < 1 || plan.Sites.Length != (long)plan.Rows * plan.Columns)
            throw new InvalidDataException("Every grid location needs a design ID.");
        foreach (var site in plan.Sites)
        {
            if (site is null || !SafeId(site.Id) || !identifiers.Add(site.Id)
                || site.Row < 0 || site.Row >= plan.Rows || site.Column < 0 || site.Column >= plan.Columns
                || !sites.TryAdd((site.Row, site.Column), site))
                throw new InvalidDataException("Invalid or duplicate design location.");
            if (!site.Omitted) active.Add(site.Id);
        }
        var noData = new HashSet<string>(StringComparer.Ordinal);
        if (plan.NoDataIds.Any(id => !active.Contains(id) || !noData.Add(id)))
            throw new InvalidDataException("No-data locations must be distinct active design IDs.");

        var path = Path.GetFullPath(source.Path, Path.GetDirectoryName(Path.GetFullPath(recipePath))!);
        var snapshot = C3DHeightFieldSnapshot.LoadVerified(path, source.Id, source.Unit, source.FrameId, source.ByteLength.Value,
            plan.SourceSha256, source.GridWidth.Value, source.GridHeight.Value);
        var observations = ReadObservations(plan, observationPath, snapshot);
        var omitted = plan.Sites.Where(s => s.Omitted).Select(s => new HeightGridCell(s.Row, s.Column)).ToArray();
        var result = new GridPositionIndexTool().Execute(snapshot.Width, snapshot.Height, plan.Rows, plan.Columns,
            new GridPoint(plan.OriginX, plan.OriginY), plan.PitchX, plan.PitchY, plan.AngleDegrees, plan.Radius, omitted, observations);
        if (!result.Success) throw new InvalidDataException($"Grid index unavailable: {result.Status}.");
        foreach (var site in result.Sites)
            if (site.Candidates.Count > 0 && noData.Contains(sites[(site.Row, site.Column)].Id))
                throw new InvalidDataException("A declared no-data location contains observations.");

        var planHash = Convert.ToHexString(SHA256.HashData(bytes));
        return new Binding(plan, planHash, snapshot, result, sites, noData, observations.Length);
    }

    internal sealed record IndexRow(string Status, string? DesignId, GridPositionSite? Site, string? ObservationId,
        GridPoint? Position, double? DeltaX = null, double? DeltaY = null, double? Distance = null);

    internal static IEnumerable<IndexRow> Rows(Binding grid)
    {
        foreach (var site in grid.Result.Sites)
        {
            var id = grid.Sites[(site.Row, site.Column)].Id;
            var state = grid.NoData.Contains(id) ? "NoData" : site.Status.ToString();
            if (site.Candidates.Count == 0) yield return new(state, id, site, null, null);
            foreach (var candidate in site.Candidates)
                yield return new(state, id, site, candidate.Id, candidate.Position, candidate.DeltaX, candidate.DeltaY, candidate.Distance);
        }
        foreach (var extra in grid.Result.Extras)
            yield return new("Extra", null, null, extra.Id, extra.Position);
    }

    public static void Write(string planPath, string recipePath, string observationPath, string output)
    {
        var extension = Path.GetExtension(output).ToLowerInvariant();
        if (extension is not (".html" or ".csv") || Path.Exists(output))
            throw new IOException("Choose a new HTML or CSV report.");
        var binding = Bind(planPath, recipePath, observationPath);
        var (plan, planHash, _, result, _, _, count) = binding;
        var recipeHash = plan.RecipeSha256;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        InspectionRunRecordReports.WriteAtomically(output, writer =>
        {
            var csv = extension == ".csv";
            if (csv)
                writer.WriteLine("Status,DesignId,Row,Column,DesignX,DesignY,ObservationId,ObservedX,ObservedY,DeltaX,DeltaY,Distance,Unit,PlanSha256,RecipeSha256,SourceSha256,ObservationsSha256");
            else
                WriteHeading(writer, plan, planHash, result, count);
            foreach (var row in Rows(binding))
                Row(row.Status, row.DesignId, row.Site, row.ObservationId, row.Position, row.DeltaX, row.DeltaY, row.Distance);
            if (!csv) writer.WriteLine("</tbody></table></div></body></html>");

            void Row(string status, string? id, GridPositionSite? site, string? observed, GridPoint? position,
                double? dx = null, double? dy = null, double? distance = null)
            {
                if (csv)
                {
                    writer.WriteLine(FormattableString.Invariant(
                        $"{status},{id},{site?.Row},{site?.Column},{site?.Position.X:R},{site?.Position.Y:R},{observed},{position?.X:R},{position?.Y:R},{dx:R},{dy:R},{distance:R},px,{planHash},{recipeHash},{plan.SourceSha256},{plan.ObservationsSha256}"));
                    return;
                }
                var label = status switch
                {
                    "Matched" => "대응", "Ambiguous" => "후보 중복", "Omitted" => "설계 공백",
                    "NoData" => "값 없음", "Missing" => "누락", "Extra" => "여분",
                    _ => throw new InvalidDataException("Unknown assignment status.")
                };
                writer.WriteLine($"<tr><td data-label='상태'>{label}</td><td data-label='설계 ID'>{id ?? "—"}</td>"
                    + $"<td data-label='행'>{N(site?.Row)}</td><td data-label='열'>{N(site?.Column)}</td>"
                    + $"<td data-label='설계 X'>{N(site?.Position.X)}</td><td data-label='설계 Y'>{N(site?.Position.Y)}</td>"
                    + $"<td data-label='관측 ID'>{observed ?? "—"}</td><td data-label='관측 X'>{N(position?.X)}</td>"
                    + $"<td data-label='관측 Y'>{N(position?.Y)}</td><td data-label='ΔX'>{N(dx)}</td>"
                    + $"<td data-label='ΔY'>{N(dy)}</td><td data-label='거리'>{N(distance)}</td></tr>");
            }
        }, overwrite: false);
    }

    private static GridObservation[] ReadObservations(Plan plan, string path, C3DHeightFieldSnapshot source)
    {
        using var stream = File.OpenRead(path);
        if (Convert.ToHexString(SHA256.HashData(stream)) != plan.ObservationsSha256)
            throw new InvalidDataException("Observation file hash mismatch.");
        stream.Position = 0;
        if (plan.ObservationKind == "points")
        {
            var data = JsonSerializer.Deserialize<Observations>(stream, Options);
            if (data is null || data.SchemaVersion != 1 || data.FrameId != plan.FrameId || data.SourceSha256 != plan.SourceSha256
                || data.CoordinateConvention != plan.CoordinateConvention || data.Points.Any(p => p is null || !SafeId(p.Id)))
                throw new InvalidDataException("Invalid observations or incompatible source.");
            return data.Points.Select(p => new GridObservation(p.Id, new GridPoint(p.X, p.Y))).ToArray();
        }
        if (plan.ObservationKind != "connected-regions")
            throw new InvalidDataException("Expected points or connected-regions.");

        // The validated store uses cell centers. Only an exact pixel-edge frame needs no conversion.
        var artifact = C3DConnectedRegionArtifactStore.Load(path);
        if (artifact.RootSourceSha256 != plan.SourceSha256 || artifact.FrameId != plan.FrameId || artifact.Unit != source.Unit
            || artifact.GridWidth != source.Width || artifact.GridHeight != source.Height
            || artifact.OriginX != 0.5 || artifact.OriginY != 0.5 || artifact.ColumnPitch != 1 || artifact.RowPitch != 1
            || artifact.Regions.Any(r => r.Metrics is null))
            throw new InvalidDataException("Connected regions require the same source grid and pixel-edge centers.");
        return artifact.Regions.Select(r => new GridObservation($"region-{r.Index}",
            new GridPoint(r.Metrics!.CenterX, r.Metrics.CenterY))).ToArray();
    }

    // Both HTML and CSV expose these identifiers, never paths or spreadsheet expressions.
    private static bool SafeId(string id) => id.Length is > 0 and <= 64 && char.IsLetterOrDigit(id[0])
        && id.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.');

    private static string N(double? value) => value?.ToString("R", CultureInfo.InvariantCulture) ?? "—";

    private static void WriteHeading(TextWriter writer, Plan plan, string hash, GridPositionIndexResult result, int count)
    {
        int Total(GridPositionSiteStatus status) => result.Sites.Count(s => s.Status == status);
        var missing = result.Sites.Count(s => s.Status == GridPositionSiteStatus.Missing)
            - plan.NoDataIds.Length;
        var source = plan.ObservationKind == "points" ? "입력 좌표" : "연결 성분 중심";
        writer.WriteLine($$"""
            <!doctype html><html lang="ko"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'">
            <title>배열 위치 대조</title><style>
            body{max-width:78rem;margin:auto;padding:1rem;color:#173345;background:#f5f8fa;font:1rem/1.55 system-ui,sans-serif;overflow-wrap:anywhere}
            h1{font-size:1.5rem}p{margin:.5rem 0}details{margin:1rem 0}summary{cursor:pointer;color:#086064}
            div{overflow:auto}table{width:100%;border-collapse:collapse;background:white;font-variant-numeric:tabular-nums}
            td,th{padding:.55rem;text-align:right;border-bottom:1px solid #c8d6de}th{background:#e1eaef;white-space:nowrap}
            th:first-child,td:first-child{white-space:nowrap;text-align:left}td{min-width:2.5rem}tr:hover{background:#eaf6f7}
            @media(max-width:54rem){
            table,tbody{display:block}thead{display:none}tr{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(100%,10rem),1fr));margin-bottom:.9rem;border:1px solid #c8d6de}
            td,td:first-child{display:block;text-align:left;min-width:0}td:before{content:attr(data-label);display:block;color:#44596a;font-size:.85rem}
            }
            </style></head><body><h1>배열 위치 대조</h1>
            <p>설계 {{plan.Rows}}행 × {{plan.Columns}}열 · {{source}} {{count}}개 · 단위 px</p>
            <p>대응 {{Total(GridPositionSiteStatus.Matched)}} · 누락 {{missing}} · 후보 중복 {{Total(GridPositionSiteStatus.Ambiguous)}} · 설계 공백 {{Total(GridPositionSiteStatus.Omitted)}} · 값 없음 {{plan.NoDataIds.Length}} · 여분 {{result.Extras.Count}}</p>
            <p>행·열은 0부터 시작 · X 오른쪽 · Y 아래쪽 · 첫 셀 중심 (0.5, 0.5) · Δ = 관측 − 설계</p>
            <p>원점 ({{N(plan.OriginX)}}, {{N(plan.OriginY)}}) · 피치 X {{N(plan.PitchX)}} / Y {{N(plan.PitchY)}} · 반시계 방향 {{N(plan.AngleDegrees)}}° · 허용 반경 {{N(plan.Radius)}}</p>
            <p>후보 중복 · 미배정 / 값 없음 · 계획에서 지정</p>
            <details><summary>입력 SHA-256</summary>계획 {{hash}}<br>레시피 {{plan.RecipeSha256}}<br>원본 {{plan.SourceSha256}}<br>관측 {{plan.ObservationsSha256}}</details>
            <div tabindex="0"><table><thead><tr><th>상태</th><th>설계 ID</th><th>행</th><th>열</th><th>설계 X</th><th>설계 Y</th><th>관측 ID</th><th>관측 X</th><th>관측 Y</th><th>ΔX</th><th>ΔY</th><th>거리</th></tr></thead><tbody>
            """);
    }
}
