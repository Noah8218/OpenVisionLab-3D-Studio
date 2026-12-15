using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Tools;
using OpenVisionLab.Vision3D.FeatureExtraction;
using OpenVisionLab.Vision3D.Geometry;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

/// <summary>A directed line or centered band on the full taught C3D. The plan declares XY geometry only.</summary>
public static class C3DLineProfileReport
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    internal sealed record Plan(int SchemaVersion, string RecipeSha256, string SourceSha256,
        string SourceEntityId, string FrameId, string HeightUnit, string PlanarUnit,
        double OriginX, double OriginY, double ColumnPitch, double RowPitch,
        double StartX, double StartY, double EndX, double EndY, int SampleCount, double Level, bool AllowPartialCoverage,
        BandSettings? Band = null);
    public sealed record BandSettings(double Width, int OffsetCount, int MinimumSupport);
    public sealed record ProfileGrid(string SourceEntityId, string FrameId, string HeightUnit, string PlanarUnit,
        double OriginX, double OriginY, double ColumnPitch, double RowPitch);
    public sealed record ViewerLine(int FirstRow, int FirstColumn, int SecondRow, int SecondColumn,
        int SampleCount, double Level, bool AllowPartialCoverage, BandSettings? Band);

    /// <summary>Persist the ordered Viewer picks in the same plan format used by the explicit profile command.</summary>
    public static string SaveViewerPlan(string output, string recipePath, string sourceSha256, ProfileGrid grid, ViewerLine line)
        => SaveViewerPlan(output, recipePath, sourceSha256, grid, line, null);

    internal static string SaveViewerPlan(string output, string recipePath, string sourceSha256, ProfileGrid grid, ViewerLine line,
        string? expectedRecipeHash)
    {
        if (!output.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || Path.Exists(output))
            throw new IOException("Choose a new line plan.");
        var (_, _, _, bytes) = Prepare(recipePath, sourceSha256, grid, line, expectedRecipeHash);
        InspectionRunRecordReports.WriteAtomically(output, writer => writer.BaseStream.Write(bytes), overwrite: false);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    internal static (Plan Plan, HeightMap3D Map, C3DHeightFieldSnapshot Source, byte[] Bytes) Prepare(
        string recipePath, string sourceSha256, ProfileGrid grid, ViewerLine line, string? expectedRecipeHash)
    {
        var (map, recipeHash, snapshot) = BindMap(recipePath, expectedRecipeHash, sourceSha256, grid);
        ValidateLine(map, line);
        var plan = new Plan(1, recipeHash, sourceSha256, grid.SourceEntityId, grid.FrameId, grid.HeightUnit, grid.PlanarUnit,
            grid.OriginX, grid.OriginY, grid.ColumnPitch, grid.RowPitch,
            map.GetX(line.FirstColumn), map.GetY(line.FirstRow), map.GetX(line.SecondColumn), map.GetY(line.SecondRow),
            line.SampleCount, line.Level, line.AllowPartialCoverage, line.Band);
        if (ViewerSelection(plan, map) != line)
            throw new InvalidDataException("The selected cells cannot be represented on this grid.");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(plan, Options);
        return (plan, map, snapshot, bytes);
    }

    /// <summary>Reopening validates the source and returns a selection. It does not evaluate a profile.</summary>
    public static ViewerLine OpenViewerPlan(string planPath, string recipePath, string sourceSha256, ProfileGrid grid,
        string? expectedHash = null)
    {
        var (plan, _) = ReadPlan(planPath, expectedHash);
        if (GridOf(plan) != grid || !plan.SourceSha256.Equals(sourceSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Viewer source or grid differs from the saved plan.");
        var (map, _, _) = BindMap(recipePath, plan.RecipeSha256, sourceSha256, grid);
        return Restore(plan, map);
    }

    internal static ViewerLine Restore(Plan plan, HeightMap3D map)
    {
        var line = ViewerSelection(plan, map);
        ValidateLine(map, line);
        return line;
    }

    internal static ProfileGrid GridOf(Plan plan) => new(plan.SourceEntityId, plan.FrameId, plan.HeightUnit, plan.PlanarUnit,
        plan.OriginX, plan.OriginY, plan.ColumnPitch, plan.RowPitch);

    private static ViewerLine ViewerSelection(Plan plan, HeightMap3D map)
    {
        // Only exact grid nodes can be restored as native picks. Never snap a free-coordinate plan.
        static int Node(int count, Func<int, double> axis, double coordinate) =>
            Enumerable.Range(0, count).Where(i => axis(i) == coordinate).Take(2).ToArray() is [var index]
                ? index : throw new InvalidDataException("A Viewer endpoint must identify one exact grid cell.");
        return new ViewerLine(Node(map.Rows, map.GetY, plan.StartY), Node(map.Columns, map.GetX, plan.StartX),
            Node(map.Rows, map.GetY, plan.EndY), Node(map.Columns, map.GetX, plan.EndX),
            plan.SampleCount, plan.Level, plan.AllowPartialCoverage, plan.Band);
    }

    private static void ValidateLine(HeightMap3D map, ViewerLine line)
    {
        bool Available(int row, int column) => row >= 0 && row < map.Rows && column >= 0 && column < map.Columns
            && double.IsFinite(map.GetHeight(row, column));
        if (!Available(line.FirstRow, line.FirstColumn) || !Available(line.SecondRow, line.SecondColumn)
            || (line.FirstRow, line.FirstColumn) == (line.SecondRow, line.SecondColumn)
            || line.SampleCount is < 2 or > HeightMapLineProfileTool.MaximumSampleCount || !double.IsFinite(line.Level))
            throw new InvalidDataException("Invalid Viewer endpoints or sampling settings.");
        if (line.Band is { } band && (!double.IsFinite(band.Width) || band.Width < 0
            || band.OffsetCount is < 1 or > HeightMapLineProfileTool.MaximumBandOffsetCount
            || band.MinimumSupport < 1 || band.MinimumSupport > band.OffsetCount
            || (band.Width == 0) != (band.OffsetCount == 1)
            || line.SampleCount * band.OffsetCount > HeightMapLineProfileTool.MaximumBandObservationCount))
            throw new InvalidDataException("Invalid Viewer band settings.");
    }

    public static HeightMapLineProfileStatus Write(string planPath, string recipePath, string output)
    {
        var extension = Path.GetExtension(output).ToLowerInvariant();
        if (extension is not (".csv" or ".html") || File.Exists(output) || Directory.Exists(output))
            throw new IOException("A new CSV or HTML file is required.");

        var (plan, planHash, result, band) = ReadProfile(planPath, recipePath);
        InspectionRunRecordReports.WriteAtomically(output, writer =>
        {
            if (extension == ".csv") WriteCsv(writer, plan, planHash, result, band);
            else WriteHtml(writer, plan, planHash, result, band);
        }, overwrite: false);
        return result.Status;
    }

    internal static (Plan Plan, string Hash) ReadPlan(string planPath, string? expectedHash)
    {
        var bytes = File.ReadAllBytes(planPath);
        var planHash = Convert.ToHexString(SHA256.HashData(bytes));
        if (expectedHash is not null && !planHash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The line profile plan changed.");
        using var stream = new MemoryStream(bytes, writable: false);
        var plan = JsonSerializer.Deserialize<Plan>(stream, Options) ?? throw new InvalidDataException("Missing line plan.");
        if (plan.SchemaVersion != 1) throw new InvalidDataException("Unsupported line plan version.");
        return (plan, planHash);
    }

    internal static (HeightMap3D Map, string RecipeHash, C3DHeightFieldSnapshot Source) BindMap(
        string recipePath, string? expectedRecipeHash, string sourceSha256, ProfileGrid grid)
    {
        ArgumentNullException.ThrowIfNull(grid);
        var recipe = ToolRecipeDocumentStore.Load(recipePath, out var recipeHash);
        var source = recipe.Source;
        if (expectedRecipeHash is not null && !recipeHash.Equals(expectedRecipeHash, StringComparison.OrdinalIgnoreCase)
            || source.Format != "C3D" || source.ByteLength is not > 0 || source.GridWidth is not > 0 || source.GridHeight is not > 0
            || string.IsNullOrWhiteSpace(sourceSha256) || !sourceSha256.Equals(source.ContentSha256, StringComparison.OrdinalIgnoreCase)
            || source.Id != grid.SourceEntityId || source.FrameId != grid.FrameId || source.Unit != grid.HeightUnit
            || !SafeId(source.Id) || !SafeId(source.FrameId)
            || grid.HeightUnit is not ("raw-height" or "mm" or "µm" or "μm" or "um" or "nm" or "m")
            || grid.PlanarUnit is not ("grid-index" or "mm" or "µm" or "μm" or "um" or "nm" or "m")
            || grid.PlanarUnit == "grid-index" && (grid.OriginX != 0 || grid.OriginY != 0 || grid.ColumnPitch != 1 || grid.RowPitch != 1))
            throw new InvalidDataException("Incompatible source, frame, units or grid.");

        var path = Path.GetFullPath(source.Path, Path.GetDirectoryName(Path.GetFullPath(recipePath))!);
        var snapshot = C3DHeightFieldSnapshot.LoadVerified(path, source.Id, source.Unit, source.FrameId,
            source.ByteLength.Value, sourceSha256, source.GridWidth.Value, source.GridHeight.Value);
        return (MapOf(snapshot, grid), recipeHash, snapshot);
    }

    internal static HeightMap3D MapOf(C3DHeightFieldSnapshot snapshot, ProfileGrid grid) =>
        new(snapshot.Height, snapshot.Width, grid.OriginX, grid.OriginY, grid.ColumnPitch, grid.RowPitch,
            snapshot.Values.ToArray(), grid.PlanarUnit, snapshot.Unit, snapshot.FrameId, snapshot.EntityId);

    internal static (Plan Plan, string PlanHash, HeightMapLineProfileResult Profile, HeightMapBandProfileResult? Band)
        ReadProfile(string planPath, string recipePath, string? expectedHash = null)
    {
        var (plan, planHash) = ReadPlan(planPath, expectedHash);
        var (map, _, _) = BindMap(recipePath, plan.RecipeSha256, plan.SourceSha256, GridOf(plan));
        var (result, band) = Evaluate(plan, map);
        return (plan, planHash, result, band);
    }

    internal static (HeightMapLineProfileResult Profile, HeightMapBandProfileResult? Band) Evaluate(Plan plan, HeightMap3D map)
    {
        var tool = new HeightMapLineProfileTool();
        var band = plan.Band is { } spec
            ? tool.ExecuteBand(map, plan.StartX, plan.StartY, plan.EndX, plan.EndY, plan.SampleCount, plan.Level,
                spec.Width, spec.OffsetCount, spec.MinimumSupport, plan.AllowPartialCoverage)
            : null;
        if (band is not null && !band.Success && band.Status != HeightMapLineProfileStatus.InsufficientCoverage)
            throw new ArgumentException($"Invalid band profile: {band.Status}.", "band");
        var result = band is null
            ? tool.Execute(map, plan.StartX, plan.StartY, plan.EndX, plan.EndY, plan.SampleCount, plan.Level, plan.AllowPartialCoverage)
            : band.Profile;
        if (!result.Success && result.Status != HeightMapLineProfileStatus.InsufficientCoverage)
            throw new ArgumentException($"Invalid line profile: {result.Status}.");

        return (result, band);
    }

    // Recipe identities are also exported as spreadsheet fields. Never reinterpret them as formulas.
    private static bool SafeId(string id) => !string.IsNullOrWhiteSpace(id) && id == id.Trim()
        && id[0] is not ('=' or '+' or '-' or '@') && !id.Any(char.IsControl);

    private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static void WriteCsv(TextWriter writer, Plan plan, string planHash, HeightMapLineProfileResult result,
        HeightMapBandProfileResult? band)
    {
        writer.Write("Index,X,Y,Distance,Height,SampleStatus,FromPreviousSupported,ProfileStatus,ValidSamples,ValidSegments,"
            + "CoveredLength,TotalLength,Level,LengthAboveLevel,AllowPartialCoverage,PlanarUnit,HeightUnit,OriginX,OriginY,"
            + "ColumnPitch,RowPitch,FrameId,SourceEntityId,SourceSha256,RecipeSha256,PlanSha256,SdkVersion");
        if (band is not null)
            writer.Write(",BandWidth,OffsetCount,MinimumSupport,SampleSupportCount,FromPreviousSupportCount,SampleSupportMask,FromPreviousSupportMask,Offsets");
        writer.WriteLine();
        var offsets = band is null ? "" : $"[{string.Join(";", band.Offsets.Select(Number))}]";
        var above = result.LengthAboveLevel is { } length ? Number(length) : "";
        var metadata = $"{result.Status},{result.ValidSampleCount},{result.ValidSegmentCount},"
            + $"{Number(result.CoveredLength)},{Number(result.TotalLength)},{Number(result.Level)},{above},{plan.AllowPartialCoverage},"
            + $"{plan.PlanarUnit},{plan.HeightUnit},{Number(plan.OriginX)},{Number(plan.OriginY)},{Number(plan.ColumnPitch)},{Number(plan.RowPitch)},"
            + $"{Quote(plan.FrameId)},{Quote(plan.SourceEntityId)},{plan.SourceSha256},{plan.RecipeSha256},{planHash},{VisionSdkHeightMapInspection.PackageVersion}";
        for (var i = 0; i < result.Samples.Count; i++)
        {
            var sample = result.Samples[i];
            var height = sample.Status == HeightMapProfileSampleStatus.Measured ? Number(sample.Height) : "";
            var supported = i == 0 ? "" : result.SupportedSegments[i - 1].ToString();
            writer.Write($"{i},{Number(sample.X)},{Number(sample.Y)},{Number(sample.Distance)},{height},{sample.Status},{supported},{metadata}");
            if (band is not null && plan.Band is { } spec)
            {
                var count = i == 0 ? "" : band.SegmentSupportCounts[i - 1].ToString(CultureInfo.InvariantCulture);
                var mask = i == 0 ? "" : $"0x{band.SegmentSupportMasks[i - 1]:X}";
                writer.Write($",{Number(spec.Width)},{spec.OffsetCount},{spec.MinimumSupport},{band.SampleSupportCounts[i]},"
                    + $"{count},0x{band.SampleSupportMasks[i]:X},{mask},{offsets}");
            }
            writer.WriteLine();
        }

        static string Quote(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private static void WriteHtml(TextWriter writer, Plan plan, string planHash, HeightMapLineProfileResult result,
        HeightMapBandProfileResult? band)
    {
        var state = result.Status switch
        {
            HeightMapLineProfileStatus.Measured => "전체 구간 측정",
            HeightMapLineProfileStatus.PartialCoverage => "일부 구간 측정",
            _ => "측정 구간 부족 · 기준 높이 대조 보류"
        };
        var xy = WebUtility.HtmlEncode(plan.PlanarUnit);
        var z = WebUtility.HtmlEncode(plan.HeightUnit);
        var above = result.LengthAboveLevel is { } length ? $"{Number(length)} {xy}" : "—";
        writer.Write($$"""
            <!doctype html><html lang="ko"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <title>A–B Profile</title><style>
            body{margin:2rem auto;padding:0 1rem;max-width:60rem;color:#183348;font:1rem/1.55 system-ui,sans-serif;overflow-wrap:anywhere}
            h1{font-size:1.6rem}h2{font-size:1.2rem}p{margin:.4rem 0}details{margin:1rem 0;color:#425d6d}
            table{width:100%;border-collapse:collapse;table-layout:fixed;font-variant-numeric:tabular-nums}
            th,td{padding:.45rem;text-align:right;border-bottom:1px solid #c8d6de}th{background:#e1eaef}strong{color:#913808}
            @media(max-width:38rem){td,th{padding:.3rem .12rem;font-size:.85rem} }
            </style><h1>A–B Profile · {{state}}</h1>
            <p>A ({{Number(plan.StartX)}}, {{Number(plan.StartY)}}) → B ({{Number(plan.EndX)}}, {{Number(plan.EndY)}}) {{xy}}</p>
            <p>사용 샘플 {{result.ValidSampleCount}} / {{result.Samples.Count}} · 측정 구간 {{result.ValidSegmentCount}} / {{result.SupportedSegments.Count}}</p>
            <p>측정 길이 {{Number(result.CoveredLength)}} / {{Number(result.TotalLength)}} {{xy}} · 기준 높이 {{Number(plan.Level)}} {{z}} · 기준 초과 길이 {{above}}</p>
            <p>XY 원점 ({{Number(plan.OriginX)}}, {{Number(plan.OriginY)}}) · X 열 피치 {{Number(plan.ColumnPitch)}} · Y 행 피치 {{Number(plan.RowPitch)}} {{xy}}</p>
            <p>XY는 계획 입력값 · 높이 환산 및 실측 공차 판정 없음</p>
            <details><summary>원본과 계획</summary>
            <p>{{WebUtility.HtmlEncode(plan.SourceEntityId)}} · {{WebUtility.HtmlEncode(plan.FrameId)}} · SDK {{VisionSdkHeightMapInspection.PackageVersion}}</p>
            <p>원본 SHA-256 {{plan.SourceSha256}}</p><p>레시피 SHA-256 {{plan.RecipeSha256}}</p><p>계획 SHA-256 {{planHash}}</p></details>
            """);
        if (band is not null && plan.Band is { } spec)
        {
            writer.Write($"<h2>평균 Profile</h2><p>폭 {Number(spec.Width)} {xy} · 측정선 {spec.OffsetCount}개 · 최소 {spec.MinimumSupport}개</p>"
                + $"<p>중심선 오프셋 ({xy}) · {string.Join(", ", band.Offsets.Select(Number))}</p>"
                + "<p>평균에 사용한 측정선이 바뀌거나 중간에 값이 없으면 해당 구간을 연결하지 않습니다.</p>");
        }
        if (result.Success)
        {
            writer.Write($"<h2>기준 높이 교차점 · {result.Crossings.Count}개</h2>");
            foreach (var crossing in result.Crossings)
            {
                var direction = crossing.Direction == HeightMapCrossingDirection.Rising ? "상승" : "하강";
                var distance = Number(crossing.Distance);
                if (crossing.PlateauEndDistance != crossing.Distance)
                    distance += $" ~ {Number(crossing.PlateauEndDistance)}";
                writer.Write($"<p>{direction} · A에서 {distance} {xy} · ({Number(crossing.X)}, {Number(crossing.Y)})</p>");
            }
        }
        writer.Write($"<h2>샘플</h2><table><thead><tr><th>번호</th><th>X, Y ({xy})</th><th>A에서 거리 ({xy})</th>"
            + $"<th>높이 ({z})</th><th>직전 구간</th></tr></thead><tbody>");
        for (var i = 0; i < result.Samples.Count; i++)
        {
            var sample = result.Samples[i];
            var height = sample.Status == HeightMapProfileSampleStatus.Measured ? Number(sample.Height) : "<strong>값 없음</strong>";
            var support = i == 0 ? "—" : result.SupportedSegments[i - 1] ? "연결" : "<strong>단절</strong>";
            if (band is not null)
            {
                height += $"<br>측정선 {band.SampleSupportCounts[i]}개";
                if (i > 0) support += $"<br>연속 {band.SegmentSupportCounts[i - 1]}개";
            }
            writer.Write($"<tr><td>{i}</td><td>{Number(sample.X)}, {Number(sample.Y)}</td>"
                + $"<td>{Number(sample.Distance)}</td><td>{height}</td><td>{support}</td></tr>");
        }
        writer.Write("</tbody></table></html>");
    }
}
