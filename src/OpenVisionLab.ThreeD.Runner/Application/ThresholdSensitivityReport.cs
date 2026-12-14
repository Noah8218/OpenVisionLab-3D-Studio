using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Tools;

internal static class ThresholdSensitivityReport
{
    private sealed record SeriesKey(string Scope, string OwnerId, string Metric, string Unit, string LimitKind);
    private sealed record Candidate(
        string Id, SeriesKey Key, string OwnerName, double? Minimum, double? Maximum,
        int FalseReject, int FalseAccept, int TuningCount, IReadOnlyDictionary<int, double> Observations)
    {
        internal double Axis => Key.LimitKind == "Minimum" ? Minimum!.Value : Maximum!.Value;
    }

    private sealed record AppliedLimit(string Label, string Before, string Suggested, string Applied);

    public static int Run(string inputPath, string reportPath)
    {
        try
        {
            var input = Path.GetFullPath(inputPath);
            var output = Path.GetFullPath(reportPath);
            Require(!string.Equals(input, output, StringComparison.OrdinalIgnoreCase)
                && !File.Exists(output) && !Directory.Exists(output), "출력 경로에 이미 파일 또는 폴더가 있습니다.");

            using var stream = File.OpenRead(input);
            using var document = JsonDocument.Parse(stream);
            var html = Build(document.RootElement);
            WriteNewReport(output, html);
            return 0;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or InvalidDataException
            or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException
            or OverflowException or NotSupportedException)
        {
            Console.Error.WriteLine($"민감도 보고서를 저장할 수 없습니다. {exception.Message}");
            return 1;
        }
    }

    private static string Build(JsonElement root)
    {
        ValidateUniqueProperties(root);
        var sensitivity = root.GetProperty("sensitivity");
        var inputHash = ReadHash(sensitivity, "inputRecipeSha256");
        var manifestHash = ReadHash(sensitivity, "validationSetManifestSha256");
        foreach (var optionalHash in new[] { "manifestRecipeContentSha256", "manifestCalculationContextSha256" })
        {
            if (sensitivity.GetProperty(optionalHash).ValueKind != JsonValueKind.Null) _ = ReadHash(sensitivity, optionalHash);
        }

        var selectedId = Text(sensitivity, "selectedCandidateId");
        var mode = Text(sensitivity, "appliedMode");
        var manual = mode == "manualOverride";
        Require(Text(root, "schemaVersion") == (manual ? "2.0" : "1.0")
            && (manual || mode == "candidate")
            && Text(sensitivity, "candidateCollectionReference") == "/candidates/candidates"
            && Text(sensitivity, "candidateKey") == "candidateId"
            && Text(sensitivity, "candidatePopulation") == "Tuning"
            && Text(sensitivity, "appliedValuesReference") == (manual ? "/evidence/manualCorrection/parameterChanges" : "/evidence/proposal/changes")
            && Text(sensitivity, "appliedValueField") == (manual ? "manualValue" : "proposedValue")
            && Text(sensitivity, "heldOutEvidenceReference") == "/evidence/heldOutSamples"
            && Count(sensitivity, "errorWeightPerMisclassification") == 1
            && Text(sensitivity, "businessCostPolicy") == "unspecified"
            && HasFields(sensitivity, "candidateAxisFields", ["scope", "ownerId", "metricName", "unit", "limitKind", "minimum", "maximum"])
            && HasFields(sensitivity, "candidateCountFields", ["goodRejectedCount", "badAcceptedCount", "developmentSampleCount"])
            && HasFields(sensitivity, "errorRankingFields", ["errorCount", "badAcceptedCount", "goodRejectedCount"]),
            "저장된 민감도 참조가 지원하는 진단 형식과 다릅니다.");

        var samples = root.GetProperty("developmentExecution").GetProperty("samples").EnumerateArray().ToArray();
        var tuning = new Dictionary<int, JsonElement>();
        foreach (var sample in samples)
        {
            var role = Text(sample, "role");
            var expectation = role == "Good" ? "Ok" : "Ng";
            var recordedUsage = sample.GetProperty("usage").GetString();
            var recordedExpectation = sample.GetProperty("expectation").GetString();
            var order = Count(sample, "order");
            Require(Text(sample, "effectiveUsage") == "Adjustment" && (role is "Good" or "Bad")
                && Text(sample, "effectiveExpectation") == expectation
                && (recordedUsage is null or "Adjustment")
                && (recordedExpectation is null || recordedExpectation == expectation)
                && order > 0 && tuning.TryAdd(order, sample),
                "Tuning 샘플의 역할 또는 순서가 올바르지 않습니다.");
            _ = ReadHash(sample, "sourceContentSha256");
        }

        var candidateReport = root.GetProperty("candidates");
        Require(Text(candidateReport, "contractVersion") == ToolRecipeThresholdCandidateReport.CurrentContractVersion
            && Count(candidateReport, "developmentSampleCount") == tuning.Count, "저장된 Tuning 건수가 일치하지 않습니다.");
        var recorded = candidateReport.GetProperty("candidates").EnumerateArray().ToArray();
        var byId = new Dictionary<string, (Candidate Data, JsonElement Raw)>(StringComparer.Ordinal);
        foreach (var raw in recorded)
        {
            var candidate = ReadCandidate(raw, tuning);
            Require(byId.TryAdd(candidate.Id, (candidate, raw)), "후보 ID가 중복되었습니다.");
        }

        Require(byId.TryGetValue(selectedId, out var selected), "선택한 후보가 저장된 후보 목록에 없습니다.");
        var evidence = root.GetProperty("evidence");
        _ = ReadHash(evidence, "recipeSourceSha256");
        var proposal = evidence.GetProperty("proposal");
        Require(Text(evidence, "contractVersion") == ToolRecipeThresholdCorrectionEvidence.CurrentContractVersion
            && Text(proposal, "contractVersion") == ToolRecipeThresholdParameterProposal.CurrentContractVersion
            && selected.Data.Key.Scope == "StepMetric" && Text(proposal, "candidateId") == selectedId
            && Text(proposal, "stepId") == selected.Data.Key.OwnerId && Text(proposal, "metricName") == selected.Data.Key.Metric
            && Text(proposal, "limitKind") == selected.Data.Key.LimitKind
            && JsonElement.DeepEquals(proposal.GetProperty("candidate"), selected.Raw),
            "선택한 후보와 적용 기록이 일치하지 않습니다.");

        var applied = ReadApplied(proposal, evidence.GetProperty("manualCorrection"), selected.Data, manual);
        var html = StartHtml(inputHash, manifestHash);
        AppendApplied(html, selected.Data, applied, manual);
        var groups = byId.Values.Select(item => item.Data).GroupBy(candidate => candidate.Key)
            .OrderByDescending(group => group.Key == selected.Data.Key);
        foreach (var group in groups)
        {
            var first = group.First();
            Require(group.All(candidate => candidate.OwnerName == first.OwnerName
                && candidate.Observations.Count == first.Observations.Count
                && candidate.Observations.All(observation => first.Observations.TryGetValue(observation.Key, out var value) && value == observation.Value)),
                "같은 비교 조건의 후보가 서로 다른 Tuning 관측을 참조합니다.");
            var open = group.Key == selected.Data.Key ? " open" : string.Empty;
            html.AppendLine($"""<details{open} data-owner="{Encode(group.Key.OwnerId)}" data-scope="{Encode(group.Key.Scope)}"><summary>{GroupLabel(first)}</summary>""");
            foreach (var slice in group.GroupBy(candidate => group.Key.LimitKind == "Range" ? candidate.Minimum : null)
                .OrderByDescending(slice => slice.Any(candidate => candidate.Id == selectedId))
                .ThenBy(slice => slice.Key))
            {
                var axis = group.Key.LimitKind == "Minimum" ? "하한" : "상한";
                var points = slice.OrderBy(candidate => candidate.Axis).ToArray();
                var condition = slice.Key is { } minimum ? $"고정 하한 {Number(minimum)}" : string.Empty;
                html.AppendLine($"""<div class="comparison"><h3>{(condition.Length == 0 ? axis : $"{condition} · {axis} 변경")}</h3>""");
                if (points.Length >= 2)
                {
                    AppendPlot(html, points, axis, selectedId);
                }
                AppendTable(html, points, selectedId);
                html.AppendLine("</div>");
            }
            html.AppendLine("</details>");
        }

        return html.Append("</main></body></html>").ToString();
    }

    private static Candidate ReadCandidate(JsonElement raw, IReadOnlyDictionary<int, JsonElement> tuning)
    {
        var unit = raw.GetProperty("unit").GetString() ?? throw new InvalidDataException("측정 단위가 누락되었습니다.");
        var key = new SeriesKey(Text(raw, "scope"), Text(raw, "ownerId"), Text(raw, "metricName"), unit, Text(raw, "limitKind"));
        var minimum = Limit(raw.GetProperty("minimum"));
        var maximum = Limit(raw.GetProperty("maximum"));
        Require(key.Scope is "StepMetric" or "RegionMetric", "지원하지 않는 측정 범위입니다.");
        Require(key.LimitKind switch
        {
            "Minimum" => minimum.HasValue && !maximum.HasValue,
            "Maximum" => maximum.HasValue && !minimum.HasValue,
            "Range" => minimum.HasValue && maximum.HasValue && minimum <= maximum,
            _ => false
        }, "후보의 하한 또는 상한이 올바르지 않습니다.");

        var decisions = new Dictionary<int, double>();
        var goodAccepted = 0;
        var goodRejected = 0;
        var badAccepted = 0;
        var badRejected = 0;
        foreach (var decision in raw.GetProperty("decisions").EnumerateArray())
        {
            var order = Count(decision, "sampleOrder");
            Require(tuning.TryGetValue(order, out var sample), "후보가 Tuning 목록 밖의 샘플을 참조합니다.");
            var role = Text(decision, "expectedRole");
            var value = Finite(decision.GetProperty("value"));
            Require(role == Text(sample, "role")
                && string.Equals(Text(decision, "sampleIdentity"), Text(sample, "sourceContentSha256"), StringComparison.OrdinalIgnoreCase)
                && Text(decision, "sourcePath") == Text(sample, "sourcePath")
                && decisions.TryAdd(order, value)
                && HasRecordedMetric(sample, key, decision, value), "후보가 저장된 Tuning 지표와 일치하지 않습니다.");
            switch (role, Text(decision, "predictedRole"), Text(decision, "decision"))
            {
                case ("Good", "Good", "CorrectGood"): goodAccepted++; break;
                case ("Good", "Bad", "FalseReject"): goodRejected++; break;
                case ("Bad", "Good", "FalseAccept"): badAccepted++; break;
                case ("Bad", "Bad", "CorrectBad"): badRejected++; break;
                default: throw new InvalidDataException("저장된 후보의 판정 분류가 일치하지 않습니다.");
            }
        }

        Require(goodAccepted + goodRejected > 0 && badAccepted + badRejected > 0
            && goodAccepted == Count(raw, "goodAcceptedCount") && goodRejected == Count(raw, "goodRejectedCount")
            && badAccepted == Count(raw, "badAcceptedCount") && badRejected == Count(raw, "badRejectedCount")
            && decisions.Count == Count(raw, "developmentSampleCount") && goodAccepted + badRejected == Count(raw, "correctCount")
            && goodRejected + badAccepted == Count(raw, "errorCount"), "저장된 후보의 판정 건수가 일치하지 않습니다.");
        return new Candidate(Text(raw, "candidateId"), key, Text(raw, "ownerName"), minimum, maximum,
            goodRejected, badAccepted, decisions.Count, decisions);
    }

    private static bool HasRecordedMetric(JsonElement sample, SeriesKey key, JsonElement decision, double value)
    {
        // Region observations are persisted in the candidate decisions rather than the step metric records.
        if (key.Scope == "RegionMetric") return key.Metric == "Mean raw height"
            || (key.Metric == "Valid cell ratio" && key.Unit == "ratio" && value is >= 0 and <= 1);
        var locator = decision.GetProperty("evidenceLocator").GetString();
        var metricName = key.Metric;
        if (!string.IsNullOrEmpty(locator))
        {
            metricName = key.Metric switch
            {
                C3DCompletenessMetricNames.MinimumFiniteCoverage => C3DCompletenessMetricNames.FiniteCoverage(locator),
                C3DCompletenessMetricNames.MinimumReferenceRelativeMean or C3DCompletenessMetricNames.MaximumReferenceRelativeMean
                    => C3DCompletenessMetricNames.ReferenceRelativeMean(locator),
                _ => string.Empty
            };
        }

        return sample.GetProperty("steps").EnumerateArray()
            .Where(step => Text(step, "stepId") == key.OwnerId)
            .SelectMany(step => step.GetProperty("metrics").EnumerateArray())
            .Any(metric => Text(metric, "name") == metricName && metric.GetProperty("unit").GetString() == key.Unit
                && metric.GetProperty("value").GetDouble() == value);
    }

    private static AppliedLimit[] ReadApplied(JsonElement proposal, JsonElement correction, Candidate selected, bool manual)
    {
        var limitKind = Enum.Parse<ToolRecipeThresholdLimitKind>(selected.Key.LimitKind);
        var mapping = ToolRecipeThresholdCandidateParameterMapper.SupportedMappings.SingleOrDefault(item =>
            item.ToolId == Text(proposal, "toolId") && item.MetricName == selected.Key.Metric && item.LimitKind == limitKind);
        Require(mapping is not null && (manual ? correction.ValueKind == JsonValueKind.Object : correction.ValueKind == JsonValueKind.Null),
            "선택한 지표와 적용할 공차 항목이 일치하지 않습니다.");
        var original = ReadParameters(proposal.GetProperty("changes"));
        var overrides = manual ? ReadParameters(correction.GetProperty("parameterChanges")) : null;
        var parameterNames = mapping!.ParameterNames;
        Require(original.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(parameterNames)
            && (overrides is null || overrides.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(parameterNames)),
            "적용할 공차 값이 누락되었거나 중복되었습니다.");
        var values = new List<AppliedLimit>();
        var applied = new List<double>();
        foreach (var name in parameterNames)
        {
            var lower = limitKind == ToolRecipeThresholdLimitKind.Minimum
                || (limitKind == ToolRecipeThresholdLimitKind.Range && values.Count == 0);
            var change = original[name];
            var before = Text(change, "beforeValue");
            var suggested = Text(change, "proposedValue");
            var expected = lower ? selected.Minimum : selected.Maximum;
            Require(ParseFinite(suggested) == expected, "후보 공차 값과 적용 기록이 일치하지 않습니다.");
            _ = ParseFinite(before);
            var appliedValue = suggested;
            if (overrides is not null)
            {
                var entry = overrides[name];
                Require(Text(entry, "suggestedValue") == suggested, "수동 적용 기록의 후보 공차 값이 일치하지 않습니다.");
                appliedValue = Text(entry, "manualValue");
            }
            applied.Add(ParseFinite(appliedValue));
            values.Add(new AppliedLimit(lower ? "하한" : "상한", before, suggested, appliedValue));
        }

        Require(applied.Count != 2 || applied[0] <= applied[1], "적용한 하한이 상한보다 높습니다.");
        Require(!manual || (Text(correction, "contractVersion") == ToolRecipeThresholdManualCorrectionEvidence.CurrentContractVersion
            && values.Any(item => item.Suggested != item.Applied)), "수동 적용의 변경 기록이 올바르지 않습니다.");
        return values.ToArray();
    }

    private static Dictionary<string, JsonElement> ReadParameters(JsonElement changes)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var change in changes.EnumerateArray())
        {
            Require(result.TryAdd(Text(change, "parameterName"), change), "공차 항목이 중복되었습니다.");
        }
        return result;
    }

    private static StringBuilder StartHtml(string inputHash, string manifestHash) => new($$"""
        <!doctype html>
        <html lang="ko"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'">
        <title>임계값별 과검·미검 비교</title>
        <style>
        *{box-sizing:border-box} body{margin:0;background:#f1f4f6;color:#172936;font:16px/1.45 "Malgun Gothic","Segoe UI",sans-serif}
        main{max-width:960px;margin:auto;padding:20px} section,details{background:white;border:1px solid #c5d1db;border-radius:8px;padding:12px 16px;margin:10px 0;overflow-wrap:anywhere}
        h1{margin:0;font-size:1.8rem} h2{margin:0 0 8px;font-size:1.2rem} h3{margin:14px 0 4px;font-size:1rem}
        summary{font-weight:700;cursor:pointer}
        p{margin:.5rem 0} .scroll{overflow-x:auto} table{width:100%;border-collapse:collapse;font-variant-numeric:tabular-nums}
        th,td{border-bottom:1px solid #dce3e9;padding:6px 9px;text-align:right;white-space:nowrap} th:first-child,td:first-child{text-align:left}
        th{background:#eef3f7} .selected{background:#e5f4e9;font-weight:700} .selected circle{stroke:#1d6349}
        .legend{font-weight:600} .reject{color:#8b360c} .accept{color:#175c81}
        svg{width:100%;height:auto;display:block} svg text{fill:#172936;font:13px "Malgun Gothic","Segoe UI",sans-serif}
        svg .axis{stroke:#708592;stroke-width:1} svg .reject{stroke:#8b360c} svg .accept{stroke:#175c81} svg polyline{fill:none;stroke-width:2}
        </style></head>
        <body><main data-recipe-sha256="{{Encode(inputHash)}}" data-manifest-sha256="{{Encode(manifestHash)}}">
        <h1>임계값별 과검·미검 비교</h1>
        <p>과검·미검 각 1건을 같은 비중으로 집계 · 현장 비용 미반영</p>
        <p class="legend"><span class="reject">○ 과검 · 양품을 NG로 판정</span>　<span class="accept">■ 미검 · 불량을 OK로 판정</span></p>
        """);

    private static void AppendApplied(StringBuilder html, Candidate selected, AppliedLimit[] applied, bool manual)
    {
        html.AppendLine($"""<section data-candidate="{Encode(selected.Id)}"><h2>선택한 후보와 적용값</h2><p>{GroupLabel(selected)} · {(manual ? "수동 적용" : "후보 적용")}</p><div class="scroll"><table><thead><tr><th scope="col">공차</th><th scope="col">기존값</th><th scope="col">후보값</th><th scope="col">적용값</th></tr></thead><tbody>""");
        foreach (var item in applied)
        {
            html.AppendLine($"<tr><th scope=\"row\">{item.Label}</th><td>{Encode(item.Before)}</td><td>{Encode(item.Suggested)}</td><td>{Encode(item.Applied)}</td></tr>");
        }
        html.AppendLine("</tbody></table></div></section>");
    }

    private static void AppendTable(StringBuilder html, Candidate[] points, string selectedId)
    {
        html.AppendLine("""<div class="scroll"><table><thead><tr><th scope="col">후보</th><th scope="col">하한</th><th scope="col">상한</th><th scope="col">과검</th><th scope="col">미검</th><th scope="col">Tuning 샘플 수</th></tr></thead><tbody>""");
        foreach (var point in points)
        {
            var selected = point.Id == selectedId;
            var selectionClass = selected ? " class=\"selected\"" : string.Empty;
            html.AppendLine($"""<tr data-candidate="{Encode(point.Id)}"{selectionClass}><th scope="row">{(selected ? "선택" : "—")}</th><td>{Number(point.Minimum)}</td><td>{Number(point.Maximum)}</td><td>{point.FalseReject}</td><td>{point.FalseAccept}</td><td>{point.TuningCount}</td></tr>""");
        }
        html.AppendLine("</tbody></table></div>");
    }

    private static void AppendPlot(StringBuilder html, Candidate[] points, string axis, string selectedId)
    {
        var minimum = points[0].Axis;
        var maximum = points[^1].Axis;
        var highest = Math.Max(1, points.Max(point => Math.Max(point.FalseReject, point.FalseAccept)));
        double X(double value)
        {
            if (minimum == maximum) return 380;
            var span = maximum - minimum;
            var fraction = double.IsFinite(span) ? (value - minimum) / span
                : ((value / 2) - (minimum / 2)) / ((maximum / 2) - (minimum / 2));
            return 100 + (560 * fraction);
        }
        double Y(int value) => 124 - (100d * value / highest);

        html.AppendLine($"""
            <svg viewBox="0 0 760 174" role="img" aria-label="{axis}별 과검 및 미검 건수">
            <text x="15" y="15">건수</text><path class="axis" d="M100 24 V124 H660" fill="none"/>
            <text x="77" y="28" text-anchor="end">{highest}</text><text x="77" y="129" text-anchor="end">0</text>
            <text x="380" y="165" text-anchor="middle">{axis}</text>
            """);
        html.AppendLine(minimum == maximum
            ? $"""<text x="380" y="144" text-anchor="middle">{Number(minimum)}</text>"""
            : $"""<text x="100" y="144" text-anchor="middle">{Number(minimum)}</text><text x="660" y="144" text-anchor="middle">{Number(maximum)}</text>""");

        var duplicateAxes = points.GroupBy(point => point.Axis).Where(group => group.Skip(1).Any()).Select(group => group.Key).ToHashSet();
        for (var index = 1; index < points.Length; index++)
        {
            var previous = points[index - 1];
            var current = points[index];
            if (duplicateAxes.Contains(previous.Axis) || duplicateAxes.Contains(current.Axis)) continue;
            html.AppendLine($"""<polyline class="reject" stroke-dasharray="5 4" points="{Number(X(previous.Axis))},{Number(Y(previous.FalseReject))} {Number(X(current.Axis))},{Number(Y(current.FalseReject))}"/>""");
            html.AppendLine($"""<polyline class="accept" points="{Number(X(previous.Axis))},{Number(Y(previous.FalseAccept))} {Number(X(current.Axis))},{Number(Y(current.FalseAccept))}"/>""");
        }

        foreach (var point in points)
        {
            var x = X(point.Axis);
            html.AppendLine($"""<g data-candidate="{Encode(point.Id)}"><title>{axis} {Number(point.Axis)} · 과검 {point.FalseReject} · 미검 {point.FalseAccept}{(point.Id == selectedId ? " · 선택" : "")}</title>""");
            if (point.Id == selectedId)
            {
                html.AppendLine($"""<circle cx="{Number(x)}" cy="{Number(Y(point.FalseReject))}" r="9" fill="none" stroke="#1d6349" stroke-width="2"/><circle cx="{Number(x)}" cy="{Number(Y(point.FalseAccept))}" r="9" fill="none" stroke="#1d6349" stroke-width="2"/>""");
            }
            html.AppendLine($"""<circle class="reject" cx="{Number(x)}" cy="{Number(Y(point.FalseReject))}" r="5" fill="white" stroke-width="2"/>""");
            html.AppendLine($"""<rect class="accept" x="{Number(x - 2.5)}" y="{Number(Y(point.FalseAccept) - 2.5)}" width="5" height="5" fill="#175c81"/></g>""");
        }
        html.AppendLine("</svg>");
    }

    private static string GroupLabel(Candidate candidate)
    {
        var ownerFallback = candidate.Key.Scope == "StepMetric" ? "Tool" : "영역";
        var owner = candidate.OwnerName == candidate.Key.OwnerId ? ownerFallback : DisplayName(candidate.OwnerName, ownerFallback);
        if (owner == "Thickness") owner = "두께";
        var metric = candidate.Key.Metric switch { "Mean" => "평균", "Maximum" => "최대", "Minimum" => "최소", _ => candidate.Key.Metric };
        var limit = candidate.Key.LimitKind switch { "Minimum" => "하한", "Maximum" => "상한", _ => "범위" };
        var unit = DisplayName(candidate.Key.Unit, string.Empty);
        return $"{Encode(owner)} · {Encode(DisplayName(metric, "측정값"))}{(unit.Length == 0 ? string.Empty : $" ({Encode(unit)})")} · {limit}";
    }

    private static string DisplayName(string value, string fallback) =>
        value.Contains('\\') || Path.IsPathRooted(value) || value.Contains(".json", StringComparison.OrdinalIgnoreCase)
        || value.Contains(".ov3d", StringComparison.OrdinalIgnoreCase) || value.StartsWith("threshold.", StringComparison.OrdinalIgnoreCase)
        || ToolRecipeValidationSampleDefinition.IsValidSourceSha256(value) ? fallback : value;

    private static void ValidateUniqueProperties(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in value.EnumerateObject())
            {
                Require(keys.Add(property.Name), "진단 기록에 같은 필드가 중복되었습니다.");
                ValidateUniqueProperties(property.Value);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in value.EnumerateArray()) ValidateUniqueProperties(element);
        }
    }

    private static bool HasFields(JsonElement source, string property, string[] expected) =>
        source.GetProperty(property).EnumerateArray().Select(item => item.GetString()).SequenceEqual(expected, StringComparer.Ordinal);

    private static string ReadHash(JsonElement source, string property)
    {
        var hash = Text(source, property);
        Require(hash.Length == 64 && hash.All(Uri.IsHexDigit), "원본 SHA-256 형식이 올바르지 않습니다.");
        return hash;
    }

    private static string Text(JsonElement source, string property)
    {
        var text = source.GetProperty(property).GetString();
        return !string.IsNullOrWhiteSpace(text) ? text : throw new InvalidDataException("필수 진단 값이 비어 있습니다.");
    }

    private static int Count(JsonElement source, string property)
    {
        var count = source.GetProperty(property).GetInt32();
        return count >= 0 ? count : throw new InvalidDataException("진단 건수가 음수입니다.");
    }

    private static double? Limit(JsonElement value) => value.ValueKind == JsonValueKind.Null ? null : Finite(value);
    private static double Finite(JsonElement value)
    {
        if (!value.TryGetDouble(out var number) || !double.IsFinite(number)) throw new InvalidDataException("후보 측정값이 유한하지 않습니다.");
        if (number == 0)
        {
            var token = value.GetRawText().AsSpan();
            var exponent = token.IndexOfAny('e', 'E');
            var significand = exponent < 0 ? token : token[..exponent];
            Require(!significand.ContainsAnyInRange('1', '9'), "후보 측정값을 원래 정밀도로 표시할 수 없습니다.");
        }
        return number;
    }
    private static double ParseFinite(string value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
            ? number : throw new InvalidDataException("공차 값이 올바른 숫자가 아닙니다.");
    private static string Encode(string value) => WebUtility.HtmlEncode(value);
    private static string Number(double? value) => value?.ToString("R", CultureInfo.InvariantCulture) ?? "—";

    private static void Require(bool valid, string message)
    {
        if (!valid) throw new InvalidDataException(message);
    }

    private static void WriteNewReport(string path, string html)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = $"{path}.tmp.{Guid.NewGuid():N}";
        var owned = false;
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                owned = true;
                var bytes = Encoding.UTF8.GetBytes(html);
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporaryPath, path, overwrite: false);
            owned = false;
        }
        finally
        {
            if (owned) File.Delete(temporaryPath);
        }
    }
}
