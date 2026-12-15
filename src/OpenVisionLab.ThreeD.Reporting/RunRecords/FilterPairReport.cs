using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Tools;
using OpenVisionLab.Vision3D.FeatureExtraction;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

/// <summary>Pair immutable step results by original source, allowing only a direct Median or outlier filter to differ.</summary>
public static class FilterPairReport
{
    // Preserve the Runner's InvalidDataException contract without parsing its English diagnostics in Studio.
    public enum SourceIssue { Duplicate, Unmatched, NoCell }

    private static InvalidDataException SourceError(SourceIssue issue, string message) =>
        new(message) { Data = { [typeof(SourceIssue)] = issue } };

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };

    private sealed record DetectionStudy(string Metric, string Unit, bool IndependentTrials, int MinimumSpecimens,
        int MinimumLots, double MaximumEscapeRate, double MaximumFalseRejectRate, double CriticalMultiplier);
    private sealed record Manifest(int SchemaVersion, string StepId, string[] RecipeSha256, Label[] Samples,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DetectionStudy? DetectionStudy = null);
    private sealed record Label(string SourceSha256, string[] RecordSha256, string Specimen, string Lot,
        string LabelOrigin, bool Verified, string Expected, Size? Size,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? ReferenceValue = null);
    private sealed record Size(string Type, double Height, int WidthCells, double AngleDegrees, int Column, int Row, bool Missing);
    private sealed record Route(ToolRecipeDocument Recipe, string Hash, ToolRecipeStep Step, ToolRecipeStep? Filter);
    private sealed record Reading(string Hash, InspectionRunSource Source, ResultStatus Status, double? Value,
        double? ChangeCount, string? FilterOutput);
    private sealed record Pair(Label Label, Reading[] Runs);

    public static void CreateTemplate(string directory, string raw, string filtered, string? outlier, string stepId, string output) =>
        CreateTemplateWithHash(directory, raw, filtered, outlier, stepId, output);

    public static string CreateTemplateWithHash(string directory, string raw, string filtered, string? outlier, string stepId, string output)
    {
        var routes = Bind(raw, filtered, outlier, stepId);
        var pairs = Read(directory, routes);
        var samples = pairs.Select(pair => pair.Label).ToArray();
        var plan = new Manifest(1, stepId, routes.Select(r => r.Hash).ToArray(), samples);
        if (!output.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
        {
            return WriteNew(output, ".json", JsonSerializer.Serialize(plan, Options));
        }

        // Labels are entered without exposing inspection results or local directory names.
        var source = routes[0].Recipe.Source;
        var payload = JsonSerializer.Serialize(new
        {
            manifest = plan, width = source.GridWidth, height = source.GridHeight,
            metric = StudyMetric(routes[0]), unit = source.Unit, teachingSha256 = source.ContentSha256,
            files = pairs.Select(p => Path.GetFileName(p.Runs[0].Source.Path))
        }, Options);
        using var stream = typeof(FilterPairReport).Assembly.GetManifestResourceStream("FilterPairForm.html")
            ?? throw new InvalidOperationException("Missing label form.");
        using var reader = new StreamReader(stream);
        return WriteNew(output, ".html", reader.ReadToEnd().Replace("<!--LABEL_DATA-->", payload, StringComparison.Ordinal));
    }

    public static void Compare(string directory, string raw, string filtered, string? outlier, string manifest, string? source, string output) =>
        CompareWithSources(directory, raw, filtered, outlier, manifest, source is null ? [] : [source], output);

    public static void CompareWithSources(string directory, string raw, string filtered, string? outlier, string manifest,
        IReadOnlyList<string> sources, string output) =>
        CompareWithSourcesAndHash(directory, raw, filtered, outlier, manifest, sources, output);

    public static string CompareWithSourcesAndHash(string directory, string raw, string filtered, string? outlier,
        string manifest, IReadOnlyList<string> sources, string output)
    {
        var plan = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(manifest), Options);
        if (plan is not { SchemaVersion: 1 or 2 } || plan.Samples.Any(s => s is null))
            throw new InvalidDataException();
        var routes = Bind(raw, filtered, outlier, plan.StepId);
        ValidateStudy(plan, routes);
        var pairs = Read(directory, routes);
        if (!plan.RecipeSha256.SequenceEqual(routes.Select(r => r.Hash)) || plan.Samples.Length != pairs.Length)
            throw new InvalidDataException();

        var specimens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var bySource = plan.Samples.ToDictionary(s => s.SourceSha256);
        for (var i = 0; i < pairs.Length; i++)
        {
            var expected = pairs[i].Label;
            if (!bySource.TryGetValue(expected.SourceSha256, out var label)
                || !expected.RecordSha256.SequenceEqual(label.RecordSha256)
                || string.IsNullOrWhiteSpace(label.Lot) || string.IsNullOrWhiteSpace(label.Specimen)
                || !specimens.Add(label.Specimen.Trim()) || label.LabelOrigin is not ("reference" or "synthetic")
                || label.LabelOrigin != plan.Samples[0].LabelOrigin
                || !label.Verified || label.Expected is not ("OK" or "NG"))
                throw new InvalidDataException("The label must identify one verified specimen per source.");
            var grid = routes[0].Recipe.Source;
            if (label.Size is { } size && (size.Type is not ("bump" or "pit" or "noise")
                || (size.Type == "noise") != (label.Expected == "OK")
                || size.Height <= 0 || !double.IsFinite(size.Height) || size.AngleDegrees is < 0 or >= 180
                || !double.IsFinite(size.AngleDegrees) || size.WidthCells <= 0 || size.WidthCells > grid.GridWidth
                || size.Column < 0 || size.Column >= grid.GridWidth || size.Row < 0 || size.Row >= grid.GridHeight))
                throw new InvalidDataException("Invalid independent size or location.");
            pairs[i] = new(label, pairs[i].Runs);
        }

        var locations = new Dictionary<int, Location>();
        foreach (var path in sources)
        {
            var (row, cells) = Locate(path, routes, pairs);
            if (!locations.TryAdd(row, cells)) throw SourceError(SourceIssue.Duplicate, "Duplicate filter source.");
        }
        return WriteNew(output, ".html", Render(routes, pairs, locations, plan.DetectionStudy));
    }

    private static Route[] Bind(string raw, string filtered, string? outlier, string stepId)
    {
        string[] paths = outlier is null ? [raw, filtered] : [raw, filtered, outlier];
        var routes = new List<Route>();
        string? baseline = null;
        foreach (var path in paths)
        {
            var recipe = ToolRecipeDocumentStore.Load(path, out var hash);
            var step = recipe.Steps.SingleOrDefault(s => s.Id == stepId);
            if (step is null || step.ToolId is not ("thickness" or "warpage") || step.AcceptanceLimitsConfigured == false
                || recipe.Source.Format != "C3D" || recipe.Source.GridWidth is not > 0 || recipe.Source.GridHeight is not > 0
                || !ToolRecipeValidator.ValidateForStepExecution(recipe, stepId).IsValid || step.InputEntityIds.Count < 2)
                throw new InvalidDataException("Expected a configured Thickness or Warpage step.");
            ToolRecipeStep? filter = null;
            var comparable = recipe;
            if (routes.Count == 0)
            {
                if (step.InputEntityIds[0] != recipe.Source.Id) throw new InvalidDataException();
                baseline = recipe.CreateStepExecutionContext(stepId);
            }
            else
            {
                filter = recipe.Steps.SingleOrDefault(s => s.OutputEntityId == step.InputEntityIds[0]);
                if (filter is null || filter.InputEntityIds is not [var input] || input != recipe.Source.Id
                    || filter.ToolId is not ("filter" or "remove-outlier-pixels")
                    || filter.ToolId == "filter" && !filter.Parameters.Any(p => p.Name == "Method" && p.Value == "Median")
                    || paths.Length == 3 && filter.ToolId != (routes.Count == 1 ? "filter" : "remove-outlier-pixels"))
                    throw new InvalidDataException("Expected one direct Median or outlier filter.");
                var direct = step with { InputEntityIds = [recipe.Source.Id, .. step.InputEntityIds.Skip(1)] };
                // Only undo the filter binding for comparison. Keep the authored rectangle and all acceptance limits.
                var selections = recipe.Selections!.Select(s =>
                {
                    if (!step.InputEntityIds.Skip(1).Contains(s.Id)) return s;
                    var b = s.SourceBinding;
                    if (b.Format != "HeightField" || b.OwnerEntityId != filter.OutputEntityId
                        || b.RootSourceContentSha256 != recipe.Source.ContentSha256 || b.Unit != recipe.Source.Unit
                        || b.FrameId != recipe.Source.FrameId || b.GridWidth != recipe.Source.GridWidth || b.GridHeight != recipe.Source.GridHeight)
                        throw new InvalidDataException("Mismatched filter ROI owner.");
                    return s with { SourceBinding = new("C3D", b.RootSourceContentSha256!, b.GridWidth, b.GridHeight) };
                }).ToArray();
                comparable = recipe with { Steps = recipe.Steps.Select(s => s.Id == stepId ? direct : s).ToArray(), Selections = selections };
            }
            if (comparable.CreateStepExecutionContext(stepId) != baseline)
                throw new InvalidDataException("ROI, limits or measurement context changed.");
            routes.Add(new(recipe, hash, step, filter));
        }
        return routes.ToArray();
    }

    private static Pair[] Read(string directory, Route[] routes)
    {
        var groups = new Dictionary<string, Reading[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly))
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException();
            var record = InspectionRunRecordJson.ReadEvidence(path, out var hash);
            var index = Array.FindIndex(routes, r => r.Hash == record.Recipe.Sha256);
            if (index < 0) continue;
            var key = record.Source.Sha256;
            if (!ToolRecipeValidationSampleDefinition.IsValidSourceSha256(key) || record.Source.ByteLength <= 0
                || record.WorkflowKind != RunRecordWorkflowKind.Inspection)
                throw new InvalidDataException();
            if (!groups.TryGetValue(key, out var runs)) groups.Add(key, runs = new Reading[routes.Length]);
            if (runs[index] is not null) throw new InvalidDataException("Duplicate recipe and source.");
            runs[index] = Project(record, hash, routes[index]);
        }

        if (groups.Count == 0) throw new InvalidDataException("No matching run records.");
        return groups.OrderBy(g => g.Key, StringComparer.Ordinal).Select(group =>
        {
            var runs = group.Value;
            if (runs.Any(r => r is null) || runs.Any(r => (r.Source with { Path = "" }) != (runs[0].Source with { Path = "" })))
                throw new InvalidDataException("Missing or inconsistent inspection pair.");
            return new Pair(new(group.Key, runs.Select(r => r.Hash).ToArray(), "", "", "", false, "Unset", null), runs);
        }).ToArray();
    }

    private static Reading Project(InspectionRunRecord record, string hash, Route route)
    {
        var recipe = route.Recipe;
        var steps = InspectionRunRecordReports.ValidateInspectionEvidence(record, recipe, route.Hash);
        if (record.SourceQualityEvidence?.Report is { } quality &&
            (quality.Grid.Width != recipe.Source.GridWidth || quality.Grid.Height != recipe.Source.GridHeight))
            throw new InvalidDataException();
        var step = steps.Single(s => s.Id == route.Step.Id);
        var input = record.Source.Sha256;
        string? output = null;
        double? count = null;
        if (route.Filter is { } filter)
        {
            var preparation = steps.Single(s => s.Id == filter.Id);
            if (preparation.RecipeIndex >= step.RecipeIndex || preparation.Status != ResultStatus.Pass
                || !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(preparation.OutputContentSha256))
                throw new InvalidDataException("Missing filter evidence.");
            input = output = preparation.OutputContentSha256!;
            var name = filter.ToolId == "filter" ? "Changed sample count" : "Removed outlier count";
            var metric = preparation.Metrics.Single(m => m.Name == name);
            count = metric.Value;
            if (metric.Kind != MetricKind.Count || metric.Unit != "count" || !double.IsFinite(metric.Value)
                || count < 0 || count > (long)recipe.Source.GridWidth! * recipe.Source.GridHeight || count % 1 != 0)
                throw new InvalidDataException("Invalid filter count.");
        }

        double? value = null;
        if (step.Status is ResultStatus.Pass or ResultStatus.Fail)
        {
            var selections = route.Step.InputEntityIds.Skip(1).Select(id => recipe.Selections?.Single(s => s.Id == id)
                ?? throw new InvalidDataException("Missing ROI.")).ToArray();
            var metric = step.Metrics.Single(m => m.Name == (step.ToolId == "thickness" ? "Mean" : "PeakToValley"));
            if (metric.Unit != recipe.Source.Unit || metric.Kind != MetricKind.Deviation || !double.IsFinite(metric.Value)
                || !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(step.OutputContentSha256)
                || step.AlgorithmEvidence is not { AlgorithmDefinitionVersion: ToolRecipeHeightMeasurementExecution.SemanticFingerprintAlgorithmVersion,
                    SdkPackageId: VisionSdkHeightMapInspection.PackageId, SdkPackageVersion: VisionSdkHeightMapInspection.PackageVersion }
                || step.SemanticFingerprint != ToolRecipeHeightMeasurementExecution.CalculateSemanticFingerprint(
                    route.Step, input, recipe.Source.Unit, recipe.Source.FrameId, selections))
                throw new InvalidDataException("Measurement identity differs from its input or recipe.");
            value = metric.Value;
        }
        return new(hash, record.Source, step.Status, value, count, output);
    }

    private sealed record Location(string?[] CellValues, string? ExcludedCells);

    // Only read explicitly supplied originals. Never resolve a path from the record or label.
    private static (int Row, Location Cells) Locate(string path, Route[] routes, Pair[] pairs)
    {
        using var stream = File.OpenRead(path);
        var hash = Convert.ToHexString(SHA256.HashData(stream));
        var row = Array.FindIndex(pairs, p => p.Label.SourceSha256 == hash);
        if (row < 0) throw SourceError(SourceIssue.Unmatched, "Original source not in this comparison.");
        var pair = pairs[row];
        var cell = pair.Label.Size;
        var values = new string?[routes.Length];
        string? excludedCells = null;
        if (cell is not null)
        {
            var source = routes[0].Recipe.Source;
            values[0] = HeightAt(C3DHeightFieldSnapshot.LoadVerified(path, source.Id, source.Unit, source.FrameId,
                pair.Runs[0].Source.ByteLength, hash, source.GridWidth!.Value, source.GridHeight!.Value), cell);
        }

        for (var i = 1; i < routes.Length; i++)
        {
            var recorded = pair.Runs[i];
            var recipe = routes[i].Recipe;
            var filter = routes[i].Filter!;
            var original = recipe.Source with { Path = Path.GetFullPath(path), ContentSha256 = hash, ByteLength = recorded.Source.ByteLength };
            var preparation = recipe with { Source = original, Steps = [filter], Selections = [], References = [] };
            if (filter.ToolId == "filter")
            {
                if (cell is null) continue;
                var median = ToolRecipeFilterExecution.Execute(preparation, filter.Id);
                if (median.Output is not { } output || output.ContentSha256 != recorded.FilterOutput
                    || median.Result.Metrics.Single(m => m.Name == "Changed sample count").Value != recorded.ChangeCount)
                    throw new InvalidDataException("Reconstructed Median output differs from the record.");
                values[i] = HeightAt(output, cell);
                continue;
            }

            var removal = ToolRecipeRemoveOutlierPixelsExecution.Execute(preparation, filter.Id);
            if (removal.Output is not { } cleaned || cleaned.ContentSha256 != recorded.FilterOutput
                || removal.OutlierMask is not { } mask || mask.OutlierCellCount != recorded.ChangeCount)
                throw new InvalidDataException("Reconstructed mask does not match the recorded filter output.");
            if (cell is not null)
            {
                if (!mask.TryIsOutlier(cell.Column, cell.Row, out var removed))
                    throw new InvalidDataException("Label outside the reconstructed mask.");
                values[i] = removed ? "라벨 셀 제외" : HeightAt(cleaned, cell);
            }
            var coordinates = new StringBuilder();
            for (var y = 0; y < mask.Height; y++)
            for (var x = 0; x < mask.Width; x++)
            {
                if (mask.TryIsOutlier(x, y, out var excluded) && excluded)
                    coordinates.Append(CultureInfo.InvariantCulture, $"({x}, {y}) ");
            }
            excludedCells = $"<details><summary>제외 {mask.OutlierCellCount}셀 · X 열, Y 행 (0부터)</summary><p>{coordinates}</p></details>";
        }
        if (cell is null && excludedCells is null)
            throw SourceError(SourceIssue.NoCell, "Median comparison requires a labeled cell to locate.");
        return (row, new Location(values, excludedCells));

        static string HeightAt(C3DHeightFieldSnapshot field, Size size)
        {
            var height = field.Values.Span[checked(size.Row * field.Width + size.Column)];
            return double.IsFinite(height) ? $"Z {N(height)}" : "값 없음";
        }
    }

    private static string Render(Route[] routes, Pair[] pairs, IReadOnlyDictionary<int, Location> locations, DetectionStudy? study)
    {
        var unit = routes[0].Recipe.Source.Unit switch
        {
            "mm" or "um" or "µm" or "μm" or "raw-height" => routes[0].Recipe.Source.Unit,
            _ => "원본 단위"
        };
        var measurement = routes[0].Step.ToolId == "warpage" ? "휨 · PV" : "두께 · 평균";
        var origin = pairs[0].Label.LabelOrigin == "synthetic" ? "예제" : "사용자 확인";
        var lots = pairs.Select(p => p.Label.Lot.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var html = new StringBuilder($$"""
            <!doctype html><html lang="ko"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <title>필터 전후 비교</title><style>
            body{max-width:940px;margin:2em auto;padding:0 1em;color:#142d38;font:16px/1.6 'Malgun Gothic',sans-serif;word-break:keep-all}
            h1{font-size:1.6em}h2{font-size:1.14em;margin-top:1.7em}strong{color:#a12e14}
            table{width:100%;border-collapse:collapse;font-variant-numeric:tabular-nums}td,th{padding:.45em;text-align:right;border-bottom:1px solid #cedcdf}
            th:first-child{text-align:left}thead{background:#eaf2f3}details{margin:1em 0}summary{cursor:pointer}div{overflow:auto}
            small{color:#45616a}a{display:inline-block;color:#055f76;padding:.15em .32em}tr:target,nav:target{background:#fff1bf}
            :focus-visible{outline:2px solid #086a99;outline-offset:-2px}td.cells{text-align:left;overflow-wrap:anywhere}
            tr[id^="sample-"] td{vertical-align:top}td small,td strong{white-space:nowrap}
            @media(max-width:600px){body{font-size:14px}td,th{padding:.4em .18em;font-size:13px} }
            </style><main><h1>필터 전후 비교</h1>
            <p>{{measurement}} ({{unit}}) · {{origin}} 라벨 · 시편 {{pairs.Length}}개 · 로트 {{lots}}개</p>
            <h2>단계 판정</h2>
            """);
        AddSummary(html, routes, pairs);
        html.Append("<p><small>판정 가능한 시편만 집계. 과검은 정답 OK, 미검은 정답 NG 기준. 필터 후 미검은 원본에서 검출한 불량 중 필터 후 OK인 경우.</small></p>");
        var indexed = pairs.Select((pair, index) => (pair, index)).ToArray();
        html.Append("<nav id=\"summary\" tabindex=\"-1\">");
        var issues = new List<(string Route, string Reason, string Links)>();
        for (var i = 0; i < routes.Length; i++)
        {
            foreach (var set in indexed.GroupBy(x => Issue(x.pair, i)))
            {
                if (set.Key is null) continue;
                var links = string.Join(", ", set.Select(x => $"<a href=\"#sample-{x.index + 1}\">{x.index + 1}</a>"));
                issues.Add((Name(routes[i]), set.Key, links));
            }
        }
        foreach (var set in issues.GroupBy(x => (x.Reason, x.Links)))
            html.Append($"<p>{string.Join(" · ", set.Select(x => x.Route))} · {set.Key.Reason} 시편 {set.Key.Links}</p>");
        html.Append("</nav><h2>크기별 비교</h2>");
        foreach (var group in indexed.GroupBy(p => (p.pair.Label.Size, p.pair.Label.ReferenceValue)))
        {
            var key = group.Key.Size;
            var title = key is null ? "크기 미기록"
                : $"{Shape(key.Type)} · 높이 {N(key.Height)} {unit} · 폭 {key.WidthCells}셀"
                  + $" · {N(key.AngleDegrees)}° · X {key.Column}, Y {key.Row} · {(key.Missing ? "값 없음" : "값 있음")}";
            html.Append($"<details><summary>{title} · {group.Count()}개</summary>");
            var members = group.Select(x => x.pair).ToArray();
            AddSummary(html, routes, members);
            if (study is not null) AppendStudy(html, routes, members, study);
            foreach (var item in group)
                html.Append($"<a href=\"#sample-{item.index + 1}\">시편 {item.index + 1}</a>");
            html.Append("</details>");
        }
        html.Append("<p>현장 검출 한계와 불확실성 미확정</p><h2>시편별 판정과 측정값</h2>");
        if (locations.Values.Any(location => location.CellValues[0] is not null))
            html.Append($"<p>라벨 위치 · X 열 / Y 행 (0부터) · Z 높이 ({unit})</p>");
        html.Append("<div><table><thead><tr><th>시편 · 정답</th>");
        foreach (var r in routes) html.Append($"<th>{Name(r)}</th>");
        html.Append("</tr></thead><tbody>");
        for (var i = 0; i < pairs.Length; i++)
        {
            var pair = pairs[i];
            locations.TryGetValue(i, out var location);
            var sizeLabel = pair.Label.Size is { } size
                ? $"<br><small>{Shape(size.Type)} {size.WidthCells}셀<br>X {size.Column}, Y {size.Row}</small>" : "";
            html.Append($"<tr id=\"sample-{i + 1}\" tabindex=\"-1\"><th>{i + 1} · {pair.Label.Expected}{sizeLabel}"
                + $"<br><a href=\"#summary\" aria-label=\"시편 {i + 1}에서 요약으로\">요약</a></th>");
            for (var j = 0; j < routes.Length; j++)
            {
                var reading = pair.Runs[j];
                var status = reading.Status switch
                {
                    ResultStatus.Pass => "OK", ResultStatus.Fail => "NG", ResultStatus.Warning => "경고",
                    ResultStatus.Error => "오류", _ => "미측정"
                };
                var reason = reading.Value.HasValue ? Issue(pair, j) : null;
                html.Append(reason is null ? $"<td>{status} · {N(reading.Value)}"
                    : $"<td><strong>{status}</strong> · {N(reading.Value)}");
                if (location?.CellValues[j] is { } cellValue)
                    html.Append($"<br><small>{cellValue}</small>");
                if (reason is not null)
                    html.Append($"<br><strong>{reason}</strong>");
                if (reading.ChangeCount is { } count)
                    html.Append($"<br><small>{(routes[j].Filter!.ToolId == "filter" ? "변경" : "제외")} {count}셀</small>");
                html.Append("</td>");
            }
            html.Append("</tr>");
            if (location?.ExcludedCells is { } cells)
                html.Append($"<tr><td class=\"cells\" colspan=\"{routes.Length + 1}\">{cells}</td></tr>");
        }
        html.Append("</tbody></table></div>");
        if (routes.Any(r => r.Filter?.ToolId == "remove-outlier-pixels"))
            html.Append($"<p>제외 좌표 대조 · {locations.Count} / {pairs.Length}개 시편</p>");
        return html.Append("</main></html>").ToString();
    }

    private static string? Issue(Pair pair, int index) => (pair.Label.Expected, pair.Runs[index].Status) switch
    {
        ("OK", ResultStatus.Fail) => "과검",
        ("NG", ResultStatus.Pass) when pair.Runs[0].Status == ResultStatus.Fail => "필터 후 미검",
        ("NG", ResultStatus.Pass) => "미검",
        _ when pair.Runs[index].Value is null => "판정 불가",
        _ => null
    };

    private static string StudyMetric(Route route) => route.Step.ToolId == "warpage" ? "PeakToValley" : "Mean";

    private static void ValidateStudy(Manifest plan, Route[] routes)
    {
        if (plan.SchemaVersion == 1 && plan.DetectionStudy is null
            && plan.Samples.All(s => s.ReferenceValue is null)) return;

        var metric = StudyMetric(routes[0]);
        if (plan.SchemaVersion != 2 || plan.DetectionStudy is not { } study
            || study.Metric != metric || study.Unit != routes[0].Recipe.Source.Unit
            || study.MinimumSpecimens < 2 || study.MinimumLots < 2
            || !double.IsFinite(study.MaximumEscapeRate) || study.MaximumEscapeRate is < 0 or > 1
            || !double.IsFinite(study.MaximumFalseRejectRate) || study.MaximumFalseRejectRate is < 0 or > 1
            || !double.IsFinite(study.CriticalMultiplier) || study.CriticalMultiplier <= 0
            || plan.Samples.Any(s => s.Size is null || s.ReferenceValue is not { } v || !double.IsFinite(v)))
            throw new InvalidDataException("Invalid size study, metric reference, or budget.");

        if (study.IndependentTrials && plan.Samples.Any(sample => routes.Any(route =>
                string.Equals(route.Recipe.Source.ContentSha256, sample.SourceSha256, StringComparison.OrdinalIgnoreCase))))
            throw new InvalidDataException("Independent trials cannot reuse the teaching source.");
    }

    // A height label describes the defect. The independent reference is for the actual step metric.
    // Never compare a thickness reading directly with a protrusion height or infer a detection limit.
    private static void AppendStudy(StringBuilder html, Route[] routes, Pair[] samples, DetectionStudy study)
    {
        html.Append($"<p>로트 {study.MinimumLots}개 이상 · 시편 {study.MinimumSpecimens}개 이상 · 기준값 {N(samples[0].Label.ReferenceValue)}</p>");
        if (!study.IndependentTrials)
        {
            html.Append("<p>독립 시편 미확인 · 구간 산출 보류</p>");
            return;
        }
        bool alarm = samples[0].Label.Expected == "OK";
        double limit = alarm ? study.MaximumFalseRejectRate : study.MaximumEscapeRate;
        static string Percent(double v) => v.ToString("0.##%", CultureInfo.InvariantCulture);
        html.Append($"<p>{(alarm ? "과검" : "미검")} 한도 {Percent(limit)} · Wilson 95% · 편향 구간 배수 {N(study.CriticalMultiplier)}</p>");
        html.Append("<div><table><thead><tr><th>조건</th><th>로트</th><th>판정 오류 / 측정</th><th>구간</th><th>평균 편향</th><th>편향 구간</th><th>비교</th></tr></thead><tbody>");
        for (int i = 0; i < routes.Length; i++)
        {
            var observed = samples.Where(p => p.Runs[i].Status is ResultStatus.Pass or ResultStatus.Fail).ToArray();
            var lots = observed.Select(p => p.Label.Lot.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            var errors = observed.Count(p => p.Runs[i].Status == (alarm ? ResultStatus.Fail : ResultStatus.Pass));
            var interval = new WilsonScoreIntervalTool().Execute(errors, observed.Length, 1.959963984540054);
            var bias = new ReferenceBiasTool().Execute(observed.Select(p => p.Runs[i].Value!.Value).ToArray(),
                samples[0].Label.ReferenceValue!.Value, study.CriticalMultiplier);
            var rateText = interval.Success ? $"{Percent(interval.LowerBound)} ~ {Percent(interval.UpperBound)}" : "—";
            var biasText = bias.Success ? $"{N(bias.LowerBound)} ~ {N(bias.UpperBound)}" : "—";
            var status = samples[0].Label.Size!.Missing || observed.Length != samples.Length ? "미측정 포함"
                : observed.Length < study.MinimumSpecimens || lots < study.MinimumLots ? "표본 부족"
                : !interval.Success || !bias.Success ? "산출 불가"
                : interval.UpperBound > limit ? "구간 상한 초과" : "구간 상한 이내";
            html.Append($"<tr><th>{Name(routes[i])}</th><td>{lots}</td><td>{errors} / {observed.Length}</td>"
                + $"<td>{rateText}</td><td>{(bias.Success ? N(bias.MeanBias) : "—")}</td><td>{biasText}</td><td>{status}</td></tr>");
        }
        html.Append("</tbody></table></div>");
    }

    private static void AddSummary(StringBuilder html, Route[] routes, Pair[] rows)
    {
        html.Append("<div><table><thead><tr><th>조건</th><th>과검</th><th>미검</th><th>필터 후 미검</th><th>판정 불가</th></tr></thead><tbody>");
        for (var i = 0; i < routes.Length; i++)
        {
            var valid = rows.Where(r => r.Runs[i].Value.HasValue).ToArray();
            var ok = valid.Where(r => r.Label.Expected == "OK").ToArray();
            var ng = valid.Where(r => r.Label.Expected == "NG").ToArray();
            var detected = ng.Where(r => r.Runs[0].Status == ResultStatus.Fail).ToArray();
            var lost = i == 0 ? "—" : Ratio(detected.Count(r => r.Runs[i].Status == ResultStatus.Pass), detected.Length);
            html.Append($"<tr><th>{Name(routes[i])}</th><td>{Ratio(ok.Count(r => r.Runs[i].Status == ResultStatus.Fail), ok.Length)}</td>"
                + $"<td>{Ratio(ng.Count(r => r.Runs[i].Status == ResultStatus.Pass), ng.Length)}</td><td>{lost}</td>"
                + $"<td>{rows.Length - valid.Length} / {rows.Length}</td></tr>");
        }
        html.Append("</tbody></table></div>");
    }

    private static string Shape(string type) => type switch { "bump" => "돌기", "pit" => "함몰", _ => "잡음" };
    private static string Ratio(int errors, int count) => count == 0 ? "—" : errors > 0 ? $"<strong>{errors} / {count}</strong>" : $"0 / {count}";
    private static string Name(Route route) => route.Filter?.ToolId switch { "filter" => "Median", "remove-outlier-pixels" => "노이즈 제거", _ => "원본" };
    private static string N(double? value) => value?.ToString("G7", CultureInfo.InvariantCulture) ?? "—";

    private static string WriteNew(string path, string extension, string content)
    {
        if (!Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        // Pin the exact UTF-8 payload sent to the atomic writer, independent of later path changes.
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
        InspectionRunRecordReports.WriteAtomically(path, writer => writer.Write(content), overwrite: false);
        return hash;
    }
}
