using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;

internal static class RecipeComparisonVerification
{
    public static int Run(string reportPath)
    {
        var fullReport = Path.GetFullPath(reportPath);
        var root = Path.Combine(Path.GetDirectoryName(fullReport)!, $"recipe-comparison-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var results = new List<(string Name, bool Passed, string Evidence)>();
        try
        {
            var fixture = CreateFixture(root);
            results.Add(Check("display-only and relative step order", () => VerifyDisplay(fixture)));
            results.Add(Check("conditions, roles, ROI, replacement, and transitive effects", () => VerifyComparison(fixture)));
            results.Add(Check("source identity, sensor, and calibration differences", () => VerifySource(fixture)));
            results.Add(Check("reference folder changes with a shared file name", () => VerifyReferenceFile(fixture)));
            results.Add(Check("bad input, report collisions, and recovery preserve source state", () => VerifyFailureBoundaries(fixture)));
        }
        catch (Exception exception)
        {
            results.Add(("fixture", false, exception.ToString()));
        }

        var passed = results.Count(result => result.Passed);
        File.WriteAllLines(fullReport,
            [$"RecipeComparisonVerification|{(passed == results.Count ? "Pass" : "Fail")}|passed={passed}/{results.Count}",
             $"Evidence directory: {root}",
             ..results.Select(result => $"{(result.Passed ? "PASS" : "FAIL")} | {result.Name} | {result.Evidence}")]);
        Console.WriteLine($"Recipe comparison verification: {passed}/{results.Count} | {fullReport}");
        return passed == results.Count ? 0 : 5;
    }

    private static (bool Passed, string Evidence) VerifyDisplay(Fixture fixture)
    {
        var renameSteps = fixture.Document.Steps.ToArray();
        renameSteps[0] = renameSteps[0] with { Id = renameSteps[0].Id.ToUpperInvariant(), ToolName = "첫 Filter <script>sample</script>" };
        var renamed = fixture.Document with
        {
            Name = "제품 B.ov3d-recipe.json",
            Steps = renameSteps,
            References = [fixture.Document.References[0] with { Name = "라인 기준 이름" }],
            Selections = fixture.Document.Selections!.Select(selection => selection.Id == "roi.base"
                ? selection with { Name = "기준 영역 이름" } : selection).ToArray()
        };
        var names = Compare(fixture, "name-only", renamed);
        var unchanged = Compare(fixture, "unchanged", fixture.Document);
        var ordered = Compare(fixture, "order-only", fixture.Document with
        {
            Steps = [.. fixture.Document.Steps.Take(3), fixture.Document.Steps[4], fixture.Document.Steps[3], ..fixture.Document.Steps.Skip(5)]
        });
        var passed = names.Contains("제품 B", StringComparison.Ordinal)
            && names.Contains("기준 영역 이름", StringComparison.Ordinal)
            && names.Contains("&lt;script&gt;sample&lt;/script&gt;", StringComparison.Ordinal)
            && !names.Contains("<script>", StringComparison.Ordinal)
            && HasRow(names, "name", "STEP.ORIGIN")
            && !HasCategory(names, "impact") && !HasCategory(names, "condition") && !HasCategory(names, "order")
            && !HasCategory(names, "removed") && !HasCategory(names, "added")
            && !Visible(names).Contains("ov3d-recipe.json", StringComparison.OrdinalIgnoreCase)
            && HasRow(ordered, "order", "step.thickness") && HasRow(ordered, "order", "step.independent")
            && !HasCategory(ordered, "condition") && !HasCategory(ordered, "impact")
            && unchanged.Contains("변경 사항이 없습니다", StringComparison.Ordinal);
        return (passed, $"reports={fixture.Root}/name-only.html,order-only.html,unchanged.html");
    }

    private static (bool Passed, string Evidence) VerifyComparison(Fixture fixture)
    {
        var steps = fixture.Document.Steps.ToArray();
        steps[0] = steps[0] with
        {
            Parameters = steps[0].Parameters.Select(parameter => parameter.Name == "KernelSize" ? parameter with { Value = "5" } : parameter).ToArray()
        };
        steps[3] = steps[3] with
        {
            InputEntityIds = [fixture.Document.Source.Id, "roi.base", "roi.measure.alternate"],
            Parameters = steps[3].Parameters.Select(parameter => parameter.Name == "MaximumThickness" ? parameter with { Value = "9.25" } : parameter).ToArray(),
            OutputEnabled = false
        };
        steps[5] = steps[5] with { Id = "step.replacement", OutputEntityId = "out.replacement" };
        var after = fixture.Document with
        {
            Steps = steps,
            Selections = fixture.Document.Selections!.Select(selection => selection.Id == "roi.measure.alternate"
                ? selection with { GridRectangle = new ToolRecipeGridRectangle(2, 1, 2, 3) } : selection).ToArray(),
            References = [fixture.Document.References[0] with { Kind = "changed-reference" }]
        };
        var html = Compare(fixture, "conditions-and-impact", after);
        var visible = Visible(html);
        var passed = HasRow(html, "impact", "step.origin") && HasRow(html, "impact", "step.middle")
            && HasRow(html, "impact", "step.final") && HasRow(html, "impact", "step.thickness")
            && HasRow(html, "common", "step.independent") && !HasRow(html, "impact", "step.independent")
            && ImpactCount(html) == 4
            && HasRow(html, "removed", "step.replaced") && HasRow(html, "added", "step.replacement")
            && !HasCategory(html, "order")
            && HasRow(html, "condition", "roi.measure.alternate") && HasRow(html, "condition", "reference.line")
            && HasRow(html, "connection", "step.thickness") && visible.Contains("측정 영역", StringComparison.Ordinal)
            && visible.Contains("두께 상한", StringComparison.Ordinal) && visible.Contains("10 raw-height", StringComparison.Ordinal)
            && visible.Contains("9.25 raw-height", StringComparison.Ordinal)
            && visible.Contains("X 열 1 · Y 행 2 · 너비 3셀 × 높이 2셀", StringComparison.Ordinal)
            && visible.Contains("사용 안 함", StringComparison.Ordinal)
            && !visible.Contains("roi.measure.alternate", StringComparison.Ordinal)
            && !visible.Contains(fixture.SourceSha, StringComparison.Ordinal)
            && !visible.Contains(fixture.Root, StringComparison.OrdinalIgnoreCase)
            && html.Contains("data-before-sha=", StringComparison.Ordinal);
        return (passed, $"impact={ImpactCount(html)};report={fixture.Root}/conditions-and-impact.html");
    }

    private static (bool Passed, string Evidence) VerifySource(Fixture fixture)
    {
        var prior = fixture.Document with
        {
            Source = fixture.Document.Source with
            {
                SensorId = "sensor.hidden.before",
                MeasurementEvidence = HeightMeasurementEvidence.DeclaredUnit("시편 취득 기록")
                    with { SensorId = "sensor.hidden.before", CalibrationId = "cal.hidden.before" }
            }
        };
        var next = prior with
        {
            Source = prior.Source with
            {
                SensorId = "sensor.hidden.after",
                MeasurementEvidence = prior.Source.MeasurementEvidence! with
                {
                    SensorId = "sensor.hidden.after", CalibrationId = "cal.hidden.after"
                }
            }
        };
        var previousPath = Path.Combine(fixture.Root, "source-before.ov3d-recipe.json");
        ToolRecipeDocumentStore.Save(previousPath, prior);
        var html = Compare(fixture, "source-binding", next, previousPath);
        var visible = Visible(html);
        return (visible.Contains("센서", StringComparison.Ordinal)
            && visible.Contains("Calibration", StringComparison.Ordinal)
            && visible.Contains("다른 Calibration", StringComparison.Ordinal)
            && !visible.Contains("cal.hidden", StringComparison.Ordinal)
            && !visible.Contains("sensor.hidden", StringComparison.Ordinal)
            && ImpactCount(html) == prior.Steps.Count,
            $"impacted={ImpactCount(html)};report={fixture.Root}/source-binding.html");
    }

    private static (bool Passed, string Evidence) VerifyReferenceFile(Fixture fixture)
    {
        var oldReference = new C3DSignedHeightDeltaReference(
            "previous/background.c3d", "source.background", 80, new string('B', 64), 4, 4, "raw-height", fixture.Document.Source.FrameId);
        var movedReference = oldReference with { Path = "next/background.c3d" };
        var changedData = oldReference with { ContentSha256 = new string('C', 64) };
        ToolRecipeDocument WithBackground(C3DSignedHeightDeltaReference value) => fixture.Document with
        {
            Steps = [new ToolRecipeStep("step.background", C3DSignedHeightDeltaRecipePolicy.ToolId, "배경 편차", 1,
                [fixture.Document.Source.Id], "out.delta", C3DSignedHeightDeltaRecipePolicy.ToParameters(value))]
        };
        var previousPath = Path.Combine(fixture.Root, "background-before.ov3d-recipe.json");
        ToolRecipeDocumentStore.Save(previousPath, WithBackground(oldReference));
        var html = Compare(fixture, "reference-file", WithBackground(movedReference), previousPath);
        var dataHtml = Compare(fixture, "reference-data", WithBackground(changedData), previousPath);
        var visible = Visible(html);
        var visibleData = Visible(dataHtml);
        return (visible.Contains("기준 파일", StringComparison.Ordinal)
            && visible.Contains("background.c3d · 이전", StringComparison.Ordinal)
            && visible.Contains("background.c3d · 변경", StringComparison.Ordinal)
            && !visible.Contains("previous/", StringComparison.Ordinal)
            && !visible.Contains("next/", StringComparison.Ordinal)
            && !visible.Contains(new string('B', 64), StringComparison.Ordinal)
            && HasRow(html, "impact", "step.background")
            && visibleData.Contains("기준 파일 데이터", StringComparison.Ordinal)
            && visibleData.Contains("다른 기준 파일 데이터", StringComparison.Ordinal)
            && !visibleData.Contains("background.c3d", StringComparison.Ordinal)
            && !visibleData.Contains(new string('C', 64), StringComparison.Ordinal)
            && HasRow(dataHtml, "impact", "step.background"),
            $"reports={fixture.Root}/reference-file.html,reference-data.html");
    }

    private static (bool Passed, string Evidence) VerifyFailureBoundaries(Fixture fixture)
    {
        var sourcePath = Path.Combine(fixture.Root, fixture.Document.Source.Path);
        var afterPath = Path.Combine(fixture.Root, "order-only.ov3d-recipe.json");
        var docs = new[] { fixture.BeforePath, afterPath, sourcePath };
        var inputHashes = docs.ToDictionary(path => path, Hash);
        var priorItems = Directory.GetFiles(fixture.Root).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existing = Path.Combine(fixture.Root, "name-only.html");
        var existingSha = Hash(existing);
        var invalid = Path.Combine(fixture.Root, "invalid.ov3d-recipe.json");
        File.WriteAllText(invalid, "{\"schemaVersion\":\"unsupported\"}");
        var ambiguous = Path.Combine(fixture.Root, "ambiguous.ov3d-recipe.json");
        File.WriteAllText(ambiguous, File.ReadAllText(fixture.BeforePath)
            .Replace("\"step.final\"", "\"STEP.ORIGIN\"", StringComparison.Ordinal));
        var recovery = Path.Combine(fixture.Root, "recovered.html");
        var mix = RunnerCommandRouter.Run([.. Args(fixture.BeforePath, afterPath, recovery), "--verify-c3d-warpage"]);
        var outputCollision = RunnerCommandRouter.Run(Args(fixture.BeforePath, afterPath, existing));
        var inputCollision = RunnerCommandRouter.Run(Args(fixture.BeforePath, afterPath, afterPath));
        var sourceCollision = RunnerCommandRouter.Run(Args(fixture.BeforePath, afterPath, sourcePath));
        var unsupported = RunnerCommandRouter.Run(Args(fixture.BeforePath, invalid, recovery));
        var duplicate = RunnerCommandRouter.Run(Args(fixture.BeforePath, ambiguous, recovery));
        var noInvalidOutput = !File.Exists(recovery);
        var recovered = RunnerCommandRouter.Run(Args(fixture.BeforePath, afterPath, recovery));
        var newFiles = Directory.GetFiles(fixture.Root).Select(Path.GetFileName).Where(name => !priorItems.Contains(name)).ToArray();
        return (mix == 2 && outputCollision == 4 && inputCollision == 4 && sourceCollision == 4
            && unsupported == 4 && duplicate == 4 && noInvalidOutput && recovered == 0 && File.Exists(recovery)
            && existingSha == Hash(existing) && inputHashes.All(pair => Hash(pair.Key) == pair.Value)
            && newFiles.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(["invalid.ov3d-recipe.json", "ambiguous.ov3d-recipe.json", "recovered.html"]),
            $"mixed={mix};collisions={outputCollision}/{inputCollision}/{sourceCollision};unsupported={unsupported};duplicate={duplicate};recovered={recovered};report={recovery}");
    }

    private static Fixture CreateFixture(string root)
    {
        var source = C3DHeightFieldSnapshot.CreateForVerification("source.internal", 4, 4,
            [50, 51, 52, 53, 51, 52, 53, 54, 52, 53, 54, 55, 53, 54, 55, 56]);
        var rawPath = Path.Combine(root, "시편-A.c3d");
        source.SaveC3D(rawPath);
        var descriptor = new ToolRecipeSource(source.EntityId, "시편 A", "C3D", source.Unit,
            source.FrameId, Path.GetFileName(rawPath), source.ByteLength, source.ContentSha256, source.Width, source.Height);
        var binding = ToolRecipeSelectionSourceBindingVerifier.ReadIdentity(rawPath);
        var baseRoi = new ToolRecipeSelection("roi.base", "상단 기준", ToolRecipeSelectionKinds.GridRectangle, source.EntityId,
            source.FrameId, binding, new ToolRecipeGridRectangle(0, 0, 2, 4), null, null);
        var measure = baseRoi with { Id = "roi.measure", Name = "하단 측정", GridRectangle = new ToolRecipeGridRectangle(2, 0, 2, 4) };
        var alternate = measure with { Id = "roi.measure.alternate", Name = "추가 측정" };
        var polygon = new ToolRecipeSelection("roi.domain", "필터 결과 영역", ToolRecipeSelectionKinds.GridPolygon,
            source.EntityId, source.FrameId,
            new ToolRecipeSelectionSourceBinding("HeightField", new string('D', 64), 4, 4, "out.origin", source.ContentSha256,
                source.Unit, source.FrameId),
            null, null, null, GridPolygon: new ToolRecipeGridPolygon(
                [new(0, 0), new(0, 3), new(3, 3), new(3, 0)]));
        ToolRecipeStep Filter(string id, string name, string input, string output) => new(id, "filter", name, 1, [input], output,
            [new("Method", "Median"), new("KernelSize", "3"), new("MissingValuePolicy", "PreserveMask"), new("BoundaryPolicy", "AvailableNeighbors")]);
        var document = new ToolRecipeDocument(ToolRecipeDocument.CurrentSchemaVersion, "제품 A.ov3d-recipe.json", descriptor,
            [new ToolRecipeReference("reference.line", "라인 기준", "reference-plane")],
            [
                Filter("step.origin", "1차 Filter", source.EntityId, "out.origin"),
                new("step.middle", "grid-polygon-domain", "다각형 영역", 2, ["out.origin", polygon.Id], "out.middle", []),
                new("step.final", "domain-mask", "영역 마스크", 2, [source.EntityId, "out.middle"], "out.final", []),
                new("step.thickness", "thickness", "두께 검사", 3, [source.EntityId, baseRoi.Id, measure.Id], "out.thickness",
                    [new("MinimumThickness", "0"), new("MaximumThickness", "10"), new("MinimumValidSampleCount", "1")]),
                Filter("step.independent", "독립 Filter", source.EntityId, "out.independent"),
                Filter("step.replaced", "같은 이름", source.EntityId, "out.replaced")
            ], [baseRoi, measure, alternate, polygon]);
        var before = Path.Combine(root, "before.ov3d-recipe.json");
        ToolRecipeDocumentStore.Save(before, document);
        return new Fixture(root, before, source.ContentSha256, document);
    }

    private static string Compare(Fixture fixture, string name, ToolRecipeDocument after, string? before = null)
    {
        var afterPath = Path.Combine(fixture.Root, $"{name}.ov3d-recipe.json");
        var outputPath = Path.Combine(fixture.Root, $"{name}.html");
        ToolRecipeDocumentStore.Save(afterPath, after);
        var status = RunnerCommandRouter.Run(Args(before ?? fixture.BeforePath, afterPath, outputPath));
        if (status != 0) throw new InvalidDataException($"Recipe compare exit {status}: {name}");
        return File.ReadAllText(outputPath);
    }

    private static string[] Args(string before, string after, string report) =>
        ["--compare-recipes", before, "--against", after, "--report", report];

    private static string Visible(string html) => WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", ""));
    private static bool HasCategory(string html, string category) => html.Contains($"data-kind=\"{category}\"", StringComparison.Ordinal);
    private static bool HasRow(string html, string category, string entity) =>
        html.Contains($"data-kind=\"{category}\" data-entity=\"{entity}\"", StringComparison.Ordinal);
    private static int ImpactCount(string html) => Regex.Matches(html, "data-kind=\"impact\"").Count;
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static (string, bool, string) Check(string name, Func<(bool Passed, string Evidence)> run)
    {
        try
        {
            var (passed, evidence) = run();
            return (name, passed, evidence);
        }
        catch (Exception exception)
        {
            return (name, false, exception.ToString());
        }
    }

    private sealed record Fixture(string Root, string BeforePath, string SourceSha, ToolRecipeDocument Document);
}
