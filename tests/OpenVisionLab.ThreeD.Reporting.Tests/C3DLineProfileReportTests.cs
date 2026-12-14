using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using OpenVisionLab.Vision3D.FeatureExtraction;
using Xunit;

namespace OpenVisionLab.ThreeD.Reporting.Tests;

public sealed class C3DLineProfileReportTests : IDisposable
{
    private readonly string root = ReportingTestRoot.Create(nameof(C3DLineProfileReportTests));
    private string Recipe => Path.Combine(root, "recipe.json");
    private string Plan => Path.Combine(root, "plan.json");
    private string Output => Path.Combine(root, "profile.csv");

    public void Dispose() => ReportingTestRoot.DeleteBestEffort(root);

    [Fact]
    public void DraftAndSavedPlanUseTheSameDirectedBandAcrossDistinctRawSources()
    {
        CreateSource();
        var draft = ProfileReview.Open(Recipe);
        Assert.Null(draft.Line);
        var line = new C3DLineProfileReport.ViewerLine(1, 4, 1, 0, 5, 9, true, new(2, 3, 2));
        var comparison = Path.Combine(root, "repeat.C3D");
        C3DHeightFieldSnapshot.CreateForVerification("repeat", 5, 3, Enumerable.Repeat(20d, 15).ToArray()).SaveC3D(comparison);
        var before = ProfileReview.LoadDraft(Recipe, draft, line, comparison);
        Assert.False(File.Exists(Plan));
        Assert.False(File.Exists(Output));
        var hash = ProfileReview.Save(Plan, Recipe, draft, line);
        Assert.Equal(before.PlanHash, hash);
        Assert.Equal(line, ProfileReview.Open(Recipe, Plan, hash).Line);
        var after = ProfileReview.Load(Recipe, Plan, comparison, expectedHash: hash);
        Assert.Equal("PartialCoverage", after.Primary.Status);
        Assert.Empty(after.Primary.Candidates);
        Assert.Equal(before.Primary.Samples.ToArray(), after.Primary.Samples.ToArray());
        Assert.True(after.Primary.Samples[1] is { X: 3, Y: 1, SupportCount: 2, SegmentSupportCount: 2, FromPreviousSupported: false });
        Assert.NotEqual(after.Source.ContentSha256, after.ComparisonSource!.ContentSha256);
        Assert.Equal("Measured", after.Comparison!.Status);
        Assert.All(after.Comparison.Samples, sample =>
        {
            var other = after.Primary.Samples[sample.Index];
            Assert.Equal((other.X, other.Y, other.Distance), (sample.X, sample.Y, sample.Distance));
            Assert.Equal(20d, sample.Z!.Value, 8);
        });
        File.AppendAllText(Plan, " ");
        Assert.Throws<InvalidDataException>(() => ProfileReview.Load(Recipe, Plan, expectedHash: hash));
        Assert.Throws<InvalidDataException>(() => ProfileReview.Open(Recipe, Plan, hash));
    }

    [Fact]
    public void RejectsWrongDimensionsChangedRecipeAndRawComparisonOnPhysicalGrid()
    {
        CreateSource();
        var draft = ProfileReview.Open(Recipe);
        var line = new C3DLineProfileReport.ViewerLine(0, 0, 2, 4, 5, 7, true, null);
        var other = Path.Combine(root, "wrong.C3D");
        C3DHeightFieldSnapshot.CreateForVerification("other", 3, 5, Enumerable.Repeat(10d, 15).ToArray()).SaveC3D(other);
        Assert.Throws<InvalidDataException>(() => ProfileReview.LoadDraft(Recipe, draft, line, other));
        var trace = ProfileReview.LoadDraft(Recipe, draft, line).Primary;
        Assert.True(trace.Samples[3] is { Status: "MissingHeight", Z: null });
        WritePlan(Recipe, 0, 0, 12, 8, 5, 7, partial: true);
        Assert.Throws<InvalidDataException>(() => ProfileReview.Load(Recipe, Plan, Path.Combine(root, "input.C3D")));
        File.AppendAllText(Recipe, " ");
        Assert.Throws<InvalidDataException>(() => ProfileReview.LoadDraft(Recipe, draft, line));
        Assert.Throws<InvalidDataException>(() => ProfileReview.Save(Path.Combine(root, "new.json"), Recipe, draft, line));
    }

    [Theory]
    [InlineData(0, 0, 2, 2, HeightMapLineProfileStatus.Measured)]
    [InlineData(2, 2, 0, 0, HeightMapLineProfileStatus.Measured)]
    [InlineData(0, 0, 0, 4, HeightMapLineProfileStatus.Measured)]
    [InlineData(2, 0, 0, 0, HeightMapLineProfileStatus.Measured)]
    [InlineData(0, 0, 2, 4, HeightMapLineProfileStatus.PartialCoverage)]
    [InlineData(2, 4, 0, 0, HeightMapLineProfileStatus.PartialCoverage)]
    public void ViewerPlanPreservesExactNodesAndScaleWithoutExecuting(int rowA, int columnA, int rowB, int columnB,
        HeightMapLineProfileStatus expected)
    {
        CreateSource();
        var source = ToolRecipeDocumentStore.Load(Recipe, out _).Source;
        var grid = new C3DLineProfileReport.ProfileGrid(source.Id, source.FrameId, source.Unit, "mm", -1, 2, 3, 4);
        var line = new C3DLineProfileReport.ViewerLine(rowA, columnA, rowB, columnB, 5, 7, true, new(0, 1, 1));
        var sha = C3DLineProfileReport.SaveViewerPlan(Plan, Recipe, source.ContentSha256!, grid, line);
        Assert.Equal(line, C3DLineProfileReport.OpenViewerPlan(Plan, Recipe, source.ContentSha256!, grid, sha));
        Assert.False(File.Exists(Output));
        Assert.Equal(expected, C3DLineProfileReport.Write(Plan, Recipe, Output));
        var rows = Rows();
        Assert.Equal(5, rows.Length);
        // On the longer diagonal one sample interpolates row 1.5 at column 3, adjacent to missing (1,3).
        if (expected == HeightMapLineProfileStatus.PartialCoverage)
            Assert.Equal("MissingHeight", rows[rowA == 0 ? 3 : 1][5]);
        Assert.Equal((-1 + 3 * columnA, 2 + 4 * rowA), (int.Parse(rows[0][1], CultureInfo.InvariantCulture), int.Parse(rows[0][2], CultureInfo.InvariantCulture)));
        Assert.Equal((-1 + 3 * columnB, 2 + 4 * rowB), (int.Parse(rows[^1][1], CultureInfo.InvariantCulture), int.Parse(rows[^1][2], CultureInfo.InvariantCulture)));
        Assert.Equal(sha, rows[0][25]);
    }

    [Fact]
    public void ViewerPlanRejectsStaleScaleUnknownCellsAndChangedSourcesBeforePublication()
    {
        CreateSource();
        var source = ToolRecipeDocumentStore.Load(Recipe, out _).Source;
        var grid = new C3DLineProfileReport.ProfileGrid(source.Id, source.FrameId, source.Unit, "mm", 0, 0, 3, 4);
        var line = new C3DLineProfileReport.ViewerLine(1, 0, 1, 4, 5, 7, true, new(8, 3, 2));
        string Save(C3DLineProfileReport.ViewerLine value) =>
            C3DLineProfileReport.SaveViewerPlan(Plan, Recipe, source.ContentSha256!, grid, value);
        Assert.Throws<InvalidDataException>(() => Save(line with { FirstRow = -1 }));
        Assert.Throws<InvalidDataException>(() => Save(line with { FirstColumn = 3 }));
        Assert.Throws<InvalidDataException>(() => Save(line with { FirstColumn = 4 }));
        Assert.Throws<InvalidDataException>(() => Save(line with { Band = new(8, 3, 4) }));
        Assert.Throws<InvalidDataException>(() => Save(line with { SampleCount = 1 }));
        Assert.Throws<InvalidDataException>(() => C3DLineProfileReport.SaveViewerPlan(Plan, Recipe, "foreign", grid, line));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            C3DLineProfileReport.SaveViewerPlan(Plan, Recipe, source.ContentSha256!, grid with { ColumnPitch = 0 }, line));
        Assert.False(File.Exists(Plan));
        var hash = Save(line);
        Assert.Throws<IOException>(() => Save(line));
        foreach (var other in new[] { grid with { PlanarUnit = "um" }, grid with { RowPitch = 1 }, grid with { OriginY = 1 } })
            Assert.Throws<InvalidDataException>(() => C3DLineProfileReport.OpenViewerPlan(Plan, Recipe, source.ContentSha256!, other));
        var original = File.ReadAllText(Plan);
        var edited = JsonNode.Parse(original)!;
        edited["startX"] = 0.1;
        File.WriteAllText(Plan, edited.ToJsonString());
        Assert.Throws<InvalidDataException>(() => C3DLineProfileReport.OpenViewerPlan(Plan, Recipe, source.ContentSha256!, grid));
        edited["startX"] = 3;
        File.WriteAllText(Plan, edited.ToJsonString());
        Assert.Throws<InvalidDataException>(() => C3DLineProfileReport.OpenViewerPlan(Plan, Recipe, source.ContentSha256!, grid, hash));
        edited.AsObject().Remove("rowPitch");
        File.WriteAllText(Plan, edited.ToJsonString());
        Assert.Throws<JsonException>(() => C3DLineProfileReport.OpenViewerPlan(Plan, Recipe, source.ContentSha256!, grid));
        File.WriteAllText(Plan, original);
        Assert.Equal(line, C3DLineProfileReport.OpenViewerPlan(Plan, Recipe, source.ContentSha256!, grid, hash));
        Assert.Equal(HeightMapLineProfileStatus.PartialCoverage, C3DLineProfileReport.Write(Plan, Recipe, Output));
        Assert.Equal("2", Rows()[3][30]);
    }

    [Fact]
    public void ExistingThicknessCouponRowMatchesTheOriginalGridAtEveryColumn()
    {
        // The original one-row Cross-section Dimensions fixture spans columns 80 to 1200 on row 400.
        var recipe = CouponRecipe();
        var document = ToolRecipeDocumentStore.Load(recipe);
        var file = Path.Combine(Path.GetDirectoryName(recipe)!, document.Source.Path);
        var expected = C3DHeightGrid.Load(file, maxRenderedPoints: 0).ReadLineProfile(400, 80, 400, 1200, includeMissing: true);
        WritePlan(recipe, 80, 400, 1200, 400, 1121, 105, grid: true);
        Assert.Equal(HeightMapLineProfileStatus.Measured, C3DLineProfileReport.Write(Plan, recipe, Output));
        var rows = Rows();
        Assert.Equal(expected.Length, rows.Length);
        for (var i = 0; i < rows.Length; i++)
        {
            Assert.Equal(expected[i].Column, int.Parse(rows[i][1], CultureInfo.InvariantCulture));
            Assert.Equal((double)expected[i].RawValue, double.Parse(rows[i][4], CultureInfo.InvariantCulture));
        }

        static string CouponRecipe([CallerFilePath] string file = "") => Path.GetFullPath(
            "../../3D/Samples/ThicknessCouponV1/inspection-recipe.ov3d-recipe.json", Path.GetDirectoryName(file)!);
    }

    [Theory]
    [InlineData(false, "1", "13", "상승")]
    [InlineData(true, "13", "1", "하강")]
    public void AnisotropicDiagonalPreservesDirectedPositionsAndLevelCrossings(bool reverse, string first, string last, string direction)
    {
        CreateSource();
        WritePlan(Recipe, reverse ? 6 : 0, reverse ? 8 : 0, reverse ? 0 : 6, reverse ? 0 : 8, 5, 7);
        Assert.Equal(HeightMapLineProfileStatus.Measured, C3DLineProfileReport.Write(Plan, Recipe, Output));
        var rows = Rows();
        Assert.Equal(new[] { "0", "2.5", "5", "7.5", "10" }, rows.Select(r => r[3]));
        Assert.Equal(first, rows[0][4]);
        Assert.Equal(last, rows[^1][4]);
        Assert.Equal(reverse ? "10" : "4", rows[1][4]);
        Assert.Equal(("3", "4", "7"), (rows[2][1], rows[2][2], rows[2][4]));
        var html = Path.Combine(root, "profile.html");
        C3DLineProfileReport.Write(Plan, Recipe, html);
        Assert.Contains($"{direction} · A에서 5 mm · (3, 4)", File.ReadAllText(html));
        Assert.Contains("기준 초과 길이 5 mm", File.ReadAllText(html));
        Assert.Contains("높이 (raw-height)", File.ReadAllText(html));
        Assert.Throws<IOException>(() => C3DLineProfileReport.Write(Plan, Recipe, Output));
    }

    [Fact]
    public void VerticalUsesRowPitchAndIncreasesYFromFirstToLast()
    {
        CreateSource();
        WritePlan(Recipe, 0, 0, 0, 8, 3, 6);
        C3DLineProfileReport.Write(Plan, Recipe, Output);
        var rows = Rows();
        Assert.Equal(new[] { "0", "4", "8" }, rows.Select(r => r[2]));
        Assert.Equal(new[] { "1", "6", "11" }, rows.Select(r => r[4]));
    }

    [Theory]
    [InlineData(false, HeightMapLineProfileStatus.InsufficientCoverage, "")]
    [InlineData(true, HeightMapLineProfileStatus.PartialCoverage, "0")]
    public void MissingCellBetweenValidStationsBlocksThatSegmentAndItsCrossing(
        bool partial, HeightMapLineProfileStatus status, string above)
    {
        CreateSource();
        WritePlan(Recipe, 0, 4, 12, 4, 3, 9, partial);
        Assert.Equal(status, C3DLineProfileReport.Write(Plan, Recipe, Output));
        var rows = Rows();
        Assert.Equal(new[] { "6", "8", "10" }, rows.Select(r => r[4]));
        Assert.Equal(new[] { "", "True", "False" }, rows.Select(r => r[6]));
        Assert.Equal(("3", "1", "6", "12"), (rows[0][8], rows[0][9], rows[0][10], rows[0][11]));
        Assert.Equal(above, rows[0][13]);
        var html = Path.Combine(root, "profile.html");
        C3DLineProfileReport.Write(Plan, Recipe, html);
        Assert.Contains(partial ? "교차점 · 0개" : "기준 높이 대조 보류", File.ReadAllText(html));
        Assert.Contains("<strong>단절</strong>", File.ReadAllText(html));
    }

    [Fact]
    public void MissingStationsStayEmptyAndPartialCannotInventAnUnsupportedMeasurement()
    {
        CreateSource();
        WritePlan(Recipe, 6, 4, 12, 4, 3, 9, partial: true);
        Assert.Equal(HeightMapLineProfileStatus.InsufficientCoverage, C3DLineProfileReport.Write(Plan, Recipe, Output));
        var rows = Rows();
        Assert.Equal(("", "MissingHeight", "False"), (rows[1][4], rows[1][5], rows[1][6]));
        Assert.Equal("", rows[1][13]);
    }

    [Fact]
    public void RejectsChangedSourceAndRecipeOrInvalidPlanBeforeWritingAndAllowsCorrectedRetry()
    {
        CreateSource();
        WritePlan(Recipe, 0, 0, 6, 8, 3, 7);
        var original = File.ReadAllText(Plan);
        void Write() => C3DLineProfileReport.Write(Plan, Recipe, Output);
        foreach (var key in new[] { "sourceEntityId", "sourceSha256", "recipeSha256", "frameId", "heightUnit", "planarUnit" })
        {
            var change = JsonNode.Parse(original)!;
            change[key] = "other";
            File.WriteAllText(Plan, change.ToJsonString());
            Assert.Throws<InvalidDataException>(Write);
        }
        foreach (var (key, value) in new[] { ("sampleCount", 1), ("sampleCount", 65537), ("columnPitch", 0), ("endX", 13) })
        {
            var change = JsonNode.Parse(original)!;
            change[key] = value;
            File.WriteAllText(Plan, change.ToJsonString());
            Assert.ThrowsAny<ArgumentException>(Write);
        }
        var incomplete = JsonNode.Parse(original)!.AsObject();
        incomplete.Remove("startX");
        File.WriteAllText(Plan, incomplete.ToJsonString());
        Assert.Throws<JsonException>(Write);
        File.WriteAllText(Plan, original);
        var path = Path.Combine(root, "input.C3D");
        var source = File.ReadAllBytes(path);
        var changed = source.ToArray();
        changed[^1] ^= 1;
        File.WriteAllBytes(path, changed);
        Assert.Throws<InvalidDataException>(Write);
        Assert.False(File.Exists(Output));
        File.WriteAllBytes(path, source);
        Write();
        Assert.Equal(3, Rows().Length);
    }

    [Fact]
    public void ZeroWidthDelegatesToTheOriginalLineAndPreservesColumnsAndGaps()
    {
        CreateSource();
        WritePlan(Recipe, 0, 4, 12, 4, 5, 7, partial: true);
        C3DLineProfileReport.Write(Plan, Recipe, Output);
        var original = Rows();
        Assert.All(original, row => Assert.Equal(27, row.Length));
        AddBand(0, 1, 1);
        var next = Path.Combine(root, "band.csv");
        C3DLineProfileReport.Write(Plan, Recipe, next);
        var band = File.ReadLines(next).Skip(1).Select(line => line.Split(',')).ToArray();
        Assert.Equal(original.Length, band.Length);
        for (var i = 0; i < original.Length; i++)
        {
            Assert.Equal(original[i][..25], band[i][..25]); // Changing the plan changes its digest.
            Assert.Equal(new[] { "0", "1", "1" }, band[i][27..30]);
            Assert.Equal(original[i][4] == "" ? "0" : "1", band[i][30]);
        }
    }

    [Theory]
    [InlineData(true, HeightMapLineProfileStatus.PartialCoverage)]
    [InlineData(false, HeightMapLineProfileStatus.InsufficientCoverage)]
    public void MeansRemainVisibleButChangingOffsetSupportCannotCreateACrossing(
        bool partial, HeightMapLineProfileStatus expected)
    {
        CreateSource();
        WritePlan(Recipe, 0, 4, 12, 4, 5, 9, partial);
        AddBand(8, 3, 2);
        Assert.Equal(expected, C3DLineProfileReport.Write(Plan, Recipe, Output));
        var rows = Rows();
        Assert.Equal(new[] { "6", "7", "8", "9", "10" }, rows.Select(r => r[4]));
        Assert.Equal(new[] { "", "True", "True", "False", "False" }, rows.Select(r => r[6]));
        Assert.Equal(new[] { "3", "3", "3", "2", "3" }, rows.Select(r => r[30]));
        Assert.Equal(new[] { "", "3", "3", "2", "2" }, rows.Select(r => r[31]));
        Assert.Equal(("0x5", "0x5", "[-4;0;4]"), (rows[3][32], rows[3][33], rows[3][34]));
        Assert.Equal("6", rows[0][10]);
        Assert.Equal(partial ? "0" : "", rows[0][13]);
        var html = Path.Combine(root, "band.html");
        C3DLineProfileReport.Write(Plan, Recipe, html);
        var page = File.ReadAllText(html);
        Assert.Contains("폭 8 mm · 측정선 3개 · 최소 2개", page);
        Assert.Contains("<strong>단절</strong><br>연속 2개", page);
        Assert.DoesNotContain("상승 ·", page);
    }

    [Fact]
    public void AnisotropicDiagonalUsesNativeDistanceInEitherDirection()
    {
        CreateSource();
        WritePlan(Recipe, 1, 2, 4, 6, 3, 6);
        AddBand(2, 2, 2);
        Assert.Equal(HeightMapLineProfileStatus.Measured, C3DLineProfileReport.Write(Plan, Recipe, Output));
        var forward = Rows();
        Assert.Equal(new[] { "0", "2.5", "5" }, forward.Select(r => r[3]));
        WritePlan(Recipe, 4, 6, 1, 2, 3, 6);
        AddBand(2, 2, 2);
        var next = Path.Combine(root, "reverse.csv");
        C3DLineProfileReport.Write(Plan, Recipe, next);
        var reverse = File.ReadLines(next).Skip(1).Reverse().Select(line => line.Split(',')).ToArray();
        for (var i = 0; i < forward.Length; i++)
        {
            Assert.Equal(forward[i][1..3], reverse[i][1..3]);
            Assert.Equal(double.Parse(forward[i][4], CultureInfo.InvariantCulture),
                double.Parse(reverse[i][4], CultureInfo.InvariantCulture), 10);
        }
    }

    [Fact]
    public void InvalidBandOrShiftedLineOutsideGridProducesNoFileBeforeValidRetry()
    {
        CreateSource();
        WritePlan(Recipe, 3, 0, 3, 8, 3, 7);
        void Write() => C3DLineProfileReport.Write(Plan, Recipe, Output);
        foreach (var (width, count, min) in new[] { (0, 2, 1), (6, 1, 1), (6, 3, 0), (6, 3, 4), (8, 3, 3), (6, 65, 1) })
        {
            AddBand(width, count, min);
            Assert.ThrowsAny<ArgumentException>(Write);
            Assert.False(File.Exists(Output));
        }
        AddBand(6, 3, 3);
        Write();
        Assert.Equal(new[] { "2", "7", "12" }, Rows().Select(r => r[4]));
    }

    private void AddBand(int width, int offsetCount, int minimumSupport)
    {
        var json = JsonNode.Parse(File.ReadAllText(Plan))!;
        json["band"] = JsonSerializer.SerializeToNode(new { width, offsetCount, minimumSupport });
        File.WriteAllText(Plan, json.ToJsonString());
    }

    private string[][] Rows() => File.ReadLines(Output).Skip(1).Select(line => line.Split(',')).ToArray();

    private void CreateSource()
    {
        var snapshot = C3DHeightFieldSnapshot.CreateForVerification("source", 5, 3,
            [1, 2, 3, 4, 5, 6, 7, 8, 0, 10, 11, 12, 13, 14, 15]);
        snapshot.SaveC3D(Path.Combine(root, "input.C3D"));
        var source = new ToolRecipeSource(snapshot.EntityId, "input", "C3D", snapshot.Unit, snapshot.FrameId,
            "input.C3D", snapshot.ByteLength, snapshot.ContentSha256, 5, 3);
        var roi = new ToolRecipeSelection("region", "region", ToolRecipeSelectionKinds.GridRectangle, source.Id,
            source.FrameId, new("C3D", snapshot.ContentSha256, 5, 3), new(0, 0, 3, 5), null, null);
        var step = new ToolRecipeStep("stage", "warpage", "measure", 2, [source.Id, roi.Id], "output",
            [new("MaximumPeakToValley", "20"), new("MaximumRms", "1000"), new("MinimumValidSampleCount", "3")]);
        ToolRecipeDocumentStore.Save(Recipe, new(ToolRecipeDocument.CurrentSchemaVersion, "test", source, [], [step], [roi]));
    }

    private void WritePlan(string recipe, int startX, int startY, int endX, int endY, int sampleCount, int level,
        bool partial = false, bool grid = false)
    {
        var source = ToolRecipeDocumentStore.Load(recipe, out var recipeSha256).Source;
        File.WriteAllText(Plan, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, recipeSha256, sourceSha256 = source.ContentSha256,
            sourceEntityId = source.Id, frameId = source.FrameId, heightUnit = source.Unit,
            planarUnit = grid ? "grid-index" : "mm", originX = 0, originY = 0,
            columnPitch = grid ? 1 : 3, rowPitch = grid ? 1 : 4, startX, startY, endX, endY, sampleCount, level,
            allowPartialCoverage = partial
        }));
    }
}
