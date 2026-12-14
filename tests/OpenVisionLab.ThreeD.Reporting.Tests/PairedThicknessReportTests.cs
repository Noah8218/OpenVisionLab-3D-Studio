using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using Xunit;

namespace OpenVisionLab.ThreeD.Reporting.Tests;

public sealed class PairedThicknessReportTests : IDisposable
{
    private readonly string root = ReportingTestRoot.Create(nameof(PairedThicknessReportTests));
    private string Front => Path.Combine(root, "private-front.C3D");
    private string Back => Path.Combine(root, "private-back.C3D");
    private string Registration => Path.Combine(root, "registration.json");
    private string Plan => Path.Combine(root, "plan.json");
    private string Output => Path.Combine(root, "diagnostic.json");
    public void Dispose() => ReportingTestRoot.DeleteBestEffort(root);

    [Theory]
    [InlineData("HeightAxis", 2.5, 4)]
    [InlineData("FrontNormal", 2, 5.2)]
    public void ParallelInclinedPlanesKeepCorrespondingTargetAndDirection(string direction, double distance, double target)
    {
        Fixture("tilt", direction);
        var paths = new[] { Front, Back, Registration, Plan };
        var before = paths.Select(Hash).ToArray();
        Write();
        var text = File.ReadAllText(Output);
        Assert.DoesNotContain("private", text);
        var report = JsonNode.Parse(text)!;
        Assert.Equal(direction, report["direction"]!.GetValue<string>());
        Assert.Equal(Hash(Registration), report["registrationSha256"]!.GetValue<string>());
        Assert.Equal(Hash(Front), report["front"]!["sourceSha256"]!.GetValue<string>());
        Assert.Equal(Hash(Back), report["back"]!["sourceSha256"]!.GetValue<string>());
        Assert.True(report["diagnosticOnly"]!.GetValue<bool>());
        var cell = report["cells"]![4 * 17 + 8]!;
        Assert.Equal("Matched", cell["status"]!.GetValue<string>());
        Assert.Equal(distance, cell["distance"]!.GetValue<double>(), 9);
        Assert.Equal(target, cell["target"]!["x"]!.GetValue<double>(), 9);
        Assert.Equal(20 + .75 * target, cell["target"]!["height"]!.GetValue<double>(), 9);
        Assert.Equal(5, cell["target"]!["y"]!.GetValue<double>(), 9);
        Assert.False(report["unmatchedMaskRowMajor"]![4 * 17 + 8]!.GetValue<bool>());
        Assert.Throws<IOException>(Write);
        Assert.Equal(before, paths.Select(Hash).ToArray());
    }

    [Theory]
    [InlineData("holes", "MissingBack")]
    [InlineData("far", "TooFar")]
    [InlineData("reversed", "InvalidDirection")]
    public void UnsupportedCellsDoNotInventThickness(string kind, string expected)
    {
        Fixture(kind, "HeightAxis");
        Write();
        var report = JsonNode.Parse(File.ReadAllText(Output))!;
        var cell = report["cells"]![4 * 17 + 8]!;
        Assert.Equal(expected, cell["status"]!.GetValue<string>());
        Assert.Null(cell["distance"]);
        Assert.Null(cell["target"]);
        Assert.True(report["unmatchedMaskRowMajor"]![4 * 17 + 8]!.GetValue<bool>());
        if (kind != "holes")
        {
            Assert.Equal(0, report["matchedCount"]!.GetValue<int>());
            Assert.Null(report["summary"]);
        }
        else
        {
            Assert.Equal("MissingFront", report["cells"]![4 * 17 + 6]!["status"]!.GetValue<string>());
            Assert.Equal(17 * 11 - 2, report["matchedCount"]!.GetValue<int>());
        }
    }

    [Fact]
    public void RegistrationRequiresBothSourcesAndValidCoordinatesBeforeAnyMapIsPublished()
    {
        Fixture("tilt", "HeightAxis");
        var binding = File.ReadAllText(Registration);
        var plan = File.ReadAllText(Plan);
        void Reject(Action<JsonNode> change)
        {
            var edited = JsonNode.Parse(binding)!;
            change(edited);
            File.WriteAllText(Registration, edited.ToJsonString());
            var input = JsonNode.Parse(plan)!;
            input["registrationSha256"] = Hash(Registration);
            File.WriteAllText(Plan, input.ToJsonString());
            Assert.Throws<InvalidDataException>(Write);
            Assert.False(File.Exists(Output));
        }
        Reject(r => r["back"]!["role"] = "Front");
        Reject(r => r["front"]!["specimenId"] = "another");
        Reject(r => r["back"]!["pitchX"] = -.5);
        Reject(r => r["back"]!["convention"] = "Mirrored");
        Reject(r => r["back"]!["frameId"] = "another");
        Reject(r => r["front"]!["unit"] = "raw-height");
        Reject(r => r["front"]!["width"] = 1_000_000);
        Reject(r => r["back"]!["sourceSha256"] = r["front"]!["sourceSha256"]!.DeepClone());
        Reject(r => r["back"]!["measurementEvidence"]!["state"] = "DeclaredUnit");
        Reject(r => r["front"]!["measurementEvidence"]!["expiresAtUtc"] = DateTimeOffset.UnixEpoch);
        Reject(r => r["back"]!["measurementEvidence"]!["calibrationFrameId"] = "unrelated");
        File.WriteAllText(Registration, binding);
        File.WriteAllText(Plan, plan);
        Assert.Throws<InvalidDataException>(() => PairedThicknessReport.Write(Plan, Registration, Back, Front, Output));
        Assert.Throws<FileNotFoundException>(() => PairedThicknessReport.Write(Plan, Registration, Front, Back + ".missing.C3D", Output));
        Assert.False(File.Exists(Output));
        Write();
        Assert.True(File.Exists(Output));
    }

    private void Write() => PairedThicknessReport.Write(Plan, Registration, Front, Back, Output);
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private void Fixture(string scenario, string direction)
    {
        const int width = 17, height = 11;
        const string frameId = "registered", specimenId = "plate", unit = "mm";
        var time = DateTimeOffset.UtcNow;
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        object Side(bool front)
        {
            var values = new double[width * height];
            for (var i = 0; i < values.Length; i++)
            {
                var x = (i % width) * .5;
                values[i] = scenario switch
                {
                    "tilt" => 20 + .75 * x + (front ? 2.5 : 0),
                    "holes" when i == 4 * width + (front ? 6 : 8) => double.NaN,
                    "far" => front ? 27 : 20,
                    "reversed" => front ? 20 : 22,
                    _ => front ? 22 : 20
                };
            }
            var role = front ? "Front" : "Back";
            var sensorId = "sensor-" + role;
            var entityId = "source-" + role;
            var map = C3DHeightFieldSnapshot.CreateForVerification(entityId, width, height, values, unit, frameId);
            map.SaveC3D(front ? Front : Back);
            return new
            {
                role, entityId, specimenId, frameId, unit, convention = "XRightYDownHTowardFront",
                originX = 0, originY = 0, pitchX = .5, pitchY = 1.25, width, height,
                sourceSha256 = map.ContentSha256, map.ByteLength, sensorId, acquiredAtUtc = time.AddDays(-1),
                measurementEvidence = HeightMeasurementEvidence.CalibratedPhysical(sensorId, "cal-" + role, frameId, "private", time.AddDays(1))
            };
        }
        File.WriteAllText(Registration, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, origin = "synthetic", registrationId = "plate-grid",
            evidence = "private", front = Side(true), back = Side(false)
        }, options));
        File.WriteAllText(Plan, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, registrationSha256 = Hash(Registration), specimenId, frameId, unit,
            direction, maximumDistance = 5, lowerLimit = 1.5, upperLimit = 2
        }, options));
    }
}
