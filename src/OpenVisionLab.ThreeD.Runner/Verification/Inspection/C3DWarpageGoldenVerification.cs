using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Tools;

internal static class C3DWarpageGoldenVerification
{
    private static readonly C3DGridRoi Roi = new(0, 0, 3, 3);

    public static int Run(string reportPath)
    {
        var fixtures = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath))!, $"warpage-profile-{Guid.NewGuid():N}");
        Directory.CreateDirectory(fixtures);
        var cases = new[]
        {
            Check("best-fit-plane-pass", VerifyBestFitPlane),
            Check("peak-to-valley-fail", VerifyPeakToValleyFailure),
            Check("rms-fail", VerifyRmsFailure),
            Check("outside-grid-error", VerifyInvalidRoi),
            Check("insufficient-valid-samples-error", VerifyInsufficientSamples),
            Check("profile-equal-pv-distinct-signed-distributions", () => VerifyProfiles(fixtures)),
            Check("profile-original-axes-reversed", () => VerifyReversedAxes(fixtures)),
            Check("profile-rectangular-diagonal-keeps-missing-and-excludes-edges", () => VerifyMissing(fixtures)),
            Check("profile-degenerate-global-plane-remains-unmeasured", () => VerifyUnmeasured(fixtures)),
            Check("profile-input-and-output-safety-and-recovery", () => VerifyProfileGuards(fixtures))
        };

        var passed = cases.Count(item => item.Passed);
        var status = passed == cases.Length ? "Pass" : "Fail";
        var lines = new List<string>
        {
            $"C3DWarpageGoldenVerification|{status}|cases={cases.Length}|passed={passed}|failed={cases.Length - passed}",
            "Definition|best-fit-inspection-roi|scalar=declared-raw-height|physicalCalibration=not-inferred"
        };
        lines.AddRange(cases.Select(item => $"Case|{item.Name}|{(item.Passed ? "Pass" : "Fail")}|{Clean(item.Evidence)}"));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
        File.WriteAllLines(reportPath, lines);
        Console.WriteLine($"C3D Warpage golden verification: {status} ({passed}/{cases.Length})");
        return passed == cases.Length ? 0 : 5;
    }

    private static (bool Passed, string Evidence) VerifyBestFitPlane()
    {
        var evaluation = Evaluate(new C3DWarpageAcceptance(0.000001, 0.000001));
        var passed = evaluation.Result.Status == ResultStatus.Pass
            && evaluation.HasMeasurement
            && evaluation.Result.ToolName == C3DWarpageRule.ToolName
            && Approximately(evaluation.PeakToValley, 0.0)
            && Approximately(evaluation.Rms, 0.0)
            && Approximately(evaluation.PlaneSlopeX, 2.0)
            && Approximately(evaluation.PlaneSlopeY, 3.0)
            && evaluation.ValidSampleCount == 9
            && evaluation.Result.Overlays.SingleOrDefault()?.Id == "overlay.c3d-warpage-roi";
        return (passed, Evidence(evaluation));
    }

    private static (bool Passed, string Evidence) VerifyPeakToValleyFailure()
    {
        var values = CreatePlanarValues();
        values[^1] += 0.1;
        var evaluation = Evaluate(new C3DWarpageAcceptance(0.001), values: values);
        var passed = evaluation.Result.Status == ResultStatus.Fail
            && evaluation.HasMeasurement
            && evaluation.PeakToValley > 0.001
            && evaluation.Rms > 0.0;
        return (passed, Evidence(evaluation));
    }

    private static (bool Passed, string Evidence) VerifyRmsFailure()
    {
        var values = CreatePlanarValues();
        values[^1] += 0.1;
        var evaluation = Evaluate(new C3DWarpageAcceptance(1.0, 0.01), values: values);
        var passed = evaluation.Result.Status == ResultStatus.Fail
            && evaluation.HasMeasurement
            && evaluation.PeakToValley < 1.0
            && evaluation.Rms > 0.01;
        return (passed, Evidence(evaluation));
    }

    private static (bool Passed, string Evidence) VerifyInvalidRoi()
    {
        var evaluation = Evaluate(new C3DWarpageAcceptance(1.0), new C3DGridRoi(2, 2, 2, 2));
        var passed = evaluation.Result.Status == ResultStatus.Error
            && !evaluation.HasMeasurement
            && evaluation.PackageResultStatus == "InvalidRoi"
            && evaluation.Result.Overlays.Count == 0;
        return (passed, Evidence(evaluation));
    }

    private static (bool Passed, string Evidence) VerifyInsufficientSamples()
    {
        var evaluation = Evaluate(
            new C3DWarpageAcceptance(1.0),
            values: [double.NaN, double.NaN, double.NaN, 1.0],
            rows: 2,
            columns: 2,
            roi: new C3DGridRoi(0, 0, 2, 2),
            minimumValidSamples: 3);
        var passed = evaluation.Result.Status == ResultStatus.Error
            && !evaluation.HasMeasurement
            && evaluation.PackageResultStatus == "InsufficientData";
        return (passed, Evidence(evaluation));
    }

    private static (bool Passed, string Evidence) VerifyProfiles(string root)
    {
        var roi = new C3DGridRoi(1, 1, 5, 5);
        var zones = new[]
        {
            new FixtureZone("top-row", 1, 1, 1, 5),
            new FixtureZone("center-row", 3, 1, 1, 5)
        };
        var shapes = new[]
        {
            (Name: "convex", Shape: new Func<int, int, double>((r, c) => -(r * r + c * c)), Min: -4d, Max: 4d, Rms: Math.Sqrt(5.6)),
            (Name: "concave", Shape: new Func<int, int, double>((r, c) => r * r + c * c), Min: -4d, Max: 4d, Rms: Math.Sqrt(5.6)),
            (Name: "saddle", Shape: new Func<int, int, double>((r, c) => r * c), Min: -4d, Max: 4d, Rms: 2d),
            (Name: "local-peak", Shape: new Func<int, int, double>((r, c) => r == 0 && c == 0 ? 8d : 0d), Min: -0.32, Max: 7.68,
                Rms: 8d * Math.Sqrt(24) / 25)
        };
        var passed = true;
        var evidence = new List<string>();
        foreach (var shape in shapes)
        {
            var fixture = CreateProfileFixture(root, shape.Name, 7, 7, roi, zones,
                (r, c) => 100 + 2 * c + 3 * r + shape.Shape(r - 3, c - 3));
            using var report = RunProfile(fixture);
            var output = report.RootElement;
            var global = output.GetProperty("global");
            var plane = output.GetProperty("plane");
            var minimum = global.GetProperty("minimum");
            var maximum = global.GetProperty("maximum");
            var first = output.GetProperty("diagonals").GetProperty("topLeftToBottomRight");
            var second = output.GetProperty("diagonals").GetProperty("topRightToBottomLeft");
            var original = output.GetProperty("originalWarpage");
            passed &= FieldEquals(global, "peakToValley", 8)
                && FieldEquals(global, "rms", shape.Rms)
                && FieldEquals(minimum, "signedResidual", shape.Min)
                && FieldEquals(maximum, "signedResidual", shape.Max)
                && FieldEquals(plane, "slopeX", 2)
                && FieldEquals(plane, "slopeY", 3)
                && global.GetProperty("validSampleCount").GetInt32() == 25
                && original.GetProperty("status").GetString() == "Fail"
                && FieldEquals(original, "peakToValley", 8)
                && FieldEquals(original.GetProperty("acceptance"), "maximumPeakToValley", 7)
                && output.GetProperty("sourceSha256").GetString() == fixture.SourceSha
                && ProfileInputsUnchanged(fixture);
            passed &= shape.Name switch
            {
                "convex" => At(maximum, 3, 3) && OnCorner(minimum)
                    && FieldEquals(first[2], "signedResidual", 4) && FieldEquals(second[0], "signedResidual", -4),
                "concave" => At(minimum, 3, 3) && OnCorner(maximum)
                    && FieldEquals(first[2], "signedResidual", -4) && FieldEquals(second[0], "signedResidual", 4),
                "saddle" => (At(maximum, 1, 1) || At(maximum, 5, 5))
                    && (At(minimum, 1, 5) || At(minimum, 5, 1))
                    && FieldEquals(first[0], "signedResidual", 4) && FieldEquals(second[0], "signedResidual", -4),
                _ => At(maximum, 3, 3) && FieldEquals(first[2], "signedResidual", 7.68)
                    && FieldEquals(second[2], "signedResidual", 7.68)
                    && FieldEquals(output.GetProperty("regions")[0], "peakToValley", 0)
                    && FieldEquals(output.GetProperty("regions")[0], "rms", 0.32)
                    && FieldEquals(output.GetProperty("regions")[1], "peakToValley", 8)
            };
            evidence.Add($"{shape.Name}:PV={global.GetProperty("peakToValley")},RMS={global.GetProperty("rms")},"
                + $"min={minimum.GetRawText()},max={maximum.GetRawText()},report={fixture.ReportPath}");
        }

        return (passed, string.Join("; ", evidence));
    }

    private static (bool Passed, string Evidence) VerifyReversedAxes(string root)
    {
        var fixture = CreateProfileFixture(root, "reverse-columns", 7, 7,
            new C3DGridRoi(1, 1, 5, 5), [new FixtureZone("top-row", 1, 1, 1, 5)],
            (row, column) => 100 + 2 * (6 - column) + 3 * row + (row - 3) * (3 - column));
        using var report = RunProfile(fixture);
        var output = report.RootElement;
        var global = output.GetProperty("global");
        var first = output.GetProperty("diagonals").GetProperty("topLeftToBottomRight");
        var second = output.GetProperty("diagonals").GetProperty("topRightToBottomLeft");
        var plane = output.GetProperty("plane");
        var minimum = global.GetProperty("minimum");
        var maximum = global.GetProperty("maximum");
        var passed = FieldEquals(plane, "slopeX", -2) && FieldEquals(plane, "slopeY", 3)
            && FieldEquals(global, "peakToValley", 8)
            && (At(minimum, 1, 1) || At(minimum, 5, 5))
            && (At(maximum, 1, 5) || At(maximum, 5, 1))
            && At(first[0], 1, 1) && At(first[4], 5, 5)
            && At(second[0], 1, 5) && At(second[4], 5, 1)
            && FieldEquals(first[0], "rawHeight", 109) && FieldEquals(second[0], "rawHeight", 109)
            && FieldEquals(first[0], "signedResidual", -4) && FieldEquals(second[0], "signedResidual", 4);
        return (passed, $"slope=({plane.GetProperty("slopeX")},{plane.GetProperty("slopeY")});min={minimum};max={maximum};report={fixture.ReportPath}");
    }

    private static (bool Passed, string Evidence) VerifyMissing(string root)
    {
        var roi = new C3DGridRoi(1, 1, 3, 5);
        var fixture = CreateProfileFixture(root, "rectangular-masked", 5, 7, roi,
            [new FixtureZone("inner-row", 2, 1, 1, 5), new FixtureZone("insufficient", 2, 2, 1, 2)],
            (r, c) => (r == 0 && c == 0) || (r == 4 && c == 6) || (r == 2 && c == 3)
                ? double.NaN : r == 0 ? 999 : 100 + 2 * c + 3 * r);
        using var report = RunProfile(fixture);
        var output = report.RootElement;
        var grid = C3DHeightGrid.Load(fixture.SourcePath, maxRenderedPoints: 0);
        var diagonals = output.GetProperty("diagonals");
        var forward = diagonals.GetProperty("topLeftToBottomRight");
        var reverse = diagonals.GetProperty("topRightToBottomLeft");
        var forwardFull = grid.ReadLineProfile(1, 1, 3, 5, includeMissing: true);
        var reverseFull = grid.ReadLineProfile(1, 5, 3, 1, includeMissing: true);
        var global = output.GetProperty("global");
        var exclusions = output.GetProperty("excludedEdgeCells");
        var innerRow = output.GetProperty("regions")[0];
        var insufficient = output.GetProperty("regions")[1];
        var passed = LegacyProfileMatches(grid.ReadLineProfile(1, 1, 3, 5), forwardFull)
            && LegacyProfileMatches(grid.ReadLineProfile(1, 5, 3, 1), reverseFull)
            && MatchesProfilePath(forward, [(1, 1), (2, 2), (2, 3), (3, 4), (3, 5)])
            && MatchesProfilePath(reverse, [(1, 5), (2, 4), (2, 3), (3, 2), (3, 1)])
            && forwardFull[2].Row == 2 && forwardFull[2].Column == 3 && float.IsNaN(forwardFull[2].RawValue)
            && reverseFull[2].Row == 2 && reverseFull[2].Column == 3 && float.IsNaN(reverseFull[2].RawValue)
            && exclusions.EnumerateObject().All(side => side.Value.GetInt32() == 1)
            && grid.ReadHeightMapValues().Count(double.IsNaN) == 3
            && global.GetProperty("support").GetString() == "partial"
            && global.GetProperty("validSampleCount").GetInt32() == 14
            && global.GetProperty("missingSampleCount").GetInt32() == 1
            && FieldEquals(global, "peakToValley", 0)
            && innerRow.GetProperty("support").GetString() == "partial"
            && innerRow.GetProperty("validSampleCount").GetInt32() == 4
            && FieldEquals(innerRow, "rms", 0)
            && insufficient.GetProperty("validSampleCount").GetInt32() == 1
            && insufficient.GetProperty("missingSampleCount").GetInt32() == 1
            && insufficient.GetProperty("peakToValley").ValueKind == JsonValueKind.Null
            && insufficient.GetProperty("unmeasuredReason").ValueKind == JsonValueKind.String;
        return (passed, $"global={global};insufficient={insufficient};forward={forward};reverse={reverse};report={fixture.ReportPath}");
    }

    private static (bool Passed, string Evidence) VerifyUnmeasured(string root)
    {
        var line = CreateProfileFixture(root, "degenerate-line", 5, 7, new C3DGridRoi(2, 1, 1, 5),
            [new FixtureZone("line", 2, 1, 1, 5)],
            (r, c) => r == 2 && c == 3 ? double.NaN : 100 + 2 * c + 3 * r);
        using var degenerate = RunProfile(line);
        var steep = CreateProfileFixture(root, "steep-plane", 5, 7, new C3DGridRoi(1, 1, 3, 5),
            [new FixtureZone("line", 2, 1, 1, 5)], (r, c) => 100 + 20 * c + 20 * r);
        using var vertical = RunProfile(steep);
        var lineOutput = degenerate.RootElement;
        var steepOutput = vertical.RootElement;
        var lineSample = lineOutput.GetProperty("diagonals").GetProperty("topLeftToBottomRight")[2];
        var passed = lineOutput.GetProperty("originalWarpage").GetProperty("status").GetString() == "Error"
            && lineOutput.GetProperty("plane").ValueKind == JsonValueKind.Null
            && ProfileUnavailable(lineOutput)
            && At(lineSample, 2, 3) && lineSample.GetProperty("missing").GetBoolean()
            && steepOutput.GetProperty("originalWarpage").GetProperty("status").GetString() == "Pass"
            && ProfileUnavailable(steepOutput)
            && steepOutput.GetProperty("global").GetProperty("unmeasuredReason").GetString()!.Contains("normalized Y", StringComparison.Ordinal);
        return (passed, $"degenerate={lineOutput.GetProperty("global")};steep={steepOutput.GetProperty("global")};"
            + $"reports={line.ReportPath},{steep.ReportPath}");
    }

    private static (bool Passed, string Evidence) VerifyProfileGuards(string root)
    {
        var fixture = CreateProfileFixture(root, "recovery", 5, 7, new C3DGridRoi(1, 1, 3, 5),
            [new FixtureZone("valid", 1, 1, 1, 5)], (r, c) => 100 + 2 * c + 3 * r);
        var zone = new FixtureZone("valid", 1, 1, 1, 5);
        var badZones = new Dictionary<string, string>
        {
            ["sha"] = ZonesJson(new string('0', 64), ProfileFrame, [zone]),
            ["frame"] = ZonesJson(fixture.SourceSha, "other.frame", [zone]),
            ["empty"] = ZonesJson(fixture.SourceSha, ProfileFrame, []),
            ["duplicate-id"] = ZonesJson(fixture.SourceSha, ProfileFrame, [zone, zone with { Id = "VALID" }]),
            ["blank-id"] = ZonesJson(fixture.SourceSha, ProfileFrame, [zone with { Id = " " }]),
            ["outside"] = ZonesJson(fixture.SourceSha, ProfileFrame, [zone with { Row = 0 }]),
            ["zero-count"] = ZonesJson(fixture.SourceSha, ProfileFrame, [zone with { RowCount = 0 }]),
            ["oversize-count"] = ZonesJson(fixture.SourceSha, ProfileFrame, [zone with { RowCount = int.MaxValue }]),
            ["unknown-property"] = File.ReadAllText(fixture.ZonesPath).Insert(1, "\"unexpected\":true,"),
            ["duplicate-property"] = File.ReadAllText(fixture.ZonesPath).Insert(1, $"\"frameId\":\"{ProfileFrame}\","),
            ["missing-coordinate"] = File.ReadAllText(fixture.ZonesPath).Replace("\"row\":1,", "", StringComparison.Ordinal)
        };
        var passed = true;
        var evidence = new List<string>();
        foreach (var (name, json) in badZones)
        {
            var path = Path.Combine(fixture.Root, $"invalid-{name}.json");
            var destination = Path.Combine(fixture.Root, $"rejected-{name}.json");
            File.WriteAllText(path, json);
            var code = RunnerCommandRouter.Run(ProfileArgs(fixture.RecipePath, path, destination));
            var rejected = code == 4 && !File.Exists(destination);
            passed &= rejected;
            evidence.Add($"{name}={code}/noOutput={rejected}");
        }

        var recipe = C3DWarpageRecipe.Load(fixture.RecipePath);
        var invalidRecipes = new Dictionary<string, C3DWarpageRecipe>
        {
            ["output-disabled"] = recipe with { OutputEnabled = false },
            ["step-disabled"] = recipe with { Step = recipe.Step with { Enabled = false } },
            ["unit"] = recipe with { Step = recipe.Step with { Unit = "mm" } },
            ["underlying-source-unit"] = recipe with { Source = recipe.Source with { Unit = "mm" } },
            ["outside-source"] = recipe with { Step = recipe.Step with { Roi = new C3DGridRoi(1, 1, 30, 5) } }
        };
        foreach (var (name, badRecipe) in invalidRecipes)
        {
            var path = Path.Combine(fixture.Root, $"invalid-{name}.recipe.json");
            var destination = Path.Combine(fixture.Root, $"rejected-{name}.json");
            badRecipe.Save(path);
            var code = RunnerCommandRouter.Run(ProfileArgs(path, fixture.ZonesPath, destination));
            var rejected = code == 4 && !File.Exists(destination);
            passed &= rejected;
            evidence.Add($"{name}={code}/noOutput={rejected}");
        }

        var existing = Path.Combine(fixture.Root, "existing.json");
        File.WriteAllText(existing, "sentinel");
        var existingCode = RunnerCommandRouter.Run(ProfileArgs(fixture.RecipePath, fixture.ZonesPath, existing));
        var mixing = Path.Combine(fixture.Root, "mixed-output.json");
        var mixedCode = RunnerCommandRouter.Run([.. ProfileArgs(fixture.RecipePath, fixture.ZonesPath, mixing), "--expect-status", "Pass"]);
        var duplicateArgumentCode = RunnerCommandRouter.Run(
            ["--warpage-profile", fixture.RecipePath, "--report", mixing, "--report", mixing]);
        using var report = RunProfile(fixture);
        passed &= existingCode == 4 && File.ReadAllText(existing) == "sentinel"
            && mixedCode == 2 && duplicateArgumentCode == 2 && !File.Exists(mixing)
            && !Directory.EnumerateFiles(fixture.Root, ".warpage-profile-*.tmp").Any()
            && ProfileInputsUnchanged(fixture)
            && FieldEquals(report.RootElement.GetProperty("global"), "peakToValley", 0);
        evidence.Add($"existing={existingCode},mixed={mixedCode},duplicateArgument={duplicateArgumentCode},recovered={fixture.ReportPath}");
        return (passed, string.Join("; ", evidence));
    }

    private const string ProfileFrame = "frame.synthetic-c3d-grid";

    private static ProfileFixture CreateProfileFixture(
        string root, string name, int rows, int columns, C3DGridRoi roi,
        FixtureZone[] zones, Func<int, int, double> measure)
    {
        var directory = Path.Combine(root, name);
        Directory.CreateDirectory(directory);
        var sourcePath = Path.Combine(directory, "source.c3d");
        var recipePath = Path.Combine(directory, "warpage.recipe.json");
        var zonesPath = Path.Combine(directory, "zones.json");
        var reportPath = Path.Combine(directory, "profile.json");
        var values = Enumerable.Range(0, rows)
            .SelectMany(row => Enumerable.Range(0, columns).Select(column => measure(row, column)))
            .ToArray();
        var source = C3DHeightFieldSnapshot.CreateForVerification("source.profile", columns, rows, values);
        source.SaveC3D(sourcePath);
        var recipe = new C3DWarpageRecipe(
            C3DWarpageRecipe.SupportedRecipeType, "1.0",
            new HeightDeviationRecipeSource(source.EntityId, "Profile synthetic data", Path.GetFileName(sourcePath), "raw-height"),
            new C3DWarpageStep("step.profile", source.EntityId, "roi.profile",
                C3DWarpageRecipe.BestFitInspectionRoiReferenceMode, roi, new C3DWarpageAcceptance(7, 5), "raw-height", ProfileFrame));
        recipe.Save(recipePath);
        File.WriteAllText(zonesPath, ZonesJson(source.ContentSha256, ProfileFrame, zones));
        return new ProfileFixture(directory, sourcePath, recipePath, zonesPath, reportPath, source.ContentSha256,
            Hash(recipePath), Hash(zonesPath));
    }

    private static string ZonesJson(string sourceSha256, string frameId, FixtureZone[] regions) =>
        JsonSerializer.Serialize(new { sourceSha256, frameId, regions }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

    private static string[] ProfileArgs(string recipePath, string zonesPath, string reportPath) =>
        ["--warpage-profile", recipePath, "--zones", zonesPath, "--report", reportPath];

    private static JsonDocument RunProfile(ProfileFixture fixture)
    {
        var code = RunnerCommandRouter.Run(ProfileArgs(fixture.RecipePath, fixture.ZonesPath, fixture.ReportPath));
        if (code != 0)
        {
            throw new InvalidDataException($"Warpage profile returned {code}: {fixture.Root}");
        }

        return JsonDocument.Parse(File.ReadAllBytes(fixture.ReportPath));
    }

    private static bool ProfileInputsUnchanged(ProfileFixture fixture) =>
        Hash(fixture.SourcePath) == fixture.SourceSha && Hash(fixture.RecipePath) == fixture.RecipeSha
        && Hash(fixture.ZonesPath) == fixture.ZonesSha;

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static bool FieldEquals(JsonElement element, string field, double expected) =>
        element.GetProperty(field).TryGetDouble(out var value) && Approximately(value, expected);

    private static bool At(JsonElement element, int row, int column) =>
        element.GetProperty("row").GetInt32() == row && element.GetProperty("column").GetInt32() == column;

    private static bool OnCorner(JsonElement element) =>
        element.GetProperty("row").GetInt32() is 1 or 5 && element.GetProperty("column").GetInt32() is 1 or 5;

    private static bool LegacyProfileMatches(HeightGridPoint[] legacy, HeightGridPoint[] full) =>
        legacy.SequenceEqual(full.Where(point => float.IsFinite(point.RawValue)));

    private static bool MatchesProfilePath(JsonElement profile, (int Row, int Column)[] expected) =>
        profile.GetArrayLength() == expected.Length
        && expected.Select((cell, index) => At(profile[index], cell.Row, cell.Column)).All(matches => matches)
        && profile[2].GetProperty("missing").GetBoolean()
        && profile[2].GetProperty("rawHeight").ValueKind == JsonValueKind.Null
        && profile[2].GetProperty("signedResidual").ValueKind == JsonValueKind.Null
        && profile.EnumerateArray().Where((_, index) => index != 2)
            .All(point => !point.GetProperty("missing").GetBoolean() && FieldEquals(point, "signedResidual", 0));

    private static bool ProfileUnavailable(JsonElement report) =>
        report.GetProperty("global").GetProperty("peakToValley").ValueKind == JsonValueKind.Null
        && report.GetProperty("global").GetProperty("unmeasuredReason").ValueKind == JsonValueKind.String
        && report.GetProperty("regions")[0].GetProperty("peakToValley").ValueKind == JsonValueKind.Null
        && report.GetProperty("diagonals").EnumerateObject()
            .SelectMany(diagonal => diagonal.Value.EnumerateArray())
            .All(point => point.GetProperty("signedResidual").ValueKind == JsonValueKind.Null
                && point.GetProperty("rawHeight").ValueKind
                    == (point.GetProperty("missing").GetBoolean() ? JsonValueKind.Null : JsonValueKind.Number));

    private sealed record FixtureZone(string Id, int Row, int Column, int RowCount, int ColumnCount);

    private sealed record ProfileFixture(string Root, string SourcePath, string RecipePath, string ZonesPath,
        string ReportPath, string SourceSha, string RecipeSha, string ZonesSha);

    private static C3DWarpageEvaluation Evaluate(
        C3DWarpageAcceptance acceptance,
        C3DGridRoi? roi = null,
        IReadOnlyList<double>? values = null,
        int rows = 3,
        int columns = 3,
        int minimumValidSamples = 3) =>
        C3DWarpageRule.Evaluate(new C3DWarpageInput(
            "source.synthetic-c3d-warpage",
            rows,
            columns,
            values ?? CreatePlanarValues(),
            roi ?? Roi,
            acceptance,
            "raw-height",
            "frame.synthetic-c3d-grid",
            minimumValidSamples));

    private static double[] CreatePlanarValues()
    {
        var values = new double[9];
        for (var row = 0; row < 3; row++)
        {
            for (var column = 0; column < 3; column++)
            {
                values[row * 3 + column] = 2.0 * column + 3.0 * row + 5.0;
            }
        }

        return values;
    }

    private static VerificationCase Check(string name, Func<(bool Passed, string Evidence)> verify)
    {
        try
        {
            var result = verify();
            return new VerificationCase(name, result.Passed, result.Evidence);
        }
        catch (Exception exception)
        {
            return new VerificationCase(name, false, $"unexpected {exception.GetType().Name}: {exception.Message}");
        }
    }

    private static bool Approximately(double actual, double expected, double tolerance = 1e-9) =>
        double.IsFinite(actual) && Math.Abs(actual - expected) <= tolerance;

    private static string Evidence(C3DWarpageEvaluation evaluation) =>
        $"status={evaluation.Result.Status},hasMeasurement={evaluation.HasMeasurement},packageStatus={evaluation.PackageResultStatus},error={evaluation.PackageErrorCode},peakToValley={Format(evaluation.PeakToValley)},rms={Format(evaluation.Rms)},minimumResidual={Format(evaluation.MinimumResidual)},maximumResidual={Format(evaluation.MaximumResidual)},valid={evaluation.ValidSampleCount}";

    private static string Format(double value) => value.ToString("F6", CultureInfo.InvariantCulture);
    private static string Clean(string value) => value.Replace('|', '/').Replace('\r', ' ').Replace('\n', ' ');
    private sealed record VerificationCase(string Name, bool Passed, string Evidence);
}
