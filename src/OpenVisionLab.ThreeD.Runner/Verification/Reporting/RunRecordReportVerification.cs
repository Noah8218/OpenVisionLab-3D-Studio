using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using OpenVisionLab.ThreeD.Tools;

internal static class RunRecordReportVerification
{
    private const string StepMessage = "state=Limited;tolerance=NotEvaluated; <candidate>, \"second\"\r\nunavailable";
    private const string SignedDeltaHeading = "<h2>Signed delta background comparison</h2>";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new JsonStringEnumConverter() }
    };

    public static int Run(string reportPath)
    {
        var directory = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath))!, "report-contract");
        Directory.CreateDirectory(directory);
        var checks = new List<(string Name, bool Passed)>();
        var originalCulture = CultureInfo.CurrentCulture;
        var cases = CreateCases(directory);
        try
        {
            foreach (var (name, record) in cases)
            {
                var snapshot = JsonSerializer.Serialize(record, JsonOptions);
                File.WriteAllText(Path.Combine(directory, name + ".record.json"), snapshot, new UTF8Encoding(false));
                byte[]? firstHtml = null;
                byte[]? firstCsv = null;
                foreach (var culture in new[] { "en-US", "ko-KR", "de-DE" })
                {
                    CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                    var prefix = Path.Combine(directory, culture, name);
                    InspectionRunRecordReports.WriteHtml(prefix + ".html", record);
                    InspectionRunRecordReports.WriteCsv(prefix + ".csv", record);
                    var html = File.ReadAllBytes(prefix + ".html");
                    var csv = File.ReadAllBytes(prefix + ".csv");
                    var htmlText = Encoding.UTF8.GetString(html);
                    var csvText = Encoding.UTF8.GetString(csv);
                    checks.Add(($"{name}/{culture}/utf8-without-bom", !HasBom(html) && !HasBom(csv)));
                    checks.Add(($"{name}/{culture}/html-document", htmlText.StartsWith("<!doctype html>") && htmlText.EndsWith("</html>")));
                    checks.Add(($"{name}/{culture}/csv-final-newline", csvText.EndsWith(Environment.NewLine)));
                    checks.Add(($"{name}/{culture}/record-unchanged", snapshot == JsonSerializer.Serialize(record, JsonOptions)));
                    checks.Add(($"{name}/{culture}/source-not-required", !File.Exists(record.Source.Path) && !File.Exists(record.Recipe.Path)));
                    if (firstHtml is not null)
                    {
                        checks.Add(($"{name}/{culture}/culture-independent", html.AsSpan().SequenceEqual(firstHtml) && csv.AsSpan().SequenceEqual(firstCsv)));
                    }
                    firstHtml ??= html;
                    firstCsv ??= csv;
                    File.WriteAllText(prefix + ".html", "stale output");
                    File.WriteAllText(prefix + ".csv", "stale output");
                    InspectionRunRecordReports.WriteHtml(prefix + ".html", record);
                    InspectionRunRecordReports.WriteCsv(prefix + ".csv", record);
                    checks.Add(($"{name}/{culture}/overwrite", html.AsSpan().SequenceEqual(File.ReadAllBytes(prefix + ".html")) && csv.AsSpan().SequenceEqual(File.ReadAllBytes(prefix + ".csv"))));
                }
            }

            var legacyHtml = File.ReadAllText(Path.Combine(directory, "en-US", "legacy.html"));
            var legacyCsv = File.ReadAllText(Path.Combine(directory, "en-US", "legacy.csv"));
            checks.Add(("html-escapes-user-text", legacyHtml.Contains("&lt;script&gt;") && !legacyHtml.Contains("<script>")));
            checks.Add(("csv-quotes-delimiters-and-newlines", legacyCsv.Contains("\"<script>,\"\"quoted\"\"\r\nmetric\"")));
            checks.Add(("legacy-environment-unavailable", legacyHtml.Contains("unknown") && legacyHtml.Contains("legacy Run Record")));
            foreach (var name in new[] { "empty", "source-error", "not-run" })
            {
                var record = cases.Single(item => item.Name == name).Record;
                var csvLines = File.ReadAllLines(Path.Combine(directory, "en-US", name + ".csv"));
                var fields = csvLines.Length == 2 ? csvLines[1].Split(',') : [];
                checks.Add(($"{name}/record-without-metrics-retains-run-identity-and-status",
                    fields.Length == 24 && fields[0] == $"\"{record.RunId}\""
                    && fields[1] == $"\"{record.RecordedAtUtc:O}\"" && fields[7] == $"\"{record.Status}\""
                    && fields.Skip(8).Take(5).All(field => field == "\"\"")
                    && fields[13] == $"\"{record.Recipe.Sha256}\"" && fields[14] == $"\"{record.Source.Sha256}\""));
            }
            checks.Add(("ordered-empty-step-retained", File.ReadAllText(Path.Combine(directory, "en-US", "ordered.csv")).Contains("\"empty-step\"")));
            checks.Add(("manual-threshold-evidence", File.ReadAllText(Path.Combine(directory, "en-US", "threshold.html")).Contains("Development mismatch:</strong> 1 -&gt; 0")));
            var measurementHtml = File.ReadAllText(Path.Combine(directory, "en-US", "measurement.html"));
            var measurementCsv = File.ReadAllText(Path.Combine(directory, "en-US", "measurement.csv"));
            var measurementJson = File.ReadAllText(Path.Combine(directory, "measurement.record.json"));
            checks.Add(("measurement-state-exported", measurementHtml.Contains("CalibratedPhysical")
                && measurementHtml.Contains("calibration-1")
                && measurementHtml.Contains("frame.calibrated")
                && measurementCsv.Contains("CalibratedPhysical")
                && measurementCsv.Contains("calibration-1")
                && measurementCsv.Contains("frame.calibrated")));
            var orderedHtml = File.ReadAllText(Path.Combine(directory, "en-US", "ordered.html"));
            var orderedCsv = File.ReadAllText(Path.Combine(directory, "en-US", "ordered.csv"));
            checks.Add(("ordered-step-message-html-escaped", orderedHtml.Contains(
                "state=Limited;tolerance=NotEvaluated; &lt;candidate&gt;, &quot;second&quot;\r\nunavailable", StringComparison.Ordinal)
                && !orderedHtml.Contains("<candidate>", StringComparison.Ordinal)));
            checks.Add(("ordered-step-message-csv-quoted", orderedCsv.Contains(
                "\"state=Limited;tolerance=NotEvaluated; <candidate>, \"\"second\"\"\r\nunavailable\"", StringComparison.Ordinal)
                && orderedCsv.Split(Environment.NewLine)[0].EndsWith(
                    ",sourceQualityCalibrationExpiresAtUtc,stepMessage", StringComparison.Ordinal)));
            checks.Add(("ordered-empty-step-message-retained", orderedHtml.Contains("No metrics; diagnosis retained.", StringComparison.Ordinal)
                && orderedCsv.Contains("No metrics; diagnosis retained.", StringComparison.Ordinal)));
            var orderedJsonPath = Path.Combine(directory, "ordered-roundtrip.json");
            InspectionRunRecordJson.Write(orderedJsonPath, cases.Single(item => item.Name == "ordered").Record);
            var orderedRoundtrip = InspectionRunRecordJson.Read(orderedJsonPath);
            var orderedStep = orderedRoundtrip.Steps?.LastOrDefault();
            checks.Add(("ordered-semantic-evidence-roundtrip", orderedRoundtrip.SchemaVersion == InspectionRunRecord.CurrentSchemaVersion
                && orderedRoundtrip.Source.FrameId == "frame.ordered"
                && orderedStep?.Message == StepMessage
                && orderedStep.SemanticFingerprint?.Length == 64
                && orderedStep.AlgorithmEvidence?.SdkPackageId == "OpenVisionLab.Vision3D"));
            checks.Add(("ordered-semantic-evidence-exported", orderedHtml.Contains("Semantic fingerprint", StringComparison.Ordinal)
                && orderedHtml.Contains("height-measurement-execution-v1", StringComparison.Ordinal)
                && orderedHtml.Contains("OpenVisionLab.Vision3D 3.0.1-dev", StringComparison.Ordinal)
                && orderedCsv.Contains("semanticFingerprint", StringComparison.Ordinal)
                && orderedCsv.Contains("height-measurement-execution-v1", StringComparison.Ordinal)
                && orderedCsv.Contains("OpenVisionLab.Vision3D", StringComparison.Ordinal)));
            checks.Add(("measurement-state-recorded", measurementJson.Contains("\"MeasurementEvidence\"", StringComparison.Ordinal)
                && measurementJson.Contains("\"State\": \"CalibratedPhysical\"", StringComparison.Ordinal)
                && measurementJson.Contains("\"CalibrationId\": \"calibration-1\"", StringComparison.Ordinal)));

            foreach (var (name, write) in new (string, Action<string, InspectionRunRecord>)[]
            {
                ("html", InspectionRunRecordReports.WriteHtml),
                ("csv", InspectionRunRecordReports.WriteCsv)
            })
            {
                var blockedParent = Path.Combine(directory, "blocked-parent-" + name);
                File.WriteAllText(blockedParent, "parent remains a file");
                checks.Add(($"{name}/invalid-parent-propagates", ThrowsIo(() => write(Path.Combine(blockedParent, "output"), cases[0].Record))));
                var lockedPath = Path.Combine(directory, "locked-output." + name);
                File.WriteAllText(lockedPath, "preserve locked output");
                using (var locked = new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    checks.Add(($"{name}/locked-output-propagates", ThrowsIo(() => write(lockedPath, cases[0].Record))));
                }
                checks.Add(($"{name}/locked-output-preserved", File.ReadAllText(lockedPath) == "preserve locked output"));
                checks.Add(($"{name}/locked-output-temp-cleanup", !Directory.GetFiles(
                    directory,
                    $"locked-output.{name}.tmp.*").Any()));
            }

            VerifySignedDelta(directory, cases, checks);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }

        var passed = checks.Count(check => check.Passed);
        var lines = checks.Select(check => $"{(check.Passed ? "PASS" : "FAIL")} | {check.Name}").ToList();
        lines.Add($"Run Record report verification: {passed}/{checks.Count} passed");
        File.WriteAllLines(reportPath, lines, new UTF8Encoding(false));
        Console.WriteLine(lines[^1]);
        return passed == checks.Count ? 0 : 1;
    }

    private static List<(string Name, InspectionRunRecord Record)> CreateCases(string directory)
    {
        var metric = new InspectionRunMetric("<script>,\"quoted\"\r\nmetric", MetricKind.Length, -1234.56789, "mm<&>", ResultStatus.Warning);
        var legacy = new InspectionRunRecord(
            "1.2", "run-고정<&>", DateTimeOffset.UnixEpoch,
            new InspectionRunRecipe("recipe<&>", "1.0", Path.Combine(directory, "absent.recipe.json"), new string('A', 64)),
            new InspectionRunSource("source<&>", Path.Combine(directory, "absent.C3D"), new string('B', 64), 123, "mm"),
            "tool<&>", ResultStatus.Warning, "<script> & \"text\"\n한글", 1.25,
            [metric, new("small", MetricKind.Number, 1.2345e-12, "ratio", null)], [], "NotCompared",
            new InspectionRunArtifacts("recorded.txt", null, null, null, null, null));
        var timing = InspectionRunTiming.Available(InspectionRunTiming.StopwatchClock, 1.25, [new("tool-execution", 1.25)], "recorded timing");
        var step = new InspectionRunStepResult(1, "metric-step", "tool-id", "tool<&>", ["source", "reference"], "result",
            ResultStatus.Warning, StepMessage, 1.25, [metric], [new("overlay<&>", OverlayKind.Point, "label", null, "source")])
        {
            Timing = timing,
            OutputContentSha256 = new string('C', 64),
            SemanticFingerprint = new string('F', 64),
            AlgorithmEvidence = new InspectionRunAlgorithmEvidence(
                "height-measurement-execution-v1",
                "OpenVisionLab.Vision3D",
                "3.0.1-dev.20260829.normal-preparation.1")
        };
        var context = legacy with
        {
            ExecutionEnvironment = new("recorded-app", "0.2.0-dev", "1.0", "recorded-commit", "recorded-tree", "recorded-runtime", "recorded-os", "x64"),
            Step = new("single-step", "source", ["reference,one"], ["measurement\"one"]),
            Timing = timing,
            SourceQualityEvidence = InspectionRunSourceQualityEvidence.Unavailable("source not captured <reason>")
        };
        var ordered = context with
        {
            SchemaVersion = InspectionRunRecord.CurrentSchemaVersion,
            Source = context.Source with { FrameId = "frame.ordered" },
            Steps = [step with { RecipeIndex = 0, Id = "empty-step", Message = "No metrics; diagnosis retained.", Metrics = [], Overlays = [], Timing = null }, step],
            Timing = InspectionRunTiming.Unavailable("no overall observation")
        };
        var measurementSnapshot = C3DHeightFieldSnapshot.CreateForVerification(
            "source.measurement",
            2,
            2,
            [1.0, 2.0, 3.0, 4.0],
            unit: "mm",
            frameId: "frame.calibrated");
        var measurementEvidence = HeightMeasurementEvidence.CalibratedPhysical(
            "sensor-1",
            "calibration-1",
            measurementSnapshot.FrameId,
            "Operator supplied calibration record calibration-1.",
            DateTimeOffset.UtcNow.AddHours(1));
        var measurementSource = ordered.Source with
        {
            EntityId = measurementSnapshot.EntityId,
            ByteLength = measurementSnapshot.ByteLength,
            Sha256 = measurementSnapshot.ContentSha256,
            Unit = measurementSnapshot.Unit,
            FrameId = measurementSnapshot.FrameId,
            SensorId = "sensor-1",
            MeasurementEvidence = measurementEvidence
        };
        var measurementReport = C3DSourceQualityAnalyzer.Create(
            measurementSnapshot,
            measurementEvidence: measurementEvidence,
            sourceSensorId: "sensor-1");
        var measurement = ordered with
        {
            RunId = "run-measurement-evidence",
            Source = measurementSource,
            SourceQualityEvidence = InspectionRunSourceQualityEvidence.Available(
                measurementSource,
                measurementReport)
        };
        var candidate = new ToolRecipeThresholdCandidate("candidate", ToolRecipeEvidenceScope.StepMetric, "metric-step", "step", "height", "mm",
            ToolRecipeThresholdLimitKind.Maximum, null, 2, 1, 0, 1, 0, []);
        var proposal = new ToolRecipeThresholdParameterProposal("1.0", "candidate", "metric-step", "tool-id", "tool", "height",
            ToolRecipeThresholdLimitKind.Maximum, [new("MaximumHeight", "1", "2")], candidate);
        var before = new ToolRecipeThresholdDevelopmentSampleEvidence(1, "before<&>", "before.C3D", ToolRecipeValidationSampleRole.Good, ResultStatus.Fail, false, "mismatch", []);
        var correction = new ToolRecipeThresholdManualCorrectionEvidence("1.0", [new("MaximumHeight", "2", "2.5")], 1, [before], 0,
            [before with { SampleIdentity = "after<&>", Status = ResultStatus.Pass, ExpectedMatch = true }]);
        var threshold = new ToolRecipeThresholdCorrectionEvidence("1.0", "recipe", new string('A', 64), proposal, ResultStatus.Pass, "committed",
            [new(2, "held-out<&>", "held-out.C3D", ResultStatus.Pass, "observed", [])], correction);
        var signedDelta = CreateSignedDeltaRecord(directory, sameBackground: false);
        var sameBytes = CreateSignedDeltaRecord(directory, sameBackground: true);
        return
        [
            ("legacy", legacy),
            ("empty", legacy with { Metrics = [], Steps = [] }),
            ("source-error", legacy with { RunId = "run-source-error", Status = ResultStatus.Error, Metrics = [], Steps = [] }),
            ("not-run", legacy with { RunId = "run-not-run", Status = ResultStatus.NotRun, Metrics = [], Steps = null }),
            ("context", context),
            ("ordered", ordered),
            ("measurement", measurement),
            ("threshold", ordered with { ThresholdCorrectionEvidence = new(InspectionRunThresholdCorrectionEvidenceState.Available, "available", "sidecar.json", new string('D', 64), threshold) }),
            ("stale-threshold", ordered with { ThresholdCorrectionEvidence = new(InspectionRunThresholdCorrectionEvidenceState.Stale, "stale <reason>", "sidecar.json", null, null) }),
            ("signed-delta", signedDelta),
            ("signed-delta-same-bytes", sameBytes)
        ];
    }

    private static InspectionRunRecord CreateSignedDeltaRecord(string directory, bool sameBackground)
    {
        const string frame = "frame.<grid>";
        const string stepId = "signed.<step>";
        const string backgroundId = "background.<script>";
        var fixtureDirectory = Path.Combine(directory, sameBackground ? "same-bytes-fixture" : "signed-delta-fixture");
        Directory.CreateDirectory(fixtureDirectory);
        var sourcePath = Path.Combine(fixtureDirectory, "current.c3d");
        var backgroundPath = sameBackground ? sourcePath : Path.Combine(fixtureDirectory, "reference.c3d");
        var recipePath = Path.Combine(fixtureDirectory, "signed.recipe.json");
        var source = C3DHeightFieldSnapshot.CreateForVerification(
            "current", 3, 2, [10, 20, 30, 40, double.NaN, 60], frameId: frame);
        var background = sameBackground ? source : C3DHeightFieldSnapshot.CreateForVerification(
            backgroundId, 3, 2, [8, 25, 30, double.NaN, 50, double.NaN], frameId: frame);
        source.SaveC3D(sourcePath);
        if (!sameBackground)
        {
            background.SaveC3D(backgroundPath);
        }

        var reference = new C3DSignedHeightDeltaReference(
            backgroundPath, backgroundId, background.ByteLength, background.ContentSha256,
            background.Width, background.Height, background.Unit, background.FrameId);
        var document = new ToolRecipeDocument(
            ToolRecipeDocument.CurrentSchemaVersion,
            "Signed delta report fixture",
            new ToolRecipeSource(
                source.EntityId, "Current", "C3D", source.Unit, source.FrameId, sourcePath,
                source.ByteLength, source.ContentSha256, source.Width, source.Height),
            [],
            [new ToolRecipeStep(
                stepId, C3DSignedHeightDeltaRecipePolicy.ToolId, "Signed Delta Background Subtraction",
                1, [source.EntityId], "signed.output", C3DSignedHeightDeltaRecipePolicy.ToParameters(reference))]);
        ToolRecipeDocumentStore.Save(recipePath, document);
        var execution = ToolRecipeOrderedGraphExecution.Execute(document, sourcePath);
        var record = OrderedRunRecordFactory.Create(
            OrderedRunRecordIdentity.Create(recipePath, sourcePath, DateTimeOffset.UnixEpoch),
            document, execution, "NotCompared", new InspectionRunArtifacts("recorded.txt", null, null, null, null, null));
        if (record.Status != ResultStatus.Pass || record.Steps?.Single().SignedDeltaBackgroundSubtraction is null)
        {
            throw new InvalidDataException($"Signed delta report fixture failed: {record.Message}");
        }

        // Retain the fixture while exercising the report with unavailable source and recipe paths.
        return record with
        {
            Source = record.Source with { Path = sourcePath + ".absent" },
            Recipe = record.Recipe with { Path = recipePath + ".absent" }
        };
    }

    private static void VerifySignedDelta(
        string directory,
        IReadOnlyList<(string Name, InspectionRunRecord Record)> cases,
        List<(string Name, bool Passed)> checks)
    {
        var record = cases.Single(item => item.Name == "signed-delta").Record;
        var step = record.Steps!.Single();
        var output = step.SignedDeltaBackgroundSubtraction!;
        var html = File.ReadAllText(Path.Combine(directory, "en-US", "signed-delta.html"));
        var csv = File.ReadAllBytes(Path.Combine(directory, "en-US", "signed-delta.csv"));
        checks.Add(("signed-delta/background-identity-and-direction",
            html.Contains(SignedDeltaHeading, StringComparison.Ordinal)
            && html.Contains("Current height − saved background height", StringComparison.Ordinal)
            && html.Contains($"background.&lt;script&gt; · {output.BackgroundByteLength} bytes<br>SHA-256 {output.BackgroundContentSha256}", StringComparison.Ordinal)));
        checks.Add(("signed-delta/grid-metadata-and-physical-alignment",
            html.Contains("3 × 2 · origin (column 0, row 0)", StringComparison.Ordinal)
            && html.Contains("<dt>Physical alignment</dt><dd>Unverified</dd>", StringComparison.Ordinal)));
        checks.Add(("signed-delta/escapes-step-background-and-frame",
            html.Contains("<dt>Step ID</dt><dd>signed.&lt;step&gt;</dd>", StringComparison.Ordinal)
            && html.Contains("frame.&lt;grid&gt; / raw-height", StringComparison.Ordinal)
            && !new[] { "<step>", "<script>", "<grid>" }.Any(tag => html.Contains(tag, StringComparison.Ordinal))));
        var metrics = new (string Name, int Expected, int Recorded)[]
        {
            ("Current valid sample count", 5, output.CurrentValidSampleCount),
            ("Background valid sample count", 4, output.BackgroundValidSampleCount),
            ("Paired valid sample count", 3, output.PairedValidSampleCount),
            ("Missing either-input sample count", 3, output.MissingEitherSampleCount),
            ("Positive delta sample count", 1, output.PositiveDeltaSampleCount),
            ("Negative delta sample count", 1, output.NegativeDeltaSampleCount),
            ("Zero delta sample count", 1, output.ZeroDeltaSampleCount)
        };
        foreach (var (name, expected, recorded) in metrics)
        {
            var metricCells = FormattableString.Invariant($"<td>{name}</td><td>Count</td><td>{expected}</td>");
            checks.Add(($"signed-delta/{name}", recorded == expected
                && html.Split(metricCells, StringSplitOptions.None).Length == 2));
        }

        var sameBytes = cases.Single(item => item.Name == "signed-delta-same-bytes").Record;
        var sameOutput = sameBytes.Steps!.Single().SignedDeltaBackgroundSubtraction!;
        var sameHtml = File.ReadAllText(Path.Combine(directory, "en-US", "signed-delta-same-bytes.html"));
        checks.Add(("signed-delta/same-bytes-retain-distinct-roles",
            sameOutput.BackgroundContentSha256 == sameBytes.Source.Sha256
            && sameOutput.CurrentSourceEntityId != sameOutput.BackgroundEntityId
            && sameOutput.ZeroDeltaSampleCount == 5 && sameOutput.MissingEitherSampleCount == 1
            && sameHtml.Contains($"background.&lt;script&gt; · {sameOutput.BackgroundByteLength} bytes<br>SHA-256 {sameBytes.Source.Sha256}", StringComparison.Ordinal)));

        var target = Path.Combine(directory, "signed-delta-recovery.html");
        var legacy = record with { Steps = [step with { SignedDeltaBackgroundSubtraction = null }] };
        InspectionRunRecordReports.WriteHtml(target, legacy);
        var legacyHtml = File.ReadAllText(target);
        var comparisonHeading = html.IndexOf(SignedDeltaHeading, StringComparison.Ordinal);
        var comparisonStart = comparisonHeading < 0 ? -1 : html.LastIndexOf("<section>", comparisonHeading, StringComparison.Ordinal);
        var comparisonEnd = comparisonHeading < 0 ? -1 : html.IndexOf("</section>", comparisonHeading, StringComparison.Ordinal);
        checks.Add(("signed-delta/legacy-omits-comparison-preserves-html",
            comparisonStart >= Environment.NewLine.Length
            && comparisonEnd > comparisonStart
            && legacyHtml == html.Remove(comparisonStart - Environment.NewLine.Length,
                comparisonEnd - comparisonStart + "</section>".Length + Environment.NewLine.Length)));
        var legacyCsv = Path.Combine(directory, "signed-delta-legacy.csv");
        InspectionRunRecordReports.WriteCsv(legacyCsv, legacy);
        checks.Add(("signed-delta/csv-preserved", csv.AsSpan().SequenceEqual(File.ReadAllBytes(legacyCsv))));
        foreach (var status in new[] { ResultStatus.Error, ResultStatus.NotRun })
        {
            InspectionRunRecordReports.WriteHtml(target, record with { Steps = [step with { Status = status }] });
            var unsuccessfulHtml = File.ReadAllText(target);
            checks.Add(($"signed-delta/{status}-omits-comparison",
                unsuccessfulHtml.Contains($"class=\"{status}\">{status}</td>", StringComparison.Ordinal)
                && !unsuccessfulHtml.Contains(SignedDeltaHeading, StringComparison.Ordinal)));
        }

        var swappedGrid = output with { Width = output.Height, Height = output.Width };
        swappedGrid = swappedGrid with { ContentSha256 = C3DSignedHeightDeltaArtifact.CalculateContentSha256(swappedGrid) };
        var changedRoot = output with { CurrentRootSourceSha256 = new string('1', 64) };
        changedRoot = changedRoot with { ContentSha256 = C3DSignedHeightDeltaArtifact.CalculateContentSha256(changedRoot) };
        var invalidRecords = new (string Name, InspectionRunRecord Record)[]
        {
            ("output-sha", record with { Steps = [step with { OutputContentSha256 = new string('1', 64) }] }),
            ("output-entity", record with { Steps = [step with { OutputEntityId = "other-output" }] }),
            ("step", record with { Steps = [step with { Id = "other-step" }] }),
            ("tool", record with { Steps = [step with { ToolId = "other-tool" }] }),
            ("source-input", record with { Steps = [step with { InputEntityIds = ["other-input"] }] }),
            ("source-entity", record with { Source = record.Source with { EntityId = "other-source" } }),
            ("source-sha", record with { Source = record.Source with { Sha256 = new string('1', 64) } }),
            ("source-root-sha", record with { Steps = [step with { SignedDeltaBackgroundSubtraction = changedRoot, OutputContentSha256 = changedRoot.ContentSha256 }] }),
            ("source-size", record with { Source = record.Source with { ByteLength = record.Source.ByteLength + 1 } }),
            ("source-unit", record with { Source = record.Source with { Unit = "mm" } }),
            ("source-frame", record with { Source = record.Source with { FrameId = "frame.other" } }),
            ("source-dimensions", record with { Steps = [step with { SignedDeltaBackgroundSubtraction = swappedGrid, OutputContentSha256 = swappedGrid.ContentSha256 }] }),
            ("artifact", record with { Steps = [step with { SignedDeltaBackgroundSubtraction = output with { BackgroundEntityId = "other-background" } }] })
        };
        File.WriteAllText(target, legacyHtml);
        foreach (var (name, invalidRecord) in invalidRecords)
        {
            checks.Add(($"signed-delta/rejects-{name}-without-overwrite",
                RejectsInvalidData(() => InspectionRunRecordReports.WriteHtml(target, invalidRecord))
                && File.ReadAllText(target) == legacyHtml));
        }

        var roundtripPath = Path.Combine(directory, "signed-delta-roundtrip.json");
        InspectionRunRecordJson.Write(roundtripPath, record);
        InspectionRunRecordReports.WriteHtml(target, InspectionRunRecordJson.Read(roundtripPath));
        checks.Add(("signed-delta/reopens-valid-record-after-rejection", File.ReadAllText(target) == html));
    }

    private static bool RejectsInvalidData(Action action)
    {
        try { action(); return false; }
        catch (InvalidDataException) { return true; }
    }

    private static bool HasBom(byte[] bytes) => bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF });

    private static bool ThrowsIo(Action action)
    {
        try { action(); return false; }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }
}
