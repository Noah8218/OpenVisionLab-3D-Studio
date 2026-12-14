using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using Xunit;

namespace OpenVisionLab.ThreeD.Reporting.Tests;

public sealed class ProfileFeatureReportTests : IDisposable
{
    private readonly string root = ReportingTestRoot.Create(nameof(ProfileFeatureReportTests));
    private string Recipe => Path.Combine(root, "recipe.json");
    private string Line => Path.Combine(root, "line.json");
    private string Features => Path.Combine(root, "features.json");
    private string Report => Path.Combine(root, "report.json");

    public void Dispose() => ReportingTestRoot.DeleteBestEffort(root);

    [Fact]
    public void ProfileReviewShowsOnlyFeaturesBoundToTheExactPlan()
    {
        Fixture(x => x < 16 ? 6 : 10);
        SavePlan(new
        {
            mode = "Step", firstSearch = Range(15, 17), firstDirection = "Rising",
            leftFit = Range(3, 14), rightFit = Range(18, 29)
        });
        var review = ProfileReview.Load(Recipe, Line, feature: Features);
        Assert.Equal("Rising", Assert.Single(review.Primary.Candidates).Direction);
        Assert.Equal(4, review.Primary.Feature!.StepHeight, 10);
        Assert.False(File.Exists(Report));
        File.AppendAllText(Line, " ");
        Assert.Throws<InvalidDataException>(() => ProfileReview.Load(Recipe, Line, feature: Features));
    }

    [Theory]
    [InlineData(false, "Rising", 15.5, 4)]
    [InlineData(true, "Falling", 16.5, -4)]
    public void ReversingTheDirectedLineReversesStepHeight(bool reverse, string direction, double distance, double height)
    {
        Fixture(x => x < 16 ? 6 : 10, reverse: reverse);
        var report = Measure(new
        {
            mode = "Step", firstSearch = Range(15, 17), firstDirection = direction,
            leftFit = Range(3, 14), rightFit = Range(18, 29)
        });
        Assert.Equal("Measured", Text(report, "status"));
        Assert.Equal(distance, Value(report, "firstDistance"), 10);
        Assert.Equal(height, Value(report, "stepHeight"), 10);
        Assert.Null(report["width"]);
    }

    [Theory]
    [InlineData("mm", "Measured")]
    [InlineData("raw-height", "IncompatibleUnits")]
    public void BandVGrooveRetainsWidthAndDepthWhenAnglesAreUnavailable(string unit, string angleStatus)
    {
        Fixture(x => Math.Min(10, 6 + Math.Abs(x - 16)), unit, band: true);
        var report = Measure(VGroove());
        Assert.Equal("Measured", Text(report, "status"));
        Assert.Equal(4, Value(report, "depth"), 10);
        Assert.Equal(4, Value(report, "width"), 10);
        Assert.Equal(16, Value(report, "bottomDistance"), 10);
        Assert.Equal(angleStatus, Text(report, "angleStatus"));
        if (unit == "mm")
        {
            Assert.Equal(-45, Value(report, "leftAngleDegrees"), 10);
            Assert.Equal(45, Value(report, "rightAngleDegrees"), 10);
            Assert.Equal(90, Value(report, "openingDegrees"), 10);
        }
        else
        {
            Assert.Null(report["openingDegrees"]);
            Assert.Null(report["leftAngleDegrees"]);
            Assert.Null(report["rightAngleDegrees"]);
        }
        Assert.Equal(Hash(Line), Text(report, "linePlanSha256"));
        Assert.Equal(Hash(Recipe), Text(report, "recipeSha256"));
    }

    [Fact]
    public void TrapezoidReportsTheThresholdWidthSeparatelyFromTheFittedBottomWidth()
    {
        Fixture(x => Math.Min(10, 6 + Math.Max(0, Math.Abs(x - 16) - 2)));
        var report = Measure(new
        {
            mode = "Trapezoid", firstDirection = "Falling", secondDirection = "Rising", includeAngles = true,
            firstSearch = Range(11, 13), secondSearch = Range(19, 21),
            leftFit = Range(10, 13), rightFit = Range(19, 22), bottomFit = Range(15, 17),
            leftReference = Range(2, 9), rightReference = Range(23, 30)
        });
        Assert.Equal("Measured", Text(report, "status"));
        Assert.Equal(8, Value(report, "width"), 10);
        Assert.Equal(4, Value(report, "bottomWidth"), 10);
        Assert.Equal(14, Value(report, "leftBottomDistance"), 10);
        Assert.Equal(18, Value(report, "rightBottomDistance"), 10);
        Assert.Equal(4, Value(report, "depth"), 10);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NeitherDuplicateNorInterveningEdgesCanBecomeAnArbitraryPair(bool duplicate)
    {
        Fixture(x => Math.Min(10, 6 + Math.Min(Math.Abs(x - 10), Math.Abs(x - 22))));
        var report = Measure(new
        {
            mode = "CrossingPair", firstDirection = "Falling", secondDirection = "Rising",
            firstSearch = duplicate ? Range(5, 21) : Range(7, 9), secondSearch = Range(23, 25)
        });
        Assert.Equal("AmbiguousCrossing", Text(report, "status"));
        Assert.Equal(4, report["crossings"]!.AsArray().Count);
        Assert.Equal(duplicate ? 2 : 1, report["firstMatchingCount"]!.GetValue<int>());
        if (!duplicate) Assert.Equal(2, report["interveningCandidateCount"]!.GetValue<int>());
        Assert.Null(report["width"]);
    }

    [Theory]
    [InlineData("missing", "UnsupportedSegment")]
    [InlineData("plateau", "Plateau")]
    [InlineData("parallel", "Parallel")]
    public void IndeterminateSectionKeepsTheRefusalReasonWithoutAComputedDepth(string problem, string status)
    {
        Fixture(x => problem switch
        {
            "missing" when x == 16 => 0,
            "plateau" when x == 15 => 8,
            "parallel" => 8 + Math.Min(2, Math.Abs(x - 16) - 2) / 512d,
            _ => Math.Min(10, 6 + Math.Abs(x - 16))
        });
        var report = Measure(VGroove());
        Assert.Equal(status, Text(report, "status"));
        Assert.Null(report["depth"]);
        Assert.Null(report["openingDegrees"]);
        if (problem == "missing") Assert.Equal(2, report["unsupportedIntervals"]!.AsArray().Count);
    }

    [Fact]
    public void ExactPlanBindingAndRequiredThresholdsSurviveRejectionAndRetry()
    {
        Fixture(x => Math.Min(10, 6 + Math.Abs(x - 16)));
        SavePlan(VGroove());
        var bytes = File.ReadAllBytes(Line);
        File.AppendAllText(Line, " ");
        Assert.Throws<InvalidDataException>(Write);
        File.WriteAllBytes(Line, bytes);
        var data = JsonNode.Parse(File.ReadAllText(Features))!.AsObject();
        data.Remove("maximumFitRms");
        File.WriteAllText(Features, data.ToJsonString());
        Assert.Throws<JsonException>(Write);
        Assert.False(File.Exists(Report));
        var report = Measure(VGroove());
        Assert.Equal("Measured", Text(report, "status"));
        var prior = Hash(Report);
        Assert.Throws<IOException>(Write);
        Assert.Equal(prior, Hash(Report));
    }

    private static object VGroove() => new
    {
        mode = "VGroove", firstDirection = "Falling", secondDirection = "Rising", includeAngles = true,
        firstSearch = Range(12, 15), secondSearch = Range(17, 20), leftFit = Range(12, 15), rightFit = Range(17, 20),
        leftReference = Range(2, 11), rightReference = Range(21, 30)
    };

    private void Write() => ProfileFeatureReport.Write(Features, Line, Recipe, Report);

    private JsonNode Measure(object fields)
    {
        SavePlan(fields);
        Write();
        return JsonNode.Parse(File.ReadAllText(Report))!;
    }

    private void SavePlan(object fields)
    {
        var plan = JsonSerializer.SerializeToNode(fields)!;
        plan["schemaVersion"] = 1;
        plan["linePlanSha256"] = Hash(Line);
        plan["minimumSupport"] = 3;
        plan["maximumFitRms"] = 0.01;
        plan["maximumExtension"] = 3;
        plan["minimumSlopeDifference"] = 0.05;
        plan["includeAngles"] ??= false;
        File.WriteAllText(Features, plan.ToJsonString());
    }

    private void Fixture(Func<int, double> height, string unit = "mm", bool reverse = false, bool band = false)
    {
        const int w = 33, h = 3;
        var values = Enumerable.Range(0, w * h).Select(i => height(i % w)).ToArray();
        var source = C3DHeightFieldSnapshot.CreateForVerification("sample", w, h, values, unit, "fixture.xy");
        source.SaveC3D(Path.Combine(root, "sample.C3D"));
        var descriptor = new ToolRecipeSource(source.EntityId, "input", "C3D", source.Unit, source.FrameId,
            "sample.C3D", source.ByteLength, source.ContentSha256, w, h);
        var region = new ToolRecipeSelection("whole", "area", ToolRecipeSelectionKinds.GridRectangle, source.EntityId,
            source.FrameId, new("C3D", source.ContentSha256, w, h), new(0, 0, h, w), null, null);
        var step = new ToolRecipeStep("stage", "warpage", "Warpage", 2, [source.EntityId, region.Id], "output",
            [new("MaximumPeakToValley", "20"), new("MaximumRms", "1000"), new("MinimumValidSampleCount", "3")]);
        ToolRecipeDocumentStore.Save(Recipe, new(ToolRecipeDocument.CurrentSchemaVersion, "synthetic", descriptor, [], [step], [region]));
        File.WriteAllText(Line, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, sourceEntityId = source.EntityId, frameId = source.FrameId,
            recipeSha256 = Hash(Recipe), sourceSha256 = source.ContentSha256, heightUnit = source.Unit, planarUnit = "mm",
            originX = 0, originY = 0, columnPitch = 1, rowPitch = 1, startX = reverse ? 32 : 0, startY = 1,
            endX = reverse ? 0 : 32, endY = 1, sampleCount = 33, level = 8, allowPartialCoverage = true,
            band = band ? new { width = 2, offsetCount = 3, minimumSupport = 3 } : null
        }));
    }

    private static object Range(int start, int end) => new { start, end };
    private static string Text(JsonNode data, string key) => data[key]!.GetValue<string>();
    private static double Value(JsonNode data, string key) => data[key]!.GetValue<double>();
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
