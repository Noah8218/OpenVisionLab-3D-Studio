using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Core;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

/// <summary>Displays saved, calibrated deviations. Reference membership is declared by the manifest.</summary>
public static class ReferenceTrendReport
{
    private static readonly JsonSerializerOptions ManifestOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };

    private sealed record Manifest(string StepId, string MetricName, Entry[] Records);
    private sealed record Entry(string ReferenceId, string RunId, string SourceSha256, string Path);

    private sealed record Conditions(
        string ReferenceId, string CalibrationId, string SensorId, string FrameId, string Unit,
        string RecipeType, string RecipeVersion, string RecipeSha256, string ToolId, string OutputEntityId,
        string Fingerprint, InspectionRunAlgorithmEvidence? Algorithm, RunRecordWorkflowKind Workflow);

    private sealed record Point(
        Entry Entry, DateTimeOffset Utc, Conditions Conditions, ResultStatus RunStatus,
        ResultStatus StepStatus, InspectionRunMetric Metric);

    public static string Create(string manifestPath)
    {
        var file = Path.GetFullPath(manifestPath);
        var root = Path.GetDirectoryName(file)!;
        using var input = File.OpenRead(file);
        var manifest = JsonSerializer.Deserialize<Manifest>(input, ManifestOptions);
        if (manifest is null || !ValidId(manifest.StepId) || !ValidId(manifest.MetricName) || manifest.Records.Length == 0)
        {
            throw new InvalidDataException("The manifest requires stepId, metricName and one or more records.");
        }

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var references = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var times = new SortedDictionary<DateTimeOffset, Point>();
        foreach (var entry in manifest.Records)
        {
            if (entry is null || !ValidId(entry.ReferenceId) || !ValidId(entry.RunId)
                || !ValidSha256(entry.SourceSha256) || !ValidId(entry.Path))
            {
                throw new InvalidDataException("Each record requires referenceId, runId, sourceSha256 and path.");
            }

            if (!ids.Add(entry.RunId))
            {
                throw new InvalidDataException($"Duplicate runId '{entry.RunId}'.");
            }

            if (!references.TryAdd(entry.SourceSha256, entry.ReferenceId)
                && references[entry.SourceSha256] != entry.ReferenceId)
            {
                throw new InvalidDataException($"The same source SHA-256 is assigned to different references at '{entry.RunId}'.");
            }

            var point = ReadPoint(root, manifest, entry);
            if (!times.TryAdd(point.Utc, point))
            {
                throw new InvalidDataException($"Ambiguous UTC order for '{entry.RunId}' and '{times[point.Utc].Entry.RunId}'.");
            }
        }

        return Render(manifest, times.Values.ToArray());
    }

    private static bool ValidId(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Trim() == value && !value.Any(char.IsControl);

    private static bool ValidSha256(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);

    private static Point ReadPoint(string root, Manifest manifest, Entry entry)
    {
        InvalidDataException Reject(string message) => new($"Run '{entry.RunId}' - {message}");

        if (Path.IsPathRooted(entry.Path) || entry.Path.Contains(':'))
        {
            throw Reject("Expected a record path relative to the manifest.");
        }

        var path = Path.GetFullPath(entry.Path, root);
        var relative = Path.GetRelativePath(root, path);
        if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || Path.IsPathRooted(relative) || RunRecordHistoryQuery.IsTransientPath(root, path))
        {
            throw Reject("Record path is outside the manifest folder or is a staging path.");
        }

        for (var current = path; !string.Equals(current, root, StringComparison.OrdinalIgnoreCase); current = Path.GetDirectoryName(current)!)
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                throw Reject("Record paths must not cross symbolic links or junctions.");
            }
        }

        var record = InspectionRunRecordJson.ReadEvidence(path);
        var source = record.Source;
        if (entry.RunId != record.RunId || !string.Equals(entry.SourceSha256, source.Sha256, StringComparison.OrdinalIgnoreCase)
            || record.RecordedAtUtc == default || source.ByteLength <= 0)
        {
            throw Reject("Recorded run identity, source SHA-256, size or timestamp does not match the required evidence.");
        }

        var evidence = source.EffectiveMeasurementEvidence;
        if (evidence.State != HeightMeasurementEvidenceState.CalibratedPhysical
            || source.Unit is not ("mm" or "µm" or "μm" or "um")
            || !ValidId(source.SensorId) || !ValidId(source.FrameId) || !ValidId(evidence.CalibrationId))
        {
            throw Reject("Calibrated physical height with a sensor, calibration ID, frame and mm or micrometre unit is required.");
        }

        if (!evidence.TryValidate(source.Unit, source.FrameId!, source.SensorId, record.RecordedAtUtc, out var problem))
        {
            throw Reject(problem);
        }

        if (record.SourceQualityEvidence is { } quality
            && (!Enum.IsDefined(quality.State) || !quality.TryValidate(source, out problem)))
        {
            throw Reject("Invalid Source Quality evidence. " + problem);
        }

        var steps = record.Steps?.Where(item => string.Equals(item.Id, manifest.StepId, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (steps is not [{ } step] || step.Id != manifest.StepId)
        {
            throw Reject($"Expected one exact step '{manifest.StepId}'.");
        }

        var metrics = step.Metrics.Where(item => string.Equals(item.Name, manifest.MetricName, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (metrics is not [{ } metric] || metric.Name != manifest.MetricName || metric.Kind != MetricKind.Deviation
            || !double.IsFinite(metric.Value) || metric.Unit != source.Unit)
        {
            throw Reject($"Expected one finite deviation '{manifest.MetricName}' in the recorded source unit.");
        }

        if (record.Status is not (ResultStatus.Pass or ResultStatus.Fail)
            || step.Status is not (ResultStatus.Pass or ResultStatus.Fail)
            || metric.Status is not (null or ResultStatus.Pass or ResultStatus.Fail)
            || record.Status == ResultStatus.Pass && step.Status == ResultStatus.Fail
            || step.Status == ResultStatus.Pass && metric.Status == ResultStatus.Fail)
        {
            throw Reject("Recorded run, step or metric verdict is unavailable or inconsistent.");
        }

        var recipe = record.Recipe;
        if (!ValidSha256(recipe.Sha256) || !ValidId(recipe.RecipeType) || !ValidId(recipe.Version)
            || !ValidId(step.ToolId) || !ValidId(step.OutputEntityId) || step.SemanticFingerprint is null)
        {
            throw Reject("Recorded recipe identity, Tool ID, output ID or step fingerprint is missing.");
        }

        var conditions = new Conditions(
            entry.ReferenceId, evidence.CalibrationId!, source.SensorId!, source.FrameId!, metric.Unit,
            recipe.RecipeType, recipe.Version, recipe.Sha256.ToUpperInvariant(), step.ToolId,
            step.OutputEntityId, step.SemanticFingerprint.ToUpperInvariant(), step.AlgorithmEvidence, record.WorkflowKind);
        return new Point(entry, record.RecordedAtUtc.ToUniversalTime(), conditions, record.Status, step.Status, metric);
    }

    private static string Render(Manifest manifest, Point[] points)
    {
        var html = new StringBuilder($$"""
            <!doctype html>
            <html lang="ko"><head><meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'">
            <title>기준물 편차 추이</title>
            <style>
            body{margin:0;background:#f4f7fa;color:#182d40;font:15px/1.55 'Malgun Gothic',sans-serif}
            main{max-width:1120px;margin:auto;padding:28px 4%}h1,h2,p{margin:0 0 10px}h1{font-size:28px}h2{font-size:18px}
            small,p,summary{color:#465e72}section{margin:18px 0;padding:20px;background:white;border:1px solid #cad8df;border-radius:8px}
            section,td,th{overflow-wrap:anywhere}table{border-collapse:collapse;width:100%;font-variant-numeric:tabular-nums}
            th,td{text-align:left;padding:8px;border-bottom:1px solid #deE6ec}th{background:#edf3f7}
            .value{text-align:right}strong{color:#a03915}svg{display:block;width:100%;max-width:820px;margin:4px auto 10px}
            summary{cursor:pointer}details{margin-top:10px}code{font-size:13px}tr,svg,h2{break-inside:avoid}
            @media print{main{padding:0}body{background:white}section{break-inside:avoid} }
            </style></head><body><main>
            <h1>기준물 편차 추이</h1>
            <p>{{E(manifest.StepId)}} · {{E(manifest.MetricName)}} · {{points.Length}}건</p>
            <p>가로축　기록 순서　·　세로축　구간별 편차　·　—　판정 미기록</p>
            """);

        var section = 0;
        for (var start = 0; start < points.Length;)
        {
            var end = start + 1;
            var c = points[start].Conditions;
            while (end < points.Length && points[end].Conditions == c) end++;

            html.AppendLine($"""
                <section><h2>구간 {++section} · {E(c.ReferenceId)} · Calibration {E(c.CalibrationId)}</h2>
                <p>센서 {E(c.SensorId)} · 프레임 {E(c.FrameId)} · {E(c.Unit)} · {end - start}건</p>
                """);
            AppendPlot(html, points.AsSpan(start, end - start));
            html.AppendLine("""
                <table><thead><tr><th>기록 시각 (UTC)</th><th>Run ID</th><th class="value">편차</th><th>단위</th>
                <th>측정 항목 판정</th><th>단계 판정</th><th>전체 판정</th></tr></thead><tbody>
                """);
            foreach (var point in points.AsSpan(start, end - start))
            {
                html.AppendLine($"""
                    <tr><td>{point.Utc.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture)}</td>
                    <td>{E(point.Entry.RunId)}</td><td class="value">{point.Metric.Value.ToString("R", CultureInfo.InvariantCulture)}</td>
                    <td>{E(c.Unit)}</td><td>{Verdict(point.Metric.Status)}</td><td>{Verdict(point.StepStatus)}</td><td>{Verdict(point.RunStatus)}</td></tr>
                    """);
            }

            html.AppendLine($"""
                </tbody></table><details><summary>검사 조건과 입력 파일 정보</summary>
                <p>{c.Workflow} · {E(c.ToolId)} · {E(c.OutputEntityId)}</p>
                <p>레시피 {E(c.RecipeType)} {E(c.RecipeVersion)} <code>{c.RecipeSha256}</code></p>
                <p>단계 설정 <code>{c.Fingerprint}</code></p>
                """);
            if (c.Algorithm is { } algorithm)
            {
                html.AppendLine($"<p>{E(algorithm.AlgorithmDefinitionVersion)} · {E(algorithm.SdkPackageId)} {E(algorithm.SdkPackageVersion)}</p>");
            }
            foreach (var point in points.AsSpan(start, end - start))
            {
                html.AppendLine($"<p>{E(point.Entry.RunId)} · {E(point.Entry.Path)}<br>입력 SHA-256 <code>{point.Entry.SourceSha256}</code></p>");
            }
            html.AppendLine("</details></section>");
            start = end;
        }

        return html.Append("</main></body></html>").ToString();
    }

    private static string E(string text) => WebUtility.HtmlEncode(text);

    private static string Verdict(ResultStatus? status) => status switch
    {
        ResultStatus.Pass => "OK",
        ResultStatus.Fail => "<strong>NG</strong>",
        _ => "—"
    };

    private static void AppendPlot(StringBuilder html, ReadOnlySpan<Point> segment)
    {
        if (segment.Length < 2) return;
        // Scale for display only, without subtracting opposite double extrema directly.
        double low = segment[0].Metric.Value, high = low;
        foreach (var point in segment)
        {
            low = Math.Min(low, point.Metric.Value);
            high = Math.Max(high, point.Metric.Value);
        }

        var scale = Math.Max(Math.Abs(low), Math.Abs(high));
        var coordinates = new string[segment.Length];
        for (var i = 0; i < segment.Length; i++)
        {
            var x = 16 + 768d * i / (segment.Length - 1);
            var y = high == low ? 54 : 96 - 84 * (segment[i].Metric.Value / scale - low / scale) / (high / scale - low / scale);
            coordinates[i] = FormattableString.Invariant($"{x:0.###},{y:0.###}");
        }

        html.AppendLine($"""
            <svg viewBox="0 0 800 108" role="img" aria-label="기록 순서별 편차">
            <path d="M16 12H784 M16 54H784 M16 96H784" stroke="#dce5ed" fill="none"/>
            <polyline points="{string.Join(" ", coordinates)}" stroke="#09676b" stroke-width="2.5" fill="none"/>
            """);
        foreach (var xy in coordinates)
        {
            var pair = xy.Split(',');
            html.AppendLine($"<circle cx=\"{pair[0]}\" cy=\"{pair[1]}\" r=\"4\" fill=\"#09676b\"/>");
        }
        html.AppendLine("</svg>");
    }
}
