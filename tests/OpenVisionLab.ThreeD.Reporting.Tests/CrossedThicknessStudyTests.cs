using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using Xunit;

namespace OpenVisionLab.ThreeD.Reporting.Tests;

public sealed class CrossedThicknessStudyTests
{
    [Fact]
    public void PlanAssignsEveryCombinationExactlyOncePerRound()
    {
        var root = Directory.CreateTempSubdirectory("crossed-plan-").FullName;
        var plan = Path.Combine(root, "plan.csv");
        CrossedThicknessStudy.Create(plan, ["A", "B"], ["P1", "P2", "P3"], 3);
        var rows = File.ReadLines(plan).Skip(1).Select(line => line.Split(',')).ToArray();
        Assert.Equal(18, rows.Length);
        Assert.Equal(18, rows.Select(row => row[4]).Distinct().Count());
        foreach (var round in rows.Chunk(6))
        {
            Assert.Single(round.Select(row => row[3]).Distinct());
            Assert.Equal(6, round.Select(row => (row[1], row[2])).Distinct().Count());
        }
        Assert.Throws<IOException>(() => CrossedThicknessStudy.Create(plan, ["A", "B"], ["P1", "P2"], 2));
        Assert.Throws<FormatException>(() => CrossedThicknessStudy.Create(plan, ["A", "a"], ["P1", "P2"], 2));
        Assert.Throws<FormatException>(() => CrossedThicknessStudy.Create(plan, ["A", "=1"], ["P1", "P2"], 2));
    }

    [Fact]
    public void ReviewChecksSourceAndSequenceAndKeepsZeroWithoutPoolingParts()
    {
        var root = Directory.CreateTempSubdirectory("crossed-review-").FullName;
        var plan = Path.Combine(root, "plan.csv");
        var study = Path.Combine(root, "study.json");
        var output = Path.Combine(root, "review.html");
        CrossedThicknessStudy.Create(plan, ["A", "B"], ["P1", "P2"], 2);
        var lines = File.ReadAllLines(plan);
        var runs = lines.Skip(1).Select((line, i) =>
        {
            var slot = line.Split(',');
            var bytes = BitConverter.GetBytes(i);
            var name = $"source-{i}.bin";
            File.WriteAllBytes(Path.Combine(root, name), bytes);
            return new
            {
                runId = slot[4], sourceEntityId = $"source-{i}", sourcePath = name,
                sourceByteLength = bytes.Length, sourceSha256 = Convert.ToHexString(SHA256.HashData(bytes)),
                capturedAt = DateTimeOffset.UnixEpoch.AddMinutes(i), unit = "mm", frameId = "frame",
                thickness = (slot[2] == "P1" ? 0 : 10) + (slot[3] == "1" ? 0 : 2)
            };
        }).ToArray();
        var json = JsonSerializer.Serialize(new
        {
            studyType = "thickness-repeatability", schemaVersion = "1.0", studyId = "test",
            measurementDefinitionId = "thickness", referenceRoiId = "ref", unit = "mm", frameId = "frame",
            acceptance = new { minimumRunCount = 2, maximumSampleStandardDeviation = 3, maximumRange = 4 },
            runs
        });
        void Review() => CrossedThicknessStudy.Review(plan, study, output);
        File.WriteAllText(study, json);
        File.WriteAllLines(plan, lines.SkipLast(1));
        Assert.Throws<FormatException>(Review);
        File.WriteAllLines(plan, lines);
        var changed = JsonNode.Parse(json)!;
        changed["runs"]![0]!.AsObject().Remove("thickness");
        File.WriteAllText(study, changed.ToJsonString());
        Assert.Throws<JsonException>(Review);
        File.WriteAllText(study, json.Replace(runs[0].runId, runs[1].runId));
        Assert.Throws<FormatException>(Review);
        File.WriteAllText(study, json.Replace(runs[0].sourceSha256, "invalid"));
        Assert.Throws<InvalidDataException>(Review);
        void RejectRun(int index, string key, JsonNode value)
        {
            var invalid = JsonNode.Parse(json)!;
            invalid["runs"]![index]![key] = value;
            File.WriteAllText(study, invalid.ToJsonString());
            Assert.Throws<FormatException>(Review);
            Assert.False(File.Exists(output));
        }
        RejectRun(runs.Length - 1, "capturedAt", DateTimeOffset.UtcNow.AddDays(1));
        RejectRun(1, "capturedAt", runs[0].capturedAt.ToOffset(TimeSpan.FromHours(9)));
        RejectRun(1, "sourceEntityId", runs[0].sourceEntityId);
        RejectRun(1, "unit", "µm");
        RejectRun(1, "frameId", "other");
        var duplicate = JsonNode.Parse(json)!;
        duplicate["runs"]![1]!["sourceSha256"] = runs[0].sourceSha256;
        File.WriteAllText(study, duplicate.ToJsonString());
        File.WriteAllBytes(Path.Combine(root, runs[1].sourcePath), BitConverter.GetBytes(0));
        Assert.Throws<InvalidDataException>(Review);
        File.WriteAllText(study, json);
        Assert.Throws<InvalidDataException>(Review);
        File.WriteAllBytes(Path.Combine(root, runs[1].sourcePath), BitConverter.GetBytes(1));
        Assert.False(File.Exists(output));
        Review();
        var html = File.ReadAllText(output);
        Assert.Contains(">1</span>", html);
        Assert.Contains(">11</span>", html);
        Assert.Contains("작업자 간 재현성은 평가하지 않음", html);
        Assert.DoesNotContain("분산 성분", html);
        Assert.DoesNotContain("source-", html);
        Assert.Throws<IOException>(Review);
        Assert.Equal(json, File.ReadAllText(study));
    }

    [Fact]
    public void VariancePlanRequiresExplicitAscendingDatesAndReplicatedMountsAndReadings()
    {
        var root = Directory.CreateTempSubdirectory("crossed-dates-").FullName;
        var plan = Path.Combine(root, "plan.csv");
        void Create(string[] dates, int mounts = 2, int repeats = 2) =>
            CrossedThicknessStudy.CreateVariancePlan(plan, ["A", "B"], ["P1", "P2"], dates, mounts, repeats);

        string[] days = ["2026-12-01", "2026-12-02"];
        Assert.Throws<FormatException>(() => Create([days[0]]));
        Assert.Throws<FormatException>(() => Create([days[0], days[0]]));
        Assert.Throws<FormatException>(() => Create([days[1], days[0]]));
        Assert.Throws<FormatException>(() => Create(["2026-02-29", days[0]]));
        Assert.Throws<FormatException>(() => Create(days, mounts: 1));
        Assert.Throws<FormatException>(() => Create(days, repeats: 1));
        Assert.Throws<FormatException>(() => Create(days, mounts: int.MaxValue));
        Assert.False(File.Exists(plan));
        Create(days, mounts: 3);
        var rows = File.ReadLines(plan).Skip(1).Select(line => line.Split(',')).ToArray();
        Assert.Equal(48, rows.Length);
        Assert.Equal(48, rows.Select(row => row[6]).Distinct().Count());
        foreach (var (round, i) in rows.Chunk(8).Select((chunk, index) => (chunk, index)))
        {
            Assert.All(round, row => Assert.Equal((days[i / 3], $"{i % 3 + 1}"), (row[3], row[4])));
            Assert.Equal(4, round.Select(row => (row[1], row[2])).Distinct().Count());
            foreach (var pair in round.Chunk(2))
            {
                Assert.Equal((pair[0][1], pair[0][2]), (pair[1][1], pair[1][2]));
                Assert.Equal(("1", "2"), (pair[0][5], pair[1][5]));
            }
        }
    }

    [Fact]
    public void VarianceReviewMatchesOrthogonalContrastsAndRetainsAcquisitionProvenance()
    {
        var root = Directory.CreateTempSubdirectory("crossed-variance-").FullName;
        var plan = Path.Combine(root, "plan.csv");
        var study = Path.Combine(root, "study.json");
        var output = Path.Combine(root, "review.html");
        CrossedThicknessStudy.CreateVariancePlan(plan, ["A", "B"], ["P1", "P2"], ["2026-12-01", "2026-12-02"], 2, 2);
        var lines = File.ReadAllLines(plan);
        Assert.Equal("Order,Operator,Part,Day,Remount,Repeat,RunId", lines[0]);
        var runs = lines.Skip(1).Select((line, i) =>
        {
            var slot = line.Split(',');
            var op = slot[1] == "A" ? -1 : 1;
            var p = slot[2] == "P1" ? -1 : 1;
            var d = slot[3] == "2026-12-01" ? -1 : 1;
            var m = slot[4] == "1" ? -1 : 1;
            var r = slot[5] == "1" ? -1 : 1;
            var bytes = BitConverter.GetBytes(i);
            var name = $"source-{i}.bin";
            File.WriteAllBytes(Path.Combine(root, name), bytes);
            return new
            {
                runId = slot[6], sourceEntityId = $"sample-{i}", sourcePath = name,
                sourceByteLength = bytes.Length, sourceSha256 = Convert.ToHexString(SHA256.HashData(bytes)),
                capturedAt = new DateTimeOffset(2026, 12, d < 0 ? 1 : 2, 0, 0, 0, TimeSpan.FromHours(9)).AddMinutes(i),
                unit = "mm", frameId = "frame",
                thickness = 88 + 12 * p + 8 * op + 5 * d + 4 * p * op + 3 * p * d + 2 * op * d + p * op * d + 4 * m + r
            };
        }).ToArray();
        var json = JsonSerializer.Serialize(new
        {
            studyType = "thickness-repeatability", schemaVersion = "1.0", studyId = "crossed-synthetic",
            measurementDefinitionId = "thickness", referenceRoiId = "ref", unit = "mm", frameId = "frame",
            acceptance = new { minimumRunCount = 2, maximumSampleStandardDeviation = 3, maximumRange = 4 },
            runs = runs.Reverse()
        });
        void Review() => CrossedThicknessStudy.Review(plan, study, output);
        File.WriteAllText(study, json.Replace("2026-12-02", "2026-12-03"));
        Assert.Throws<FormatException>(Review);
        File.WriteAllText(study, json.Replace(runs[1].sourceSha256, runs[0].sourceSha256));
        Assert.Throws<InvalidDataException>(Review);
        File.WriteAllText(study, json);
        File.WriteAllLines(plan, lines.Select(line => line.Replace("2026-12-02,1,", "2026-12-02,3,")));
        Assert.Throws<FormatException>(Review);
        File.WriteAllLines(plan, lines);
        Assert.False(File.Exists(output));
        Review();
        var html = File.ReadAllText(output);
        Assert.Contains("평균제곱 (mm²)", html);
        Assert.Contains("분산 성분 (mm²)", html);
        Assert.DoesNotContain("작업자 간 재현성은 평가하지 않음", html);
        Assert.DoesNotContain("source-", html);

        // Independent balanced two-level contrasts. Each coefficient b gives a sum of squares of 32*b².
        // Mount and repeat contrasts have 8 and 16 df. The three-way interaction estimate stays negative.
        (string term, int df, int ms, int variance)[] expected =
        [
            ("반복 취득", 16, 2, 2), ("재장착", 8, 64, 31), ("부품 × 작업자 × 측정일", 1, 32, -8),
            ("부품 × 작업자", 1, 512, 60), ("부품 × 측정일", 1, 288, 32), ("작업자 × 측정일", 1, 128, 12),
            ("부품", 1, 4608, 240), ("작업자", 1, 2048, 90), ("측정일", 1, 800, 26)
        ];
        foreach (var (term, df, ms, variance) in expected)
            Assert.Contains($"<tr><td>{term}</td><td>{df}</td><td><span title=\"{ms}\">{ms}</span></td>"
                + $"<td><span title=\"{variance}\">{variance}</span></td></tr>", html);
        foreach (var run in runs)
        {
            Assert.Contains(run.capturedAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture), html);
            Assert.Contains($"<summary>{run.runId}</summary>SHA-256 · {run.sourceSha256}", html);
        }
        Assert.Throws<IOException>(Review);
        Assert.Equal(html, File.ReadAllText(output));
        Assert.Equal(json, File.ReadAllText(study));
    }
}
