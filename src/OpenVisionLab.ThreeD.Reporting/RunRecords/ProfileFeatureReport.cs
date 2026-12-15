using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Tools;
using OpenVisionLab.Vision3D.FeatureExtraction;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

/// <summary>Reviews a pinned directed profile using explicit search and fit windows, without changing a recipe.</summary>
public static class ProfileFeatureReport
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true
    };

    public sealed record Window(double Start, double End);
    public sealed record Plan(int SchemaVersion, string LinePlanSha256, string Mode, Window FirstSearch, string FirstDirection,
        int MinimumSupport, double MaximumFitRms, double MaximumExtension, double MinimumSlopeDifference, bool IncludeAngles,
        Window? SecondSearch = null, string? SecondDirection = null, Window? LeftFit = null, Window? RightFit = null,
        Window? LeftReference = null, Window? RightReference = null, Window? BottomFit = null);

    internal static (Plan Plan, string Hash, ProfileFeatureOptions Options) ReadSettings(string featurePath)
    {
        var bytes = File.ReadAllBytes(featurePath);
        using var stream = new MemoryStream(bytes, writable: false);
        var plan = JsonSerializer.Deserialize<Plan>(stream, Options);
        if (plan is not { SchemaVersion: 1 } || string.IsNullOrWhiteSpace(plan.LinePlanSha256))
            throw new InvalidDataException("The feature plan requires an exact profile identity.");
        var options = new ProfileFeatureOptions
        {
            Mode = plan.Mode switch
            {
                "Step" => ProfileFeatureMode.Step,
                "CrossingPair" => ProfileFeatureMode.CrossingPair,
                "VGroove" => ProfileFeatureMode.VGroove,
                "Trapezoid" => ProfileFeatureMode.Trapezoid,
                _ => throw new InvalidDataException("Unknown feature mode.")
            },
            FirstSearch = WindowOf(plan.FirstSearch),
            FirstDirection = Direction(plan.FirstDirection),
            SecondSearch = WindowOf(plan.SecondSearch),
            SecondDirection = plan.SecondDirection is null ? null : Direction(plan.SecondDirection),
            LeftFit = WindowOf(plan.LeftFit),
            RightFit = WindowOf(plan.RightFit),
            LeftReference = WindowOf(plan.LeftReference),
            RightReference = WindowOf(plan.RightReference),
            BottomFit = WindowOf(plan.BottomFit),
            MinimumSupport = plan.MinimumSupport,
            MaximumFitRms = plan.MaximumFitRms,
            MaximumExtension = plan.MaximumExtension,
            MinimumSlopeDifference = plan.MinimumSlopeDifference,
            IncludeAngles = plan.IncludeAngles
        };
        return (plan, Convert.ToHexString(SHA256.HashData(bytes)), options);
    }

    // Checking the line and options must not sample the height map or evaluate a feature.
    public static (Plan Plan, string Hash) OpenSettings(string featurePath, string linePath, string lineHash)
    {
        var (_, hash) = C3DLineProfileReport.ReadPlan(linePath, lineHash);
        var settings = ReadSettings(featurePath);
        if (!hash.Equals(settings.Plan.LinePlanSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Feature settings refer to a different line.");
        if (settings.Plan.Mode == "Step" && !ValidStep(settings.Plan, double.MaxValue))
            throw new InvalidDataException("Invalid step settings.");
        return (settings.Plan, settings.Hash);
    }

    public static bool ValidStep(Plan plan, double length)
    {
        bool Range(Window? range) => range is not null && range.Start >= 0 && range.Start < range.End && range.End <= length;
        return double.IsFinite(length) && plan.SchemaVersion == 1 && plan.Mode == "Step"
            && plan.FirstDirection is "Rising" or "Falling"
            && Range(plan.FirstSearch) && Range(plan.LeftFit) && Range(plan.RightFit)
            && plan.LeftFit!.End <= plan.FirstSearch.Start && plan.FirstSearch.End <= plan.RightFit!.Start
            && plan.MinimumSupport >= 2 && double.IsFinite(plan.MaximumFitRms) && plan.MaximumFitRms >= 0
            && double.IsFinite(plan.MaximumExtension) && plan.MaximumExtension >= 0
            && plan.SecondSearch is null && plan.SecondDirection is null && plan.LeftReference is null
            && plan.RightReference is null && plan.BottomFit is null;
    }

    public static string SaveStep(string output, string recipePath, string linePath, Plan plan, double length)
    {
        if (!output.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || Path.Exists(output))
            throw new IOException("A new step file is required.");
        if (!ValidStep(plan, length) || string.IsNullOrWhiteSpace(plan.LinePlanSha256))
            throw new InvalidDataException("Invalid step settings.");
        // Recheck the saved line, recipe and source; no calculation or overwrite during authoring.
        ProfileReview.Open(recipePath, linePath, plan.LinePlanSha256);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(plan, Options);
        InspectionRunRecordReports.WriteAtomically(output, writer => writer.BaseStream.Write(bytes), overwrite: false);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    internal static ProfileFeatureResult Evaluate(HeightMapLineProfileResult profile, ProfileFeatureOptions options)
    {
        var result = new ProfileFeatureTool().Execute(profile, options);
        if (result.Status == ProfileFeatureStatus.InvalidInput)
            throw new InvalidDataException("Incompatible search windows, fit settings or directions.");
        return result;
    }

    public static void Write(string featurePath, string linePath, string recipePath, string output)
    {
        if (Path.GetExtension(output).ToLowerInvariant() is not (".json" or ".html") || Path.Exists(output))
            throw new IOException("A new HTML or JSON report is required.");

        var (plan, featureHash, options) = ReadSettings(featurePath);
        var (line, lineHash, profile, _) = C3DLineProfileReport.ReadProfile(linePath, recipePath, plan.LinePlanSha256);
        var result = Evaluate(profile, options);

        if (output.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
        {
            InspectionRunRecordReports.WriteAtomically(output, writer => WriteHtml(writer, profile, result, options.Mode), overwrite: false);
            return;
        }
        var report = new
        {
            schemaVersion = 1,
            diagnosticOnly = true,
            semantics = ProfileFeatureTool.Semantics,
            sdk = VisionSdkHeightMapInspection.PackageVersion,
            featurePlanSha256 = featureHash,
            linePlanSha256 = lineHash,
            line.RecipeSha256, line.SourceSha256, line.SourceEntityId, line.FrameId,
            line.PlanarUnit, line.HeightUnit,
            line.StartX, line.StartY, line.EndX, line.EndY, line.Level, line.Band,
            line.SampleCount, line.AllowPartialCoverage,
            profileStatus = profile.Status.ToString(),
            profile.ValidSampleCount, profile.ValidSegmentCount, profile.CoveredLength, profile.TotalLength,
            unsupportedIntervals = Enumerable.Range(0, profile.SupportedSegments.Count)
                .Where(i => !profile.SupportedSegments[i])
                .Select(i => new { start = profile.Samples[i].Distance, end = profile.Samples[i + 1].Distance }),
            settings = plan,
            status = result.Status.ToString(),
            result.FirstCandidateCount, result.FirstMatchingCount, result.SecondCandidateCount, result.SecondMatchingCount,
            result.InterveningCandidateCount,
            crossings = profile.Crossings.Select(c => new
            {
                direction = c.Direction.ToString(), c.Distance, c.PlateauEndDistance, c.X, c.Y
            }),
            firstDistance = Number(result.FirstDistance),
            secondDistance = Number(result.SecondDistance),
            width = Number(result.Width),
            stepHeight = Number(result.StepHeight),
            depth = Number(result.Depth),
            bottomDistance = Number(result.BottomDistance),
            bottomHeight = Number(result.BottomHeight),
            leftBottomDistance = Number(result.LeftBottomDistance),
            rightBottomDistance = Number(result.RightBottomDistance),
            bottomWidth = Number(result.BottomWidth),
            angleStatus = result.AngleStatus.ToString(),
            leftAngleDegrees = Number(result.LeftAngleDegrees),
            rightAngleDegrees = Number(result.RightAngleDegrees),
            openingDegrees = Number(result.OpeningDegrees),
            result.LeftFit, result.RightFit, result.ReferenceFit, result.BottomFit
        };
        InspectionRunRecordReports.WriteAtomically(output, writer => writer.Write(JsonSerializer.Serialize(report, Options)), overwrite: false);
    }

    private static void WriteHtml(TextWriter writer, HeightMapLineProfileResult profile, ProfileFeatureResult result, ProfileFeatureMode mode)
    {
        var state = result.Status switch
        {
            ProfileFeatureStatus.Measured => "측정 완료",
            ProfileFeatureStatus.MissingCrossing => "교차점 없음",
            ProfileFeatureStatus.AmbiguousCrossing => "교차점 중복",
            ProfileFeatureStatus.Plateau => "기준 높이와 겹치는 구간",
            ProfileFeatureStatus.UnsupportedSegment => "Profile 데이터 끊김",
            ProfileFeatureStatus.InsufficientSupport => "샘플 부족",
            ProfileFeatureStatus.FitErrorExceeded => "피팅 오차 초과",
            ProfileFeatureStatus.ExtensionExceeded => "연장 범위 초과",
            ProfileFeatureStatus.Parallel => "평행선",
            _ => "측정 불가"
        };
        var xy = System.Net.WebUtility.HtmlEncode(profile.PlanarUnit);
        var z = System.Net.WebUtility.HtmlEncode(profile.HeightUnit);
        string Format(double value) => value.ToString("G7", System.Globalization.CultureInfo.InvariantCulture);
        writer.WriteLine("""
            <!doctype html><html lang="ko"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none';style-src 'unsafe-inline';base-uri 'none'">
            <title>A–B Profile</title><style>
            body{max-width:65rem;margin:1.5rem auto;padding:0 1rem;background:#12181e;color:#e5ebef;font:1rem/1.5 system-ui,sans-serif;overflow-wrap:anywhere;font-variant-numeric:tabular-nums}
            h1{font-size:1.4rem}section{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(100%,14rem),1fr));gap:.8rem}
            div,svg{background:#1d2832;border-radius:6px}div{padding:1rem}b{display:block;font-size:1.25rem;color:#82dabe}
            p,small{color:#b8c7d3}svg{display:block;width:100%;height:auto;margin:1rem 0}strong{color:#ffbd87}
            </style><body>
            """);
        writer.WriteLine($"<h1>A–B Profile · {mode}</h1><strong>{state}</strong>");
        writer.WriteLine($"<p>거리 {Format(profile.TotalLength)} {xy} · 기준 높이 {Format(profile.Level)} {z} · 사용 샘플 {profile.ValidSampleCount} / {profile.Samples.Count}</p>");
        // Draw only supported segments. The plot scales are independent and never used for measurement.
        var measured = profile.Samples.Where(p => p.Status == HeightMapProfileSampleStatus.Measured).ToArray();
        if (measured.Length > 0 && profile.TotalLength > 0)
        {
            var low = Math.Min(profile.Level, measured.Min(p => p.Height));
            var high = Math.Max(profile.Level, measured.Max(p => p.Height));
            var span = high - low;
            if (double.IsFinite(span))
            {
                string X(double distance) => Format(30 + 900 * (distance / profile.TotalLength));
                string Y(double height) => span == 0 ? "150" : Format(265 - 230 * ((height - low) / span));
                writer.WriteLine($"<svg viewBox='0 0 960 300' role='img' aria-label='A–B Profile 및 기준 높이'><path stroke='#95b0c7' stroke-dasharray='8 6' d='M30 {Y(profile.Level)}H930'/>");
                writer.Write("<path fill='none' stroke='#71e3cf' stroke-width='3' d='");
                for (var i = 1; i < profile.Samples.Count; i++)
                {
                    if (!profile.SupportedSegments[i - 1]) continue;
                    var a = profile.Samples[i - 1];
                    var b = profile.Samples[i];
                    if (i == 1 || !profile.SupportedSegments[i - 2]) writer.Write($"M{X(a.Distance)} {Y(a.Height)}");
                    writer.Write($"L{X(b.Distance)} {Y(b.Height)}");
                }
                writer.WriteLine("'/>");
                foreach (var crossing in profile.Crossings)
                    writer.WriteLine($"<circle cx='{X(crossing.Distance)}' cy='{Y(profile.Level)}' r='5' fill='#ffbd87'/>");
                writer.WriteLine("<g font-size='22' fill='#e5ebef'><text x='12' y='291'>A</text><text x='932' y='291'>B</text></g></svg>");
            }
        }
        writer.WriteLine($"<p>첫 구간 후보 {result.FirstCandidateCount}개"
            + (mode == ProfileFeatureMode.Step ? "" : $" · 둘째 구간 후보 {result.SecondCandidateCount}개") + "</p>");
        if (result.Success)
        {
            writer.WriteLine("<section>");
            Metric("첫 교차점 · A 기준", result.FirstDistance, xy);
            Metric("둘째 교차점 · A 기준", result.SecondDistance, xy);
            Metric("폭", result.Width, xy);
            Metric("단차", result.StepHeight, z);
            Metric("깊이", result.Depth, z);
            Metric("바닥 폭", result.BottomWidth, xy);
            Metric("왼쪽 각도", result.LeftAngleDegrees, "°");
            Metric("오른쪽 각도", result.RightAngleDegrees, "°");
            Metric("열림각", result.OpeningDegrees, "°");
            writer.WriteLine("</section>");
            if (result.AngleStatus == ProfileAngleStatus.IncompatibleUnits)
                writer.WriteLine("<p>거리와 높이 단위 불일치 · 각도 미산출</p>");
        }
        writer.WriteLine("</body></html>");

        void Metric(string name, double value, string unit)
        {
            if (double.IsFinite(value)) writer.WriteLine($"<div>{name}<b>{Format(value)} {unit}</b></div>");
        }
    }

    private static double? Number(double value) => double.IsFinite(value) ? value : null;

    private static ProfileWindow? WindowOf(Window? window) => window is null ? null : new ProfileWindow(window.Start, window.End);

    private static HeightMapCrossingDirection Direction(string direction) => direction switch
    {
        "Rising" => HeightMapCrossingDirection.Rising,
        "Falling" => HeightMapCrossingDirection.Falling,
        _ => throw new InvalidDataException("Unknown crossing direction.")
    };
}
