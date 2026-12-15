using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Tools;
using OpenVisionLab.Vision3D.FeatureExtraction;
using static OpenVisionLab.ThreeD.Tools.TrackingPreview;

internal static class C3DHeightImageAlignmentRunnerExecution
{
    public static int Run(string specificationPath, string reportPath, string? htmlReportPath = null,
        string? trackingPath = null, string? checkPath = null, string? expectedDigest = null)
    {
        string fullSpecificationPath;
        string fullReportPath;
        try
        {
            fullSpecificationPath = Path.GetFullPath(specificationPath);
            fullReportPath = Path.GetFullPath(reportPath);
            if (fullReportPath.TrimEnd(' ', '.').Equals(fullSpecificationPath, StringComparison.OrdinalIgnoreCase)
                || Path.GetExtension(fullReportPath.TrimEnd(' ', '.')).Equals(".c3d", StringComparison.OrdinalIgnoreCase))
                throw new IOException("The alignment report cannot replace the specification or a C3D file.");
            if (trackingPath is not null || checkPath is not null)
            {
                RequireNewReport(fullReportPath, ".txt");
                if (trackingPath is not null)
                {
                    trackingPath = Path.GetFullPath(trackingPath);
                    RequireNewReport(trackingPath, ".json");
                }
                if ((checkPath is null) != (expectedDigest is null)
                    || checkPath is not null && (htmlReportPath is not null || trackingPath is not null))
                    throw new ArgumentException("Invalid tracking record options.");
            }
            if (htmlReportPath is not null)
            {
                htmlReportPath = Path.GetFullPath(htmlReportPath);
                RequireNewReport(fullReportPath, ".txt");
                RequireNewReport(htmlReportPath, ".html");
            }
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or NotSupportedException)
        {
            Console.Error.WriteLine(exception.Message);
            return 5;
        }

        var review = new AlignmentReview { NewReportOnly = trackingPath is not null || checkPath is not null };
        var writingReports = false;
        try
        {
            var specification = ReadSpecification(fullSpecificationPath);
            foreach (var source in new[] { specification.Reference, specification.Moving })
            {
                if (!string.IsNullOrWhiteSpace(source?.Path)
                    && Path.GetFullPath(source.Path).Equals(fullReportPath, StringComparison.OrdinalIgnoreCase))
                {
                    Console.Error.WriteLine("The alignment report cannot replace a source.");
                    return 5;
                }
            }

            if (checkPath is not null)
            {
                var status = AlignmentTrackingRecord.Check(specification, checkPath, expectedDigest!);
                writingReports = true;
                WriteLinesAtomically(fullReportPath, [status], overwrite: false);
                Console.WriteLine(status);
                return 0;
            }
            var input = Prepare(specification, review);
            var translationLimits = review.Limits;
            var trackedRoi = review.Roi;
            Evaluate(input, review, preview: false);
            var verificationLines = review.VerificationLines;
            var output = review.Primary!;
            var roiLines = trackedRoi is null ? [] : RoiLines(trackedRoi, input, review);
            if (trackingPath is not null)
            {
                review.Record = AlignmentTrackingRecord.Create(specification, output, review.Secondary!,
                    review.Agreement!, review.FirstCoverage!.Value, review.SecondCoverage!.Value,
                    review.Mapping!, trackedRoi!.Id, review.Height);
                review.RecordPath = trackingPath;
            }
            writingReports = true;
            WriteReports(fullReportPath, htmlReportPath, review, true, [
                "OpenVisionLab 3D Height Image Alignment Runner report",
                $"Specification|path={fullSpecificationPath}",
                $"Alignment|status={ResultStatus.Pass}|step={output.StepId}|mode={output.Mode}|output={output.OutputEntityId}|sha256={output.ContentSha256}",
                $"Reference|entity={output.ReferenceEntityId}|sha256={output.ReferenceContentSha256}|unit={output.Unit}|frame={output.FrameId}|selection={output.SelectionId}",
                $"Moving|entity={output.MovingEntityId}|sha256={output.MovingContentSha256}",
                $"Pose|translation={output.Pose.TranslationX:R},{output.Pose.TranslationY:R}|rotation={output.Pose.RotationDegrees:R}|scale={output.Pose.Scale:R}|center={output.Pose.CenterX:R},{output.Pose.CenterY:R}|bounds={output.Pose.BoundingX:R},{output.Pose.BoundingY:R},{output.Pose.BoundingWidth:R},{output.Pose.BoundingHeight:R}",
                $"Diagnostics|candidates={output.Diagnostics.CandidateCount}|best={output.Diagnostics.BestScorePercent:R}|second={output.Diagnostics.SecondScorePercent:R}|margin={output.Diagnostics.ScoreMarginPercent:R}|searchMin={output.Diagnostics.SearchScoreMinimum:R}|acceptMinPercent={output.Diagnostics.AcceptanceScoreMinimumPercent:R}|marginMinPercent={output.Diagnostics.MinimumCandidateMarginPercent:R}|angle={output.Diagnostics.AngleMinimumDegrees:R}..{output.Diagnostics.AngleMaximumDegrees:R}/{output.Diagnostics.AngleStepDegrees:R}",
                $"Provenance|{output.Provenance}",
                .. (translationLimits is { } accepted ? new[] { accepted.FormatReportLine() } : Array.Empty<string>()),
                .. verificationLines,
                .. review.AgreementLines(),
                .. (review.RequireIdenticalTranslation ? new[] { "IdenticalTranslation|status=Pass|unit=px" } : Array.Empty<string>()),
                .. roiLines,
                .. (review.Record is null ? Array.Empty<string>() : new[] { $"TrackingRecord|sha256={AlignmentTrackingRecord.Digest(review.Record)}" })
            ]);
            Console.WriteLine($"3D Height Image Alignment Runner: Pass ({output.ContentSha256})");
            return 0;
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or InvalidDataException
                or ArgumentException
                or OverflowException
                or JsonException)
        {
            if (!writingReports)
            {
                try
                {
                    WriteReports(fullReportPath, htmlReportPath, review, false, [
                        "OpenVisionLab 3D Height Image Alignment Runner report",
                        $"Error|{exception.Message}",
                        .. (checkPath is null ? Array.Empty<string>() : new[] { "TrackingReview|status=Rejected|inspectionExecuted=False" }),
                        .. review.AgreementLines()
                    ]);
                }
                catch (Exception reportException) when (reportException is IOException or UnauthorizedAccessException or ArgumentException or OverflowException)
                {
                    Console.Error.WriteLine($"Height-image alignment report could not be written: {reportException.Message}");
                }
            }
            Console.Error.WriteLine(exception.Message);
            return 5;
        }
    }

    private static string[] RoiLines(TrackedRoiSpecification roi, C3DHeightImageAlignmentInput input, AlignmentReview review)
    {
        var result = review.Mapping!;
        var points = roi.ReferencePoints();
        var lines = new string[points.Length + (roi.MeasureHeight ? 1 : 0)];
        for (var i = 0; i < points.Length; i++)
        {
            var moving = result.TransformedPoints[i];
            var inverse = result.InverseMappedPoints[i];
            var part = roi.Circle is { } circle ? FormattableString.Invariant($"center=0|radius={circle.Radius:R}")
                : roi.Polygon is not null ? $"vertex={i}" : $"corner={i}";
            lines[i] = FormattableString.Invariant(
                $"TrackedRoi|id={roi.Id}|{part}|reference={points[i].X:R},{points[i].Y:R}|moving={moving.X:R},{moving.Y:R}|inverse={inverse.X:R},{inverse.Y:R}|unit=px");
        }
        if (roi.MeasureHeight)
        {
            review.Measurement = roi;
            lines[^1] = MeasureTrackedHeight(roi, input.Moving, result.TransformedPoints, review);
        }
        return lines;
    }

    private static string MeasureTrackedHeight(TrackedRoiSpecification roi, C3DHeightFieldSnapshot moving, IReadOnlyList<GridPoint> corners, AlignmentReview review)
    {
        if (review.Height is null)
        {
            if (roi.Corners is null || review.Agreement is not null)
                throw new InvalidDataException("Missing accepted first-mask measurement.");
            var mask = new GridQuadrilateralMaskTool().Execute(moving.Height, moving.Width, corners);
            if (!mask.Success || mask.Mask is null)
                throw new InvalidDataException($"trackedRoi '{roi.Id}' height mask failed: {mask.Status}.");
            review.Height = ReadStatistics(roi, moving, mask.Mask);
        }
        var statistics = review.Height;
        if (statistics.FiniteCellCount < roi.MinimumFiniteSamples)
            throw new InvalidDataException(FormattableString.Invariant(
                $"trackedRoi '{roi.Id}' height has {statistics.FiniteCellCount} finite samples, minimumFiniteSamples={roi.MinimumFiniteSamples}."));
        if (!double.IsFinite(statistics.Minimum) || !double.IsFinite(statistics.Maximum) || !double.IsFinite(statistics.Mean))
            throw new InvalidDataException($"trackedRoi '{roi.Id}' height statistics are not finite.");

        return FormattableString.Invariant(
            $"TrackedRoiHeight|id={roi.Id}|unit={moving.Unit}|total={statistics.TotalCellCount}|finite={statistics.FiniteCellCount}|missing={statistics.MissingCellCount}|minimum={statistics.Minimum:R}|maximum={statistics.Maximum:R}|mean={statistics.Mean:R}|minimumFiniteSamples={roi.MinimumFiniteSamples}");
    }

    private sealed class AlignmentReview : Session
    {
        public string? RecordPath { get; set; }
        public string? Record { get; set; }
        public TrackedRoiSpecification? Measurement { get; set; }

        public IEnumerable<string> AgreementLines()
        {
            if (Policy is not { } p) yield break;
            var status = AgreementAccepted ? "Pass" : Agreement is null ? "NotEvaluated" : "Rejected";
            yield return FormattableString.Invariant(
                $"PoseAgreement|status={status}|sdk={Agreement?.Status}|maxResidualPixels={p.MaxResidualPixels:R}|maxAngleDifferenceDegrees={p.MaxAngleDifferenceDegrees:R}|minBaselinePixels={p.MinBaselinePixels:R}|minRegionIntersectionOverUnion={p.MinRegionIntersectionOverUnion:R}|minFiniteFraction={p.MinFiniteFraction:R}");
            if (p.ExpectedTargetCell is { } target)
                yield return FormattableString.Invariant($"ExpectedTargetCell|column={target.Column}|row={target.Row}");
            if (Agreement is { Success: true } a)
                yield return FormattableString.Invariant(
                    $"PoseAgreementMetrics|referenceBaselinePixels={a.ReferenceBaselinePixels:R}|detectedBaselinePixels={a.DetectedBaselinePixels:R}|firstResidualPixels={a.FirstResidualPixels:R}|secondResidualPixels={a.SecondResidualPixels:R}|angleDifferenceDegrees={a.AngleDifferenceDegrees:R}|regionIntersectionOverUnion={a.RegionIntersectionOverUnion:R}|firstFiniteFraction={FirstCoverage:R}|secondFiniteFraction={SecondCoverage:R}");
        }

        public string Render(bool accepted)
        {
            var html = new StringBuilder("""
                <!doctype html><html lang="ko"><head><meta charset="utf-8">
                <meta name="viewport" content="width=device-width, initial-scale=1">
                <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'">
                <title>마크 정렬</title>
                <style>
                body{margin:0 auto;max-width:1050px;padding:24px;background:#14191f;color:#edf2f7;font:16px/1.55 "Malgun Gothic",sans-serif;overflow-wrap:anywhere;font-variant-numeric:tabular-nums}
                h1{font-size:1.45rem}h2{margin:0 0 10px;font-size:1.1rem}p{margin:6px 0}
                .ok{color:#78e2c3}.reject{color:#ffb489}main,footer{display:grid;gap:16px;grid-template-columns:repeat(auto-fit,minmax(min(100%,390px),1fr));margin-top:20px}
                section{padding:18px;background:#202831;border:1px solid #394754;border-radius:8px}strong{font-size:1.15rem}
                </style></head><body><h1>마크 정렬</h1>
                """);
            html.Append(accepted || Measurement is not null ? "<strong class=ok>정렬 조건 충족</strong>" : $"<strong class=reject>정렬 거부 · {Failure}</strong>");
            html.Append("<p>X 열 · Y 행 · 티칭 ROI 유지</p>");
            if (Policy is { } policy)
            {
                html.Append("<p>두 마크의 정렬 오차 · ROI 겹침 · Coverage</p>");
                if (Agreement is { Success: true } a)
                {
                    html.Append(CultureInfo.InvariantCulture, $"<p>마크 간 거리 · 티칭 {a.ReferenceBaselinePixels:0.##} px · 검출 {a.DetectedBaselinePixels:0.##} px · 하한 {policy.MinBaselinePixels:R} px</p>");
                    html.Append(CultureInfo.InvariantCulture, $"<p>정렬 오차 · 기준 {a.FirstResidualPixels:0.##} px · 확인 {a.SecondResidualPixels:0.##} px · 상한 {policy.MaxResidualPixels:R} px</p>");
                    html.Append(CultureInfo.InvariantCulture, $"<p>회전 차이 {a.AngleDifferenceDegrees:0.##}° · 상한 {policy.MaxAngleDifferenceDegrees:R}°</p>");
                    html.Append(CultureInfo.InvariantCulture, $"<p>ROI 겹침 {a.RegionIntersectionOverUnion:0.##%} · 하한 {policy.MinRegionIntersectionOverUnion:0.##%}</p>");
                    if (FirstCoverage.HasValue && SecondCoverage.HasValue)
                        html.Append(CultureInfo.InvariantCulture, $"<p>Coverage · 기준 {FirstCoverage:0.##%} · 확인 {SecondCoverage:0.##%} · 하한 {policy.MinFiniteFraction:0.##%}</p>");
                }
            }
            else if (Mark is not null)
                html.Append(RequireIdenticalTranslation
                    ? "<p>두 마크의 X·Y 이동량 일치 필요 · 회전 0° · 배율 1</p>"
                    : "<p>마크별 이동 범위만 확인 · 두 마크의 이동량은 서로 비교하지 않음</p>");
            if (Reference is not null && Moving is not null)
            {
                html.Append("<main>");
                AppendMark("기준 마크", Primary, Limits, PrimaryAccepted ? "조건 충족" : "거부");
                if (Mark is not null)
                    AppendMark("확인 마크", Secondary, Mark.Limits, !PrimaryAccepted ? "미실행" : SecondaryAccepted ? "조건 충족" : "거부");
                if (Measurement is { } request)
                {
                    html.Append($"<section><h2>ROI 높이 · {WebUtility.HtmlEncode(request.Id)}</h2>");
                    if (accepted && Height is { } stats)
                    {
                        html.Append(CultureInfo.InvariantCulture, $"<strong>평균 {stats.Mean:0.##} {WebUtility.HtmlEncode(Moving.Unit)}</strong>");
                        html.Append(CultureInfo.InvariantCulture, $"<p>최소 {stats.Minimum:0.##} · 최대 {stats.Maximum:0.##}</p>");
                        html.Append($"<p>사용 {stats.FiniteCellCount} / {stats.TotalCellCount} 셀 · 값 없음 {stats.MissingCellCount}</p>");
                    }
                    else if (Height is { } insufficient && insufficient.FiniteCellCount < request.MinimumFiniteSamples)
                        html.Append($"<strong class=reject>높이값이 있는 셀 부족 · {insufficient.FiniteCellCount} 셀 / 최소 {request.MinimumFiniteSamples} 셀</strong>");
                    else
                        html.Append("<strong class=reject>측정 실패</strong>");
                    html.Append("</section>");
                }
                html.Append("</main><footer>");
                AppendSource("기준 파일", Reference);
                AppendSource("비교 파일", Moving);
                html.Append("</footer>");
            }
            return html.Append("</body></html>").ToString();

            void AppendSource(string label, C3DHeightFieldSnapshot source)
            {
                html.Append($"<section><h2>{label} · {WebUtility.HtmlEncode(Path.GetFileName(source.SourcePath))}</h2>");
                html.Append($"<p>{source.Width} × {source.Height} px</p></section>");
            }

            void AppendMark(string label, C3DHeightImageAlignmentArtifact? artifact, TranslationLimits? limits, string status)
            {
                html.Append($"<section><h2>{label} · {status}</h2>");
                if (artifact is not null)
                {
                    var pose = artifact.Pose;
                    var d = artifact.Diagnostics;
                    var template = artifact.TemplateSelection;
                    html.Append(CultureInfo.InvariantCulture, $"<strong>이동 X {pose.TranslationX:R} px · Y {pose.TranslationY:R} px · 회전 {pose.RotationDegrees:R}°</strong>");
                    html.Append($"<p>티칭 영역 · X {template.Column} Y {template.Row} · {template.ColumnCount} × {template.RowCount} px</p>");
                    html.Append(CultureInfo.InvariantCulture, $"<p>검출 영역 · X {pose.BoundingX:R} Y {pose.BoundingY:R} · {pose.BoundingWidth:R} × {pose.BoundingHeight:R} px</p>");
                    html.Append(CultureInfo.InvariantCulture, $"<p>후보 {d.CandidateCount}개 · 최고 점수 {d.BestScorePercent:0.##}% · 하한 {d.AcceptanceScoreMinimumPercent:0.##}%</p>");
                    if (d.CandidateCount > 1)
                        html.Append(CultureInfo.InvariantCulture, $"<p>후보 간 점수 차 {d.ScoreMarginPercent:0.##}%p · 하한 {d.MinimumCandidateMarginPercent:0.##}%p</p>");
                }
                if (limits is { } l)
                    html.Append(CultureInfo.InvariantCulture, $"<p>이동 허용 범위 · X {l.MinX:R} ~ {l.MaxX:R} px · Y {l.MinY:R} ~ {l.MaxY:R} px</p>");
                html.Append("</section>");
            }
        }
    }

    private static void RequireNewReport(string path, string extension)
    {
        if (!Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase) || Path.Exists(path))
            throw new IOException($"Alignment review requires a new {extension} file.");
    }

    private static void WriteReports(string textPath, string? htmlPath, AlignmentReview review, bool accepted, string[] lines)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(textPath)!);
        if (htmlPath is null && !review.NewReportOnly)
        {
            WriteLinesAtomically(textPath, lines);
            return;
        }

        RequireNewReport(textPath, ".txt");
        if (htmlPath is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(htmlPath)!);
            RequireNewReport(htmlPath, ".html");
        }

        // Publish the text receipt last. Never replace a file created by another run.
        var created = new List<string>();
        try
        {
            if (accepted && review.RecordPath is { } recordPath)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(recordPath)!);
                WriteLinesAtomically(recordPath, [review.Record!], overwrite: false);
                created.Add(recordPath);
            }
            if (htmlPath is not null)
            {
                WriteLinesAtomically(htmlPath, [review.Render(accepted)], overwrite: false);
                created.Add(htmlPath);
            }
            WriteLinesAtomically(textPath, lines, overwrite: false);
        }
        catch
        {
            foreach (var path in created) File.Delete(path);
            throw;
        }
    }

    private static void WriteLinesAtomically(string path, IEnumerable<string> lines, bool overwrite = true)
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
                foreach (var line in lines)
                {
                    writer.WriteLine(line);
                }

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
