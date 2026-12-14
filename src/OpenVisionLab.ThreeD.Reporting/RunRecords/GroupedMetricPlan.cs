using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Tools;
using OpenVisionLab.Vision3D.FeatureExtraction;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

/// <summary>Reviews versioned group measures over recorded Thickness values without changing recorded decisions.</summary>
public static class GroupedMetricPlan
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };

    private sealed record Plan(int FormulaVersion, string RecipeSha256, string GroupId, Input[] Inputs, Output[] Outputs)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? MaximumSpread { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DerivedPair? Derived { get; init; }
    }
    private sealed record DerivedPair(string LeftStepId, string RightStepId);
    private sealed record Limits(double Lower, double Upper);
    private sealed record Input(string Id, string StepId, string ToolId, string MetricId, string Kind, string Unit)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Limits? Limits { get; init; }
    }
    private sealed record Output(string Id, string Op, string[] Args);
    private sealed record Reading(int StepNumber, double? Value, ResultStatus StepStatus, ResultStatus? MetricStatus);

    public static void Create(string groupId, string metricId, string recipePath, string recordPath, string outputPath) =>
        Create(groupId, metricId, recipePath, recordPath, outputPath, null);

    public static void Create(string groupId, string metricId, string recipePath, string recordPath, string outputPath, double? maximumSpread)
        => CreatePlan(groupId, metricId, recipePath, recordPath, outputPath, maximumSpread, null);

    public static void CreateDerived(string groupId, string metricId, string recipePath, string recordPath,
        string outputPath, string leftStepId, string rightStepId)
        => CreatePlan(groupId, metricId, recipePath, recordPath, outputPath, null, new(leftStepId, rightStepId));

    private static void CreatePlan(string groupId, string metricId, string recipePath, string recordPath, string outputPath,
        double? maximumSpread, DerivedPair? derived)
    {
        var recipe = ToolRecipeDocumentStore.Load(recipePath, out var recipeHash);
        var plan = Bind(recipe, recipeHash, groupId, metricId, maximumSpread, derived);
        var record = InspectionRunRecordJson.ReadEvidence(recordPath);
        if (ReadGroup(plan, recipe, record, out _).Any(r => r.Value is null))
            throw new InvalidDataException("A binding record must contain every requested measurement.");
        WriteNew(outputPath, ".json", JsonSerializer.Serialize(plan, Options));
    }

    public static void Review(string planPath, string recipePath, IReadOnlyList<string> recordPaths, string reportPath)
    {
        if (recordPaths.Count == 0) throw new InvalidDataException("Missing measurement records.");
        var recipe = ToolRecipeDocumentStore.Load(recipePath, out var recipeHash);
        var plan = ReadPlan(planPath, recipe, recipeHash, out var digest);
        if (plan.FormulaVersion == 3)
            WriteDerivedReview(plan, recipe, recordPaths, reportPath, digest);
        else
            WriteReview(plan, recipe, recordPaths.Select(InspectionRunRecordJson.ReadEvidence), recordPaths.Count, reportPath);
    }

    private static Plan ReadPlan(string planPath, ToolRecipeDocument recipe, string recipeHash, out string digest)
    {
        using var file = File.OpenRead(planPath);
        using var reader = new StreamReader(file);
        var plan = JsonSerializer.Deserialize<Plan>(reader.ReadToEnd(), Options);
        if (plan is null || plan.RecipeSha256 != recipeHash
            || plan.Inputs.Length is < 2 or > 20 || plan.Inputs[0] is null)
            throw new InvalidDataException("Unsupported plan or recipe.");

        // Only direct references rebuilt from the pinned recipe are legal. No expression or output can be an operand.
        var expected = Bind(recipe, recipeHash, plan.GroupId, plan.Inputs[0].MetricId, plan.MaximumSpread, plan.Derived);
        if (plan.FormulaVersion != expected.FormulaVersion || plan.Outputs.Length != expected.Outputs.Length
            || !plan.Inputs.SequenceEqual(expected.Inputs) || !plan.Outputs.Zip(expected.Outputs).All(pair =>
            pair.First is { } output && output.Id == pair.Second.Id && output.Op == pair.Second.Op
            && output.Args.SequenceEqual(pair.Second.Args)))
            throw new InvalidDataException("Invalid grouped metric references.");

        file.Position = 0;
        digest = Convert.ToHexString(SHA256.HashData(file));
        return plan;
    }

    public static void Embed(string planPath, string recipePath, string outputPath)
    {
        var recipe = ToolRecipeDocumentStore.Load(recipePath, out var recipeHash);
        if (recipe.SchemaVersion != ToolRecipeDocument.GroupSchemaVersion || recipe.GroupCalculation is not null)
            throw new InvalidDataException("Use an unbound group-capable recipe.");
        var plan = ReadPlan(planPath, recipe, recipeHash, out _);
        if (plan.FormulaVersion != 3 || plan.Derived is not { } pair)
            throw new InvalidDataException("A version 3 measurement plan is required.");
        var calculation = new ToolRecipeGroupCalculation(plan.FormulaVersion, plan.GroupId, plan.Inputs[0].MetricId,
            plan.Inputs[0].Unit, plan.Inputs.Select(i => i.StepId).ToArray(), pair.LeftStepId, pair.RightStepId);
        SaveBeside(recipePath, outputPath, recipe with { GroupCalculation = calculation });
    }

    public static void Detach(string recipePath, string outputPath)
    {
        var recipe = ToolRecipeDocumentStore.Load(recipePath);
        if (recipe.GroupCalculation is null)
            throw new InvalidDataException("The recipe has no embedded calculation.");
        SaveBeside(recipePath, outputPath, recipe with { GroupCalculation = null });
    }

    private static void SaveBeside(string original, string output, ToolRecipeDocument recipe)
    {
        var path = Path.GetFullPath(output);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetDirectoryName(path), Path.GetDirectoryName(Path.GetFullPath(original)), comparison)
            || Path.GetFileName(path).Equals("run-record.json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Save beside the original recipe to preserve relative paths.");
        ToolRecipeDocumentStore.SaveNew(path, recipe);
    }

    public static void ReviewEmbedded(string recipePath, IReadOnlyList<string> recordPaths, string reportPath)
    {
        var recipe = ToolRecipeDocumentStore.Load(recipePath, out var hash);
        if (recipe.GroupCalculation is not { FormulaVersion: 3 } calculation || recordPaths.Count == 0)
            throw new InvalidDataException("A saved calculation and matching inspection records are required.");
        var plan = Bind(recipe, hash, calculation.GroupId, calculation.MetricId, derived:
            new DerivedPair(calculation.LeftStepId, calculation.RightStepId));
        if (recipe.Source.Unit != calculation.Unit || !plan.Inputs.Select(i => i.StepId).SequenceEqual(calculation.StepIds))
            throw new InvalidDataException("The measurement group or unit changed.");
        // An embedded definition has no self-hash. Bind the canonical plan to the exact file reviewed now.
        var digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(plan, Options)));
        WriteDerivedReview(plan, recipe, recordPaths, reportPath, digest);
    }

    public static void ReviewSelection(string recipePath, string stepId, string metricName,
        IReadOnlyList<(string Path, InspectionRunRecord Record)> selection, string reportPath)
    {
        var recipe = ToolRecipeDocumentStore.Load(recipePath, out var hash);
        var step = recipe.Steps.SingleOrDefault(item => item.Id == stepId);
        if (step?.Group is null || selection.Count == 0)
            throw new InvalidDataException("Select a recorded Thickness group.");
        var metricId = metricName switch
        {
            "Mean" => "thickness-mean",
            "Minimum" => "thickness-minimum",
            "Maximum" => "thickness-maximum",
            _ => throw new InvalidDataException("Unsupported thickness output.")
        };
        var plan = Bind(recipe, hash, step.Group.Id, metricId);
        WriteReview(plan, recipe, selection.Select(item => InspectionRunRecordJson.ReadConfirmed(item.Path, item.Record, out _)),
            selection.Count, reportPath);
    }

    private static void WriteDerivedReview(Plan plan, ToolRecipeDocument recipe, IReadOnlyList<string> paths,
        string output, string planSha256)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var runs = new List<object>();
        var tool = new DerivedMeasurementTool();
        foreach (var path in paths)
        {
            var record = InspectionRunRecordJson.ReadEvidence(path, out var hash);
            if (!seen.Add(record.RunId)) throw new InvalidDataException("Repeated inspection.");
            var readings = ReadGroup(plan, recipe, record, out _);
            var values = plan.Inputs.Select((input, i) => (input.Id, readings[i].Value)).ToDictionary(x => x.Id, x => x.Value);
            var outputs = plan.Outputs.Select(formula =>
            {
                var operation = formula.Op switch
                {
                    "min" => DerivedMeasurementOperation.Minimum,
                    "max" => DerivedMeasurementOperation.Maximum,
                    "difference" => DerivedMeasurementOperation.Difference,
                    "ratio" => DerivedMeasurementOperation.Ratio,
                    _ => throw new InvalidDataException("Unsupported operation.")
                };
                var result = tool.Execute(operation, formula.Args.Select(id => values[id]).ToArray());
                return new
                {
                    formula.Id, formula.Op, formula.Args, unit = operation == DerivedMeasurementOperation.Ratio ? "ratio" : recipe.Source.Unit,
                    status = result.Status.ToString(), result.Value
                };
            }).ToArray();
            runs.Add(new
            {
                record.RunId, record.RecordedAtUtc, recordSha256 = hash, sourceSha256 = record.Source.Sha256,
                recordedStatus = record.Status.ToString(),
                inputs = readings.Select((r, i) => new
                {
                    plan.Inputs[i].Id, r.StepNumber, r.Value,
                    stepStatus = r.StepStatus.ToString(), metricStatus = r.MetricStatus?.ToString()
                }),
                outputs
            });
        }
        var report = new
        {
            plan.FormulaVersion, diagnosticOnly = true, semantics = DerivedMeasurementTool.Semantics,
            sdk = VisionSdkHeightMapInspection.PackageVersion, planSha256, plan.RecipeSha256, plan.GroupId,
            plan.Derived, plan.Inputs, runs
        };
        if (output.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
        {
            var rows = JsonSerializer.SerializeToElement(report, Options).GetProperty("runs");
            WriteNew(output, ".html", RenderDerived(plan, rows));
        }
        else
            WriteNew(output, ".json", JsonSerializer.Serialize(report, Options));
    }

    // Read the exact serialized numbers and statuses used by the v3 report. Never recompute from displayed values.
    private static string RenderDerived(Plan plan, JsonElement runs)
    {
        var unit = plan.Inputs[0].Unit == "raw-height" ? "원본 단위" : WebUtility.HtmlEncode(plan.Inputs[0].Unit);
        var pair = plan.Outputs.Single(o => o.Op == "difference").Args;
        var difference = $"{pair[0]} − {pair[1]}";
        var ratio = $"{pair[0]} ÷ {pair[1]}";
        var html = new StringBuilder($$"""
            <!doctype html><html lang="ko"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none';style-src 'unsafe-inline';base-uri 'none'">
            <title>그룹별 두께 측정 결과</title><style>
            *{box-sizing:border-box}body{max-width:76rem;margin:auto;padding:1rem;color:#e5ebef;background:#12181e;
            font:1rem/1.5 system-ui,sans-serif;word-break:keep-all;overflow-wrap:anywhere;font-variant-numeric:tabular-nums}
            h1{font-size:1.45rem;margin:.5rem 0}p,time,small{color:#b8c7d3}time,small{font-size:.86rem;display:block}
            table{width:100%;border-collapse:collapse;table-layout:fixed}td,th{padding:.6rem;text-align:right;vertical-align:top}
            thead th{background:#26313a}th:first-child,td:first-child{text-align:left}tbody th{font-weight:500}
            .result>thead th{position:sticky;top:0;z-index:1}.result>thead th:first-child{width:28%}
            .data th,.data td{padding-bottom:.25rem}tbody:hover,.inputs{background:#1b252e}
            .detail>td{border-bottom:1px solid #3a4751;padding-top:.15rem}
            summary{width:fit-content;color:#99d8ed;cursor:pointer;font-size:.9rem}summary:focus-visible{outline:2px solid currentColor}
            .inputs{margin-top:.6rem}.inputs th:first-child{width:40%}.inputs td,.inputs th{border-top:1px solid #3a4751}
            .ng{color:#ff9988;font-weight:700}.hold{color:#ffca86}
            @media(max-width:60rem){table,tbody,.detail,.detail>td{display:block}thead{display:none}
            .result>tbody{background:#1b252e;border:1px solid #3a4751;margin-bottom:.8rem}
            .data,.inputs tr{display:grid;grid-template-columns:repeat(2,minmax(0,1fr))}
            .data>th,.inputs th:first-child{grid-column:1/-1;width:auto}.data>td:nth-child(2){grid-column:1/-1;text-align:left}
            .data td::before,.inputs td::before{content:attr(data-label);display:block;font-size:.85rem;color:#b8c7d3}
            .detail>td{border:0;padding-top:.6rem}.inputs td{border:0;padding-top:0}.inputs td:last-child{grid-column:1/-1} }
            </style></head><body><h1>그룹별 두께 측정 결과</h1>
            <p>{{WebUtility.HtmlEncode(plan.GroupId)}} · {{Metric(plan.Inputs[0].MetricId).Label}} ({{unit}}) · 기록 {{runs.GetArrayLength()}}건</p>
            <table class="result"><thead><tr><th>검사 기록 (UTC)</th><th>검사 당시 판정</th>
            <th>최솟값</th><th>최댓값</th>
            <th>차이<small>{{difference}}</small></th><th>비율<small>{{ratio}}</small></th></tr></thead>
            """);
        foreach (var run in runs.EnumerateArray())
        {
            var id = WebUtility.HtmlEncode(run.GetProperty("runId").GetString());
            var stamp = run.GetProperty("recordedAtUtc").GetDateTimeOffset().UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture);
            var inputs = run.GetProperty("inputs");
            var skipped = inputs.EnumerateArray().Any(i => i.GetProperty("value").ValueKind == JsonValueKind.Null);
            html.Append($"<tbody><tr class=\"data\"><th scope=\"row\">{id}<time>{stamp} UTC</time></th>"
                + $"<td data-label=\"검사 당시 판정\">{Status(run.GetProperty("recordedStatus"), skipped)}</td>");
            foreach (var output in run.GetProperty("outputs").EnumerateArray())
            {
                var label = output.GetProperty("op").GetString() switch
                {
                    "min" => "최솟값", "max" => "최댓값",
                    "difference" => $"차이 · {difference}", "ratio" => $"비율 · {ratio}",
                    _ => throw new InvalidDataException("Unsupported operation.")
                };
                var value = output.GetProperty("status").GetString() switch
                {
                    "Calculated" => output.GetProperty("value").GetRawText(),
                    "ZeroDenominator" => "<span class=\"hold\">분모 0</span>",
                    "MissingOperand" => "<span class=\"hold\">미측정</span>",
                    _ => "<span class=\"hold\">계산 범위 초과</span>"
                };
                html.Append($"<td data-label=\"{label}\">{value}</td>");
            }
            html.Append($"</tr><tr class=\"detail\"><td colspan=\"6\"><details><summary>입력값 {plan.Inputs.Length}개</summary>"
                + "<table class=\"inputs\"><thead><tr><th>측정 ID · 단계 ID</th><th>측정값</th><th>측정 항목 판정</th><th>단계 판정</th></tr></thead><tbody>");
            var index = 0;
            foreach (var input in inputs.EnumerateArray())
            {
                var item = plan.Inputs[index++];
                var reading = input.GetProperty("value");
                var missing = reading.ValueKind == JsonValueKind.Null;
                html.Append($"<tr><th scope=\"row\">{item.Id} · {WebUtility.HtmlEncode(item.StepId)}</th>"
                    + $"<td data-label=\"측정값\">{(missing ? "미측정" : reading.GetRawText())}</td>"
                    + $"<td data-label=\"측정 항목 판정\">{Status(input.GetProperty("metricStatus"), missing)}</td>"
                    + $"<td data-label=\"단계 판정\">{Status(input.GetProperty("stepStatus"), missing)}</td></tr>");
            }
            html.Append("</tbody></table></details></td></tr></tbody>");
        }
        return html.Append("</table></body></html>").ToString();

        static string Status(JsonElement field, bool missing) => field.GetString() switch
        {
            null => "—",
            "NotRun" when missing => "미검사",
            string value => Verdict(Enum.Parse<ResultStatus>(value))
        };
    }

    private static void WriteReview(Plan plan, ToolRecipeDocument recipe, IEnumerable<InspectionRunRecord> records,
        int count, string reportPath)
    {
        var unit = plan.Inputs[0].Unit;
        var label = Metric(plan.Inputs[0].MetricId).Label;
        var html = new StringBuilder($$"""
            <!doctype html><html lang="ko"><head><meta charset="utf-8">
            <meta name="viewport" content="width=device-width,initial-scale=1">
            <title>그룹별 두께 측정 결과</title><style>
            body{max-width:54rem;margin:auto;padding:1rem;color:#173345;font:1rem/1.5 system-ui,sans-serif}
            h1{font-size:1.55rem}h2{font-size:1.14rem;margin:1.5rem 0 .3rem}table{border-collapse:collapse;width:100%}
            th,td{padding:.45rem;text-align:left;border-bottom:1px solid #c8d6de;font-variant-numeric:tabular-nums;white-space:nowrap}
            th{background:#edf3f7}.ng{color:#99290e;font-weight:700}strong{font-size:1.1rem}
            time{font-size:.9rem;font-weight:400;display:inline-block;color:#465e70}div{overflow:auto}
            @media(max-width:32rem){th,td{padding:.4rem .25rem;font-size:.9rem}time{display:block;margin-top:.2rem} }
            </style></head><body><h1>그룹별 두께 측정 결과 · {{label}}</h1>
            <p>기록 {{count}}건 · 단계 {{plan.Inputs.Length}}개 · 단위 {{unit}}</p>
            """);
        var runs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var record in records)
        {
            if (!runs.Add(record.RunId)) throw new InvalidDataException("Repeated inspection.");
            var readings = ReadGroup(plan, recipe, record, out var deviation);
            var summary = new HeightDistributionStatisticsTool().Execute(readings.Select(item => item.Value!.Value).ToArray(),
                new HeightDistributionStatisticsOptions { BinCount = 1, ZeroIsMissing = false, ExpectedValidSampleCount = readings.Length });
            if (!summary.Success || summary.ValidSampleCount != readings.Length || summary.MissingSampleCount != 0
                || !double.IsFinite(summary.Minimum) || !double.IsFinite(summary.Maximum))
                throw new InvalidDataException("The SDK did not return a complete summary.");

            html.Append($"<section><h2>기록 {runs.Count} · 검사 당시 전체 판정 {Verdict(record.Status)} <time>{record.RecordedAtUtc.UtcDateTime:yyyy-MM-dd HH:mm:ss.fff} UTC</time></h2>"
                + $"<p>최소 <strong>{Format(summary.Minimum)}</strong> · 최대 <strong>{Format(summary.Maximum)}</strong></p>"
                + $"<div><table><thead><tr><th>단계</th><th>{label}</th><th>측정 항목 판정</th><th>단계 판정</th></tr></thead><tbody>");
            foreach (var reading in readings)
                html.Append($"<tr><td>{reading.StepNumber}</td><td>{Format(reading.Value!.Value)}</td><td>{Verdict(reading.MetricStatus!.Value)}</td><td>{Verdict(reading.StepStatus)}</td></tr>");
            html.Append("</tbody></table></div>");
            if (deviation is not null) AppendDeviation(html, plan, readings, deviation);
            html.Append("</section>");
        }
        WriteNew(reportPath, ".html", html.Append("</body></html>").ToString());
    }

    private static void AppendDeviation(StringBuilder html, Plan plan, Reading[] readings, GroupDeviationResult result)
    {
        var verdict = result.WithinLimit == true ? ResultStatus.Pass : ResultStatus.Fail;
        html.Append($"<h2>계획 기준 · 그룹 편차 범위 <strong>{Format(result.Spread)}</strong> · 상한 {Format(plan.MaximumSpread!.Value)} · {Verdict(verdict)}</h2>"
            + $"<p>최대 편차 {result.MaxId} {Signed(result.MaxDeviation)} · 최소 편차 {result.MinId} {Signed(result.MinDeviation)}</p>"
            + "<div><table><thead><tr><th>개체</th><th>단계</th><th>평균 두께</th><th>하한</th><th>상한</th><th>공차 중심</th><th>편차</th></tr></thead><tbody>");
        for (var i = 0; i < readings.Length; i++)
        {
            var input = plan.Inputs[i];
            var limits = input.Limits!;
            var item = result.Items[i];
            html.Append($"<tr><td>{input.Id}</td><td>{readings[i].StepNumber}</td><td>{Format(readings[i].Value!.Value)}</td>"
                + $"<td>{Format(limits.Lower)}</td><td>{Format(limits.Upper)}</td><td>{Format(item.Center)}</td><td>{Signed(item.Deviation)}</td></tr>");
        }
        html.Append("</tbody></table></div>");

        static string Signed(double value) => value > 0 ? "+" + Format(value) : Format(value);
    }

    private static Plan Bind(ToolRecipeDocument recipe, string recipeHash, string groupId, string metricId,
        double? maximumSpread = null, DerivedPair? derived = null)
    {
        _ = Metric(metricId);
        var group = recipe.Steps.Where(step => string.Equals(step.Group?.Id, groupId, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (!RunRecordHistoryAnalysis.ValidId(groupId) || group.Length is < 2 or > 20 || recipe.Source.Format != "C3D"
            || recipe.Source.Unit is not ("raw-height" or "mm" or "µm" or "μm" or "um" or "m" or "nm")
            || group.Any(step => step.Group?.Id != groupId || step.ToolId != "thickness" || !step.OutputEnabled
                || step.InputEntityIds.Count != 3 || step.InputEntityIds[0] != recipe.Source.Id))
            throw new InvalidDataException("Expected 2 to 20 enabled Thickness steps on the same source.");

        if (maximumSpread is { } upper && (metricId != "thickness-mean" || !double.IsFinite(upper) || upper <= 0))
            throw new InvalidDataException("A group deviation limit must be positive and requires thickness-mean.");

        var inputs = group.Select((step, index) => new Input($"m{index + 1}", step.Id, step.ToolId, metricId,
            nameof(MetricKind.Deviation), recipe.Source.Unit)
        {
            Limits = maximumSpread.HasValue ? ReadLimits(step) : null
        }).ToArray();
        var args = inputs.Select(input => input.Id).ToArray();
        Output[] extrema = [new("low", "min", args), new("high", "max", args)];
        if (derived is not null)
        {
            var left = inputs.SingleOrDefault(i => i.StepId == derived.LeftStepId);
            var right = inputs.SingleOrDefault(i => i.StepId == derived.RightStepId);
            if (maximumSpread.HasValue || left is null || right is null || left.Id == right.Id)
                throw new InvalidDataException("Two distinct members of the selected group are required.");
            string[] pair = [left.Id, right.Id];
            return new Plan(3, recipeHash, groupId, inputs,
                [.. extrema, new("difference", "difference", pair), new("ratio", "ratio", pair)]) { Derived = derived };
        }
        return maximumSpread.HasValue
            ? new Plan(2, recipeHash, groupId, inputs, [.. extrema, new("spread", "tolerance-center-spread", args)]) { MaximumSpread = maximumSpread }
            : new Plan(1, recipeHash, groupId, inputs, extrema);
    }

    private static Limits ReadLimits(ToolRecipeStep step)
    {
        if (step.AcceptanceLimitsConfigured == false || step.Parameters is null)
            throw new InvalidDataException("Each group member needs configured limits.");
        return new Limits(Read("MinimumThickness"), Read("MaximumThickness"));

        double Read(string name)
        {
            if (step.Parameters.Where(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray() is not [var parameter]
                || parameter.Name != name || !double.TryParse(parameter.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                || !double.IsFinite(value))
                throw new InvalidDataException("Each group member needs unique finite limits.");
            return value;
        }
    }

    private static Reading[] ReadGroup(Plan plan, ToolRecipeDocument recipe, InspectionRunRecord record, out GroupDeviationResult? deviation)
    {
        deviation = null;
        var steps = InspectionRunRecordReports.ValidateInspectionEvidence(record, recipe, plan.RecipeSha256);
        if (record.WorkflowKind != RunRecordWorkflowKind.Inspection || record.Status == ResultStatus.Error
            || !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(record.Source.Sha256)
            || record.Source.ByteLength <= 0 || record.SourceQualityEvidence?.Report?.Grid is { } grid
                && (recipe.Source.GridWidth != grid.Width || recipe.Source.GridHeight != grid.Height))
            throw new InvalidDataException("Missing or inconsistent inspection source.");

        var readings = new List<Reading>();
        foreach (var input in plan.Inputs)
        {
            var step = steps.SingleOrDefault(s => s.Id == input.StepId)
                ?? throw new InvalidDataException("Missing measurement step.");
            var definition = recipe.Steps[step.RecipeIndex];
            var selections = definition.InputEntityIds.Skip(1)
                .Select(id => recipe.Selections?.SingleOrDefault(s => s.Id == id)
                    ?? throw new InvalidDataException("Missing Thickness ROI.")).ToArray();
            if (definition.Parameters is null || selections.Any(s => s.RootSourceId != recipe.Source.Id
                    || s.FrameId != recipe.Source.FrameId || s.Kind != ToolRecipeSelectionKinds.GridRectangle || s.GridRectangle is null)
                || step.AlgorithmEvidence is not { AlgorithmDefinitionVersion: ToolRecipeHeightMeasurementExecution.SemanticFingerprintAlgorithmVersion,
                    SdkPackageId: VisionSdkHeightMapInspection.PackageId, SdkPackageVersion: VisionSdkHeightMapInspection.PackageVersion }
                || !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(step.OutputContentSha256)
                || step.SemanticFingerprint != ToolRecipeHeightMeasurementExecution.CalculateSemanticFingerprint(
                    definition, record.Source.Sha256, recipe.Source.Unit, recipe.Source.FrameId, selections))
                throw new InvalidDataException("Measurement context differs from the recorded execution.");

            var name = Metric(input.MetricId).Name;
            var noLimits = definition.AcceptanceLimitsConfigured == false && step.Status == ResultStatus.NotRun
                && step.Message == ToolRecipeStep.UnconfiguredAcceptanceMessage;
            var matches = step.Metrics.Where(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (plan.FormulaVersion == 3 && matches.Length == 0)
            {
                readings.Add(new(step.RecipeIndex + 1, null, step.Status, null));
                continue;
            }
            if (matches is not [var metric] || metric.Name != name || metric.Kind != MetricKind.Deviation
                || metric.Unit != input.Unit || !double.IsFinite(metric.Value))
                throw new InvalidDataException("Missing, ambiguous or incompatible measurement.");
            if (plan.FormulaVersion == 3 && (record.Status == ResultStatus.Warning || !noLimits &&
                (step.Status is ResultStatus.NotRun or ResultStatus.Warning
                 || metric.Status is ResultStatus.NotRun or ResultStatus.Warning)))
            {
                readings.Add(new(step.RecipeIndex + 1, null, step.Status, metric.Status));
                continue;
            }
            if (noLimits ? metric.Status != ResultStatus.NotRun
                : definition.AcceptanceLimitsConfigured == false || step.Status is not (ResultStatus.Pass or ResultStatus.Fail)
                    || metric.Status is not (ResultStatus.Pass or ResultStatus.Fail))
                throw new InvalidDataException("Missing, ambiguous or incompatible measurement.");

            if (input.Limits is { } limits && (step.Status != metric.Status
                || !Matches("LowerLimit", limits.Lower) || !Matches("UpperLimit", limits.Upper)))
                throw new InvalidDataException("Recorded Thickness limits or verdict differ from the plan.");
            readings.Add(new(step.RecipeIndex + 1, metric.Value, step.Status, metric.Status.Value));

            bool Matches(string key, double value) =>
                step.Metrics.Where(m => string.Equals(m.Name, key, StringComparison.OrdinalIgnoreCase)).ToArray() is [var limit]
                && limit.Name == key && limit.Kind == MetricKind.Deviation && limit.Unit == input.Unit && limit.Value == value;
        }
        if (record.Status == ResultStatus.NotRun && readings.All(item => item.StepStatus != ResultStatus.NotRun))
            throw new InvalidDataException("Inspection not run.");
        if (plan.MaximumSpread is { } upper)
        {
            var inputs = plan.Inputs.Select((input, i) =>
                new GroupDeviationInput(input.Id, readings[i].Value!.Value, input.Limits!.Lower, input.Limits.Upper)).ToArray();
            deviation = new GroupDeviationTool().Execute(inputs, upper);
            if (!deviation.Success || deviation.WithinLimit is null || deviation.Items.Count != inputs.Length)
                throw new InvalidDataException($"Group deviation unavailable: {deviation.Status}.");
        }
        return readings.ToArray();
    }

    // DualSurfaceThicknessRule emits these three named Deviation metrics with individual statuses.
    private static (string Name, string Label) Metric(string id) => id switch
    {
        "thickness-mean" => ("Mean", "평균 두께"),
        "thickness-minimum" => ("Minimum", "최소 두께"),
        "thickness-maximum" => ("Maximum", "최대 두께"),
        _ => throw new InvalidDataException("Unsupported metric.")
    };

    private static string Format(double value)
    {
        var exact = value.ToString("R", CultureInfo.InvariantCulture);
        var display = value.ToString("G7", CultureInfo.InvariantCulture);
        return exact == display ? exact : $"<span title=\"{exact}\">{display}</span>";
    }

    private static string Verdict(ResultStatus status) => status switch
    {
        ResultStatus.Pass => "OK",
        ResultStatus.Fail => "<span class=\"ng\">NG</span>",
        ResultStatus.NotRun => "판정 기준 미설정",
        ResultStatus.Warning => "경고",
        _ => throw new InvalidDataException("Invalid measurement status.")
    };

    private static void WriteNew(string path, string extension, string content)
    {
        if (!Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase) || File.Exists(path) || Directory.Exists(path))
            throw new IOException("A new output path is required.");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        InspectionRunRecordReports.WriteAtomically(path, writer => writer.Write(content), overwrite: false);
    }
}
