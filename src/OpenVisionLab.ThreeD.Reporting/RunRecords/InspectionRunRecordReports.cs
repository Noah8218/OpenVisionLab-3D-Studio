using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using OpenVisionLab.ThreeD.Core;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

/// <summary>
/// Writes HTML and CSV from completed Run Record evidence, without reading sources or rerunning inspection.
/// </summary>
public static class InspectionRunRecordReports
{
    // Keep report formatting here. Execution identity/environment and output selection stay with callers.
    // These formats deliberately preserve legacy columns, escaping, encoding and unavailable evidence text.
    // Extend this owner in place; another split requires a concrete contract or dependency problem.

    // Only fixed display terms and numeric evidence enter this shareable report. Paths in a
    // record are never followed. A caller can explicitly supply the matching recipe for ROIs.
    public static void WriteInspectionEvidence(
        string path,
        InspectionRunRecord record,
        ToolRecipeDocument? recipe = null,
        string? recipeSha256 = null,
        C3DGridDomainArtifact? gridDomain = null,
        InspectionMaskEvidence? maskEvidence = null,
        InspectionSectionEvidence? sectionEvidence = null)
    {
        if (!string.Equals(Path.GetExtension(path), ".html", StringComparison.OrdinalIgnoreCase)
            || File.Exists(path) || Directory.Exists(path))
        {
            throw new IOException("A new HTML file is required.");
        }

        var steps = ValidateInspectionEvidence(record, recipe, recipeSha256);
        var byOutput = steps.Where(step => !string.IsNullOrWhiteSpace(step.OutputEntityId)).ToDictionary(step => step.OutputEntityId);
        var selections = (recipe?.Selections ?? []).ToDictionary(selection => selection.Id);
        var mask = gridDomain is null ? null : ValidateEvidenceDomain(record, gridDomain, byOutput, recipe is null ? null : selections);
        maskEvidence?.Validate(record, gridDomain);
        sectionEvidence?.Validate(record, recipe);
        var maskSummary = maskEvidence is not null ? $"<a href=\"#step-{maskEvidence.RecipeIndex + 1}\">마스크 제외 위치</a>"
            : mask is null ? "제외 마스크" : $"<a href=\"#step-{mask.RecipeIndex + 1}\">마스크 포함 영역</a> · 제외 위치";
        maskSummary += sectionEvidence is not null
            ? (maskEvidence is null ? " 미기록" : "") + $" · <a href=\"#step-{sectionEvidence.Sections[0].RecipeIndex + 1}\">측정 Profile</a>"
            : maskEvidence is null && mask is not null ? " 및 Profile 이미지 미기록" : " · Profile 이미지 미기록";
        var sections = steps.Where(step => step.ToolId == "cross-section-dimensions" && step.InputEntityIds.Count > 0)
            .ToLookup(step => step.InputEntityIds[0]);
        var index = new StringBuilder();
        var details = new StringBuilder();
        foreach (var step in steps)
        {
            var number = step.RecipeIndex + 1;
            var label = step.ToolId switch
            {
                "warpage" => "휨",
                "thickness" => "두께",
                "plane-flatness" => "평탄도",
                "datum-plane-raw-height-deviation" => "기준면 편차",
                "nine-point-surface-compensation" => "9점 보정",
                "cross-section-dimensions" => "Cross-section",
                "completeness-grid" => "셀별 검사",
                "grid-polygon-domain" when step == mask => "마스크 포함 영역",
                "domain-mask" when mask is not null && IsDomainConsumer(step, mask) => "마스크 적용",
                _ => "단계"
            };
            var heading = $"{number}. {label} · {Verdict(step.Status)}";
            if (step.Status is ResultStatus.Fail or ResultStatus.Error)
            {
                index.Append($"<li><a href=\"#step-{number}\">{heading}</a></li>");
            }

            details.Append($"<section id=\"step-{number}\"><h2>{heading}</h2>");
            var input = step.InputEntityIds.FirstOrDefault();
            var inputLink = input == record.Source.EntityId ? "<a href=\"#source\">원본</a>"
                : input is not null && byOutput.TryGetValue(input, out var producer) && producer.RecipeIndex < step.RecipeIndex
                    ? $"<a href=\"#step-{producer.RecipeIndex + 1}\">처리 결과 · {producer.RecipeIndex + 1}단계</a>"
                    : "입력 연결 없음";
            details.Append($"<p>{inputLink}");
            if (step.ToolId != "cross-section-dimensions" && input is not null)
            {
                foreach (var section in sections[input])
                {
                    details.Append($" · <a href=\"#step-{section.RecipeIndex + 1}\">같은 입력의 Profile · {section.RecipeIndex + 1}단계</a>");
                }
            }

            details.Append("</p>");
            if (gridDomain is not null && step == mask)
            {
                AppendEvidenceDomain(details, gridDomain);
            }
            else if (mask is not null && IsDomainConsumer(step, mask))
            {
                details.Append($"<p><a href=\"#step-{mask.RecipeIndex + 1}\">마스크 포함 영역</a> · {mask.RecipeIndex + 1}단계</p>");
                var reduced = step.Metrics.FirstOrDefault(metric => metric.Name == "Reduced to missing cell count");
                if (maskEvidence?.RecipeIndex == step.RecipeIndex)
                {
                    maskEvidence.AppendMap(details);
                }
                else if (reduced is { Kind: MetricKind.Count, Unit: "count" } && double.IsInteger(reduced.Value)
                    && reduced.Value >= 0 && reduced.Value <= (long)gridDomain!.GridWidth * gridDomain.GridHeight - gridDomain.Cells.Count)
                {
                    details.Append($"<p>마스크 제외 셀 수 · {Format(reduced.Value)}</p>");
                }
            }
            var measuredSection = sectionEvidence?.Sections.SingleOrDefault(section => section.RecipeIndex == step.RecipeIndex);
            details.Append(measuredSection?.ToSvg());
            AppendEvidenceMetrics(details, step, measuredSection is not null, recipe?.Steps[step.RecipeIndex]);
            AppendEvidenceLocation(details, index, step, selections, byOutput, record.Source, measuredSection is not null);
            details.Append("<a href=\"#summary\">목록</a></section>");
        }

        var source = record.SourceQualityEvidence?.Report is { } report
            ? $"{report.Grid.Width} × {report.Grid.Height} · 사용 샘플 {report.Coverage.ValidSampleCount} · 값 없음 {report.Coverage.MissingSampleCount}"
            : "입력 품질 기록 없음";
        var origin = ToolRecipeValidationSampleDefinition.IsValidSourceSha256(record.Source.Sha256)
            ? "원본 해시 기록 있음" : "원본 해시 기록 없음";
        var html = $$"""
            <!doctype html>
            <html lang="ko"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <title>검사 판정 근거</title>
            <style>
            body{max-width:56rem;margin:auto;padding:1rem;color:#183040;font:1rem/1.6 system-ui,sans-serif}
            h1,h2{line-height:1.3}h2{font-size:1.2rem}a{color:#005b91;text-underline-offset:.2em}
            ul{display:flex;gap:1rem;flex-wrap:wrap;padding:0;list-style:none}
            section{margin:1rem 0;padding:1rem;border:1px solid #c4d2da;border-radius:.5rem;break-inside:avoid}
            :target{outline:3px solid #2482a2}table{width:100%;border-collapse:collapse;font-variant-numeric:tabular-nums}
            th,td{padding:.35rem;text-align:left;border-bottom:1px solid #d3dfe5;overflow-wrap:anywhere}
            th{background:#edf4f7}.fault{color:#a52c14;font-weight:bold}svg{display:block;width:14rem;max-width:100%;max-height:11rem}
            .measured :is(th,td):not(:first-child){text-align:right}.measured small{display:block;font-weight:400;color:#425865}
            @media(max-width:36rem){body{padding:.6rem;font-size:.9rem}section{padding:.6rem}
            .measured{table-layout:fixed}.measured :is(th,td){padding:.38rem .2rem;word-break:keep-all}
            .measured th:nth-child(2){width:29%}.measured th:last-child{width:21%} }
            </style></head><body>
            <header id="summary"><h1>검사 판정 근거 · {{Verdict(record.Status)}}</h1>
            <p>{{record.RecordedAtUtc.UtcDateTime:yyyy-MM-dd HH:mm:ss}} UTC · {{(recipe is null ? "레시피 미첨부" : "검사 레시피 일치")}}</p>
            <ul>{{index}}</ul></header>
            <p id="source">원본 · {{source}} · {{origin}}<br>좌표 기준 · X 열, Y 행 (0부터 시작)<br>{{maskSummary}}</p>
            {{details}}</body></html>
            """;
        EnsureDirectory(path);
        WriteAtomically(path, writer => writer.Write(html), overwrite: false);
    }

    internal static IReadOnlyList<InspectionRunStepResult> ValidateInspectionEvidence(
        InspectionRunRecord record, ToolRecipeDocument? recipe, string? recipeSha256)
    {
        InspectionRunRecordJson.Validate(record);
        if (record.WorkflowKind == RunRecordWorkflowKind.Validation || record.RecordedAtUtc == default
            || record.SourceQualityEvidence is { } quality && (!Enum.IsDefined(quality.State) || !quality.TryValidate(record.Source, out _)))
        {
            throw new InvalidDataException("Invalid inspection evidence.");
        }

        IReadOnlyList<InspectionRunStepResult> steps = record.Steps is { Count: > 0 } ordered
            ? ordered
            : [new(0, "", "", record.ToolName, [record.Source.EntityId], "", record.Status, record.Message,
                record.ElapsedMilliseconds, record.Metrics, record.Overlays)];
        if (steps.Any(step => step.RecipeIndex is < 0 or int.MaxValue || !Enum.IsDefined(step.Status)
                || step.InputEntityIds.Any(string.IsNullOrWhiteSpace)
                || step.Metrics.Any(metric => metric.Status is { } status && !Enum.IsDefined(status)
                    || step.Status == ResultStatus.Pass && metric.Status is ResultStatus.Fail or ResultStatus.Error))
            || steps.Select(step => step.RecipeIndex).Distinct().Count() != steps.Count
            || steps.Any(step => step.OutputEntityId == record.Source.EntityId)
            || record.Status == ResultStatus.Pass && steps.Any(step => step.Status is ResultStatus.Error or ResultStatus.Fail))
        {
            throw new InvalidDataException("Invalid step or metric.");
        }

        if (recipe is not null)
        {
            if (record.Recipe.RecipeType != "tool-recipe" || record.Recipe.Version != recipe.SchemaVersion
                || !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(recipeSha256)
                || !string.Equals(recipeSha256, record.Recipe.Sha256, StringComparison.OrdinalIgnoreCase)
                || record.Source.EntityId != recipe.Source.Id || record.Source.FrameId != recipe.Source.FrameId
                || record.Source.Unit != recipe.Source.Unit || record.Steps is not { Count: > 0 }
                || steps.Any(step => step.RecipeIndex >= recipe.Steps.Count
                    || recipe.Steps[step.RecipeIndex].Id != step.Id
                    || recipe.Steps[step.RecipeIndex].ToolId != step.ToolId
                    || recipe.Steps[step.RecipeIndex].OutputEntityId != step.OutputEntityId
                    || !recipe.Steps[step.RecipeIndex].InputEntityIds.SequenceEqual(step.InputEntityIds)))
            {
                throw new InvalidDataException("The recipe differs from the recorded inspection.");
            }

            if (steps.Any(step => step.AppliedMeasurementRoi is not null))
            {
                var selections = (recipe.Selections ?? []).ToDictionary(s => s.Id);
                foreach (var step in steps)
                {
                    if (step.AppliedMeasurementRoi is not { } applied) continue;
                    var definition = recipe.Steps[step.RecipeIndex];
                    var orderedSelections = definition.InputEntityIds.Skip(1).Select(id =>
                        selections.TryGetValue(id, out var selection) ? selection
                            : throw new InvalidDataException("Missing measurement selection.")).ToArray();
                    if (recipe.Source.Format != "C3D" || recipe.Source.GridWidth != applied.GridWidth
                        || recipe.Source.GridHeight != applied.GridHeight || orderedSelections[^1].GridRectangle != applied.Rectangle
                        || orderedSelections.Any(s => s.Kind != ToolRecipeSelectionKinds.GridRectangle || s.GridRectangle is null
                            || s.RootSourceId != applied.SourceEntityId || s.FrameId != applied.FrameId
                            || s.SourceBinding.Format != "C3D" || s.SourceBinding.GridWidth != applied.GridWidth
                            || s.SourceBinding.GridHeight != applied.GridHeight
                            || !string.Equals(s.SourceBinding.ContentSha256, recipe.Source.ContentSha256, StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidDataException("Recorded measurement region differs from the recipe.");
                }
            }
        }

        return steps;
    }

    internal static InspectionRunStepResult ValidateEvidenceDomain(
        InspectionRunRecord record,
        C3DGridDomainArtifact domain,
        IReadOnlyDictionary<string, InspectionRunStepResult> byOutput,
        IReadOnlyDictionary<string, ToolRecipeSelection>? selections)
    {
        // The Core validator hashes a dense grid. Bound both that allocation and the
        // number of cells before accepting an explicitly supplied external artifact.
        if (domain.GridWidth <= 0 || domain.GridHeight <= 0 || (long)domain.GridWidth * domain.GridHeight > 16_777_216
            || domain.Cells is not { Count: > 0 and <= 1_048_576 } || domain.Cells.Any(cell => cell is null)
            || !C3DGridDomainArtifactValidator.Inspect(domain).IsValid)
        {
            throw new InvalidDataException("Invalid or oversized grid domain.");
        }

        if (record.WorkflowKind != RunRecordWorkflowKind.Inspection
            || !domain.RootSourceSha256.Equals(record.Source.Sha256, StringComparison.OrdinalIgnoreCase)
            || domain.Unit != record.Source.Unit || domain.FrameId != record.Source.FrameId
            || !byOutput.TryGetValue(domain.ArtifactId, out var producer)
            || producer.ToolId != "grid-polygon-domain" || producer.Status != ResultStatus.Pass
            || !domain.ContentSha256.Equals(producer.OutputContentSha256, StringComparison.OrdinalIgnoreCase)
            || producer.InputEntityIds is not [var input, var selectionId]
            || input != domain.SourceEntityId || selectionId != domain.SelectionId
            || selections is not null && (!selections.TryGetValue(selectionId, out var selection)
                || selection.GridPolygon is null || selection.SourceBinding is null
                || C3DGridDomainArtifact.CalculateSelectionContentSha256(selection) != domain.SelectionContentSha256)
            || !byOutput.Values.Any(step => IsDomainConsumer(step, producer))
            || byOutput.Values.Where(step => step == producer || IsDomainConsumer(step, producer))
                .Any(step => !step.Metrics.Any(metric => metric is { Name: "Domain cell count", Kind: MetricKind.Count, Unit: "cells" }
                    && metric.Value == domain.Cells.Count)))
        {
            throw new InvalidDataException("The saved domain does not match this inspection.");
        }

        var inputHash = input == record.Source.EntityId ? record.Source.Sha256
            : byOutput.TryGetValue(input, out var prior) && prior.RecipeIndex < producer.RecipeIndex
                ? prior.OutputContentSha256 : null;
        if (!domain.SourceContentSha256.Equals(inputHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The saved domain belongs to a different input.");
        }

        return producer;
    }

    internal static bool IsDomainConsumer(InspectionRunStepResult step, InspectionRunStepResult producer) =>
        step.ToolId == "domain-mask" && step.Status == ResultStatus.Pass && step.RecipeIndex > producer.RecipeIndex
        && step.InputEntityIds is [var input, var domain] && input == producer.InputEntityIds[0] && domain == producer.OutputEntityId
        && ToolRecipeValidationSampleDefinition.IsValidSourceSha256(step.OutputContentSha256);

    private static void AppendEvidenceDomain(StringBuilder html, C3DGridDomainArtifact domain)
    {
        html.Append($"<p>{domain.Cells.Count}셀 · 전체 {domain.GridWidth}열 × {domain.GridHeight}행</p>");
        html.Append($"<svg role=\"img\" aria-label=\"마스크 포함 영역\" viewBox=\"0 0 {domain.GridWidth} {domain.GridHeight}\">"
            + "<rect width=\"100%\" height=\"100%\" fill=\"#e0edf2\"/><path fill=\"#15698c\" d=\"");
        // Render only recorded cells. Coalesce adjacent cells in each sorted row.
        for (var i = 0; i < domain.Cells.Count; i++)
        {
            var first = domain.Cells[i];
            while (i + 1 < domain.Cells.Count && domain.Cells[i + 1].Row == first.Row
                && domain.Cells[i + 1].Column == domain.Cells[i].Column + 1)
            {
                i++;
            }

            html.Append($"M{first.Column} {first.Row}H{domain.Cells[i].Column + 1}v1H{first.Column}Z");
        }

        html.Append("\"/></svg>");
    }

    private static string Verdict(ResultStatus? status) => status switch
    {
        ResultStatus.Pass => "OK",
        ResultStatus.Fail => "NG",
        ResultStatus.Error => "오류",
        ResultStatus.Warning => "경고",
        ResultStatus.NotRun => "미검사",
        _ => "—"
    };

    internal static string EvidenceUnit(string unit) => unit switch
    {
        "mm" or "µm" or "μm" or "um" or "m" or "nm" or "raw-height" or "synthetic-unit" or "grid-index" or "px" or "cell" or "ratio" or "count" => unit,
        _ => ""
    };

    private static void AppendEvidenceMetrics(
        StringBuilder html, InspectionRunStepResult step, bool measuredSection, ToolRecipeStep? recipeStep)
    {
        var metrics = step.Metrics.ToDictionary(metric => metric.Name, StringComparer.Ordinal);
        var rows = new StringBuilder();
        var explained = false;
        foreach (var metric in step.Metrics)
        {
            var label = metric.Name switch
            {
                "PeakToValley" or "PeakToValleyRawHeight" => "PV",
                "Rms" or "RmsRawHeightResidual" => "RMS",
                "Minimum" => "최소",
                "Maximum" => "최대",
                "Mean" => "평균",
                "Flatness" => "평탄도",
                "Reference fit H RMS" => "기준면 RMS",
                "Reference peak-to-valley" => "기준점 PV",
                "Reference RMS" => "기준점 RMS",
                "Target height" => "목표 높이",
                "ValidSampleCount" => "사용 샘플 수",
                "MissingSampleCount" => "값 없음 (샘플 수)",
                "ValidCoverageRatio" => "값이 있는 샘플 비율",
                "BelowLowerLimitCount" => "하한 미달 수",
                "AboveUpperLimitCount" => "상한 초과 수",
                "Section width" => "Profile 폭",
                "Raw-height range" => "높이 범위",
                "Raw minimum" => "최소 높이",
                "Raw maximum" => "최대 높이",
                "H range" when measuredSection => "높이 범위",
                "H minimum" when measuredSection => "최소 높이",
                "H maximum" when measuredSection => "최대 높이",
                "Valid section samples" => "Profile 샘플 수",
                _ => null
            };
            if (label is null)
            {
                continue;
            }

            var unit = EvidenceUnit(metric.Unit);
            var (limit, cause) = unit.Length == 0 ? ("—", "") : ToolResultFailureCause.RecordedLimit(step.Status, metric, metrics);
            var exact = Format(metric.Value);
            var display = measuredSection ? metric.Value.ToString("G9", CultureInfo.InvariantCulture) : exact;
            if (measuredSection && unit.Length > 0 && metric.Name is "Section width" or "H range"
                && recipeStep is { AcceptanceLimitsConfigured: not false })
            {
                var width = metric.Name == "Section width";
                var expected = SectionParameter(width ? "ExpectedWidth" : "ExpectedHeightRange");
                var tolerance = SectionParameter(width ? "WidthTolerance" : "HeightTolerance");
                limit = $"기준 {Format(expected)} ± {Format(tolerance)} {unit}";
                if (metric.Status == ResultStatus.Fail) cause = "공차 초과";
                // Formatting must not move a recorded measurement across its displayed tolerance.
                var rounded = double.Parse(display, CultureInfo.InvariantCulture);
                if ((Math.Abs(rounded - expected) <= tolerance) != (metric.Status == ResultStatus.Pass))
                    display = exact;

                double SectionParameter(string name)
                {
                    if (recipeStep.Parameters.Where(parameter => parameter.Name == name).ToArray() is not [var parameter]
                        || !double.TryParse(parameter.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                        || !double.IsFinite(value) || value < 0)
                    {
                        throw new InvalidDataException("Invalid section tolerance or target.");
                    }
                    return value;
                }
            }
            else if (metric.Status == ResultStatus.Fail)
            {
                display = exact;
            }
            if (step.AppliedMeasurementRoi is not null && unit == "raw-height" && double.IsFinite(metric.Value))
            {
                var compact = metric.Value.ToString("G6", CultureInfo.InvariantCulture);
                var shown = double.Parse(compact, CultureInfo.InvariantCulture);
                // Preserve which side of every recorded limit the displayed number is on.
                if (double.IsFinite(shown) && !metrics.Values.Any(m => m.Unit == unit
                    && m.Name is "LowerLimit" or "UpperLimit" or "MaximumPeakToValley" or "MaximumRms" or "MaximumReferenceFitRms"
                    && shown.CompareTo(m.Value) != metric.Value.CompareTo(m.Value)))
                    display = compact;
            }
            var title = display == exact ? "" : $" title=\"{exact}\"";
            var value = !double.IsFinite(metric.Value) ? "측정 불가" : unit is "count" or "ratio"
                || step.AppliedMeasurementRoi is not null && unit == "raw-height"
                ? display : $"{display} {(unit.Length == 0 ? "단위 미확인" : unit)}";
            var failing = cause.Length != 0 || metric.Status is ResultStatus.Fail or ResultStatus.Error;
            explained |= cause.Length != 0;
            var result = cause.Length == 0 ? Verdict(metric.Status) : cause;
            rows.Append($"<tr><td>{label}</td><td{title}>{value}</td><td>{limit}</td><td{(failing ? " class=\"fault\"" : "")}>{result}</td></tr>");
        }

        if (rows.Length != 0)
        {
            var measured = step.AppliedMeasurementRoi;
            var table = measured is null ? "<table>" : "<table class=\"measured\">";
            var valueHeader = measured?.Unit == "raw-height" ? "값<small>원본 단위</small>" : "값";
            html.Append($"{table}<thead><tr><th>항목</th><th>{valueHeader}</th><th>조건</th><th>판정 근거</th></tr></thead><tbody>{rows}</tbody></table>");
        }

        if (step.ToolId == "nine-point-surface-compensation")
        {
            var points = new StringBuilder();
            for (var i = 1; i <= 9; i++)
            {
                var prefix = $"Reference {i} ";
                if (metrics.TryGetValue(prefix + "height", out var before) && metrics.TryGetValue(prefix + "compensated", out var after)
                    && metrics.TryGetValue(prefix + "column", out var x) && metrics.TryGetValue(prefix + "row", out var y)
                    && double.IsInteger(x.Value) && double.IsInteger(y.Value) && x.Value >= 0 && y.Value >= 0
                    && double.IsFinite(before.Value) && double.IsFinite(after.Value) && before.Unit == after.Unit
                    && EvidenceUnit(before.Unit) is { Length: > 0 } unit)
                {
                    points.Append($"<tr><td>X {Format(x.Value)}, Y {Format(y.Value)}</td><td>{Format(before.Value)} {unit}</td><td>{Format(after.Value)} {unit}</td></tr>");
                }
            }
            if (points.Length != 0)
            {
                html.Append($"<table><thead><tr><th>기준점</th><th>보정 전</th><th>보정 후</th></tr></thead><tbody>{points}</tbody></table>");
            }
        }

        if (step.Status is ResultStatus.Fail or ResultStatus.Error && !explained && step.CompletenessGrid is null)
        {
            var reason = step.Message switch
            {
                "Measurement ROI contains a non-finite sample." => "측정 ROI에 높이값이 없는 셀 포함",
                "Reference ROI must contain at least three finite samples." => "기준 ROI의 유효 샘플 3개 미만",
                "Measurement surface must contain at least three finite samples." => "측정면의 유효 샘플 3개 미만",
                "Cross-section contains an out-of-range or non-finite sample." => "Profile 범위 초과 또는 높이값 없음",
                _ => "세부 원인 미확인"
            };
            html.Append($"<p class=\"fault\">{reason}</p>");
        }
    }

    private static void AppendEvidenceLocation(
        StringBuilder html,
        StringBuilder index,
        InspectionRunStepResult step,
        IReadOnlyDictionary<string, ToolRecipeSelection> selections,
        IReadOnlyDictionary<string, InspectionRunStepResult> byOutput,
        InspectionRunSource source,
        bool measuredSection)
    {
        if (step.CompletenessGrid is { } grid)
        {
            var hash = grid.InputEntityId == source.EntityId ? source.Sha256
                : byOutput.TryGetValue(grid.InputEntityId, out var prior) && prior.RecipeIndex < step.RecipeIndex ? prior.OutputContentSha256 : null;
            if (!ToolRecipeValidationSampleDefinition.IsValidSourceSha256(hash)
                || !string.Equals(grid.InputContentSha256, hash, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Cell input does not match the inspection.");
            }
            AppendCellEvidence(html, index, step, grid, source);
            return;
        }

        if (step.ToolId == "cross-section-dimensions")
        {
            const string prefix = "Source row ";
            var planes = step.Overlays.Where(overlay => overlay.Id == "overlay.c3d-cross-section-plane"
                && overlay.Kind == OverlayKind.Plane && overlay.SourceEntityId == step.InputEntityIds.FirstOrDefault()).ToArray();
            if (planes is [{ } plane] && plane.Label.StartsWith(prefix, StringComparison.Ordinal)
                && int.TryParse(plane.Label.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var row))
            {
                html.Append($"<p>Profile · Y {row}</p>");
            }
        }

        // Prefer the execution snapshot. Legacy records still need an exact selection/source match.
        if (step.AppliedMeasurementRoi is { } applied)
        {
            AppendRectangle(applied.Rectangle, applied.GridWidth, applied.GridHeight);
        }
        else
        {
            for (var i = 0; i < step.InputEntityIds.Count; i++)
            {
                if (!ToolRecipeSelectionContract.TryGetRequirement(step.ToolId, i, out var route)
                    || route.Role != ToolRecipeSelectionRoles.MeasurementRegion
                    || !selections.TryGetValue(step.InputEntityIds[i], out var selection)
                    || selection.GridRectangle is not { } roi || selection.Kind != ToolRecipeSelectionKinds.GridRectangle)
                {
                    continue;
                }

                var binding = selection.SourceBinding;
                var input = step.InputEntityIds[0];
                var expected = input == source.EntityId ? source.Sha256
                    : byOutput.TryGetValue(input, out var producer) && producer.RecipeIndex < step.RecipeIndex ? producer.OutputContentSha256 : null;
                if (!ToolRecipeValidationSampleDefinition.IsValidSourceSha256(expected)
                    || !string.Equals(expected, binding.ContentSha256, StringComparison.OrdinalIgnoreCase)
                    || selection.RootSourceId != source.EntityId || selection.FrameId != source.FrameId
                    || binding.RootSourceContentSha256 is { } root && !root.Equals(source.Sha256, StringComparison.OrdinalIgnoreCase)
                    || input != (binding.OwnerEntityId ?? source.EntityId)
                    || roi.Column < 0 || roi.Row < 0 || roi.ColumnCount <= 0 || roi.RowCount <= 0
                    || (long)roi.Column + roi.ColumnCount > binding.GridWidth || (long)roi.Row + roi.RowCount > binding.GridHeight)
                {
                    continue;
                }

                AppendRectangle(roi, binding.GridWidth, binding.GridHeight);
            }
        }

        void AppendRectangle(ToolRecipeGridRectangle roi, int width, int height)
        {
            html.Append($"<p>측정 ROI · {Region(roi)}</p>");
            html.Append($"<svg role=\"img\" aria-label=\"측정 ROI\" viewBox=\"0 0 {width} {height}\">"
                + $"<rect width=\"100%\" height=\"100%\" fill=\"#e0edf2\"/>"
                + $"<rect x=\"{roi.Column}\" y=\"{roi.Row}\" width=\"{roi.ColumnCount}\" height=\"{roi.RowCount}\" fill=\"#15698c\"/></svg>");
        }

        // PV uses two extrema. Neither one is an RMS failure location.
        if (step.ToolId is "datum-plane-raw-height-deviation" or "warpage" && step.Status == ResultStatus.Fail)
        {
            var metrics = step.Metrics.ToDictionary(metric => metric.Name);
            var name = step.ToolId == "warpage" ? "PeakToValley" : "PeakToValleyRawHeight";
            if (metrics.TryGetValue(name, out var pv)
                && EvidenceUnit(pv.Unit).Length != 0 && ToolResultFailureCause.RecordedLimit(step.Status, pv, metrics).Cause.Length != 0
                && Position("MinimumResidual") is { } low && Position("MaximumResidual") is { } high)
            {
                html.Append($"<p>PV · 최소 {low} · 최대 {high}</p>");
                return;
            }

            string? Position(string prefix)
            {
                if (!metrics.TryGetValue(prefix + "Row", out var row) || !metrics.TryGetValue(prefix + "Column", out var column)
                    || row.Kind != MetricKind.Count || column.Kind != MetricKind.Count
                    || row.Status is ResultStatus.Error or ResultStatus.NotRun || column.Status is ResultStatus.Error or ResultStatus.NotRun
                    || !double.IsInteger(row.Value) || !double.IsInteger(column.Value)
                    || row.Value is < 0 or > int.MaxValue || column.Value is < 0 or > int.MaxValue)
                {
                    return null;
                }

                return $"X {Format(column.Value)}, Y {Format(row.Value)}";
            }
        }

        if (!measuredSection && step.Status is ResultStatus.Fail or ResultStatus.Error)
        {
            html.Append("<p>불량 지점 미기록</p>");
        }
    }

    private static string Region(ToolRecipeGridRectangle region) =>
        $"X {region.Column}, Y {region.Row} · {region.ColumnCount} × {region.RowCount}";

    private static void AppendCellEvidence(
        StringBuilder html,
        StringBuilder index,
        InspectionRunStepResult step,
        C3DCompletenessGridMetricOutput grid,
        InspectionRunSource source)
    {
        if (step.ToolId != "completeness-grid" || grid.OutputEntityId != step.OutputEntityId
            || grid.RootSourceEntityId != source.EntityId || grid.InputEntityId != step.InputEntityIds.FirstOrDefault()
            || !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(grid.ContentSha256)
            || !grid.ContentSha256.Equals(step.OutputContentSha256, StringComparison.OrdinalIgnoreCase)
            || grid.Cells.Any(cell => cell is null || cell.Region is not { Row: >= 0, Column: >= 0, RowCount: > 0, ColumnCount: > 0 }
                || !double.IsFinite(cell.FiniteCoverageRatio) || cell.FiniteCoverageRatio is < 0 or > 1
                || cell.TotalCellCount <= 0 || cell.FiniteCellCount < 0 || cell.MissingCellCount < 0
                || (long)cell.FiniteCellCount + cell.MissingCellCount != cell.TotalCellCount))
        {
            throw new InvalidDataException("Cell evidence does not match this inspection.");
        }

        var failed = grid.Cells.Where(cell => cell.Decision is ResultStatus.Fail or ResultStatus.Error).ToArray();
        if (failed.Length == 0)
        {
            if (step.Status is ResultStatus.Fail or ResultStatus.Error)
            {
                html.Append("<p>셀별 원인·위치 미기록</p>");
            }
            return;
        }

        if (grid.PresencePolicy is { } policy)
        {
            html.Append($"<p>값이 있는 샘플 비율 하한 {Format(policy.MinimumFiniteCoverageRatio)} · 기준면 대비 평균 높이 "
                + $"{Format(policy.MinimumReferenceRelativeMeanRawHeight)} ~ {Format(policy.MaximumReferenceRelativeMeanRawHeight)} {EvidenceUnit(grid.Unit)}</p>");
        }

        html.Append("<table><thead><tr><th>위치</th><th>값이 있는 샘플 비율</th><th>기준면 대비 평균 높이</th><th>값 없음 (셀 수)</th><th>원인</th></tr></thead><tbody>");
        for (var i = 0; i < failed.Length; i++)
        {
            var cell = failed[i];
            var anchor = $"step-{step.RecipeIndex + 1}-cell-{i + 1}";
            index.Append($"<li><a href=\"#{anchor}\">X {cell.Region.Column}, Y {cell.Region.Row}</a></li>");
            var height = cell.ReferenceRelativeMeanRawHeight is { } mean && double.IsFinite(mean)
                ? $"{Format(mean)} {EvidenceUnit(grid.Unit)}" : "측정 불가";
            var reason = cell.DecisionReason switch
            {
                "Fail: coverage below minimum; finite mean missing." => "값이 있는 샘플 비율 미달 · 평균값 없음",
                "Fail: coverage below minimum; relative mean below minimum." => "값이 있는 샘플 비율 미달 · 평균 하한 미달",
                "Fail: coverage below minimum; relative mean above maximum." => "값이 있는 샘플 비율 미달 · 평균 상한 초과",
                "Fail: coverage below minimum; relative mean accepted." => "값이 있는 샘플 비율 미달",
                "Fail: coverage accepted; finite mean missing." => "평균값 없음",
                "Fail: coverage accepted; relative mean below minimum." => "평균 하한 미달",
                "Fail: coverage accepted; relative mean above maximum." => "평균 상한 초과",
                _ => "미확인"
            };
            html.Append($"<tr id=\"{anchor}\"><td>{Verdict(cell.Decision)} · {Region(cell.Region)}</td><td>{Format(cell.FiniteCoverageRatio)}</td>"
                + $"<td>{height}</td><td>{cell.MissingCellCount}</td><td class=\"fault\">{reason}</td></tr>");
        }
        html.Append("</tbody></table>");
    }

    public static void WriteHtml(string path, InspectionRunRecord record)
    {
        var signedDeltaSection = FormatSignedDeltaHtml(record);
        EnsureDirectory(path);
        var hasSteps = record.Steps is { Count: > 0 };
        var rows = hasSteps
            ? string.Join(Environment.NewLine, record.Steps!.SelectMany(step =>
                step.Metrics.Count == 0
                    ? [FormatHtmlStepRow(step, null)]
                    : step.Metrics.Select(metric => FormatHtmlStepRow(step, metric))))
            : string.Join(Environment.NewLine, record.Metrics.Select(metric =>
                $"<tr><td>{Encode(metric.Name)}</td><td>{Encode(metric.Kind.ToString())}</td><td>{Format(metric.Value)}</td><td>{Encode(metric.Unit)}</td><td>{Encode(metric.Status?.ToString() ?? string.Empty)}</td></tr>"));
        var tableHeader = hasSteps
            ? "<tr><th>Order</th><th>Step ID</th><th>Tool</th><th>Route</th><th>Step status</th><th>Elapsed ms</th><th>Stage timing</th><th>Output SHA-256</th><th>Semantic fingerprint</th><th>Algorithm definition</th><th>SDK package</th><th>Metric</th><th>Kind</th><th>Value</th><th>Unit</th><th>Metric status</th><th>Overlays</th></tr>"
            : "<tr><th>Metric</th><th>Kind</th><th>Value</th><th>Unit</th><th>Status</th></tr>";
        // Preserve recorded reasons even when a step has no metric or only a limited measurement.
        var stepEvidenceSection = hasSteps
            ? "<h2>Step evidence</h2><dl>" + string.Join(Environment.NewLine, record.Steps!.Select(step =>
                $"<dt>{Encode(step.Id)} ({step.Status})</dt><dd>{Encode(step.Message)}</dd>")) + "</dl>"
            : string.Empty;
        var timingSection = FormatTimingHtml(record.Timing);
        var sourceQualitySection =
            FormatSourceQualityHtml(record.SourceQualityEvidence);
        var completenessSection = FormatCompletenessHtml(record.Steps);
        var thresholdCorrectionSection =
            record.SurfaceMatchEvidence is null
                ? FormatThresholdCorrectionHtml(
                    record.ThresholdCorrectionEvidence)
                : string.Empty;
        var surfaceMatchSection =
            FormatSurfaceMatchHtml(record.SurfaceMatchEvidence);
        var html = $$"""
        <!doctype html>
        <html lang="en">
        <head>
          <meta charset="utf-8">
          <title>OpenVisionLab 3D Inspection Run</title>
          <style>body{font-family:Segoe UI,Arial,sans-serif;margin:24px;color:#111827}h1{font-size:22px}dl{display:grid;grid-template-columns:150px 1fr;gap:6px 12px}dt{font-weight:600}dd{margin:0;overflow-wrap:anywhere}.table-scroll{overflow-x:auto}table{border-collapse:collapse;width:100%;margin-top:16px}th,td{border:1px solid #d1d5db;padding:7px;text-align:left}th{background:#f3f4f6}.Pass{color:#047857}.Fail,.Error{color:#b91c1c}</style>
        </head>
        <body>
          <h1>OpenVisionLab 3D Inspection Run</h1>
          <dl>
            <dt>Run ID</dt><dd>{{Encode(record.RunId)}}</dd>
            <dt>Recorded UTC</dt><dd>{{Encode(record.RecordedAtUtc.ToString("O", CultureInfo.InvariantCulture))}}</dd>
            <dt>Tool</dt><dd>{{Encode(record.ToolName)}}</dd>
            <dt>Step</dt><dd>{{Encode(FormatStepSummary(record))}}</dd>
            <dt>Status</dt><dd class="{{record.Status}}">{{record.Status}}</dd>
            <dt>Recipe</dt><dd>{{Encode(record.Recipe.Path)}}<br>SHA-256 {{record.Recipe.Sha256}}</dd>
            <dt>Source</dt><dd>{{Encode(record.Source.Path)}}<br>SHA-256 {{record.Source.Sha256}}</dd>
            <dt>Viewer/Runner</dt><dd>{{Encode(record.ViewerRunnerMatchState)}}</dd>
            <dt>Application</dt><dd>{{Encode(FormatApplication(record.ExecutionEnvironment))}}</dd>
            <dt>Viewer Host API</dt><dd>{{Encode(record.ExecutionEnvironment?.ViewerHostApiVersion ?? "unknown")}}</dd>
            <dt>Git</dt><dd>{{Encode(FormatGit(record.ExecutionEnvironment))}}</dd>
            <dt>.NET Runtime</dt><dd>{{Encode(record.ExecutionEnvironment?.DotNetRuntime ?? "unknown")}}</dd>
            <dt>Platform</dt><dd>{{Encode(FormatPlatform(record.ExecutionEnvironment))}}</dd>
          </dl>
          <p>{{Encode(record.Message)}}</p>
          {{stepEvidenceSection}}
          {{timingSection}}
          {{sourceQualitySection}}
          {{completenessSection}}{{signedDeltaSection}}
          {{thresholdCorrectionSection}}
          {{surfaceMatchSection}}
          <table><thead>{{tableHeader}}</thead><tbody>
          {{rows}}
          </tbody></table>
        </body>
        </html>
        """;
        WriteTextAtomically(path, html);
    }

    private static string FormatSignedDeltaHtml(InspectionRunRecord record)
    {
        var sections = new List<string>();
        var source = record.Source;
        var sourceQuality = record.SourceQualityEvidence?.Report;
        foreach (var step in record.Steps ?? [])
        {
            if (step.SignedDeltaBackgroundSubtraction is not { } output
                || step.Status is ResultStatus.Error or ResultStatus.NotRun)
            {
                continue;
            }

            // The signed-delta adapter takes the recipe's original C3D as its current input.
            var valid = string.Equals(step.ToolId, C3DSignedHeightDeltaRecipePolicy.ToolId, StringComparison.Ordinal)
                && string.Equals(step.Id, output.StepId, StringComparison.Ordinal)
                && string.Equals(step.OutputEntityId, output.OutputEntityId, StringComparison.Ordinal)
                && string.Equals(step.OutputContentSha256, output.ContentSha256, StringComparison.OrdinalIgnoreCase)
                && step.InputEntityIds is { Count: 1 }
                && string.Equals(step.InputEntityIds[0], output.CurrentSourceEntityId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(source.EntityId, output.CurrentSourceEntityId, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(output.CurrentSourceEntityId, output.BackgroundEntityId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(source.Sha256, output.CurrentSourceContentSha256, StringComparison.OrdinalIgnoreCase)
                && string.Equals(source.Sha256, output.CurrentRootSourceSha256, StringComparison.OrdinalIgnoreCase)
                && string.Equals(source.Sha256, output.OutputRootSourceSha256, StringComparison.OrdinalIgnoreCase)
                && string.Equals(output.BackgroundContentSha256, output.BackgroundRootSourceSha256, StringComparison.OrdinalIgnoreCase)
                && source.ByteLength == output.CurrentByteLength
                && !string.IsNullOrWhiteSpace(output.Unit)
                && !string.IsNullOrWhiteSpace(output.FrameId)
                && string.Equals(source.Unit, output.Unit, StringComparison.Ordinal)
                && (source.FrameId is null || string.Equals(source.FrameId, output.FrameId, StringComparison.Ordinal))
                && (sourceQuality is null
                    || (sourceQuality.Grid.Width == output.Width
                        && sourceQuality.Grid.Height == output.Height
                        && string.Equals(sourceQuality.Coordinates.FrameId, output.FrameId, StringComparison.Ordinal)))
                && (step.SignedDeltaSidecar is null
                    || step.SignedDeltaSidecar.TryValidateContract(step.Id, step.ToolId, step.OutputEntityId, output, out _))
                && output.TryValidate(out _);
            if (!valid)
            {
                throw new InvalidDataException(
                    $"Signed delta evidence for step '{step.Id}' does not match the recorded run.");
            }

            sections.Add(FormattableString.Invariant($"""
                <section>
                  <h2>Signed delta background comparison</h2>
                  <dl>
                    <dt>Step ID</dt><dd>{Encode(step.Id)}</dd>
                    <dt>Delta</dt><dd>Current height − saved background height</dd>
                    <dt>Saved background</dt><dd>{Encode(output.BackgroundEntityId)} · {output.BackgroundByteLength} bytes<br>SHA-256 {Encode(output.BackgroundContentSha256)}</dd>
                    <dt>Matched grid</dt><dd>{output.Width} × {output.Height} · origin (column {output.GridOriginColumn}, row {output.GridOriginRow})</dd>
                    <dt>Frame / unit</dt><dd>{Encode(output.FrameId)} / {Encode(output.Unit)}</dd>
                    <dt>Physical alignment</dt><dd>Unverified</dd>
                  </dl>
                </section>
                """));
        }

        return sections.Count == 0 ? string.Empty : Environment.NewLine + string.Join(Environment.NewLine, sections);
    }

    private static string FormatCompletenessHtml(
        IReadOnlyList<InspectionRunStepResult>? steps)
    {
        var outputs = (steps ?? [])
            .Where(step => step.CompletenessGrid is not null)
            .Select(step => (Step: step, Output: step.CompletenessGrid!))
            .ToArray();
        if (outputs.Length == 0)
        {
            return string.Empty;
        }

        var rows = string.Join(
            Environment.NewLine,
            outputs.SelectMany(item => item.Output.Cells.Select(cell =>
                $"<tr><td>{Encode(item.Step.Id)}</td><td>{Encode(cell.CellId)}</td>"
                + $"<td>{cell.GridRow}, {cell.GridColumn}</td>"
                + $"<td>{cell.Region.Row}, {cell.Region.Column} · {cell.Region.RowCount} × {cell.Region.ColumnCount}</td>"
                + $"<td>{cell.TotalCellCount} / {cell.FiniteCellCount} / {cell.MissingCellCount}</td>"
                + $"<td>{Format(cell.FiniteCoverageRatio)}</td>"
                + $"<td>{FormatNullable(cell.MeanRawHeight)}</td>"
                + $"<td>{Format(cell.ReferenceMeanRawHeight)}</td>"
                + $"<td>{FormatNullable(cell.ReferenceRelativeMeanRawHeight)}</td>"
                + $"<td>{Encode(item.Output.Unit)} / {Encode(item.Output.FrameId)}</td>"
                + $"<td class=\"{cell.Decision}\">{Encode(cell.Decision?.ToString() ?? string.Empty)}</td>"
                + $"<td>{Encode(cell.DecisionReason)}</td>"
                + $"<td>{Encode(item.Output.ContentSha256)}</td></tr>")));

        return $"""
               <section>
                 <h2>Completeness cell results</h2>
                 <p>Grid and source-region coordinates are zero-based. Nullable heights remain empty.</p>
                 <div class="table-scroll"><table>
                   <thead><tr><th>Step ID</th><th>Cell ID</th><th>Grid row, column</th><th>Region row, column · size</th><th>Total / finite / missing</th><th>Finite coverage</th><th>Mean raw height</th><th>Reference mean raw height</th><th>Reference-relative mean raw height</th><th>Unit / frame</th><th>Decision</th><th>Reason</th><th>Completeness SHA-256</th></tr></thead>
                   <tbody>{rows}</tbody>
                 </table></div>
               </section>
               """;
    }

    private static string FormatThresholdCorrectionHtml(
        InspectionRunThresholdCorrectionEvidence? snapshot)
    {
        if (snapshot is null)
        {
            return """
            <section>
              <h2>Threshold correction evidence</h2>
              <p><strong>State:</strong> Unavailable</p>
              <p>This legacy Run Record did not record threshold-correction evidence.</p>
            </section>
            """;
        }

        var evidence = snapshot.Evidence;
        var identity = evidence is null
            ? string.Empty
            : $"""
               <dt>Candidate</dt><dd>{Encode(evidence.Proposal.CandidateId)}</dd>
               <dt>Step / Tool</dt><dd>{Encode(evidence.Proposal.StepId)} / {Encode(evidence.Proposal.ToolId)}</dd>
               <dt>Metric / Limit</dt><dd>{Encode(evidence.Proposal.MetricName)} / {Encode(evidence.Proposal.LimitKind.ToString())}</dd>
               """;
        var parameters = evidence is null
            ? string.Empty
            : string.Join(
                Environment.NewLine,
                evidence.Proposal.Changes.Select(change =>
                {
                    var manual = evidence.ManualCorrection?.ParameterChanges
                        .FirstOrDefault(item => string.Equals(
                            item.ParameterName,
                            change.ParameterName,
                            StringComparison.Ordinal));
                    return
                        $"<tr><td>{Encode(change.ParameterName)}</td>"
                        + $"<td>{Encode(change.BeforeValue)}</td>"
                        + $"<td>{Encode(change.ProposedValue)}</td>"
                        + $"<td>{Encode(manual?.ManualValue ?? change.ProposedValue)}</td></tr>";
                }));
        var development = evidence?.ManualCorrection is not { } correction
            ? string.Empty
            : $"""
               <p><strong>Development mismatch:</strong> {correction.BeforeMismatchCount} -&gt; {correction.AfterMismatchCount}</p>
               <p><strong>Before development identities:</strong> {Encode(FormatDevelopmentIdentities(correction.BeforeDevelopmentSamples))}</p>
               <p><strong>Corrected development identities:</strong> {Encode(FormatDevelopmentIdentities(correction.AfterDevelopmentSamples))}</p>
               """;
        var heldOut = evidence is null
            ? string.Empty
            : $"<p><strong>Held-out identities:</strong> {Encode(FormatHeldOutIdentities(evidence.HeldOutSamples))}</p>";
        var parameterTable = evidence is null
            ? string.Empty
            : $"""
               <table>
                 <thead><tr><th>Parameter</th><th>Before</th><th>Suggested</th><th>Committed</th></tr></thead>
                 <tbody>{parameters}</tbody>
               </table>
               """;

        return $"""
               <section>
                 <h2>Threshold correction evidence</h2>
                 <dl>
                   <dt>State</dt><dd>{Encode(snapshot.State.ToString())}</dd>
                   <dt>Sidecar</dt><dd>{Encode(snapshot.SidecarPath)}</dd>
                   <dt>Sidecar SHA-256</dt><dd>{Encode(snapshot.SidecarSha256 ?? "(unavailable)")}</dd>
                   {identity}
                 </dl>
                 <p>{Encode(snapshot.Message)}</p>
                 {parameterTable}
                 {development}
                 {heldOut}
               </section>
               """;
    }

    private static string FormatSourceQualityHtml(
        InspectionRunSourceQualityEvidence? evidence)
    {
        if (evidence?.Report is not { } report)
        {
            return $"""
                   <section>
                     <h2>Source Quality evidence</h2>
                     <p><strong>State:</strong> {Encode(evidence?.State.ToString() ?? "Unavailable")}</p>
                     <p>{Encode(evidence?.Message ?? "This legacy Run Record did not record Source Quality evidence.")}</p>
                   </section>
                   """;
        }

        var channels = string.Join(
            Environment.NewLine,
            report.Channels.Select(channel =>
                $"<tr><td>{Encode(channel.Channel.ToString())}</td><td>{Encode(channel.State.ToString())}</td><td>{Encode(channel.Evidence)}</td></tr>"));
        var gridDiagnostics = FormatSourceQualityGridDiagnosticsHtml(
            report.GridDiagnostics);
        return $"""
                <section>
                  <h2>Source Quality evidence</h2>
                  <dl>
                    <dt>State</dt><dd>{evidence.State}</dd>
                    <dt>Report SHA-256</dt><dd>{evidence.SourceQualitySha256}</dd>
                    <dt>Source entity</dt><dd>{Encode(report.Source.EntityId)}</dd>
                    <dt>Grid</dt><dd>{report.Grid.Width} x {report.Grid.Height} ({report.Grid.CellCount} cells)</dd>
                    <dt>Coverage</dt><dd>{report.Coverage.ValidSampleCount} valid ({Format(report.Coverage.ValidRatio)}); {report.Coverage.MissingSampleCount} missing ({Format(report.Coverage.MissingRatio)})</dd>
                    <dt>Invalid-cell mask</dt><dd>{Encode(report.Coverage.InvalidCellMask.Encoding)}; {report.Coverage.InvalidCellMask.ByteLength} bytes; SHA-256 {report.Coverage.InvalidCellMask.Sha256}</dd>
                    <dt>Height</dt><dd>{Encode(report.Height.ScalarMeaning)}; min {FormatNullable(report.Height.Minimum)}; max {FormatNullable(report.Height.Maximum)}; mean {FormatNullable(report.Height.Mean)}</dd>
                    <dt>Coordinates</dt><dd>{Encode(report.Coordinates.FrameId)}; {Encode(report.Coordinates.Unit)}; {Encode(report.Coordinates.CoordinateConvention)}</dd>
                    <dt>Measurement state</dt><dd>{Encode(report.EffectiveMeasurementEvidence.State.ToString())}</dd>
                    <dt>Measurement evidence</dt><dd>{Encode(report.EffectiveMeasurementEvidence.Evidence)}</dd>
                    <dt>Calibration identity</dt><dd>{Encode(FormatMeasurementCalibration(report.EffectiveMeasurementEvidence))}</dd>
                    <dt>Provenance</dt><dd>{Encode(report.Provenance)}</dd>
                    <dt>Derived</dt><dd>{report.IsDerived}</dd>
                  </dl>
                  <table><thead><tr><th>Channel</th><th>State</th><th>Evidence</th></tr></thead><tbody>{channels}</tbody></table>
                  {gridDiagnostics}
                </section>
                """;
    }

    private static string FormatSourceQualityGridDiagnosticsHtml(
        SourceQualityGridDiagnostics? diagnostics)
    {
        if (diagnostics is null)
        {
            return "<p><strong>Grid diagnostics:</strong> Unavailable in this legacy Source Quality report.</p>";
        }

        var rows = string.Join(
            Environment.NewLine,
            diagnostics.Checks.Select(check =>
                $"<tr><td>{Encode(check.Code.ToString())}</td>"
                + $"<td class=\"{check.State}\">{Encode(check.State.ToString())}</td>"
                + $"<td>{check.AffectedCount}</td>"
                + $"<td>{Encode(check.FirstSampleOrdinal?.ToString(CultureInfo.InvariantCulture) ?? string.Empty)}</td>"
                + $"<td>{Encode(check.FirstRow?.ToString(CultureInfo.InvariantCulture) ?? string.Empty)}</td>"
                + $"<td>{Encode(check.FirstColumn?.ToString(CultureInfo.InvariantCulture) ?? string.Empty)}</td>"
                + $"<td>{Encode(check.FirstComponent ?? string.Empty)}</td>"
                + $"<td>{Encode(check.Message)}</td></tr>"));
        return $"""
               <h3>Grid diagnostics</h3>
               <dl>
                 <dt>Schema</dt><dd>{Encode(diagnostics.SchemaVersion)}</dd>
                 <dt>State</dt><dd class="{diagnostics.State}">{Encode(diagnostics.State.ToString())}</dd>
                 <dt>Declared cells</dt><dd>{diagnostics.DeclaredCellCount}</dd>
                 <dt>Observed samples</dt><dd>{diagnostics.ObservedSampleCount}</dd>
                 <dt>Unique locators</dt><dd>{diagnostics.UniqueLocatorCount}</dd>
               </dl>
               <table><thead><tr><th>Check</th><th>State</th><th>Affected</th><th>First sample ordinal</th><th>First row</th><th>First column</th><th>First component</th><th>Message</th></tr></thead><tbody>{rows}</tbody></table>
               """;
    }

    private static string FormatMeasurementCalibration(HeightMeasurementEvidence evidence) =>
        evidence.State == HeightMeasurementEvidenceState.CalibratedPhysical
            ? string.Join(
                " | ",
                new[]
                {
                    $"sensor={evidence.SensorId}",
                    $"calibration={evidence.CalibrationId}",
                    $"frame={evidence.CalibrationFrameId}",
                    evidence.ExpiresAtUtc is { } expiresAt
                        ? $"expires={expiresAt:O}"
                        : "expiry=none"
                })
            : "Physical calibration evidence is not asserted.";

    private static string FormatTimingHtml(InspectionRunTiming? timing)
    {
        if (timing is null)
        {
            return string.Empty;
        }

        var stages = timing.State == InspectionRunTimingState.Available
            ? string.Join(
                Environment.NewLine,
                timing.Stages.Select(stage =>
                    $"<tr><td>{Encode(stage.StageId)}</td><td>{Format(stage.ElapsedMilliseconds)}</td></tr>"))
            : string.Empty;
        var table = stages.Length == 0
            ? string.Empty
            : $"<table><thead><tr><th>Stage</th><th>Elapsed ms</th></tr></thead><tbody>{stages}</tbody></table>";
        return $"""
               <section>
                 <h2>Execution timing</h2>
                 <p><strong>State:</strong> {timing.State}</p>
                 <p>{Encode(timing.Message)}</p>
                 <p><strong>Clock:</strong> {Encode(timing.Clock)}</p>
                 <p><strong>Total:</strong> {FormatNullable(timing.TotalElapsedMilliseconds)} ms</p>
                 {table}
               </section>
               """;
    }

    private static string FormatSurfaceMatchHtml(
        InspectionRunSurfaceMatchEvidence? evidence)
    {
        if (evidence is null)
        {
            return string.Empty;
        }

        var execution = evidence.Execution;
        var poseResult = execution.PoseResult;
        var pose = poseResult.Pose;
        var poseRows = pose is null
            ? "<p>No pose was produced.</p>"
            : $"""
               <table>
                 <thead><tr><th>Unit</th><th>Source frame</th><th>Target frame</th><th>Rotation matrix (row-major)</th><th>Translation XYZ</th></tr></thead>
                 <tbody><tr><td>{Encode(pose.Unit)}</td><td>{Encode(pose.SourceFrameId)}</td><td>{Encode(pose.TargetFrameId)}</td><td>{Format(pose.M11)} {Format(pose.M12)} {Format(pose.M13)}<br>{Format(pose.M21)} {Format(pose.M22)} {Format(pose.M23)}<br>{Format(pose.M31)} {Format(pose.M32)} {Format(pose.M33)}</td><td>{Format(pose.TranslationX)}, {Format(pose.TranslationY)}, {Format(pose.TranslationZ)}</td></tr></tbody>
               </table>
               """;
        var scoreRows = evidence.Score is not { } score
            ? "<p>No score components were produced for this result.</p>"
            : $"""
               <table>
                 <thead><tr><th>Component</th><th>Semantics</th><th>Model count</th><th>Scene count</th><th>Matched</th><th>Unmatched</th><th>Coverage</th><th>Inlier RMSE</th><th>Maximum distance</th></tr></thead>
                 <tbody>
                   <tr><td>Surface</td><td>{Encode(score.SurfaceScore.Semantics)}</td><td>{score.SurfaceScore.ModelSampleCount}</td><td>{score.SurfaceScore.SceneSampleCount}</td><td>{score.SurfaceScore.MatchedModelSampleCount}</td><td>{poseResult.Coverage.UnmatchedModelSampleCount}</td><td>{Format(score.SurfaceScore.CoverageRatio)}</td><td>{FormatNullable(score.SurfaceScore.InlierRmse)}</td><td>{Format(score.SurfaceScore.MaximumCorrespondenceDistance)}</td></tr>
                   <tr><td>Edge</td><td>{Encode(score.EdgeScore.Semantics)}</td><td>{score.EdgeScore.ModelEdgeCount}</td><td>{score.EdgeScore.SceneEdgeCount}</td><td>{score.EdgeScore.MatchedModelEdgeCount}</td><td>{score.EdgeScore.UnmatchedModelEdgeCount}</td><td>{Format(score.EdgeScore.CoverageRatio)}</td><td>{FormatNullable(score.EdgeScore.InlierRmse)}</td><td>{Format(score.EdgeScore.MaximumCorrespondenceDistance)}</td></tr>
                 </tbody>
               </table>
               """;
        var assessmentRows = evidence.Assessment is not { } assessment
            ? "<p>No assessment was produced for this result.</p>"
            : $"""
               <table>
                 <thead><tr><th>Component</th><th>Decision</th><th>Reason</th><th>Raw coverage</th><th>Raw RMSE</th><th>Minimum coverage</th><th>Maximum RMSE</th></tr></thead>
                 <tbody>
                   <tr><td>Surface</td><td>{assessment.Surface.Decision}</td><td>{assessment.Surface.Reason}</td><td>{Format(assessment.Surface.RawCoverageRatio)}</td><td>{FormatNullable(assessment.Surface.RawInlierRmse)}</td><td>{Format(assessment.Surface.MinimumCoverageRatio)}</td><td>{Format(assessment.Surface.MaximumInlierRmse)}</td></tr>
                   <tr><td>Edge</td><td>{assessment.Edge.Decision}</td><td>{assessment.Edge.Reason}</td><td>{Format(assessment.Edge.RawCoverageRatio)}</td><td>{FormatNullable(assessment.Edge.RawInlierRmse)}</td><td>{Format(assessment.Edge.MinimumCoverageRatio)}</td><td>{Format(assessment.Edge.MaximumInlierRmse)}</td></tr>
                 </tbody>
               </table>
               <p><strong>Overall assessment:</strong> {assessment.Decision} ({assessment.Reason})</p>
               """;

        return $"""
               <section>
                 <h2>Surface Match evidence</h2>
                 <dl>
                   <dt>Semantics</dt><dd>{Encode(evidence.Semantics)}</dd>
                   <dt>Model</dt><dd>{Encode(evidence.ModelArtifactId)}<br>SHA-256 {evidence.ModelContentSha256}</dd>
                   <dt>Scene</dt><dd>{Encode(evidence.SceneArtifactId)}<br>SHA-256 {evidence.SceneContentSha256}</dd>
                   <dt>Execution SHA-256</dt><dd>{execution.ContentSha256}</dd>
                   <dt>Pose SHA-256</dt><dd>{poseResult.ContentSha256}</dd>
                   <dt>Score SHA-256</dt><dd>{Encode(evidence.Score?.ContentSha256 ?? "(none)")}</dd>
                   <dt>Assessment SHA-256</dt><dd>{Encode(evidence.Assessment?.ContentSha256 ?? "(none)")}</dd>
                   <dt>Pose state</dt><dd>{poseResult.State}</dd>
                   <dt>Evaluated candidates</dt><dd>{poseResult.EvaluatedCandidateCount}</dd>
                 </dl>
                 {poseRows}
                 {scoreRows}
                 {assessmentRows}
               </section>
               """;
    }

    private static string FormatDevelopmentIdentities(
        IReadOnlyList<ToolRecipeThresholdDevelopmentSampleEvidence> samples) =>
        string.Join(
            "; ",
            samples.Select(sample =>
                $"{sample.SampleOrder}:{sample.Role}:{sample.SampleIdentity}:{sample.Status}:expectedMatch={sample.ExpectedMatch}"));

    private static string FormatHeldOutIdentities(
        IReadOnlyList<ToolRecipeThresholdHeldOutSampleEvidence> samples) =>
        string.Join(
            "; ",
            samples.Select(sample =>
                $"{sample.SampleOrder}:{sample.SampleIdentity}:{sample.Status}"));

    public static void WriteCsv(string path, InspectionRunRecord record)
    {
        EnsureDirectory(path);
        if (record.SurfaceMatchEvidence is not null)
        {
            WriteSurfaceMatchCsv(path, record);
            return;
        }
        if (record.Steps is { Count: > 0 })
        {
            WriteMultiStepCsv(path, record);
            return;
        }
        var lines = new List<string> { "runId,recordedAtUtc,tool,stepId,stepSourceEntityId,stepReferenceIds,stepMeasurementIds,status,metric,kind,value,unit,metricStatus,recipeSha256,sourceSha256,viewerRunnerMatch,applicationName,applicationVersion,viewerHostApiVersion,gitCommit,gitWorkingTree,dotNetRuntime,operatingSystem,processArchitecture" };
        IEnumerable<InspectionRunMetric?> metrics = record.Metrics.Count == 0 ? Enumerable.Repeat<InspectionRunMetric?>(null, 1) : record.Metrics;
        lines.AddRange(metrics.Select(metric => string.Join(',',
            Csv(record.RunId),
            Csv(record.RecordedAtUtc.ToString("O", CultureInfo.InvariantCulture)),
            Csv(record.ToolName),
            Csv(record.Step?.Id ?? string.Empty),
            Csv(record.Step?.SourceEntityId ?? string.Empty),
            Csv(record.Step is null ? string.Empty : FormatIds(record.Step.ReferenceIds)),
            Csv(record.Step is null ? string.Empty : FormatIds(record.Step.MeasurementIds)),
            Csv(record.Status.ToString()),
            Csv(metric?.Name ?? string.Empty),
            Csv(metric?.Kind.ToString() ?? string.Empty),
            Csv(metric is null ? string.Empty : Format(metric.Value)),
            Csv(metric?.Unit ?? string.Empty),
            Csv(metric?.Status?.ToString() ?? string.Empty),
            Csv(record.Recipe.Sha256),
            Csv(record.Source.Sha256),
            Csv(record.ViewerRunnerMatchState),
            Csv(record.ExecutionEnvironment?.ApplicationName ?? "unknown"),
            Csv(record.ExecutionEnvironment?.ApplicationVersion ?? "unknown"),
            Csv(record.ExecutionEnvironment?.ViewerHostApiVersion ?? "unknown"),
            Csv(record.ExecutionEnvironment?.GitCommit ?? "unknown"),
            Csv(record.ExecutionEnvironment?.GitWorkingTree ?? "unknown"),
            Csv(record.ExecutionEnvironment?.DotNetRuntime ?? "unknown"),
            Csv(record.ExecutionEnvironment?.OperatingSystem ?? "unknown"),
            Csv(record.ExecutionEnvironment?.ProcessArchitecture ?? "unknown"))));
        WriteLinesAtomically(path, lines);
    }

    private static void WriteSurfaceMatchCsv(
        string path,
        InspectionRunRecord record)
    {
        var evidence = record.SurfaceMatchEvidence!;
        var execution = evidence.Execution;
        var poseResult = execution.PoseResult;
        var lines = new List<string>
        {
            "runId,component,field,value,unit,sourceContentSha256"
        };
        void Add(
            string component,
            string field,
            string value,
            string unit,
            string sourceSha256) =>
            lines.Add(string.Join(',',
                Csv(record.RunId),
                Csv(component),
                Csv(field),
                Csv(value),
                Csv(unit),
                Csv(sourceSha256)));

        AddSourceQualityCsvRows(Add, record.SourceQualityEvidence);

        Add("identity", "modelArtifactId", evidence.ModelArtifactId, string.Empty, evidence.ModelContentSha256);
        Add("identity", "sceneArtifactId", evidence.SceneArtifactId, string.Empty, evidence.SceneContentSha256);
        Add("identity", "executionContentSha256", execution.ContentSha256, string.Empty, execution.ContentSha256);
        Add("pose", "state", poseResult.State.ToString(), string.Empty, poseResult.ContentSha256);
        Add("pose", "evaluatedCandidateCount", poseResult.EvaluatedCandidateCount.ToString(CultureInfo.InvariantCulture), "count", poseResult.ContentSha256);
        Add("pose", "rejectionReason", poseResult.RejectionReason ?? string.Empty, string.Empty, poseResult.ContentSha256);
        var timing = record.Timing;
        Add("timing", "state", timing?.State.ToString() ?? "Unavailable", string.Empty, execution.ContentSha256);
        Add("timing", "clock", timing?.Clock ?? string.Empty, string.Empty, execution.ContentSha256);
        Add("timing", "totalElapsedMilliseconds", timing?.TotalElapsedMilliseconds is { } total ? Format(total) : string.Empty, "ms", execution.ContentSha256);
        if (timing is not null)
        {
            foreach (var stage in timing.Stages)
            {
                Add("timing", stage.StageId, Format(stage.ElapsedMilliseconds), "ms", execution.ContentSha256);
            }
        }
        if (poseResult.Pose is { } pose)
        {
            Add("pose", "sourceFrameId", pose.SourceFrameId, string.Empty, poseResult.ContentSha256);
            Add("pose", "targetFrameId", pose.TargetFrameId, string.Empty, poseResult.ContentSha256);
            Add("pose", "m11", Format(pose.M11), "ratio", poseResult.ContentSha256);
            Add("pose", "m12", Format(pose.M12), "ratio", poseResult.ContentSha256);
            Add("pose", "m13", Format(pose.M13), "ratio", poseResult.ContentSha256);
            Add("pose", "m21", Format(pose.M21), "ratio", poseResult.ContentSha256);
            Add("pose", "m22", Format(pose.M22), "ratio", poseResult.ContentSha256);
            Add("pose", "m23", Format(pose.M23), "ratio", poseResult.ContentSha256);
            Add("pose", "m31", Format(pose.M31), "ratio", poseResult.ContentSha256);
            Add("pose", "m32", Format(pose.M32), "ratio", poseResult.ContentSha256);
            Add("pose", "m33", Format(pose.M33), "ratio", poseResult.ContentSha256);
            Add("pose", "translationX", Format(pose.TranslationX), pose.Unit, poseResult.ContentSha256);
            Add("pose", "translationY", Format(pose.TranslationY), pose.Unit, poseResult.ContentSha256);
            Add("pose", "translationZ", Format(pose.TranslationZ), pose.Unit, poseResult.ContentSha256);
        }

        if (evidence.Score is { } score)
        {
            AddScoreRows(Add, "surface-score", score.SurfaceScore.Semantics, score.SurfaceScore.ModelSampleCount, score.SurfaceScore.SceneSampleCount, score.SurfaceScore.MatchedModelSampleCount, poseResult.Coverage.UnmatchedModelSampleCount, score.SurfaceScore.CoverageRatio, score.SurfaceScore.InlierRmse, score.SurfaceScore.MaximumCorrespondenceDistance, poseResult.Pose?.Unit ?? string.Empty, score.ContentSha256);
            AddScoreRows(Add, "edge-score", score.EdgeScore.Semantics, score.EdgeScore.ModelEdgeCount, score.EdgeScore.SceneEdgeCount, score.EdgeScore.MatchedModelEdgeCount, score.EdgeScore.UnmatchedModelEdgeCount, score.EdgeScore.CoverageRatio, score.EdgeScore.InlierRmse, score.EdgeScore.MaximumCorrespondenceDistance, poseResult.Pose?.Unit ?? string.Empty, score.ContentSha256);
            Add("edge-score", "matchCount", score.EdgeScore.Matches.Length.ToString(CultureInfo.InvariantCulture), "count", score.ContentSha256);
            Add("edge-score", "evidence", score.EdgeScore.Evidence, string.Empty, score.ContentSha256);
        }

        if (evidence.Assessment is { } assessment)
        {
            AddAssessmentRows(Add, "surface-assessment", assessment.Surface, assessment.ContentSha256);
            AddAssessmentRows(Add, "edge-assessment", assessment.Edge, assessment.ContentSha256);
            Add("assessment", "decision", assessment.Decision.ToString(), string.Empty, assessment.ContentSha256);
            Add("assessment", "reason", assessment.Reason.ToString(), string.Empty, assessment.ContentSha256);
            Add("assessment", "policyContentSha256", assessment.Policy.ContentSha256, string.Empty, assessment.ContentSha256);
        }

        WriteLinesAtomically(path, lines);
    }

    private static void AddScoreRows(
        Action<string, string, string, string, string> add,
        string component,
        string semantics,
        int modelCount,
        int sceneCount,
        int matchedCount,
        int unmatchedCount,
        double coverage,
        double? rmse,
        double maximumDistance,
        string unit,
        string sourceSha256)
    {
        add(component, "semantics", semantics, string.Empty, sourceSha256);
        add(component, "modelCount", modelCount.ToString(CultureInfo.InvariantCulture), "count", sourceSha256);
        add(component, "sceneCount", sceneCount.ToString(CultureInfo.InvariantCulture), "count", sourceSha256);
        add(component, "matchedCount", matchedCount.ToString(CultureInfo.InvariantCulture), "count", sourceSha256);
        add(component, "unmatchedCount", unmatchedCount.ToString(CultureInfo.InvariantCulture), "count", sourceSha256);
        add(component, "coverageRatio", Format(coverage), "ratio", sourceSha256);
        add(component, "inlierRmse", FormatNullable(rmse), unit, sourceSha256);
        add(component, "maximumCorrespondenceDistance", Format(maximumDistance), unit, sourceSha256);
    }

    private static void AddSourceQualityCsvRows(
        Action<string, string, string, string, string> add,
        InspectionRunSourceQualityEvidence? evidence)
    {
        var reportSha = evidence?.SourceQualitySha256 ?? string.Empty;
        add("source-quality", "state", evidence?.State.ToString() ?? "Unavailable", string.Empty, reportSha);
        if (evidence?.Report is not { } report)
        {
            add("source-quality", "message", evidence?.Message ?? "Legacy Run Record", string.Empty, reportSha);
            return;
        }

        add("source-quality", "reportSha256", evidence.SourceQualitySha256, string.Empty, reportSha);
        add("source-quality", "gridWidth", report.Grid.Width.ToString(CultureInfo.InvariantCulture), "cells", reportSha);
        add("source-quality", "gridHeight", report.Grid.Height.ToString(CultureInfo.InvariantCulture), "cells", reportSha);
        add("source-quality", "cellCount", report.Grid.CellCount.ToString(CultureInfo.InvariantCulture), "count", reportSha);
        add("source-quality", "validSampleCount", report.Coverage.ValidSampleCount.ToString(CultureInfo.InvariantCulture), "count", reportSha);
        add("source-quality", "missingSampleCount", report.Coverage.MissingSampleCount.ToString(CultureInfo.InvariantCulture), "count", reportSha);
        add("source-quality", "validRatio", Format(report.Coverage.ValidRatio), "ratio", reportSha);
        add("source-quality", "missingRatio", Format(report.Coverage.MissingRatio), "ratio", reportSha);
        add("source-quality", "invalidCellMaskSha256", report.Coverage.InvalidCellMask.Sha256, string.Empty, reportSha);
        add("source-quality", "frameId", report.Coordinates.FrameId, string.Empty, reportSha);
        add("source-quality", "unit", report.Coordinates.Unit, string.Empty, reportSha);
        add("source-quality", "coordinateConvention", report.Coordinates.CoordinateConvention, string.Empty, reportSha);
        var measurementEvidence = report.EffectiveMeasurementEvidence;
        add("source-quality", "measurementState", measurementEvidence.State.ToString(), string.Empty, reportSha);
        add("source-quality", "measurementEvidence", measurementEvidence.Evidence, string.Empty, reportSha);
        add("source-quality", "sensorId", measurementEvidence.SensorId ?? string.Empty, string.Empty, reportSha);
        add("source-quality", "calibrationId", measurementEvidence.CalibrationId ?? string.Empty, string.Empty, reportSha);
        add("source-quality", "calibrationFrameId", measurementEvidence.CalibrationFrameId ?? string.Empty, string.Empty, reportSha);
        add("source-quality", "calibrationExpiresAtUtc", measurementEvidence.ExpiresAtUtc?.ToString("O", CultureInfo.InvariantCulture) ?? string.Empty, string.Empty, reportSha);
        add("source-quality", "provenance", report.Provenance, string.Empty, reportSha);
        add("source-quality", "isDerived", report.IsDerived.ToString(CultureInfo.InvariantCulture), string.Empty, reportSha);
        foreach (var channel in report.Channels)
        {
            add("source-quality-channel", $"{channel.Channel}.state", channel.State.ToString(), string.Empty, reportSha);
            add("source-quality-channel", $"{channel.Channel}.evidence", channel.Evidence, string.Empty, reportSha);
        }

        if (report.GridDiagnostics is not { } diagnostics)
        {
            return;
        }

        add("source-quality-grid-diagnostics", "schemaVersion", diagnostics.SchemaVersion, string.Empty, reportSha);
        add("source-quality-grid-diagnostics", "state", diagnostics.State.ToString(), string.Empty, reportSha);
        add("source-quality-grid-diagnostics", "declaredCellCount", diagnostics.DeclaredCellCount.ToString(CultureInfo.InvariantCulture), "count", reportSha);
        add("source-quality-grid-diagnostics", "observedSampleCount", diagnostics.ObservedSampleCount.ToString(CultureInfo.InvariantCulture), "count", reportSha);
        add("source-quality-grid-diagnostics", "uniqueLocatorCount", diagnostics.UniqueLocatorCount.ToString(CultureInfo.InvariantCulture), "count", reportSha);
        foreach (var check in diagnostics.Checks)
        {
            var field = check.Code.ToString();
            add("source-quality-grid-diagnostic", $"{field}.state", check.State.ToString(), string.Empty, reportSha);
            add("source-quality-grid-diagnostic", $"{field}.affectedCount", check.AffectedCount.ToString(CultureInfo.InvariantCulture), "count", reportSha);
            add("source-quality-grid-diagnostic", $"{field}.firstSampleOrdinal", check.FirstSampleOrdinal?.ToString(CultureInfo.InvariantCulture) ?? string.Empty, string.Empty, reportSha);
            add("source-quality-grid-diagnostic", $"{field}.firstRow", check.FirstRow?.ToString(CultureInfo.InvariantCulture) ?? string.Empty, string.Empty, reportSha);
            add("source-quality-grid-diagnostic", $"{field}.firstColumn", check.FirstColumn?.ToString(CultureInfo.InvariantCulture) ?? string.Empty, string.Empty, reportSha);
            add("source-quality-grid-diagnostic", $"{field}.firstComponent", check.FirstComponent ?? string.Empty, string.Empty, reportSha);
            add("source-quality-grid-diagnostic", $"{field}.message", check.Message, string.Empty, reportSha);
        }
    }

    private static void AddAssessmentRows(
        Action<string, string, string, string, string> add,
        string component,
        SurfaceAndEdgeComponentAssessment assessment,
        string sourceSha256)
    {
        add(component, "decision", assessment.Decision.ToString(), string.Empty, sourceSha256);
        add(component, "reason", assessment.Reason.ToString(), string.Empty, sourceSha256);
        add(component, "rawCoverageRatio", Format(assessment.RawCoverageRatio), "ratio", sourceSha256);
        add(component, "rawInlierRmse", FormatNullable(assessment.RawInlierRmse), string.Empty, sourceSha256);
        add(component, "minimumCoverageRatio", Format(assessment.MinimumCoverageRatio), "ratio", sourceSha256);
        add(component, "maximumInlierRmse", Format(assessment.MaximumInlierRmse), string.Empty, sourceSha256);
    }

    private static void WriteMultiStepCsv(string path, InspectionRunRecord record)
    {
        var lines = new List<string> { "runId,recordedAtUtc,recipeIndex,stepId,toolId,toolName,inputEntityIds,outputEntityId,stepStatus,elapsedMilliseconds,timingState,timingClock,stageTimings,outputContentSha256,semanticFingerprint,algorithmDefinitionVersion,sdkPackageId,sdkPackageVersion,overlayIds,metric,kind,value,unit,metricStatus,recipeSha256,sourceSha256,sourceFrameId,viewerRunnerMatch,sourceQualityState,sourceQualitySha256,sourceQualityGrid,sourceQualityValidCount,sourceQualityMissingCount,sourceQualityValidRatio,sourceQualityMissingRatio,sourceQualityInvalidMaskSha256,sourceQualityFrame,sourceQualityUnit,sourceQualityProvenance,sourceQualityChannels,sourceQualityGridDiagnostics,rowType,completenessContentSha256,completenessUnit,completenessFrame,cellId,gridRow,gridColumn,regionRow,regionColumn,regionRowCount,regionColumnCount,totalCellCount,finiteCellCount,missingCellCount,finiteCoverageRatio,meanRawHeight,referenceMeanRawHeight,referenceRelativeMeanRawHeight,decision,decisionReason,sourceQualityMeasurementState,sourceQualityMeasurementEvidence,sourceQualityCalibrationId,sourceQualityCalibrationFrameId,sourceQualityCalibrationExpiresAtUtc,stepMessage" };
        lines.AddRange(record.Steps!.SelectMany(step =>
        {
            var stepRows = step.Metrics.Count == 0
                ? [FormatMultiStepCsvRow(record, step, null, null)]
                : step.Metrics.Select(metric =>
                    FormatMultiStepCsvRow(record, step, metric, null));
            var cellRows = step.CompletenessGrid?.Cells.Select(cell =>
                FormatMultiStepCsvRow(record, step, null, cell)) ?? [];
            return stepRows.Concat(cellRows);
        }));
        WriteLinesAtomically(path, lines);
    }

    private static string FormatMultiStepCsvRow(
        InspectionRunRecord record,
        InspectionRunStepResult step,
        InspectionRunMetric? metric,
        C3DCompletenessCellMetric? cell) =>
        string.Join(',',
            Csv(record.RunId),
            Csv(record.RecordedAtUtc.ToString("O", CultureInfo.InvariantCulture)),
            Csv(step.RecipeIndex.ToString(CultureInfo.InvariantCulture)),
            Csv(step.Id),
            Csv(step.ToolId),
            Csv(step.ToolName),
            Csv(FormatIds(step.InputEntityIds)),
            Csv(step.OutputEntityId),
            Csv(step.Status.ToString()),
            Csv(Format(step.ElapsedMilliseconds)),
            Csv(step.Timing?.State.ToString() ?? "Unavailable"),
            Csv(step.Timing?.Clock ?? string.Empty),
            Csv(FormatStageTimings(step.Timing)),
            Csv(step.OutputContentSha256 ?? string.Empty),
            Csv(step.SemanticFingerprint ?? string.Empty),
            Csv(step.AlgorithmEvidence?.AlgorithmDefinitionVersion ?? string.Empty),
            Csv(step.AlgorithmEvidence?.SdkPackageId ?? string.Empty),
            Csv(step.AlgorithmEvidence?.SdkPackageVersion ?? string.Empty),
            Csv(FormatIds(step.Overlays.Select(overlay => overlay.Id).ToArray())),
            Csv(metric?.Name ?? string.Empty),
            Csv(metric?.Kind.ToString() ?? string.Empty),
            Csv(metric is null ? string.Empty : Format(metric.Value)),
            Csv(metric?.Unit ?? string.Empty),
            Csv(metric?.Status?.ToString() ?? string.Empty),
            Csv(record.Recipe.Sha256),
            Csv(record.Source.Sha256),
            Csv(record.Source.FrameId ?? string.Empty),
            Csv(record.ViewerRunnerMatchState),
            Csv(record.SourceQualityEvidence?.State.ToString() ?? "Unavailable"),
            Csv(record.SourceQualityEvidence?.SourceQualitySha256 ?? string.Empty),
            Csv(FormatSourceQualityGrid(record.SourceQualityEvidence)),
            Csv(record.SourceQualityEvidence?.Report?.Coverage.ValidSampleCount.ToString(CultureInfo.InvariantCulture) ?? string.Empty),
            Csv(record.SourceQualityEvidence?.Report?.Coverage.MissingSampleCount.ToString(CultureInfo.InvariantCulture) ?? string.Empty),
            Csv(record.SourceQualityEvidence?.Report is { } quality ? Format(quality.Coverage.ValidRatio) : string.Empty),
            Csv(record.SourceQualityEvidence?.Report is { } missingQuality ? Format(missingQuality.Coverage.MissingRatio) : string.Empty),
            Csv(record.SourceQualityEvidence?.Report?.Coverage.InvalidCellMask.Sha256 ?? string.Empty),
            Csv(record.SourceQualityEvidence?.Report?.Coordinates.FrameId ?? string.Empty),
            Csv(record.SourceQualityEvidence?.Report?.Coordinates.Unit ?? string.Empty),
            Csv(record.SourceQualityEvidence?.Report?.Provenance ?? string.Empty),
            Csv(FormatSourceQualityChannels(record.SourceQualityEvidence)),
            Csv(FormatSourceQualityGridDiagnostics(record.SourceQualityEvidence)),
            Csv(cell is not null ? "completenessCell" : metric is not null ? "stepMetric" : "step"),
            Csv(step.CompletenessGrid?.ContentSha256 ?? string.Empty),
            Csv(step.CompletenessGrid?.Unit ?? string.Empty),
            Csv(step.CompletenessGrid?.FrameId ?? string.Empty),
            Csv(cell?.CellId ?? string.Empty),
            Csv(cell?.GridRow.ToString(CultureInfo.InvariantCulture) ?? string.Empty),
            Csv(cell?.GridColumn.ToString(CultureInfo.InvariantCulture) ?? string.Empty),
            Csv(cell?.Region.Row.ToString(CultureInfo.InvariantCulture) ?? string.Empty),
            Csv(cell?.Region.Column.ToString(CultureInfo.InvariantCulture) ?? string.Empty),
            Csv(cell?.Region.RowCount.ToString(CultureInfo.InvariantCulture) ?? string.Empty),
            Csv(cell?.Region.ColumnCount.ToString(CultureInfo.InvariantCulture) ?? string.Empty),
            Csv(cell?.TotalCellCount.ToString(CultureInfo.InvariantCulture) ?? string.Empty),
            Csv(cell?.FiniteCellCount.ToString(CultureInfo.InvariantCulture) ?? string.Empty),
            Csv(cell?.MissingCellCount.ToString(CultureInfo.InvariantCulture) ?? string.Empty),
            Csv(cell is null ? string.Empty : Format(cell.FiniteCoverageRatio)),
            Csv(cell?.MeanRawHeight is { } mean ? Format(mean) : string.Empty),
            Csv(cell is null ? string.Empty : Format(cell.ReferenceMeanRawHeight)),
            Csv(cell?.ReferenceRelativeMeanRawHeight is { } relative
                ? Format(relative)
                : string.Empty),
            Csv(cell?.Decision?.ToString() ?? string.Empty),
            Csv(cell?.DecisionReason ?? string.Empty),
            Csv(record.SourceQualityEvidence?.Report?.EffectiveMeasurementEvidence.State.ToString() ?? "Unavailable"),
            Csv(record.SourceQualityEvidence?.Report?.EffectiveMeasurementEvidence.Evidence ?? string.Empty),
            Csv(record.SourceQualityEvidence?.Report?.EffectiveMeasurementEvidence.CalibrationId ?? string.Empty),
            Csv(record.SourceQualityEvidence?.Report?.EffectiveMeasurementEvidence.CalibrationFrameId ?? string.Empty),
            Csv(record.SourceQualityEvidence?.Report?.EffectiveMeasurementEvidence.ExpiresAtUtc?.ToString("O", CultureInfo.InvariantCulture) ?? string.Empty),
            Csv(step.Message));

    private static string FormatHtmlStepRow(
        InspectionRunStepResult step,
        InspectionRunMetric? metric) =>
        $"<tr><td>{step.RecipeIndex + 1}</td><td>{Encode(step.Id)}</td><td>{Encode(step.ToolName)}</td>"
        + $"<td>{Encode($"{FormatIds(step.InputEntityIds)} -> {step.OutputEntityId}")}</td>"
        + $"<td class=\"{step.Status}\">{step.Status}</td><td>{Format(step.ElapsedMilliseconds)}</td>"
        + $"<td>{Encode(FormatStageTimings(step.Timing))}</td>"
        + $"<td>{Encode(step.OutputContentSha256 ?? string.Empty)}</td>"
        + $"<td>{Encode(step.SemanticFingerprint ?? string.Empty)}</td>"
        + $"<td>{Encode(step.AlgorithmEvidence?.AlgorithmDefinitionVersion ?? string.Empty)}</td>"
        + $"<td>{Encode(step.AlgorithmEvidence is { } evidence ? $"{evidence.SdkPackageId} {evidence.SdkPackageVersion}" : string.Empty)}</td>"
        + $"<td>{Encode(metric?.Name ?? string.Empty)}</td>"
        + $"<td>{Encode(metric?.Kind.ToString() ?? string.Empty)}</td><td>{(metric is null ? string.Empty : Format(metric.Value))}</td>"
        + $"<td>{Encode(metric?.Unit ?? string.Empty)}</td><td>{Encode(metric?.Status?.ToString() ?? string.Empty)}</td>"
        + $"<td>{Encode(FormatIds(step.Overlays.Select(overlay => overlay.Id).ToArray()))}</td></tr>";

    private static string FormatStageTimings(InspectionRunTiming? timing) =>
        timing is not { State: InspectionRunTimingState.Available }
            ? "Unavailable"
            : string.Join(
                "; ",
                timing.Stages.Select(stage =>
                    $"{stage.StageId}={Format(stage.ElapsedMilliseconds)} ms"));

    private static string FormatSourceQualityGrid(
        InspectionRunSourceQualityEvidence? evidence) =>
        evidence?.Report is { } report
            ? $"{report.Grid.Width}x{report.Grid.Height}"
            : string.Empty;

    private static string FormatSourceQualityChannels(
        InspectionRunSourceQualityEvidence? evidence) =>
        evidence?.Report is { } report
            ? string.Join(
                "; ",
                report.Channels.Select(channel =>
                    $"{channel.Channel}={channel.State}:{channel.Evidence}"))
            : string.Empty;

    private static string FormatSourceQualityGridDiagnostics(
        InspectionRunSourceQualityEvidence? evidence) =>
        evidence?.Report?.GridDiagnostics is { } diagnostics
            ? JsonSerializer.Serialize(diagnostics)
            : string.Empty;

    private static string FormatApplication(InspectionRunEnvironment? environment) =>
        environment is null ? "unknown" : $"{environment.ApplicationName} {environment.ApplicationVersion}";

    private static string FormatGit(InspectionRunEnvironment? environment) =>
        environment is null ? "unknown" : $"{environment.GitCommit} ({environment.GitWorkingTree})";

    private static string FormatPlatform(InspectionRunEnvironment? environment) =>
        environment is null ? "unknown" : $"{environment.OperatingSystem} / {environment.ProcessArchitecture}";

    private static string FormatStep(InspectionRunStep? step) => step is null
        ? "Not recorded"
        : $"{step.Id} | Source {step.SourceEntityId} | References {FormatIds(step.ReferenceIds)} | Measurements {FormatIds(step.MeasurementIds)}";

    private static string FormatStepSummary(InspectionRunRecord record) => record.Steps is { Count: > 0 } steps
        ? $"{steps.Count} ordered steps"
        : FormatStep(record.Step);

    private static string FormatIds(IReadOnlyList<string>? ids) =>
        ids is null || ids.Count == 0 ? "(none)" : string.Join(";", ids);
    private static void EnsureDirectory(string path) => Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
    private static string Encode(string value) => WebUtility.HtmlEncode(value);
    private static string Format(double value) => value.ToString("R", CultureInfo.InvariantCulture);
    private static string FormatNullable(double? value) =>
        value.HasValue ? Format(value.Value) : string.Empty;
    private static string Csv(string value) => $"\"{value.Replace("\"", "\"\"")}\"";

    private static void WriteTextAtomically(string path, string text) =>
        WriteAtomically(path, writer => writer.Write(text));

    private static void WriteLinesAtomically(
        string path,
        IEnumerable<string> lines) =>
        WriteAtomically(
            path,
            writer =>
            {
                foreach (var line in lines)
                {
                    writer.WriteLine(line);
                }
            });

    internal static void WriteAtomically(
        string path,
        Action<StreamWriter> write,
        bool overwrite = true)
    {
        var fullPath = Path.GetFullPath(path);
        var temporaryPath = $"{fullPath}.tmp.{Guid.NewGuid():N}";
        try
        {
            using (var stream = new FileStream(
                       temporaryPath,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None,
                       bufferSize: 4096,
                       FileOptions.WriteThrough))
            using (var writer = new StreamWriter(
                       stream,
                       new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                       bufferSize: 4096,
                       leaveOpen: true))
            {
                write(writer);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, fullPath, overwrite);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }
}
