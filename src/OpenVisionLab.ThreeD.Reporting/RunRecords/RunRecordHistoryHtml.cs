using System.Globalization;
using System.Net;
using System.Text;
using OpenVisionLab.ThreeD.Core;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

/// <summary>Offline view of the filtered projection. Only local row numbers cross the HTML boundary.</summary>
public static class RunRecordHistoryHtml
{
    public static void WriteSelection(string path, IReadOnlyList<(string Path, InspectionRunRecord Record)> selection,
        string stepId, string metricName)
    {
        if (selection.Count == 0 || !string.Equals(Path.GetExtension(path), ".html", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Select recorded measurements and an HTML destination.");
        var options = new RunRecordHistoryQueryOptions { StepId = stepId, MetricName = metricName };
        options.Validate();
        var records = new List<RunRecordHistoryEntry>(selection.Count);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in selection)
        {
            var record = InspectionRunRecordJson.ReadConfirmed(item.Path, item.Record, out var hash);
            if (!ids.Add(record.RunId)) throw new InvalidDataException("Repeated inspection.");
            records.Add(RunRecordHistoryQuery.CreateEntry(item.Path, record) with
            {
                Detail = RunRecordHistoryAnalysis.Project(record, hash, options)
            });
        }
        var result = new RunRecordHistoryQueryResult(string.Empty, records.Count, 0, records, [], 0, options)
        {
            Analysis = RunRecordHistoryAnalysis.Summarize(records, options)
        };
        InspectionRunRecordReports.WriteAtomically(path, writer => writer.Write(Create(result)), overwrite: false);
    }

    public static string Create(RunRecordHistoryQueryResult result)
    {
        if (result.Analysis is not { MetricName: { } name, StepId: not null } analysis)
            throw new InvalidDataException("Select a step and metric to export history HTML.");

        var rows = result.Records;
        var ordinals = rows.Select((row, i) => (row.RunId, Number: i + 1)).ToDictionary(x => x.RunId, x => x.Number);
        var lots = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        string Lot(string? id)
        {
            if (id is null) return "—";
            lots.TryAdd(id, lots.Count + 1);
            return $"로트 {lots[id]}";
        }

        var html = new StringBuilder($$$"""
            <!doctype html><html lang="ko"><head><meta charset="utf-8">
            <meta name="viewport" content="width=device-width,initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'">
            <title>검사 기록 · 측정 통계</title><style>
            *{box-sizing:border-box}body{margin:auto;max-width:80rem;padding:clamp(1rem,3vw,3rem);color:#172f43;background:#f5f8fa;
            font:1rem/1.55 'Malgun Gothic',system-ui,sans-serif;word-break:keep-all;overflow-wrap:anywhere;font-variant-numeric:tabular-nums}
            h1,h2,p{margin:0}h1{font-size:1.75rem;line-height:1.35;margin:.35rem 0 1.2rem}h2{font-size:1.22rem;margin:2rem 0 .65rem}
            header{border-top:.25rem solid #086c70;padding-top:1rem}header>p:first-child{color:#126367;font-weight:700}
            .totals{display:flex;gap:.5rem 2rem;flex-wrap:wrap;color:#405969}strong{font-size:1.25rem;color:#172f43;margin-left:.4rem}
            .issue{color:#923805}.note{color:#455f70;font-size:.92rem;margin-top:.6rem}
            table{width:100%;border-collapse:collapse;table-layout:fixed;background:white}
            td,th{padding:.75rem .55rem;text-align:right;border-bottom:1px solid #cedae1}
            thead th{background:#e1eaef;color:#29465a;font-size:.9rem}tr>:first-child,.links,.stamp{text-align:left}
            .links{width:18%}.stamp{width:21%}.reason{width:16%}tr{scroll-margin:4rem}
            a{color:#005c73;text-decoration-thickness:.08em;text-underline-offset:.18em;font-weight:700;display:inline-block;padding:.2rem}
            .links a{min-width:2rem;text-align:center;border:1px solid #a0b9c7;border-radius:.3rem;margin:.12rem}
            tr:hover,a:hover{background:#edf8f7}tr:target,tr:focus{background:#fff1c0}a:focus-visible,tr:focus-visible{outline:.18rem solid #005ec4;outline-offset:-.15rem}
            @media(max-width:68rem){table,tbody{display:block}thead{position:absolute;clip-path:inset(50%);width:1px;height:1px;overflow:hidden}
            tr{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));border-top:2px solid #8fa7b4;margin-bottom:1rem}
            tr>:is(th,td){width:auto!important;text-align:left;padding:.5rem .7rem}td::before,tbody th::before{display:block;content:attr(data-label);font-size:.85rem;color:#476172}
            .links,.stamp{grid-column:1/-1}}@media(max-width:24rem){tr{grid-template-columns:minmax(0,1fr)}}
            @media print{body{background:white;padding:0}tr{break-inside:avoid}}
            </style></head><body><main><header><p>검사 기록</p><h1>{{{Label(name, "측정 통계")}}}</h1>
            <p class="totals"><span>대상<strong>{{{analysis.TargetCount}}}</strong></span><span>측정<strong>{{{analysis.MeasuredCount}}}</strong></span><span>제외<strong>{{{analysis.ExcludedCount}}}</strong></span></p>
            """);
        if (result.Issues.Count > 0)
            html.Append($"<p class=issue>기록 읽기 실패 {result.Issues.Count}건 · 집계 제외</p>");
        if (analysis.UnboundCount is > 0)
            html.Append($"<p class=note>로트 미지정 {analysis.UnboundCount}건</p>");
        html.Append("</header>");
        if (rows.Count == 0)
            return html.Append("<h2>조회 결과 없음</h2></main></body></html>").ToString();

        html.Append("""
            <h2>조건별 통계</h2><table aria-label="조건별 통계"><thead><tr>
            <th>조건</th><th>로트 순번</th><th>단위</th><th>측정 / 대상</th><th>평균</th><th>최소</th><th>최대</th><th>표본 표준편차</th><th class="links">검사 기록 번호</th>
            </tr></thead><tbody>
            """);
        var groups = new int[rows.Count];
        var number = 0;
        foreach (var group in analysis.Groups)
            AddSummary(group, group.RunIds, group.LotId);
        foreach (var unmatched in rows.Where(row => row.Detail!.Conditions is null)
                     .GroupBy(row => row.Detail!.LotId, StringComparer.OrdinalIgnoreCase))
            AddSummary(null, unmatched.Select(row => row.RunId).ToArray(), unmatched.Key);

        if (analysis.QuantileTailFraction is { } tail)
        {
            html.Append("</tbody></table><h2>조건별 분위수</h2>");
            html.Append(CultureInfo.InvariantCulture, $"<p>하위·상위 각각 {tail:R} 비율로 제외 · 사분위수는 제외 전 측정값 기준</p>");
            html.Append("<p class=note>사분위수는 선형 보간(Type 7) · 각 끝에서 측정 수 × 비율의 정수 부분만큼 제외합니다. 동점도 순서대로 셉니다.</p>");
            if (analysis.Groups.Any(g => g.Conditions.SeparateRun is not null))
                html.Append("<p class=note>측정 조건이 불완전한 기록은 분위수 계산에서 제외합니다.</p>");
            html.Append("""
                <table aria-label="조건별 분위수"><thead><tr>
                <th>조건</th><th>단위</th><th>Q1</th><th>중앙값</th><th>Q3</th><th>전체 범위</th><th>한쪽 제외 수</th><th>하한</th><th>상한</th><th>상한 − 하한</th>
                </tr></thead><tbody>
                """);
            for (var i = 1; i <= number; i++)
            {
                var group = i <= analysis.Groups.Length ? analysis.Groups[i - 1] : null;
                var q = group?.Quantiles;
                html.Append($"""
                    <tr><th scope="row" data-label="조건"><a href="#group-{i}">조건 {i}</a></th>
                    <td data-label="단위">{Label(group?.Conditions.Unit)}</td><td data-label="Q1">{Number(q?.Q1)}</td>
                    <td data-label="중앙값">{Number(q?.Median)}</td><td data-label="Q3">{Number(q?.Q3)}</td>
                    <td data-label="전체 범위">{Number(q?.Range)}</td><td data-label="한쪽 제외 수">{Number(q?.ExcludedPerTail)}</td>
                    <td data-label="하한">{Number(q?.LowerQuantile)}</td><td data-label="상한">{Number(q?.UpperQuantile)}</td>
                    <td data-label="상한 − 하한">{Number(q?.Spread)}</td></tr>
                    """);
            }
        }

        html.Append("""
            </tbody></table>
            <h2>원본 기록</h2><table aria-label="원본 기록"><thead><tr>
            <th>행</th><th class="stamp">검사 시각 (UTC)</th><th>전체 판정</th><th>단계 판정</th><th>측정 판정</th><th>측정값</th><th>단위</th><th class="reason">제외 사유</th><th>조건별 통계</th>
            </tr></thead><tbody>
            """);
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var detail = row.Detail!;
            var time = row.RecordedAtUtc.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture);
            html.Append($"""
                <tr id="row-{i + 1}" tabindex="-1"><th scope="row" data-label="행">{i + 1}</th>
                <td class="stamp" data-label="검사 시각 (UTC)">{time}</td><td data-label="전체 판정">{Verdict(row.Status)}</td>
                <td data-label="단계 판정">{Verdict(detail.StepStatus)}</td><td data-label="측정 판정">{Verdict(detail.MetricStatus)}</td>
                <td data-label="측정값">{Number(detail.Value)}</td>
                <td data-label="단위">{Label(detail.Conditions?.Unit)}</td><td data-label="제외 사유">{Exclusion(detail)}</td>
                <td data-label="조건별 통계"><a href="#group-{groups[i]}" aria-label="{i + 1}행 조건별 통계로 돌아가기">조건 {groups[i]}</a></td></tr>
                """);
        }
        return html.Append("</tbody></table></main></body></html>").ToString();

        void AddSummary(RunRecordMetricGroup? group, string[] runIds, string? lotId)
        {
            number++;
            html.Append($"""
                <tr id="group-{number}" tabindex="-1"><th scope="row" data-label="조건">조건 {number}</th>
                <td data-label="로트 순번">{Lot(lotId)}</td><td data-label="단위">{Label(group?.Conditions.Unit)}</td>
                <td data-label="측정 / 대상">{group?.MeasuredCount ?? 0} / {runIds.Length}</td>
                <td data-label="평균">{Number(group?.Mean)}</td><td data-label="최소">{Number(group?.Minimum)}</td>
                <td data-label="최대">{Number(group?.Maximum)}</td><td data-label="표본 표준편차">{Number(group?.SampleStandardDeviation)}</td>
                <td class="links" data-label="검사 기록 번호">
                """);
            foreach (var id in runIds)
            {
                var index = ordinals[id];
                groups[index - 1] = number;
                html.Append($"<a href=\"#row-{index}\" aria-label=\"조건 {number} 원본 {index}행\">{index}</a>");
            }
            html.Append("</td></tr>");
        }
    }

    private static string Number(double? value)
    {
        if (value is not { } x || !double.IsFinite(x)) return "—";
        var exact = x.ToString("R", CultureInfo.InvariantCulture);
        var display = x.ToString("G7", CultureInfo.InvariantCulture);
        return display == exact ? display : $"<data value=\"{exact}\" title=\"{exact}\">{display}</data>";
    }

    private static string Label(string? text, string fallback = "—") =>
        string.IsNullOrWhiteSpace(text) || text.IndexOfAny(['/', '\\', ':', '@']) >= 0 || text.Any(char.IsControl)
            || text.Contains(".json", StringComparison.OrdinalIgnoreCase) || text.Contains(".ov3d", StringComparison.OrdinalIgnoreCase)
            || text.Contains(".c3d", StringComparison.OrdinalIgnoreCase) || text.Contains("www.", StringComparison.OrdinalIgnoreCase)
            || ToolRecipeValidationSampleDefinition.IsValidSourceSha256(text) || Guid.TryParse(text, out _)
            ? fallback : WebUtility.HtmlEncode(text);

    private static string Verdict(ResultStatus? status) => status switch
    {
        ResultStatus.Pass => "OK",
        ResultStatus.Fail => "NG",
        ResultStatus.Warning => "경고",
        ResultStatus.Error => "오류",
        ResultStatus.NotRun => "미검사",
        _ => "—"
    };

    private static string Exclusion(RunRecordHistoryDetail detail) => detail.Exclusion switch
    {
        "MissingOrAmbiguousStep" => "단계 확인 불가",
        "MissingOrAmbiguousMetric" => "측정 항목 확인 불가",
        "NonFinite" => "측정값 오류",
        "ErrorOrNotRun" when detail.StepStatus is ResultStatus.Error or ResultStatus.NotRun => $"단계 {Verdict(detail.StepStatus)}",
        "ErrorOrNotRun" when detail.MetricStatus is ResultStatus.Error or ResultStatus.NotRun => $"측정 {Verdict(detail.MetricStatus)}",
        "ErrorOrNotRun" => "검사 오류 또는 미검사",
        _ => "—"
    };
}
