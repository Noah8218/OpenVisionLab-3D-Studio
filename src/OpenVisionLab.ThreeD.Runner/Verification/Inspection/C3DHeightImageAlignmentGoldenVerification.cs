using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Tools;

internal static class C3DHeightImageAlignmentGoldenVerification
{
    public static int Run(string reportPath)
    {
        var cases = new[]
        {
            Check("border-translated-rotated", VerifyBorderTranslatedRotated),
            Check("feature-translated", VerifyFeatureTranslated),
            Check("deterministic-content-identity", VerifyDeterminism),
            Check("runner-replay-parity", () => VerifyRunnerParity(reportPath)),
            Check("runner-pose-agreement", () => VerifyPoseAgreement(reportPath)),
            Check("runner-report-atomicity", () => VerifyRunnerReportAtomicity(reportPath)),
            Check("negative-no-result", VerifyNoResult),
            Check("negative-threshold-rejection", VerifyThresholdRejection),
            Check("negative-ambiguous-candidates", VerifyAmbiguousCandidates),
            Check("negative-invalid-roi", VerifyInvalidRoi),
            Check("negative-unit-frame", VerifyUnitAndFrame)
        };
        var passed = cases.Count(item => item.Passed);
        var status = passed == cases.Length ? "Pass" : "Fail";
        var lines = new List<string>
        {
            $"C3DHeightImageAlignmentGoldenVerification|{status}|cases={cases.Length}|passed={passed}|failed={cases.Length - passed}",
            "Definition|mapping=pixelX=column,pixelY=row,no-flip,one-source-cell-per-pixel|output=software-pixel-grid-pose|physical-calibration=not-claimed|modes=BorderTemplate,FeatureHomography"
        };
        lines.AddRange(cases.Select(item => $"Case|{item.Name}|{(item.Passed ? "Pass" : "Fail")}|{Clean(item.Evidence)}"));
        Directory.CreateDirectory(GetReportDirectory(reportPath)!);
        File.WriteAllLines(reportPath, lines);
        Console.WriteLine($"C3D Height Image Alignment golden verification: {status} ({passed}/{cases.Length})");
        return passed == cases.Length ? 0 : 5;
    }

    private static (bool Passed, string Evidence) VerifyBorderTranslatedRotated()
    {
        var fixture = CreateFixture();
        var beforeReference = fixture.Reference.Values.ToArray();
        var beforeMoving = fixture.Moving.Values.ToArray();
        var evaluation = Evaluate(fixture, C3DHeightImageAlignmentMode.BorderTemplate);
        var output = evaluation.Output;
        var pose = output?.Pose;
        var passed = evaluation.Result.Status == ResultStatus.Pass
            && output is not null
            && pose is not null
            && Math.Abs(pose.TranslationX - fixture.TranslationX) <= 2.0
            && Math.Abs(pose.TranslationY - fixture.TranslationY) <= 2.0
            && Math.Abs(pose.RotationDegrees - fixture.RotationDegrees) <= 2.0
            && output.ContentSha256.Length == 64
            && fixture.Reference.Values.Span.SequenceEqual(beforeReference)
            && fixture.Moving.Values.Span.SequenceEqual(beforeMoving);
        return (passed, $"{Evidence(evaluation)},pose=({pose?.TranslationX:0.###},{pose?.TranslationY:0.###},{pose?.RotationDegrees:0.###}),expected=({fixture.TranslationX},{fixture.TranslationY},{fixture.RotationDegrees})");
    }

    private static (bool Passed, string Evidence) VerifyFeatureTranslated()
    {
        var fixture = CreateFeatureFixture();
        var evaluation = Evaluate(
            fixture,
            C3DHeightImageAlignmentMode.FeatureHomography,
            searchScoreMinimum: 0.75,
            acceptanceScoreMinimumPercent: 35d,
            angleMinimumDegrees: -180,
            angleMaximumDegrees: 180);
        var output = evaluation.Output;
        var pose = output?.Pose;
        var passed = evaluation.Result.Status == ResultStatus.Pass
            && output is not null
            && pose is not null
            && Math.Abs(pose.TranslationX - fixture.TranslationX) <= 2.0
            && Math.Abs(pose.TranslationY - fixture.TranslationY) <= 2.0
            && Math.Abs(pose.RotationDegrees - fixture.RotationDegrees) <= 2.0;
        return (passed, $"{Evidence(evaluation)},pose=({pose?.TranslationX:0.###},{pose?.TranslationY:0.###},{pose?.RotationDegrees:0.###}),expected=({fixture.TranslationX},{fixture.TranslationY},{fixture.RotationDegrees})");
    }

    private static (bool Passed, string Evidence) VerifyDeterminism()
    {
        var fixture = CreateFixture();
        var first = Evaluate(fixture, C3DHeightImageAlignmentMode.BorderTemplate);
        var second = Evaluate(fixture, C3DHeightImageAlignmentMode.BorderTemplate);
        var passed = first.Result.Status == ResultStatus.Pass
            && second.Result.Status == ResultStatus.Pass
            && first.Output?.ContentSha256 == second.Output?.ContentSha256
            && first.Output?.Pose == second.Output?.Pose
            && first.Output?.Diagnostics == second.Output?.Diagnostics;
        return (passed, $"first={first.Output?.ContentSha256},second={second.Output?.ContentSha256}");
    }

    private static (bool Passed, string Evidence) VerifyRunnerParity(string verificationReportPath)
    {
        var fixture = CreateFixture();
        var direct = Evaluate(fixture, C3DHeightImageAlignmentMode.BorderTemplate);
        var directory = Path.Combine(
            Path.GetTempPath(),
            "OpenVisionLab.ThreeD",
            "HeightImageAlignment",
            $"runner-fixture-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var referencePath = Path.Combine(directory, "reference.c3d");
            var movingPath = Path.Combine(directory, "moving.c3d");
            fixture.Reference.SaveC3D(referencePath);
            fixture.Moving.SaveC3D(movingPath);
            var specification = CreateRunnerSpecification(fixture, referencePath, movingPath);
            var specificationPath = Path.Combine(directory, "alignment.json");
            var reportPath = Path.Combine(directory, "runner.txt");
            File.WriteAllText(
                specificationPath,
                JsonSerializer.Serialize(specification, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Converters = { new JsonStringEnumConverter() }
                }));
            var runnerExit = C3DHeightImageAlignmentRunnerExecution.Run(specificationPath, reportPath);
            var report = File.ReadAllText(reportPath);
            var passed = direct.Output is not null
                && direct.Result.Status == ResultStatus.Pass
                && runnerExit == 0
                && report.Contains($"sha256={direct.Output.ContentSha256}", StringComparison.Ordinal)
                && report.Contains($"translation={direct.Output.Pose.TranslationX:R},{direct.Output.Pose.TranslationY:R}", StringComparison.Ordinal);
            var bounded = VerifyRunnerTranslationLimits(verificationReportPath);
            var mark = VerifyRunnerIndependentMark(verificationReportPath);
            var roi = VerifyRunnerTrackedRoi(verificationReportPath);
            return (passed && bounded.Passed && mark.Passed && roi.Passed,
                $"direct={direct.Output?.ContentSha256},runnerExit={runnerExit},hashMatched={report.Contains(direct.Output?.ContentSha256 ?? "(none)", StringComparison.Ordinal)}; {bounded.Evidence}; {mark.Evidence}; {roi.Evidence}");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }

    private static (bool Passed, string Evidence) VerifyRunnerIndependentMark(string reportPath)
    {
        const int width = 232, height = 160, dx = 12, dy = 8, pitch = 40;
        var primary = new ToolRecipeGridRectangle(24, 24, 32, 32);
        var secondary = new ToolRecipeGridRectangle(86, 94, 32, 32);
        var reference = CreatePattern(width, height, primary);
        AddVerificationPattern(reference, width, secondary);

        var onlyPrimary = TransformPattern(reference, width, height, primary, dx, dy, 0);
        var agreed = (double[])onlyPrimary.Clone();
        CopyPattern(reference, agreed, width, height, secondary, secondary.Column + dx, secondary.Row + dy);
        var displaced = (double[])onlyPrimary.Clone();
        CopyPattern(reference, displaced, width, height, secondary, secondary.Column + dx + pitch, secondary.Row + dy);
        var ambiguous = (double[])agreed.Clone();
        CopyPattern(reference, ambiguous, width, height, secondary, secondary.Column + dx + pitch, secondary.Row + dy);
        var repeatedReference = CreatePattern(width, height, primary);
        CopyPattern(repeatedReference, repeatedReference, width, height, primary, secondary.Column, secondary.Row);

        var directory = Path.Combine(GetReportDirectory(reportPath)!, "verification-mark-fixture");
        Directory.CreateDirectory(directory);
        var taught = SaveSource("reference", reference);
        var repeated = SaveSource("reference-identical-marks", repeatedReference);
        var both = SaveSource("moving-agreed", agreed);
        var missing = SaveSource("moving-mark-missing", onlyPrimary);
        var shifted = SaveSource("moving-mark-one-pitch", displaced);
        var doubled = SaveSource("moving-mark-ambiguous", ambiguous);
        var fixture = new Fixture(taught.Snapshot, both.Snapshot, primary, dx, dy, 0);
        var spec = CreateRunnerSpecification(fixture, taught.Source.Path, both.Source.Path, angleMinimumDegrees: 0, angleMaximumDegrees: 0);
        var limits = JsonSerializer.SerializeToElement(new { minX = dx - 1, maxX = dx + 1, minY = dy - 1, maxY = dy + 1 });
        var unrestricted = JsonSerializer.SerializeToElement(new { minX = -width, maxX = width, minY = -height, maxY = height });
        var mark = Mark(secondary, "selection.verification", limits);
        var options = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
        var specificationPath = Path.Combine(directory, "alignment.json");
        var outputPath = Path.Combine(directory, "runner.txt");
        var checks = new List<(string Name, bool Passed)>();

        spec.TranslationLimits = limits;
        var legacy = Replay("legacy", both.Source, default);
        var legacyBytes = File.ReadAllBytes(outputPath);
        var accepted = Replay("accepted", both.Source, mark);
        File.Copy(specificationPath, Path.Combine(directory, "example-specification.json"), overwrite: true);
        var acceptedLines = accepted.Lines.Skip(legacy.Lines.Length).ToArray();
        checks.Add(("independent verification preserves main pose and hash", legacy.Exit == 0 && accepted.Exit == 0
            && accepted.Lines.Take(legacy.Lines.Length).SequenceEqual(legacy.Lines)
            && acceptedLines.Length == 4
            && acceptedLines[0].StartsWith("VerificationMark|status=Pass|selection=selection.verification|output=alignment.height-image.01.verification-mark|sha256=", StringComparison.Ordinal)
            && acceptedLines[0].EndsWith("|template=86,94,32,32", StringComparison.Ordinal)
            && acceptedLines[1].StartsWith("VerificationMarkPose|translation=12,8|", StringComparison.Ordinal)
            && acceptedLines[1].EndsWith("|bounds=106,94,32,32", StringComparison.Ordinal)
            && acceptedLines[2].StartsWith("VerificationMarkDiagnostics|candidates=", StringComparison.Ordinal)
            && acceptedLines[3] == "VerificationMarkTranslationLimits|unit=px|minX=11|maxX=13|minY=7|maxY=9"));

        CheckRejection("missing verification", Replay("missing", missing.Source, mark), "Verification mark 'selection.verification' failed");
        CheckRejection("one-pitch verification displacement", Replay("one-pitch", shifted.Source, mark), "Verification mark 'selection.verification' translation X=52 px");
        CheckRejection("ambiguous duplicate verification mark", Replay("ambiguous", doubled.Source, mark), "ambiguous");

        spec.Reference = repeated.Source;
        CheckRejection("same moving detection", Replay("same-moving-detection", missing.Source, Mark(secondary, "selection.verification", unrestricted)),
            "moving detection overlaps the primary mark detection");
        spec.Reference = taught.Source;

        CheckRejection("overlapping teaching", Replay("overlapping-teaching", both.Source, Mark(primary with { Column = primary.Column + 1 }, "selection.verification", limits)), "taught regions overlap");
        CheckRejection("out-of-grid teaching", Replay("out-of-grid-teaching", both.Source, Mark(secondary with { Column = width - 1 }, "selection.verification", limits)), "outside the recorded");
        CheckRejection("same taught ID", Replay("same-id", both.Source, Mark(secondary, $" {spec.SelectionId.ToUpperInvariant()} ", limits)), "nonempty and distinct");
        CheckRejection("null taught ID", Replay("null-id", both.Source, Mark(secondary, null, limits)), "nonempty and distinct");
        CheckRejection("missing secondary limits", Replay("missing-mark-limits", both.Source, Mark(secondary, "selection.verification", default)), "translationLimits");
        var inverted = JsonSerializer.SerializeToElement(new { minX = 2, maxX = 1, minY = 0, maxY = 1 });
        CheckRejection("invalid secondary limits", Replay("invalid-mark-limits", both.Source, Mark(secondary, "selection.verification", inverted)), "minX <= maxX");
        spec.MinimumCandidateMarginPercent = 0;
        CheckRejection("zero candidate margin", Replay("zero-margin", both.Source, mark), "positive minimumCandidateMarginPercent");
        spec.MinimumCandidateMarginPercent = 1;
        spec.TranslationLimits = default;
        CheckRejection("missing primary limits", Replay("missing-primary-limits", both.Source, mark), "requires primary translationLimits");
        spec.TranslationLimits = JsonSerializer.SerializeToElement(new { minX = dx + 1, maxX = dx + 2, minY = dy - 1, maxY = dy + 1 });
        CheckRejection("main mark failure cannot be rescued", Replay("primary-outside", both.Source, mark), "Alignment translation X=12 px");
        spec.TranslationLimits = limits;

        var recovered = Replay("recovered", both.Source, mark);
        var omitted = Replay("legacy-restored", both.Source, default);
        checks.Add(("verification restoration and exact legacy bytes", recovered.Exit == 0 && recovered.Lines.SequenceEqual(accepted.Lines)
            && omitted.Exit == 0 && File.ReadAllBytes(outputPath).SequenceEqual(legacyBytes)
            && Directory.GetFiles(directory, "*.txt.tmp.*").Length == 0));

        var reviewDirectory = Path.Combine(directory, $"review-{Guid.NewGuid():N}");
        Directory.CreateDirectory(reviewDirectory);
        spec.VerificationMark = Mark(secondary, "selection.verification", unrestricted);
        spec.Moving = shifted.Source;
        var independent = Review("independent");
        checks.Add(("independent wide limits remain compatible", independent.Exit == 0
            && independent.Html.Contains("두 마크의 이동량은 서로 비교하지 않음", StringComparison.Ordinal)));

        spec.RequireIdenticalTranslation = true;
        var disagreement = Review("disagree");
        checks.Add(("strict one-pitch mismatch inside limits", disagreement.Exit == 5
            && disagreement.Text.Contains("Identical translation required", StringComparison.Ordinal)
            && disagreement.Html.Contains("기준 마크 · 조건 충족", StringComparison.Ordinal)
            && disagreement.Html.Contains("확인 마크 · 조건 충족", StringComparison.Ordinal)
            && disagreement.Html.Contains("정렬 거부 · X·Y 이동량 불일치", StringComparison.Ordinal)
            && disagreement.Html.Contains("이동 X 52 px", StringComparison.Ordinal)
            && disagreement.Html.Contains("이동 X 12 px", StringComparison.Ordinal)));
        spec.Moving = doubled.Source;
        var duplicate = Review("ambiguous");
        checks.Add(("strict ambiguous mark", duplicate.Exit == 5 && duplicate.Text.Contains("ambiguous", StringComparison.Ordinal)
            && duplicate.Html.Contains("확인 마크 · 거부", StringComparison.Ordinal)
            && !duplicate.Html.Contains("이동 X 52 px", StringComparison.Ordinal)));
        spec.Moving = both.Source;
        spec.AngleMaximumDegrees = 1;
        checks.Add(("strict rotation search refused", Review("rotation").Exit == 5));
        spec.AngleMaximumDegrees = 0;
        spec.VerificationMark = default;
        checks.Add(("strict missing mark specification refused", Review("unpaired").Exit == 5));
        spec.VerificationMark = mark;
        checks.Add(("case-variant duplicate policy refused", Review("duplicate", duplicatePolicy: true).Exit == 5));

        var reviewed = Review("agreed");
        var agreedPath = Path.Combine(reviewDirectory, "review-agreed");
        checks.Add(("strict recovery with pinned sources", reviewed.Exit == 0
            && reviewed.Text.Contains("IdenticalTranslation|status=Pass", StringComparison.Ordinal)
            && reviewed.Html.Contains("확인 마크 · 조건 충족", StringComparison.Ordinal)
            && reviewed.Text.Contains(taught.Source.ContentSha256, StringComparison.Ordinal)
            && reviewed.Text.Contains(both.Source.ContentSha256, StringComparison.Ordinal)
            && !reviewed.Html.Contains(both.Source.ContentSha256, StringComparison.Ordinal)
            && !reviewed.Html.Contains(directory, StringComparison.OrdinalIgnoreCase)));

        var originalSpec = File.ReadAllBytes(agreedPath + ".json");
        var originalSource = File.ReadAllBytes(taught.Source.Path);
        var extra = Path.Combine(reviewDirectory, "extra.txt");
        checks.Add(("protect spec, C3D and existing HTML", C3DHeightImageAlignmentRunnerExecution.Run(agreedPath + ".json", agreedPath + ".json") == 5
            && C3DHeightImageAlignmentRunnerExecution.Run(agreedPath + ".json", taught.Source.Path) == 5
            && C3DHeightImageAlignmentRunnerExecution.Run(agreedPath + ".json", extra, agreedPath + ".html") == 5
            && !File.Exists(extra) && File.ReadAllText(agreedPath + ".html") == reviewed.Html
            && File.ReadAllBytes(agreedPath + ".json").SequenceEqual(originalSpec)
            && File.ReadAllBytes(taught.Source.Path).SequenceEqual(originalSource)));
        return (checks.All(check => check.Passed), string.Join("; ", checks.Select(check => $"{check.Name}={check.Passed}")));

        (int Exit, string Text, string Html) Review(string name, bool duplicatePolicy = false)
        {
            var path = Path.Combine(reviewDirectory, "review-" + name);
            var json = JsonSerializer.Serialize(spec, options);
            if (duplicatePolicy) json = json.Insert(json.LastIndexOf('}'), ",\"requireIdenticalTranslation\":false");
            File.WriteAllText(path + ".json", json);
            var exit = C3DHeightImageAlignmentRunnerExecution.Run(path + ".json", path + ".txt", path + ".html");
            return (exit, File.ReadAllText(path + ".txt"), File.ReadAllText(path + ".html"));
        }

        (C3DHeightFieldSnapshot Snapshot, C3DHeightImageAlignmentRunnerSource Source) SaveSource(string name, double[] values)
        {
            var snapshot = C3DHeightFieldSnapshot.CreateForVerification(name, width, height, values);
            var path = Path.Combine(directory, name + ".c3d");
            snapshot.SaveC3D(path);
            return (snapshot, ToRunnerSource(snapshot, path));
        }

        (int Exit, string[] Lines) Replay(string name, C3DHeightImageAlignmentRunnerSource source, JsonElement verificationMark)
        {
            spec.Moving = source;
            spec.VerificationMark = verificationMark;
            File.WriteAllText(specificationPath, JsonSerializer.Serialize(spec, options));
            var exit = C3DHeightImageAlignmentRunnerExecution.Run(specificationPath, outputPath);
            File.Copy(outputPath, Path.Combine(directory, name + ".txt"), overwrite: true);
            return (exit, File.ReadAllLines(outputPath));
        }

        void CheckRejection(string label, (int Exit, string[] Lines) result, string cause) => checks.Add((label,
            result.Exit == 5 && result.Lines.Length == 2 && result.Lines[1].StartsWith("Error|", StringComparison.Ordinal)
            && result.Lines[1].Contains(cause, StringComparison.OrdinalIgnoreCase)));

        static JsonElement Mark(ToolRecipeGridRectangle rectangle, string? selectionId, JsonElement translationLimits)
        {
            var values = new Dictionary<string, object?>
            {
                ["selectionId"] = selectionId, ["templateRow"] = rectangle.Row, ["templateColumn"] = rectangle.Column,
                ["templateRowCount"] = rectangle.RowCount, ["templateColumnCount"] = rectangle.ColumnCount
            };
            if (translationLimits.ValueKind != JsonValueKind.Undefined) values.Add("translationLimits", translationLimits);
            return JsonSerializer.SerializeToElement(values);
        }
    }

    private static JsonElement PadRoi(string id, int left, int top, int right, int bottom) =>
        JsonSerializer.SerializeToElement(new
        {
            id,
            corners = new[] { new { x = left, y = top }, new { x = right, y = top }, new { x = right, y = bottom }, new { x = left, y = bottom } }
        });

    private static void AddVerificationPattern(double[] reference, int width, ToolRecipeGridRectangle secondary)
    {
        for (var row = 4; row < 26; row++)
        for (var column = 4; column < 26; column++)
        {
            if (column < 9 || row is >= 19 and <= 23 || (row < 11 && column >= 16))
                reference[(secondary.Row + row) * width + secondary.Column + column] = 175d + (row % 4) * 20d;
        }
    }

    private static (bool Passed, string Evidence) VerifyPoseAgreement(string reportPath)
    {
        const int width = 224, height = 96, pitch = 40;
        var directory = Path.Combine(GetReportDirectory(reportPath)!, "pose-agreement-fixture");
        Directory.CreateDirectory(directory);
        var primary = new ToolRecipeGridRectangle(30, 38, 32, 32);
        var secondary = primary with { Column = 124 };
        var reference = CreatePattern(width, height, primary);
        AddVerificationPattern(reference, width, secondary);
        // The 86 px horizontal baseline rotates +4° in raster coordinates, giving (-0.21, +6.00) px
        // relative motion at the second center. Round its detection to a whole source cell.
        reference[38 * width + 74] = 141;
        reference[38 * width + 74 + pitch] = 171;
        var onlyPrimary = TransformPattern(reference, width, height, primary, 7, -5, 4);
        onlyPrimary[34 * width + 81] = 141;
        onlyPrimary[37 * width + 121] = 171;
        var correct = Pair(4);
        var taught = Save("reference", reference);
        var moving = Save("moving", correct);
        var fixture = new Fixture(taught, moving, primary, 7, -5, -4);
        var spec = CreateRunnerSpecification(fixture, Path.Combine(directory, "reference.c3d"), Path.Combine(directory, "moving.c3d"));
        var validSource = spec.Moving;
        var validMark = JsonSerializer.SerializeToElement(new
        {
            selectionId = "selection.verification", templateRow = secondary.Row, templateColumn = secondary.Column,
            templateRowCount = secondary.RowCount, templateColumnCount = secondary.ColumnCount,
            translationLimits = new { minX = 0, maxX = 15, minY = -4, maxY = 6 }
        });
        spec.TranslationLimits = JsonSerializer.SerializeToElement(new { minX = 5, maxX = 9, minY = -7, maxY = -3 });
        spec.VerificationMark = validMark;
        var corners = PadRoi("pad-141", 70, 35, 78, 41).GetProperty("corners");
        var region = JsonSerializer.SerializeToElement(new { id = "pad-141", corners, measureHeight = true });
        spec.TrackedRoi = region;
        var policy = new
        {
            maxResidualPixels = 2.0, maxAngleDifferenceDegrees = 1, minBaselinePixels = 80,
            minRegionIntersectionOverUnion = 0.50, minFiniteFraction = 1.0
        };
        var options = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
        var checks = new List<(string Name, bool Passed)>();
        spec.PoseAgreement = JsonSerializer.SerializeToElement(policy);
        var rotated = Accept("rotated");
        Reject("shifted", Pair(4, 4), "maxResidualPixels", "Rejected");
        VerifyTrackingRecord(directory, checks);
        VerifyTrackingShapes(directory, checks);
        Reject("tilted", Pair(-4), "maxAngleDifferenceDegrees", "Rejected");
        var sharedPitch = Enumerable.Repeat(10d, width * height).ToArray();
        CopyPattern(correct, sharedPitch, width, height, new ToolRecipeGridRectangle(0, 0, height, width), pitch, 0);
        Reject("pitch", sharedPitch, "translation X", "NotEvaluated");
        var originalLimits = spec.TranslationLimits;
        var pitchSource = spec.Moving;
        var wide = JsonSerializer.SerializeToElement(new { minX = 0, maxX = 55, minY = -7, maxY = 6 });
        spec.TranslationLimits = wide;
        spec.VerificationMark = JsonSerializer.SerializeToElement(new
        {
            selectionId = "selection.verification", templateRow = secondary.Row, templateColumn = secondary.Column,
            templateRowCount = secondary.RowCount, templateColumnCount = secondary.ColumnCount, translationLimits = wide
        });
        var uncheckedPitch = Replay("shared-pitch-control", sharedPitch);
        checks.Add(("shared pitch within both limits", uncheckedPitch.Exit == 0
            && uncheckedPitch.Lines.Any(l => l.StartsWith("Pose|translation=47,-5|", StringComparison.Ordinal))));
        JsonElement Target(string hash, int column = 81) => JsonSerializer.SerializeToElement(new
        {
            policy.maxResidualPixels, policy.maxAngleDifferenceDegrees, policy.minBaselinePixels,
            policy.minRegionIntersectionOverUnion, policy.minFiniteFraction,
            expectedTargetCell = new { roiId = "pad-141", column, row = 34, movingSha256 = hash }
        });
        spec.PoseAgreement = Target(pitchSource.ContentSha256);
        Reject("shared-pitch-guard", sharedPitch, "expectedTargetCell", "Rejected");
        Reject("stale-target", null, "expectedTargetCell");
        spec.PoseAgreement = Target(validSource.ContentSha256, width);
        Reject("outside-target", null, "expectedTargetCell");
        spec.PoseAgreement = Target(validSource.ContentSha256);
        Accept("target-recovery");
        var blocked = TrackingPreview.Load(Path.Combine(directory, "shared-pitch-guard.json"));
        var targetPreview = TrackingPreview.Load(Path.Combine(directory, "target-recovery.json"));
        checks.Add(("target preview rejects and restores", !blocked.Accepted && blocked.MovingPoints.Count == 0
            && blocked.RecordedMean is null && targetPreview.Accepted && targetPreview.RoiId == "pad-141"
            && targetPreview.RecordedMean is null));
        spec.PoseAgreement = JsonSerializer.SerializeToElement(policy);
        spec.TranslationLimits = originalLimits;
        spec.VerificationMark = validMark;
        var doubled = (double[])correct.Clone();
        CopyPattern(correct, doubled, width, height, secondary with { Column = secondary.Column + 7, Row = secondary.Row + 1 },
            secondary.Column + 7 + pitch, secondary.Row + 1);
        Reject("ambiguous", doubled, "ambiguous", "NotEvaluated");
        Reject("missing", onlyPrimary, "Verification mark", "NotEvaluated");
        var occluded = (double[])correct.Clone();
        for (var row = 0; row < 24; row++)
            Array.Fill(occluded, 10d, (secondary.Row + 1 + row) * width + secondary.Column + 7, 32);
        Reject("occluded", occluded, "Verification mark", "NotEvaluated");
        Reject("reversed", Pair(180), "Verification mark", "NotEvaluated");
        var hole = (double[])correct.Clone();
        hole[34 * width + 81] = 0;
        Reject("coverage", hole, "minFiniteFraction", "Rejected");
        spec.PoseAgreement = JsonSerializer.SerializeToElement(policy with { maxResidualPixels = 8, minRegionIntersectionOverUnion = 0.9 });
        Reject("overlap", Pair(4, 4), "minRegionIntersectionOverUnion", "Rejected");
        spec.PoseAgreement = JsonSerializer.SerializeToElement(policy with { minBaselinePixels = 87 });
        Reject("baseline", null, "minBaselinePixels", "Rejected");
        spec.PoseAgreement = JsonSerializer.SerializeToElement(policy with { minFiniteFraction = 0 });
        Reject("invalid-policy", null, "minFiniteFraction");
        spec.PoseAgreement = JsonSerializer.SerializeToElement(new { maxResidualPixels = 1 });
        Reject("incomplete-policy", null, "required");
        spec.PoseAgreement = JsonSerializer.SerializeToElement(policy);
        spec.RequireIdenticalTranslation = true;
        Reject("conflicting-policy", null, "requireIdenticalTranslation");
        spec.RequireIdenticalTranslation = false;
        spec.VerificationMark = default;
        Reject("no-mark", null, "verificationMark");
        spec.VerificationMark = validMark;
        spec.TrackedRoi = default;
        Reject("no-roi", null, "trackedRoi");
        spec.TrackedRoi = region;
        var recovered = Accept("recovered");
        checks.Add(("restored original pad and agreement", rotated.Skip(2).SequenceEqual(recovered.Skip(2))));
        return (checks.All(check => check.Passed), string.Join("; ", checks.Select(check => $"{check.Name}={check.Passed}")));

        double[] Pair(int rasterAngle, int offset = 0)
        {
            var field = (double[])onlyPrimary.Clone();
            var mark = TransformPattern(reference, width, height, secondary, 7 + offset, 1, rasterAngle);
            CopyPattern(mark, field, width, height, secondary with { Column = secondary.Column + 7 + offset, Row = secondary.Row + 1 },
                secondary.Column + 7 + offset, secondary.Row + 1);
            return field;
        }

        C3DHeightFieldSnapshot Save(string name, double[] cells)
        {
            var snapshot = C3DHeightFieldSnapshot.CreateForVerification(name, width, height, cells);
            snapshot.SaveC3D(Path.Combine(directory, name + ".c3d"));
            return snapshot;
        }

        (int Exit, string[] Lines) Replay(string name, double[]? cells)
        {
            var path = Path.Combine(directory, name);
            spec.Moving = cells is null ? validSource : ToRunnerSource(Save(name, cells), path + ".c3d");
            File.WriteAllText(path + ".json", JsonSerializer.Serialize(spec, options));
            var exit = C3DHeightImageAlignmentRunnerExecution.Run(path + ".json", path + ".txt");
            return (exit, File.ReadAllLines(path + ".txt"));
        }

        string[] Accept(string name)
        {
            var (exit, lines) = Replay(name, null);
            checks.Add((name, exit == 0
                && lines.Any(line => line.StartsWith("Pose|translation=7,-5|rotation=-4|", StringComparison.Ordinal))
                && lines.Any(line => line.StartsWith("PoseAgreement|status=Pass|sdk=Compared|", StringComparison.Ordinal))
                && lines.Any(line => line.StartsWith("PoseAgreementMetrics|referenceBaselinePixels=86|", StringComparison.Ordinal)
                    && line.EndsWith("|firstFiniteFraction=1|secondFiniteFraction=1", StringComparison.Ordinal))
                && lines.Any(line => line.StartsWith("TrackedRoiHeight|id=pad-141|", StringComparison.Ordinal)
                    && line.Contains("|maximum=141|", StringComparison.Ordinal))));
            return lines;
        }

        void Reject(string name, double[]? cells, string reason, string? status = null)
        {
            var (exit, lines) = Replay(name, cells);
            checks.Add((name, exit == 5
                && lines.Any(line => line.StartsWith("Error|", StringComparison.Ordinal) && line.Contains(reason, StringComparison.OrdinalIgnoreCase))
                && (status is null || lines.Any(line => line.StartsWith($"PoseAgreement|status={status}|", StringComparison.Ordinal)))
                && !lines.Any(line => line.StartsWith("TrackedRoi", StringComparison.Ordinal) || line.StartsWith("Alignment|", StringComparison.Ordinal))));
        }
    }

    private static void VerifyTrackingShapes(string directory, List<(string Name, bool Passed)> checks)
    {
        var folder = Path.Combine(directory, "shapes-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var basis = File.ReadAllText(Path.Combine(directory, "rotated.json"));
        var sources = new[] { Path.Combine(directory, "reference.c3d"), Path.Combine(directory, "moving.c3d") };
        var before = sources.Select(Hash).ToArray();
        const string id = "pad-141";
        var circle = new { x = 74, y = 38, radius = 3 };
        var polygon = Vertices((70, 35), (78, 35), (78, 37), (76, 37), (76, 41), (70, 41));
        var round = new { id, circle, measureHeight = true };
        var concave = new { id, polygon, measureHeight = true };

        // Independent cell-center counts on the +4° raster, with (81,34) at 141 and all other selected cells at 10.
        Accept("circle", round, new { id, circle = circle with { radius = 4 }, measureHeight = true },
            "center=0|radius=3", 1, 27, 401d / 27);
        Accept("polygon", concave, new { id, polygon = polygon.Reverse(), measureHeight = true },
            "vertex=0", 6, 40, 531d / 40);
        var map = Run("map", new { id, polygon = polygon.Reverse() });
        checks.Add(("polygon map only", map.Exit == 0 && map.Text.Contains("vertex=5", StringComparison.Ordinal)
            && !map.Text.Contains("TrackedRoiHeight", StringComparison.Ordinal)));
        Reject("circle-no-policy", round, "require poseAgreement", false);
        Reject("polygon-no-policy", concave, "require poseAgreement", false);
        Reject("two-shapes", new { id, circle, polygon }, "exactly one");
        Reject("explicit-null", new { id, circle, corners = (object?)null }, "exactly one");
        Reject("null-only", new { id, polygon = (object?)null }, "exactly one");
        Reject("zero-radius", new { id, circle = circle with { radius = 0 } }, "poseAgreement failed");
        Reject("circle-reference", new { id, circle = circle with { x = 2 } }, "OutsideGrid");
        Reject("polygon-reference", new { id, polygon = Vertices((-1, 35), (7, 35), (7, 41)) }, "OutsideGrid");
        Reject("circle-moving", new { id, circle = circle with { x = 221 } }, "OutsideGrid");
        Reject("polygon-moving", new { id, polygon = Vertices((215, 35), (223, 35), (223, 41)) }, "OutsideGrid");
        // The primary contour fits. Only the verification mark projects the right edge beyond X=224.
        Reject("circle-secondary", new { id, circle = new { x = 213.95, y = 42, radius = 3 } }, "OutsideGrid");
        Reject("polygon-secondary", new { id, polygon = Vertices((210, 42), (217, 42), (217, 48), (210, 48)) }, "OutsideGrid");
        Reject("crossed", new { id, polygon = Vertices((70, 35), (78, 41), (70, 41), (78, 35)) }, "poseAgreement failed");
        Reject("repeated-point", new { id, polygon = polygon.Append(polygon[0]) }, "poseAgreement failed");
        Reject("empty-circle", new { id, circle = new { x = 74, y = 38, radius = 0.01 } }, "EmptySelection");
        Reject("minimum", new { id, circle, measureHeight = true, minimumFiniteSamples = 28 }, "27 finite samples");
        checks.Add(("shape inputs preserved", before.SequenceEqual(sources.Select(Hash))));

        static object[] Vertices(params (int X, int Y)[] points) => points.Select(p => new { x = p.X, y = p.Y }).ToArray();
        static string Hash(string path) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));

        string Settings(string name, object roi, bool agreement = true)
        {
            var settings = System.Text.Json.Nodes.JsonNode.Parse(basis)!.AsObject();
            settings["TrackedRoi"] = JsonSerializer.SerializeToNode(roi);
            if (!agreement) settings.Remove("PoseAgreement");
            var path = Path.Combine(folder, name + ".json");
            File.WriteAllText(path, settings.ToJsonString());
            return path;
        }

        (int Exit, string Text, string Spec, string Record) Run(string name, object roi, bool agreement = true)
        {
            var path = Path.Combine(folder, name);
            var spec = Settings(name, roi, agreement);
            var record = path + "-record.json";
            var exit = C3DHeightImageAlignmentRunnerExecution.Run(spec, path + ".txt", trackingPath: agreement ? record : null);
            return (exit, File.ReadAllText(path + ".txt"), spec, record);
        }

        void Reject(string name, object roi, string reason, bool agreement = true)
        {
            var result = Run(name, roi, agreement);
            checks.Add((name, result.Exit == 5 && !File.Exists(result.Record) && result.Text.Contains(reason, StringComparison.Ordinal)
                && !result.Text.Contains("TrackedRoiHeight|", StringComparison.Ordinal)));
        }

        void Accept(string name, object roi, object changed, string marker, int count, int cells, double mean)
        {
            var result = Run(name, roi);
            if (result.Exit != 0 || !File.Exists(result.Record))
            {
                checks.Add(($"{name} tracking record", false));
                return;
            }
            var digest = Hash(result.Record);
            using var saved = JsonDocument.Parse(File.ReadAllBytes(result.Record));
            var root = saved.RootElement;
            var height = root.GetProperty("height");
            var dependencies = root.GetProperty("dependencies").GetProperty("TrackedRoi");
            var inverse = root.GetProperty("inverseCorners");
            var expected = dependencies.GetProperty(name);
            checks.Add(($"{name} geometry, inverse and first mask height",
                result.Text.Contains($"TrackedRoi|id={id}|{marker}|", StringComparison.Ordinal)
                && result.Text.Contains($"TrackingRecord|sha256={digest}", StringComparison.Ordinal)
                && JsonElement.DeepEquals(dependencies, JsonSerializer.SerializeToElement(roi))
                && root.GetProperty("movingCorners").GetArrayLength() == count && inverse.GetArrayLength() == count
                && Enumerable.Range(0, count).All(i =>
                {
                    var point = count == 1 ? expected : expected[i];
                    return Math.Abs(inverse[i].GetProperty("X").GetDouble() - point.GetProperty("x").GetDouble()) < 1e-10
                        && Math.Abs(inverse[i].GetProperty("Y").GetDouble() - point.GetProperty("y").GetDouble()) < 1e-10;
                })
                && height.GetProperty("TotalCellCount").GetInt32() == cells
                && height.GetProperty("Maximum").GetDouble() == 141
                && Math.Abs(height.GetProperty("Mean").GetDouble() - mean) < 1e-10));
            var tampered = Path.Combine(folder, name + "-tampered.json");
            File.WriteAllText(tampered, File.ReadAllText(result.Record) + " ");
            Review("tamper", result.Spec, tampered, false);
            Review("changed", Settings(name + "-changed", changed), result.Record, false);
            Review("restore", result.Spec, result.Record, true);

            void Review(string label, string input, string path, bool valid)
            {
                var report = Path.Combine(folder, $"{name}-{label}.txt");
                var exit = C3DHeightImageAlignmentRunnerExecution.Run(input, report, checkPath: path, expectedDigest: digest);
                var text = File.ReadAllText(report);
                checks.Add(($"{name} {label}", exit == (valid ? 0 : 5)
                    && text.Contains(valid ? "status=Current" : "status=Rejected", StringComparison.Ordinal)
                    && text.Contains("inspectionExecuted=False", StringComparison.Ordinal)
                    && !text.Contains("TrackedRoiHeight|", StringComparison.Ordinal) && Hash(result.Record) == digest));
            }
        }
    }

    private static void VerifyTrackingRecord(string directory, List<(string Name, bool Passed)> checks)
    {
        var review = Path.Combine(directory, "record-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(review);
        var settings = Path.Combine(directory, "rotated.json");
        var record = Path.Combine(review, "tracking.json");
        var text = Path.Combine(review, "receipt.txt");
        const string specKey = "--height-image-alignment-spec";
        string[] save = [specKey, settings, "--tracking-record", record, "--report", text];
        var exit = RunnerCommandRouter.Run(save);
        if (exit != 0 || !File.Exists(record))
        {
            checks.Add(("tracking record published", false));
            return;
        }

        var saved = File.ReadAllBytes(record);
        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(saved));
        using var doc = JsonDocument.Parse(saved);
        var root = doc.RootElement;
        checks.Add(("record identity, pose, region and measurement",
            File.ReadLines(text).Last() == $"TrackingRecord|sha256={digest}"
            && root.GetProperty("roles").GetProperty("region").GetString() == "pad-141"
            && root.GetProperty("movingCorners").GetArrayLength() == 4
            && root.GetProperty("inverseCorners")[0].GetProperty("X").GetDouble() == 70
            && root.GetProperty("height").GetProperty("Maximum").GetDouble() == 141
            && root.GetProperty("agreement").GetProperty("RegionIntersectionOverUnion").GetDouble() > .8
            && !root.GetProperty("dependencies").GetProperty("Moving").TryGetProperty("Path", out _)));
        checks.Add(("existing receipt and record protected", RunnerCommandRouter.Run(save) == 5
            && File.ReadAllBytes(record).SequenceEqual(saved)));
        checks.Add(("review needs external digest", RunnerCommandRouter.Run(
            [specKey, settings, "--check-tracking-record", record, "--report", Path.Combine(review, "bad.txt")]) == 2));
        CheckRecord("reopened", settings, digest, true);
        // Recompute the receipt so these cases exercise coordinate consistency, not just file identity.
        void RejectRecord(string name, Action<System.Text.Json.Nodes.JsonObject> edit)
        {
            var changed = System.Text.Json.Nodes.JsonNode.Parse(saved)!.AsObject();
            edit(changed);
            var copy = Path.Combine(review, name + ".json");
            File.WriteAllText(copy, changed.ToJsonString());
            var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(copy)));
            CheckRecord(name, settings, sha, false, copy);
            var preview = TrackingPreview.Load(settings, copy, sha);
            checks.Add(($"preview {name}", !preview.Accepted && preview.FromRecord
                && preview.MovingPoints.Count == 0 && preview.RecordedMean is null));
        }
        RejectRecord("neighbor-roi", o =>
        {
            foreach (var p in o["movingCorners"]!.AsArray()) p!["X"] = p["X"]!.GetValue<double>() + 32;
        });
        RejectRecord("inverse-shift", o => o["inverseCorners"]![0]!["X"] = 71);
        RejectRecord("inverse-absent", o => o.Remove("inverseCorners"));
        RejectRecord("wrong-region", o => o["roles"]!["region"] = "pad-171");
        RejectRecord("anchor-shift", o => o["primary"]!["Pose"]!["TranslationX"] = 8);
        RejectRecord("check-shift", o => o["secondary"]!["Pose"]!["TranslationY"] = 2);
        RejectRecord("neighbor-mark", o =>
        {
            var pose = o["secondary"]!["Pose"]!;
            foreach (var field in new[] { "CenterX", "TranslationX", "BoundingX" })
                pose[field] = pose[field]!.GetValue<double>() + 4;
        });
        RejectRecord("wrong-overlap", o => o["agreement"]!["RegionIntersectionOverUnion"] = 1);
        var restored = TrackingPreview.Load(settings, record, digest);
        checks.Add(("preview restored", restored.Accepted && restored.FromRecord && restored.RoiId == "pad-141"
            && restored.MovingPoints.Count == 4 && restored.RecordedMean.HasValue && File.ReadAllBytes(record).SequenceEqual(saved)));
        CheckRecord("wrong-digest", settings, new string('0', 64), false);
        CheckRecord("changed-input", Path.Combine(directory, "shifted.json"), digest, false);
        var original = File.ReadAllText(settings);
        void Change(string name, Action<System.Text.Json.Nodes.JsonObject> edit, bool valid = false)
        {
            var input = System.Text.Json.Nodes.JsonNode.Parse(original)!.AsObject();
            edit(input);
            var path = Path.Combine(review, name + ".json");
            File.WriteAllText(path, input.ToJsonString());
            CheckRecord(name, path, digest, valid);
        }
        Change("anchor-deleted", o => o.Remove("VerificationMark"));
        Change("step-replaced", o => o["StepId"] = "different-step");
        Change("other-frame", o => o["Reference"]!["FrameId"] = "different-frame");
        Change("region-replaced", o => o["TrackedRoi"]!["id"] = "pad-171");
        Change("operation-changed", o => o["TrackedRoi"]!["measureHeight"] = false);
        Change("policy-changed", o => o["PoseAgreement"]!["maxResidualPixels"] = 0.1);
        Change("moved-source", o =>
        {
            var copy = Path.Combine(review, "moved.c3d");
            File.Copy(o["Moving"]!["Path"]!.GetValue<string>(), copy);
            o["Moving"]!["Path"] = copy;
        }, true);
        Change("reversed", o =>
        {
            var source = o["Reference"]!.DeepClone();
            o["Reference"] = o["Moving"]!.DeepClone();
            o["Moving"] = source;
        });
        var refused = Path.Combine(review, "refused.json");
        checks.Add(("failed agreement does not publish record", RunnerCommandRouter.Run(
            [specKey, Path.Combine(directory, "shifted.json"), "--tracking-record", refused,
                "--report", Path.Combine(review, "refused.txt")]) == 5 && !File.Exists(refused)));
        CheckRecord("recovery", settings, digest, true);

        void CheckRecord(string name, string spec, string sha, bool valid, string? copy = null)
        {
            var output = Path.Combine(review, name + ".txt");
            var code = RunnerCommandRouter.Run(
                [specKey, spec, "--check-tracking-record", copy ?? record, "--tracking-sha256", sha, "--report", output]);
            var lines = File.ReadAllText(output);
            checks.Add(($"tracking {name}", code == (valid ? 0 : 5)
                && lines.Contains(valid ? "status=Current" : "status=Rejected", StringComparison.Ordinal)
                && lines.Contains("inspectionExecuted=False", StringComparison.Ordinal)
                && !lines.Contains("TrackedRoiHeight|", StringComparison.Ordinal)
                && !lines.Contains("Pose|", StringComparison.Ordinal)));
        }
    }

    private static (bool Passed, string Evidence) VerifyRunnerTrackedRoi(string reportPath)
    {
        var directory = Path.Combine(GetReportDirectory(reportPath)!, "tracked-roi-fixture");
        Directory.CreateDirectory(directory);
        var fixture = CreateFixture();
        var reference = fixture.Reference.Values.ToArray();
        var moving = fixture.Moving.Values.ToArray();
        // Known pad labels at the cell containing each center, with a different pad one pitch away.
        reference[38 * 128 + 74] = moving[34 * 128 + 81] = 141;
        reference[38 * 128 + 86] = moving[35 * 128 + 93] = 171;
        fixture = fixture with
        {
            Reference = C3DHeightFieldSnapshot.CreateForVerification("reference.pads", 128, 96, reference),
            Moving = C3DHeightFieldSnapshot.CreateForVerification("moving.pads", 128, 96, moving)
        };
        var referencePath = Path.Combine(directory, "reference.c3d");
        var movingPath = Path.Combine(directory, "moving.c3d");
        fixture.Reference.SaveC3D(referencePath);
        fixture.Moving.SaveC3D(movingPath);
        var beforeReference = File.ReadAllBytes(referencePath);
        var beforeMoving = File.ReadAllBytes(movingPath);
        var spec = CreateRunnerSpecification(fixture, referencePath, movingPath);
        var options = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
        var limits = JsonSerializer.SerializeToElement(new { minX = 7, maxX = 7, minY = -5, maxY = -5 });
        var pad = PadRoi("pad-141", 70, 35, 78, 41);
        var checks = new List<(string Name, bool Passed)>();
        Reject("missing-limits", pad, "translationLimits");
        spec.TranslationLimits = limits;
        spec.Mode = C3DHeightImageAlignmentMode.FeatureHomography;
        Reject("nonrigid", pad, "BorderTemplate");
        spec.Mode = C3DHeightImageAlignmentMode.BorderTemplate;
        spec.MinimumCandidateMarginPercent = 0;
        Reject("no-margin", pad, "positive minimumCandidateMarginPercent");
        spec.MinimumCandidateMarginPercent = 1;
        Reject("invalid-id", PadRoi("bad|id", 70, 35, 78, 41), "ID");
        Reject("inverted", PadRoi("pad-141", 78, 35, 70, 41), "rectangle");
        Reject("outside-reference", PadRoi("pad-141", -1, 35, 7, 41), "OutsideGrid");
        Reject("outside-moving", PadRoi("pad-141", 120, 35, 128, 41), "OutsideGrid");

        // Independent complex-plane reference for pivot (54,46), shift (+7,-5), raster rotation +4°.
        (int X, int Y, double MovingX, double MovingY)[] expected =
        [
            (70, 35, 77.72834601534257, 31.14289902704794),
            (78, 35, 85.70885841742115, 31.70095081700094),
            (78, 41, 85.29031957495641, 37.68633511855989),
            (70, 41, 77.30980717287781, 37.128283328606884)
        ];
        var rotated = Replay("rotated", pad);
        var rows = rotated.Lines.Where(line => line.StartsWith("TrackedRoi|", StringComparison.Ordinal)).ToArray();
        var matched = rotated.Exit == 0 && rows.Length == expected.Length;
        var mappedCorners = new List<(double X, double Y)>();
        for (var i = 0; matched && i < expected.Length; i++)
        {
            var fields = rows[i].Split('|');
            var target = expected[i];
            var point = ParsePoint(fields[4], "moving=");
            var inverse = ParsePoint(fields[5], "inverse=");
            mappedCorners.Add(point);
            matched = fields.Length == 7 && fields[1] == "id=pad-141" && fields[2] == $"corner={i}"
                && fields[3] == $"reference={target.X},{target.Y}" && fields[6] == "unit=px"
                && Math.Abs(point.X - target.MovingX) < 1e-10 && Math.Abs(point.Y - target.MovingY) < 1e-10
                && Math.Abs(inverse.X - target.X) < 1e-10 && Math.Abs(inverse.Y - target.Y) < 1e-10;
        }
        checks.Add(("rotated pad ID and ordered forward/inverse corners", matched
            && moving[(int)mappedCorners.Average(p => p.Y) * 128 + (int)mappedCorners.Average(p => p.X)] == reference[38 * 128 + 74]));
        const string id = "pad-141";
        var corners = pad.GetProperty("corners");
        var disabled = Replay("disabled", JsonSerializer.SerializeToElement(new { id, corners, measureHeight = false }));
        checks.Add(("height opt-in only", disabled.Exit == 0 && rotated.Lines.Skip(2).SequenceEqual(disabled.Lines.Skip(2))
            && !rotated.Lines.Any(line => line.StartsWith("TrackedRoiHeight|", StringComparison.Ordinal))));
        Reject("invalid-flag", JsonSerializer.SerializeToElement(new { id, corners, measureHeight = "true" }), "measureHeight");
        Reject("unknown-option", JsonSerializer.SerializeToElement(new { id, corners, measureHeigth = true }), "measureHeigth");
        Reject("missing-corners", JsonSerializer.SerializeToElement(new { id, measureHeight = true }), "Corners");
        Reject("missing-flag", JsonSerializer.SerializeToElement(new { id, corners, minimumFiniteSamples = 1 }), "measureHeight");
        Reject("invalid-minimum", JsonSerializer.SerializeToElement(new { id, corners, measureHeight = true, minimumFiniteSamples = 0 }), "positive integer");
        Reject("measure-outside", WithHeight(PadRoi(id, 120, 35, 128, 41)), "OutsideGrid");

        // Independently mapped cell centers for the four corners above. (85,31) is inside
        // the bounding box but outside the polygon. (78,31) is selected and missing.
        moving[31 * 128 + 85] = 210;
        moving[31 * 128 + 78] = 0;
        var measuredSource = C3DHeightFieldSnapshot.CreateForVerification("moving.measured", 128, 96, moving);
        var measuredPath = Path.Combine(directory, "measured-moving.c3d");
        measuredSource.SaveC3D(measuredPath);
        var beforeMeasured = File.ReadAllBytes(measuredPath);
        spec.Moving = ToRunnerSource(measuredSource, measuredPath);
        spec.TranslationLimits = JsonSerializer.SerializeToElement(new { minX = 0, maxX = 0, minY = -5, maxY = -5 });
        Reject("measure-misaligned", WithHeight(pad), "translation X");
        spec.TranslationLimits = limits;
        Reject("empty-mask", WithHeight(PadRoi(id, 75, 38, 76, 39)), "EmptySelection");
        Reject("all-missing", WithHeight(PadRoi(id, 70, 35, 71, 36)), "0 finite samples");
        Reject("threshold", JsonSerializer.SerializeToElement(new { id, corners, measureHeight = true, minimumFiniteSamples = 48 }), "47 finite samples");
        var measured = Replay("measured", JsonSerializer.SerializeToElement(new { id, corners, measureHeight = true, minimumFiniteSamples = 47 }));
        var defaultMinimum = Replay("measured-default", WithHeight(pad));
        // The finite samples are 46 background heights of 10 and the pad center at 141.
        const string heightLine = "TrackedRoiHeight|id=pad-141|unit=raw-height|total=48|finite=47|missing=1|minimum=10|maximum=141|mean=12.787234042553191|minimumFiniteSamples=";
        checks.Add(("rotated height recovery and inclusive minimum", measured.Exit == 0 && defaultMinimum.Exit == 0
            && measured.Lines.TakeLast(5).SequenceEqual(rows.Append(heightLine + "47"))
            && defaultMinimum.Lines.TakeLast(5).SequenceEqual(rows.Append(heightLine + "1"))));
        checks.Add(("tracked ROI source bytes preserved", beforeReference.SequenceEqual(File.ReadAllBytes(referencePath))
            && beforeMoving.SequenceEqual(File.ReadAllBytes(movingPath)) && beforeMeasured.SequenceEqual(File.ReadAllBytes(measuredPath))));
        return (checks.All(check => check.Passed), string.Join("; ", checks.Select(check => $"{check.Name}={check.Passed}")));

        static JsonElement WithHeight(JsonElement roi) => JsonSerializer.SerializeToElement(new
        {
            id = roi.GetProperty("id"), corners = roi.GetProperty("corners"), measureHeight = true
        });

        static (double X, double Y) ParsePoint(string field, string prefix)
        {
            if (!field.StartsWith(prefix, StringComparison.Ordinal)) throw new InvalidDataException(field);
            var pair = field[prefix.Length..].Split(',');
            return (double.Parse(pair[0], CultureInfo.InvariantCulture), double.Parse(pair[1], CultureInfo.InvariantCulture));
        }

        (int Exit, string[] Lines) Replay(string name, JsonElement roi)
        {
            spec.TrackedRoi = roi;
            var path = Path.Combine(directory, name);
            File.WriteAllText(path + ".json", JsonSerializer.Serialize(spec, options));
            var exit = C3DHeightImageAlignmentRunnerExecution.Run(path + ".json", path + ".txt");
            return (exit, File.ReadAllLines(path + ".txt"));
        }

        void Reject(string name, JsonElement roi, string reason)
        {
            var result = Replay(name, roi);
            checks.Add(($"tracked ROI {name}", result.Exit == 5 && result.Lines.Length == 2
                && result.Lines[1].StartsWith("Error|", StringComparison.Ordinal) && result.Lines[1].Contains(reason, StringComparison.Ordinal)));
        }
    }

    private static (bool Passed, string Evidence) VerifyRunnerTranslationLimits(string reportPath)
    {
        var checks = new List<(string Name, bool Passed)>();
        var jsonOptions = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
        foreach (var translationX in new[] { -50d, 50d })
        {
            const int width = 176, height = 112;
            var selection = new ToolRecipeGridRectangle(32, 70, 32, 32);
            var reference = CreatePattern(width, height, selection);
            var moving = TransformPattern(reference, width, height, selection, translationX, 20d, 0d);
            var fixture = new Fixture(
                C3DHeightFieldSnapshot.CreateForVerification("reference.translation-limits", width, height, reference),
                C3DHeightFieldSnapshot.CreateForVerification("moving.translation-limits", width, height, moving),
                selection, translationX, 20d, 0d);
            var expected = Evaluate(fixture, C3DHeightImageAlignmentMode.BorderTemplate, angleMinimumDegrees: 0, angleMaximumDegrees: 0);
            if (expected.Output is not { } output || expected.Result.Status != ResultStatus.Pass)
            {
                return (false, $"translation fixture {translationX}: {Evidence(expected)}");
            }

            var x = output.Pose.TranslationX;
            var y = output.Pose.TranslationY;
            var name = translationX < 0 ? "negative-x" : "positive-x";
            var directory = Path.Combine(GetReportDirectory(reportPath)!, "translation-limits-fixture", name);
            Directory.CreateDirectory(directory);
            var referencePath = Path.Combine(directory, "reference.c3d");
            var movingPath = Path.Combine(directory, "moving.c3d");
            fixture.Reference.SaveC3D(referencePath);
            fixture.Moving.SaveC3D(movingPath);
            var specification = CreateRunnerSpecification(fixture, referencePath, movingPath, angleMinimumDegrees: 0, angleMaximumDegrees: 0);
            var specificationPath = Path.Combine(directory, "alignment.json");
            var outputPath = Path.Combine(directory, "runner.txt");

            var legacy = Replay(default, "legacy");
            var legacyBytes = File.ReadAllBytes(outputPath);
            var equality = Limits(x, x, y, y);
            var bounded = Replay(equality, "equality");
            var invariantBounds = FormattableString.Invariant($"TranslationLimits|unit=px|minX={x:R}|maxX={x:R}|minY={y:R}|maxY={y:R}");
            checks.Add(($"{name}: known pose and inclusive equality", Math.Abs(x - translationX) <= 2d && Math.Abs(y - 20d) <= 2d
                && legacy.Exit == 0 && legacy.Lines.Any(line => line.EndsWith($"sha256={output.ContentSha256}", StringComparison.Ordinal))
                && bounded.Exit == 0 && bounded.Lines.SequenceEqual(legacy.Lines.Append(invariantBounds))));

            specification.TrackedRoi = PadRoi("pad-B", 110, 64, 126, 92);
            var tracked = Replay(equality, "tracked");
            var left = translationX < 0 ? 60 : 160;
            var right = translationX < 0 ? 76 : 176;
            checks.Add(($"{name}: tracked ROI inclusive edges", tracked.Exit == 0 && tracked.Lines.SequenceEqual(bounded.Lines.Concat([
                $"TrackedRoi|id=pad-B|corner=0|reference=110,64|moving={left},84|inverse=110,64|unit=px",
                $"TrackedRoi|id=pad-B|corner=1|reference=126,64|moving={right},84|inverse=126,64|unit=px",
                $"TrackedRoi|id=pad-B|corner=2|reference=126,92|moving={right},112|inverse=126,92|unit=px",
                $"TrackedRoi|id=pad-B|corner=3|reference=110,92|moving={left},112|inverse=110,92|unit=px"
            ]))));
            specification.TrackedRoi = default;

            var minX = translationX < 0 ? Math.BitIncrement(x) : x - 1d;
            var maxX = translationX < 0 ? x + 1d : Math.BitDecrement(x);
            var rejectedX = Replay(Limits(minX, maxX, y, y), "outside-x");
            var rejectedXAgain = Replay(Limits(minX, maxX, y, y));
            var outsideX = FormattableString.Invariant($"Error|Alignment translation X={x:R} px is outside the inclusive limits [{minX:R}, {maxX:R}] px.");
            checks.Add(($"{name}: adjacent X rejection replaces Pass and repeats", rejectedX.Exit == 5 && rejectedXAgain.Exit == 5
                && rejectedX.Lines.SequenceEqual([legacy.Lines[0], outsideX]) && rejectedXAgain.Lines.SequenceEqual(rejectedX.Lines)));

            var maxY = Math.BitDecrement(y);
            var rejectedY = Replay(Limits(x, x, y - 1d, maxY), "outside-y");
            var outsideY = FormattableString.Invariant($"Error|Alignment translation Y={y:R} px is outside the inclusive limits [{y - 1d:R}, {maxY:R}] px.");
            checks.Add(($"{name}: adjacent Y rejection", rejectedY.Exit == 5 && rejectedY.Lines.SequenceEqual([legacy.Lines[0], outsideY])));

            if (translationX > 0)
            {
                // A missing source proves malformed settings are rejected before input loading.
                specification.Reference.Path = Path.Combine(directory, "not-present.c3d");
                foreach (var (label, json, reason) in new[]
                {
                    ("null object", "null", "must be an object"),
                    ("incomplete object", """{"minX":0,"maxX":1,"minY":0}""", "maxY"),
                    ("nonfinite value", """{"minX":0,"maxX":1e400,"minY":0,"maxY":1}""", "finite numbers"),
                    ("inverted X", """{"minX":2,"maxX":1,"minY":0,"maxY":1}""", "minX <= maxX"),
                    ("inverted Y", """{"minX":0,"maxX":1,"minY":2,"maxY":1}""", "minY <= maxY")
                })
                {
                    using var parsed = JsonDocument.Parse(json);
                    var invalid = Replay(parsed.RootElement);
                    checks.Add((label, invalid.Exit == 5 && invalid.Lines.Length == 2
                        && invalid.Lines[1].StartsWith("Error|", StringComparison.Ordinal)
                        && invalid.Lines[1].Contains(reason, StringComparison.OrdinalIgnoreCase)
                        && !invalid.Lines[1].Contains("not-present.c3d", StringComparison.Ordinal)));
                }
                specification.Reference.Path = referencePath;
            }

            var recovered = Replay(equality, "recovered");
            var legacyAgain = Replay(default);
            checks.Add(($"{name}: recovery and exact legacy bytes", recovered.Exit == 0 && recovered.Lines.SequenceEqual(bounded.Lines)
                && legacyAgain.Exit == 0 && File.ReadAllBytes(outputPath).SequenceEqual(legacyBytes)
                && Directory.GetFiles(directory, "*.txt.tmp.*").Length == 0));

            (int Exit, string[] Lines) Replay(JsonElement limits, string? keepReport = null)
            {
                specification.TranslationLimits = limits;
                File.WriteAllText(specificationPath, JsonSerializer.Serialize(specification, jsonOptions));
                var exit = C3DHeightImageAlignmentRunnerExecution.Run(specificationPath, outputPath);
                if (keepReport is not null) File.Copy(outputPath, Path.Combine(directory, keepReport + ".txt"), overwrite: true);
                return (exit, File.ReadAllLines(outputPath));
            }
        }

        return (checks.All(check => check.Passed), string.Join("; ", checks.Select(check => $"{check.Name}={check.Passed}")));

        static JsonElement Limits(double minX, double maxX, double minY, double maxY) =>
            JsonSerializer.SerializeToElement(new { minX, maxX, minY, maxY });
    }

    private static C3DHeightImageAlignmentRunnerSpecification CreateRunnerSpecification(
        Fixture fixture, string referencePath, string movingPath, int angleMinimumDegrees = -10, int angleMaximumDegrees = 10) => new()
    {
        StepId = "step.height-image-align.01",
        SelectionId = "selection.height-image-template.01",
        OutputEntityId = "alignment.height-image.01",
        Mode = C3DHeightImageAlignmentMode.BorderTemplate,
        TemplateRow = fixture.Selection.Row,
        TemplateColumn = fixture.Selection.Column,
        TemplateRowCount = fixture.Selection.RowCount,
        TemplateColumnCount = fixture.Selection.ColumnCount,
        SearchScoreMinimum = 0.4d,
        AcceptanceScoreMinimumPercent = 60d,
        MinimumCandidateMarginPercent = 1d,
        AngleMinimumDegrees = angleMinimumDegrees,
        AngleMaximumDegrees = angleMaximumDegrees,
        AngleStepDegrees = 1d,
        Reference = ToRunnerSource(fixture.Reference, referencePath),
        Moving = ToRunnerSource(fixture.Moving, movingPath)
    };

    private static (bool Passed, string Evidence) VerifyRunnerReportAtomicity(string reportPath)
    {
        var fixture = CreateFixture();
        var directory = Path.Combine(
            GetReportDirectory(reportPath) ?? Environment.CurrentDirectory,
            $"height-image-alignment-atomic-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var referencePath = Path.Combine(directory, "reference.c3d");
            var movingPath = Path.Combine(directory, "moving.c3d");
            fixture.Reference.SaveC3D(referencePath);
            fixture.Moving.SaveC3D(movingPath);
            var specification = new C3DHeightImageAlignmentRunnerSpecification
            {
                StepId = "step.height-image-align.atomic",
                SelectionId = "selection.height-image-template.atomic",
                OutputEntityId = "alignment.height-image.atomic",
                Mode = C3DHeightImageAlignmentMode.BorderTemplate,
                TemplateRow = fixture.Selection.Row,
                TemplateColumn = fixture.Selection.Column,
                TemplateRowCount = fixture.Selection.RowCount,
                TemplateColumnCount = fixture.Selection.ColumnCount,
                SearchScoreMinimum = 0.4d,
                AcceptanceScoreMinimumPercent = 60d,
                MinimumCandidateMarginPercent = 1d,
                AngleMinimumDegrees = -10,
                AngleMaximumDegrees = 10,
                AngleStepDegrees = 1d,
                Reference = ToRunnerSource(fixture.Reference, referencePath),
                Moving = ToRunnerSource(fixture.Moving, movingPath)
            };
            var specificationPath = Path.Combine(directory, "alignment.json");
            File.WriteAllText(
                specificationPath,
                JsonSerializer.Serialize(specification, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Converters = { new JsonStringEnumConverter() }
                }),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            var reportOutputPath = Path.Combine(directory, "runner.txt");
            var firstExit = C3DHeightImageAlignmentRunnerExecution.Run(specificationPath, reportOutputPath);
            var firstBytes = File.Exists(reportOutputPath)
                ? File.ReadAllBytes(reportOutputPath)
                : [];
            File.WriteAllText(reportOutputPath, "pre-existing-output", new UTF8Encoding(false));
            var overwriteExit = C3DHeightImageAlignmentRunnerExecution.Run(specificationPath, reportOutputPath);
            var overwriteBytes = File.Exists(reportOutputPath)
                ? File.ReadAllBytes(reportOutputPath)
                : [];

            var lockedPath = Path.Combine(directory, "locked.txt");
            var lockedSentinel = Encoding.UTF8.GetBytes("locked-output");
            File.WriteAllBytes(lockedPath, lockedSentinel);
            int lockedExit;
            using (var lockStream = new FileStream(
                       lockedPath,
                       FileMode.Open,
                       FileAccess.ReadWrite,
                       FileShare.None))
            {
                lockedExit = C3DHeightImageAlignmentRunnerExecution.Run(specificationPath, lockedPath);
            }
            var lockedPreserved = File.ReadAllBytes(lockedPath).SequenceEqual(lockedSentinel);

            var invalidParentMarker = Path.Combine(directory, "parent-file");
            File.WriteAllText(invalidParentMarker, "parent-file", new UTF8Encoding(false));
            var invalidParentExit = C3DHeightImageAlignmentRunnerExecution.Run(
                specificationPath,
                Path.Combine(invalidParentMarker, "report.txt"));
            var invalidParentPreserved = File.ReadAllText(invalidParentMarker) == "parent-file";
            var temporaryFilesRemain = Directory.GetFiles(directory, "*.txt.tmp.*").Length != 0;
            var noBom = !HasUtf8Bom(overwriteBytes);
            var passed = firstExit == 0
                && overwriteExit == 0
                && firstBytes.Length > 0
                && firstBytes.SequenceEqual(overwriteBytes)
                && noBom
                && lockedExit == 5
                && lockedPreserved
                && invalidParentExit == 5
                && invalidParentPreserved
                && !temporaryFilesRemain;
            return (
                passed,
                $"firstExit={firstExit};overwriteExit={overwriteExit};bytes={firstBytes.Length}/{overwriteBytes.Length};noBom={noBom};lockedExit={lockedExit};lockedPreserved={lockedPreserved};invalidParentExit={invalidParentExit};invalidParentPreserved={invalidParentPreserved};temporaryFiles={temporaryFilesRemain}");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }

    private static bool HasUtf8Bom(byte[] bytes) => bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF });

    private static C3DHeightImageAlignmentRunnerSource ToRunnerSource(
        C3DHeightFieldSnapshot snapshot,
        string path)
        => new()
        {
            Path = path,
            EntityId = snapshot.EntityId,
            Unit = snapshot.Unit,
            FrameId = snapshot.FrameId,
            ByteLength = snapshot.ByteLength,
            ContentSha256 = snapshot.ContentSha256,
            Width = snapshot.Width,
            Height = snapshot.Height
        };

    private static (bool Passed, string Evidence) VerifyNoResult()
    {
        var fixture = CreateFixture();
        var blankValues = Enumerable.Repeat(10d, fixture.Moving.Width * fixture.Moving.Height).ToArray();
        var blank = C3DHeightFieldSnapshot.CreateForVerification(
            "moving.blank",
            fixture.Moving.Width,
            fixture.Moving.Height,
            blankValues,
            fixture.Moving.Unit,
            fixture.Moving.FrameId);
        var evaluation = Evaluate(fixture with { Moving = blank }, C3DHeightImageAlignmentMode.BorderTemplate);
        return (evaluation.Result.Status == ResultStatus.Error && evaluation.Output is null, evaluation.Result.Message);
    }

    private static (bool Passed, string Evidence) VerifyThresholdRejection()
    {
        var fixture = CreateFixture();
        var evaluation = Evaluate(
            fixture,
            C3DHeightImageAlignmentMode.BorderTemplate,
            acceptanceScoreMinimumPercent: 80d);
        var passed = evaluation.Result.Status == ResultStatus.Error
            && evaluation.Output is null
            && evaluation.Result.Message.Contains("below the acceptance threshold", StringComparison.Ordinal);
        return (passed, Evidence(evaluation));
    }

    private static (bool Passed, string Evidence) VerifyAmbiguousCandidates()
    {
        var fixture = CreateAmbiguousFixture();
        var evaluation = Evaluate(
            fixture,
            C3DHeightImageAlignmentMode.BorderTemplate,
            searchScoreMinimum: 0.2,
            acceptanceScoreMinimumPercent: 30d,
            angleMinimumDegrees: 0,
            angleMaximumDegrees: 0);
        var passed = evaluation.Result.Status == ResultStatus.Error
            && evaluation.Output is null
            && evaluation.Result.Message.Contains("ambiguous", StringComparison.OrdinalIgnoreCase);
        return (passed, Evidence(evaluation));
    }

    private static (bool Passed, string Evidence) VerifyInvalidRoi()
    {
        var fixture = CreateFixture() with
        {
            Selection = new ToolRecipeGridRectangle(0, 0, 7, 7)
        };
        var evaluation = Evaluate(fixture, C3DHeightImageAlignmentMode.BorderTemplate);
        return (evaluation.Result.Status == ResultStatus.Error && evaluation.Output is null, evaluation.Result.Message);
    }

    private static (bool Passed, string Evidence) VerifyUnitAndFrame()
    {
        var fixture = CreateFixture();
        var unitMismatch = fixture with
        {
            Moving = C3DHeightFieldSnapshot.CreateForVerification(
                "moving.unit-mismatch",
                fixture.Moving.Width,
                fixture.Moving.Height,
                fixture.Moving.Values.ToArray(),
                "millimetre",
                fixture.Moving.FrameId)
        };
        var frameMismatch = fixture with
        {
            Moving = C3DHeightFieldSnapshot.CreateForVerification(
                "moving.frame-mismatch",
                fixture.Moving.Width,
                fixture.Moving.Height,
                fixture.Moving.Values.ToArray(),
                fixture.Moving.Unit,
                "other-frame")
        };
        var unitEvaluation = Evaluate(unitMismatch, C3DHeightImageAlignmentMode.BorderTemplate);
        var frameEvaluation = Evaluate(frameMismatch, C3DHeightImageAlignmentMode.BorderTemplate);
        return (unitEvaluation.Result.Status == ResultStatus.Error
            && frameEvaluation.Result.Status == ResultStatus.Error
            && unitEvaluation.Output is null
            && frameEvaluation.Output is null,
            $"unit={unitEvaluation.Result.Message};frame={frameEvaluation.Result.Message}");
    }

    private static C3DHeightImageAlignmentEvaluation Evaluate(
        Fixture fixture,
        C3DHeightImageAlignmentMode mode,
        double searchScoreMinimum = 0.4,
        double acceptanceScoreMinimumPercent = 60d,
        int angleMinimumDegrees = -10,
        int angleMaximumDegrees = 10)
        => C3DHeightImageAlignmentAdapter.Evaluate(new C3DHeightImageAlignmentInput(
            "step.height-image-align.01",
            fixture.Reference,
            fixture.Moving,
            "selection.height-image-template.01",
            fixture.Selection,
            "alignment.height-image.01",
            mode,
            searchScoreMinimum,
            acceptanceScoreMinimumPercent,
            1d,
            angleMinimumDegrees,
            angleMaximumDegrees,
            1d));

    private static Fixture CreateFixture()
    {
        const int width = 128;
        const int height = 96;
        var selection = new ToolRecipeGridRectangle(30, 38, 32, 32);
        var referenceValues = CreatePattern(width, height, selection);
        const double translationX = 7d;
        const double translationY = -5d;
        // MatchingTool reports the OpenCV image-plane sign for this fixture;
        // the +4° raster transform is therefore expected as -4° in its result.
        const double rotationDegrees = -4d;
        var movingValues = TransformPattern(referenceValues, width, height, selection, translationX, translationY, 4d);
        return new Fixture(
            C3DHeightFieldSnapshot.CreateForVerification("reference.height-image", width, height, referenceValues),
            C3DHeightFieldSnapshot.CreateForVerification("moving.height-image", width, height, movingValues),
            selection,
            translationX,
            translationY,
            rotationDegrees);
    }

    private static Fixture CreateFeatureFixture()
    {
        const int width = 144;
        const int height = 108;
        var selection = new ToolRecipeGridRectangle(4, 4, 96, 80);
        var referenceValues = Enumerable.Repeat(10d, width * height).ToArray();
        for (var y = selection.Row; y < selection.Row + selection.RowCount; y++)
        {
            for (var x = selection.Column; x < selection.Column + selection.ColumnCount; x++)
            {
                referenceValues[y * width + x] = 35d + ((x * 17 + y * 29 + x * x + y * y * 3) % 180);
            }
        }
        for (var y = 18; y < 50; y++)
        {
            for (var x = 24; x < 64; x++)
            {
                referenceValues[y * width + x] = 220d;
            }
        }
        for (var x = 4; x < width - 5; x++)
        {
            var y = (int)Math.Round((height - 7) + (4 - (height - 7)) * (x - 3d) / (width - 8d));
            for (var offset = -1; offset <= 1; offset++)
            {
                var row = y + offset;
                if (row >= 0 && row < height)
                {
                    referenceValues[row * width + x] = 130d;
                }
            }
        }
        var circleCenterX = width - 12;
        var circleCenterY = height - 11;
        for (var y = circleCenterY - 6; y <= circleCenterY + 6; y++)
        {
            for (var x = circleCenterX - 6; x <= circleCenterX + 6; x++)
            {
                if ((x - circleCenterX) * (x - circleCenterX) + (y - circleCenterY) * (y - circleCenterY) <= 25)
                {
                    referenceValues[y * width + x] = 255d;
                }
            }
        }

        const double translationX = 9d;
        const double translationY = 6d;
        var movingValues = TransformPattern(referenceValues, width, height, selection, translationX, translationY, 0d);
        return new Fixture(
            C3DHeightFieldSnapshot.CreateForVerification("reference.feature-image", width, height, referenceValues),
            C3DHeightFieldSnapshot.CreateForVerification("moving.feature-image", width, height, movingValues),
            selection,
            translationX,
            translationY,
            0d);
    }

    private static Fixture CreateAmbiguousFixture()
    {
        const int width = 160;
        const int height = 120;
        var selection = new ToolRecipeGridRectangle(20, 20, 32, 32);
        var referenceValues = CreatePattern(width, height, selection);
        var movingValues = Enumerable.Repeat(10d, width * height).ToArray();
        CopyPattern(referenceValues, movingValues, width, height, selection, 8, 10);
        CopyPattern(referenceValues, movingValues, width, height, selection, 86, 56);
        return new Fixture(
            C3DHeightFieldSnapshot.CreateForVerification("reference.ambiguous-image", width, height, referenceValues),
            C3DHeightFieldSnapshot.CreateForVerification("moving.ambiguous-image", width, height, movingValues),
            selection,
            8d,
            10d,
            0d);
    }

    private static void CopyPattern(
        IReadOnlyList<double> source,
        IList<double> destination,
        int width,
        int height,
        ToolRecipeGridRectangle selection,
        int targetColumn,
        int targetRow)
    {
        for (var row = 0; row < selection.RowCount; row++)
        {
            for (var column = 0; column < selection.ColumnCount; column++)
            {
                var value = source[(selection.Row + row) * width + selection.Column + column];
                if (value == 10d)
                {
                    continue;
                }

                var destinationColumn = targetColumn + column;
                var destinationRow = targetRow + row;
                if (destinationColumn >= 0 && destinationColumn < width
                    && destinationRow >= 0 && destinationRow < height)
                {
                    destination[destinationRow * width + destinationColumn] = value;
                }
            }
        }
    }

    private static double[] CreatePattern(int width, int height, ToolRecipeGridRectangle selection)
    {
        var values = Enumerable.Repeat(10d, width * height).ToArray();
        var left = selection.Column;
        var top = selection.Row;
        var right = left + selection.ColumnCount - 1;
        var bottom = top + selection.RowCount - 1;
        for (var y = top + 3; y <= bottom - 3; y++)
        {
            for (var x = left + 3; x <= right - 3; x++)
            {
                var border = x == left + 3 || x == right - 3 || y == top + 3 || y == bottom - 3;
                var diagonal = (x - left - 3) == (y - top - 3)
                    || (x - left - 3) + (y - top - 3) == selection.ColumnCount - 6;
                var cross = x == left + selection.ColumnCount / 2 || y == top + selection.RowCount / 2;
                var notch = (x - left) % 7 == 0 && (y - top) % 5 == 0;
                if (border || diagonal || cross || notch)
                {
                    values[y * width + x] = border ? 220d : (diagonal ? 180d : (cross ? 140d : 90d));
                }
            }
        }
        return values;
    }

    private static double[] TransformPattern(
        IReadOnlyList<double> source,
        int width,
        int height,
        ToolRecipeGridRectangle selection,
        double translationX,
        double translationY,
        double rotationDegrees)
    {
        var output = Enumerable.Repeat(10d, width * height).ToArray();
        var centerX = selection.Column + selection.ColumnCount / 2d;
        var centerY = selection.Row + selection.RowCount / 2d;
        var radians = rotationDegrees * Math.PI / 180d;
        var cos = Math.Cos(radians);
        var sin = Math.Sin(radians);
        for (var y = selection.Row; y < selection.Row + selection.RowCount; y++)
        {
            for (var x = selection.Column; x < selection.Column + selection.ColumnCount; x++)
            {
                var value = source[y * width + x];
                if (value == 10d)
                {
                    continue;
                }

                var relativeX = x - centerX;
                var relativeY = y - centerY;
                var targetX = centerX + cos * relativeX - sin * relativeY + translationX;
                var targetY = centerY + sin * relativeX + cos * relativeY + translationY;
                var targetColumn = (int)Math.Round(targetX, MidpointRounding.AwayFromZero);
                var targetRow = (int)Math.Round(targetY, MidpointRounding.AwayFromZero);
                if (targetColumn >= 0 && targetColumn < width && targetRow >= 0 && targetRow < height)
                {
                    output[targetRow * width + targetColumn] = value;
                }
            }
        }
        return output;
    }

    private static (string Name, bool Passed, string Evidence) Check(
        string name,
        Func<(bool Passed, string Evidence)> check)
    {
        try
        {
            var result = check();
            return (name, result.Passed, result.Evidence);
        }
        catch (Exception exception)
        {
            return (name, false, exception.GetBaseException().Message);
        }
    }

    private static string Evidence(C3DHeightImageAlignmentEvaluation evaluation)
        => $"status={evaluation.Result.Status};message={evaluation.Result.Message};hash={evaluation.Output?.ContentSha256};candidates={evaluation.Output?.Diagnostics.CandidateCount};best={evaluation.Output?.Diagnostics.BestScorePercent:0.###};second={evaluation.Output?.Diagnostics.SecondScorePercent:0.###};margin={evaluation.Output?.Diagnostics.ScoreMarginPercent:0.###}";

    private static string Clean(string value)
        => value.Replace('\r', ' ').Replace('\n', ' ').Replace('|', '/');

    private static string? GetReportDirectory(string reportPath) => Path.GetDirectoryName(Path.GetFullPath(reportPath));

    private sealed record Fixture(
        C3DHeightFieldSnapshot Reference,
        C3DHeightFieldSnapshot Moving,
        ToolRecipeGridRectangle Selection,
        double TranslationX,
        double TranslationY,
        double RotationDegrees);
}
