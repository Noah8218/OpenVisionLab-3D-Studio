using System.Globalization;
using System.Net;
using System.Text.Json;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

/// <summary>Two views of the same calculated evidence. No second fit or automatic grading.</summary>
internal static class BumpReportOutput
{
    public static void RequireNew(string path)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is not (".html" or ".json") || Path.Exists(path))
            throw new IOException("Use a new HTML or JSON report.");
    }

    public static void Write(string output, object report, JsonSerializerOptions options)
    {
        InspectionRunRecordReports.WriteAtomically(output, writer =>
        {
            if (output.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
                Render(writer, JsonSerializer.SerializeToElement(report, options));
            else
                writer.Write(JsonSerializer.Serialize(report, options));
        }, overwrite: false);
    }

    private static void Render(TextWriter writer, JsonElement report)
    {
        var contour = report.TryGetProperty("model", out var model);
        var title = contour ? "범프 윤곽" : "범프 높이";
        var xy = Value(report, "planarUnit");
        var z = Value(report, "heightUnit");
        writer.WriteLine("""
            <!doctype html><html lang="ko"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none';style-src 'unsafe-inline';base-uri 'none'">
            <style>
            *{box-sizing:border-box}body{max-width:82rem;margin:0 auto;padding:1rem;font:1rem/1.5 system-ui,sans-serif;background:#12181e;color:#e5ebef;overflow-wrap:anywhere}
            header{display:flex;flex-wrap:wrap;align-items:center;justify-content:space-between}h1{font-size:1.5rem}p{margin:0 0 1rem;color:#b8c7d3}
            strong{color:#82dabe}span{color:#ffc289}table{table-layout:fixed;width:100%;border-collapse:collapse;font-variant-numeric:tabular-nums}
            th,td{padding:.6rem .4rem;border-bottom:1px solid #3a4751;text-align:right}th{background:#26313a;position:sticky;top:0}
            td:first-child,th:first-child,td:nth-child(2),th:nth-child(2){text-align:left}tr:hover{background:#233039}
            summary{color:#99d8ed;cursor:pointer}details{margin:1rem 0}small{display:block;color:#b8c7d3}
            @media(max-width:68rem){table,tbody{display:block}thead{display:none}
            tr{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(10rem,100%),1fr));border:1px solid #425262;background:#1a222a;margin-bottom:1rem}
            td{text-align:left}td:before{content:attr(data-name);display:block;font-size:.8rem;color:#b8c7d3}}
            </style>
            """);
        var sites = report.GetProperty("sites");
        var extras = report.GetProperty("extras");
        int count = sites.EnumerateArray().Count(s => s.TryGetProperty("status", out var status) && status.GetString() == "Measured");
        writer.WriteLine($"<title>{title}</title><body><header><h1>{title}</h1><strong>설계 {sites.GetArrayLength()} · 측정 {count} · 여분 {extras.GetArrayLength()}</strong></header>");
        writer.WriteLine(contour
            ? $"<p>{Encode(model.GetString())} · 기준 높이 {Value(report, "level")} {z} · XY 피치 {Value(report, "pitchX")} × {Value(report, "pitchY")} {xy} · 각도 X축 기준 반시계 방향</p>"
            : $"<p>기준면 대비 높이 · {z} · XY 위치 px</p>");
        string[] headers = contour
            ? ["설계 ID", "상태", "중심 X, Y (px)", $"장축 ({xy})", $"단축 ({xy})", "각도 (°)", $"중심 편차 ({xy})", "이웃 ID", $"간격 ({xy})", "교차점 수", "최대 공백 (°)"]
            : ["설계 ID", "상태", "위치 X, Y", "방식", "높이", "기준면 높이", "중심 셀", "기준 셀", "이웃 제외", "중심 RMS", "기준 RMS"];
        writer.WriteLine("<table><thead><tr>");
        foreach (var header in headers) writer.Write($"<th scope='col'>{header}</th>");
        writer.WriteLine("</tr></thead><tbody>");
        foreach (var site in sites.EnumerateArray())
        {
            string status = (site.TryGetProperty("status", out var measurementStatus)
                ? measurementStatus : site.GetProperty("indexStatus")).GetString()!;
            string label = status == "Measured" ? "<strong>측정</strong>" : $"<span>{Reason(status)}</span>";
            var id = Value(site, "designId");
            var location = $"<small>행 {Value(site, "row")} · 열 {Value(site, "column")}</small>";
            site.TryGetProperty("measurement", out var m);
            site.TryGetProperty("settings", out var settings);
            string[] cells = contour
                ? [id + location, label, Pair(m, "centerX", "centerY"), Value(m, "majorDiameter"), Value(m, "minorDiameter"),
                    Value(m, "angleDegrees"), Value(m, "offsetDistance"), Value(m, "nearestId"), Value(m, "nearestDistance"),
                    Value(site, "crossingCount"), Value(site, "angularGapDegrees")]
                : [id + location, label, Pair(site, "observedX", "observedY"), Value(settings, "mode"), Value(site, "height"),
                    Value(site, "referenceHeight"), Value(site, "coreCount"), Value(site, "ringCount"), Value(site, "excludedNeighborCount"),
                    Value(site, "coreRms"), Value(site, "ringRms")];
            writer.Write("<tr>");
            for (var i = 0; i < headers.Length; i++)
                writer.Write($"<td data-name='{headers[i]}'>{cells[i]}</td>");
            writer.WriteLine("</tr>");
        }
        writer.WriteLine("</tbody></table>");
        if (extras.GetArrayLength() > 0)
        {
            writer.WriteLine("<details><summary>여분 위치 (px)</summary>");
            foreach (var p in extras.EnumerateArray()) writer.WriteLine($"<p>{Value(p, "id")} · {Pair(p, "x", "y")}</p>");
            writer.WriteLine("</details>");
        }
        writer.WriteLine("</body></html>");
    }

    private static string Encode(string? text) => WebUtility.HtmlEncode(text ?? "—");

    private static string Pair(JsonElement row, string x, string y) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(x, out _) ? $"{Value(row, x)}, {Value(row, y)}" : "—";

    private static string Value(JsonElement row, string key)
    {
        if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty(key, out var field)) return "—";
        return field.ValueKind switch
        {
            JsonValueKind.String => Encode(field.GetString()),
            JsonValueKind.Number => field.GetDouble().ToString("G6", CultureInfo.InvariantCulture),
            _ => "—"
        };
    }

    private static string Reason(string status) => status switch
    {
        "NoData" => "값 없음", "Omitted" => "설계 공백", "Missing" => "누락", "Ambiguous" => "후보 중복",
        "Clipped" or "OutsideGrid" => "범위 이탈", "NeighborOverlap" => "이웃 간섭", "Merged" => "이웃과 연결",
        "SaturatedCore" => "중심 포화", "InsufficientCore" => "중심 샘플 부족", "InsufficientRing" => "기준 샘플 부족",
        "DegenerateRing" => "기준면 산출 불가", "DegenerateCore" => "중심 피팅 불가",
        "RingRmsExceeded" => "기준 RMS 초과", "CoreRmsExceeded" => "중심 RMS 초과",
        "NonPositiveHeight" => "높이 0 이하", "BelowLevel" => "기준 높이 미만", "InsufficientArc" => "윤곽 부족",
        "DegenerateFit" => "피팅 불가", "FitErrorExceeded" => "피팅 오차 초과", "NumericFailure" => "계산 불가",
        _ => throw new InvalidDataException("Unknown measurement status.")
    };
}
