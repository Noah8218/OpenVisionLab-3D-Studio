using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Shell;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

namespace OpenVisionLab.ThreeD.Verification.Shell.Support;

internal static class PrivacySafeSupportBundleVerification
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static bool Verify(string reportPath, out string summary)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportPath);
        var lines = new List<string>
        {
            "OpenVisionLab 3D privacy-safe support bundle verification",
            $"Generated: {DateTimeOffset.Now:O}"
        };
        var passed = 0;
        var total = 0;

        void Check(string name, bool condition, string detail)
        {
            total++;
            lines.Add($"{(condition ? "PASS" : "FAIL")} | {name} | {detail}");
            if (condition)
            {
                passed++;
            }
        }

        try
        {
            var reportDirectory = Path.GetDirectoryName(
                Path.GetFullPath(reportPath))!;
            var root = Path.Combine(
                reportDirectory,
                $"support-bundle-fixture-{Guid.NewGuid():N}");
            var privateRoot = Path.Combine(
                root,
                $"private-{Environment.UserName}-{Environment.MachineName}");
            Directory.CreateDirectory(privateRoot);
            var fixture = CreateFixture(privateRoot);
            var logs = Enumerable.Range(0, 250)
                .Select(index => new ToolWorkbenchLogItem(
                    $"12:{index / 60:00}:{index % 60:00}",
                    "Support",
                    $"entry={index:D3}|file=Marker Private Coupon.C3D|path={privateRoot}\\log-{index:D3}.txt|username={Environment.UserName}|machine={Environment.MachineName}"))
                .ToArray();
            var exportRoot = Path.Combine(root, "exports");
            var first = PrivacySafeSupportBundleWriter.Write(
                fixture.RunRecordPath,
                exportRoot,
                logs);
            var second = PrivacySafeSupportBundleWriter.Write(
                fixture.RunRecordPath,
                exportRoot,
                logs);

            Check(
                "collision-safe ZIP names preserve both exports",
                File.Exists(first)
                && File.Exists(second)
                && !string.Equals(first, second, StringComparison.OrdinalIgnoreCase),
                $"first={Path.GetFileName(first)};second={Path.GetFileName(second)}");
            Check(
                "completed exports leave no sibling staging ZIP",
                Directory.GetFiles(exportRoot, "*.staging.*", SearchOption.TopDirectoryOnly).Length == 0,
                $"staging={Directory.GetFiles(exportRoot, "*.staging.*", SearchOption.TopDirectoryOnly).Length}");

            var entries = ReadEntries(first);
            var expectedEntries = new[]
            {
                "manifest.json",
                "recipe.json",
                "log-excerpt.json",
                "source-identity.json",
                "source-quality.json",
                "current-result.json"
            };
            Check(
                "bundle contains only the six documented entries",
                entries.Keys.OrderBy(name => name, StringComparer.Ordinal)
                    .SequenceEqual(expectedEntries.OrderBy(name => name, StringComparer.Ordinal)),
                string.Join(",", entries.Keys.OrderBy(name => name, StringComparer.Ordinal)));

            using var manifest = JsonDocument.Parse(entries["manifest.json"]);
            var manifestPayloads = manifest.RootElement
                .GetProperty("Payloads")
                .EnumerateArray()
                .ToArray();
            var manifestIntegrity = manifestPayloads.All(payload =>
            {
                var entryName = payload.GetProperty("Entry").GetString()!;
                var bytes = entries[entryName];
                return payload.GetProperty("Length").GetInt32() == bytes.Length
                    && string.Equals(
                        payload.GetProperty("Sha256").GetString(),
                        Convert.ToHexString(SHA256.HashData(bytes)),
                        StringComparison.OrdinalIgnoreCase);
            });
            Check(
                "manifest names every payload with byte length and SHA-256",
                manifestPayloads.Length == 5 && manifestIntegrity,
                $"payloads={manifestPayloads.Length};integrity={manifestIntegrity}");

            var allText = string.Join(
                "\n",
                entries.Values.Select(bytes => Encoding.UTF8.GetString(bytes)));
            Check(
                "raw source bytes and exact private roots are absent",
                !allText.Contains(fixture.RawSourceMarker, StringComparison.Ordinal)
                && !allText.Contains(privateRoot, StringComparison.OrdinalIgnoreCase)
                && !allText.Contains(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    StringComparison.OrdinalIgnoreCase),
                $"sourceMarker={fixture.RawSourceMarker};privateRoot={privateRoot}");
            Check(
                "labeled user and machine identity are redacted from logs",
                !allText.Contains(
                    $"username={Environment.UserName}",
                    StringComparison.OrdinalIgnoreCase)
                && !allText.Contains(
                    $"machine={Environment.MachineName}",
                    StringComparison.OrdinalIgnoreCase),
                "username and machine labels absent");

            var review = manifest.RootElement.GetProperty("Review");
            Check("declared allowlist matches actual ZIP and does not claim raw replay",
                review.GetProperty("AllowedEntries").EnumerateArray().Select(item => item.GetString()).Order(StringComparer.Ordinal)
                    .SequenceEqual(entries.Keys.Order(StringComparer.Ordinal))
                && !review.GetProperty("ReplayAvailable").GetBoolean()
                && review.GetProperty("Checks").GetArrayLength() == 3, review.GetRawText());
            Check("operator text, tool labels and standalone filenames are excluded",
                !new[] { "MarkerCategory", "MarkerTarget", "MarkerOperatorNote", "MarkerPrivateTool", "Marker Private Coupon", "Private overlay" }
                    .Any(marker => allText.Contains(marker, StringComparison.Ordinal)), "checked all six entries");

            using var recipe = JsonDocument.Parse(entries["recipe.json"]);
            var recipeDocument = recipe.RootElement.GetProperty("Recipe");
            var recipeParameter = recipeDocument.GetProperty("Steps")[0]
                .GetProperty("Parameters")[0];
            Check(
                "recipe preserves algorithm configuration while omitting free-form names notes and paths",
                recipe.RootElement.GetProperty("State").GetString() == "Available"
                && recipeDocument.GetProperty("Name").GetString() == "<omitted>"
                && recipeDocument.GetProperty("Source").GetProperty("Path").GetString() == "<omitted-path>"
                && recipeDocument.GetProperty("Source").GetProperty("AcquisitionProvenance").GetProperty("Evidence").GetString() == "<omitted>"
                && recipeParameter.GetProperty("Name").GetString() == "Method"
                && recipeParameter.GetProperty("Value").GetString() == "Median",
                $"state={recipe.RootElement.GetProperty("State").GetString()};parameter={recipeParameter}");

            using var log = JsonDocument.Parse(entries["log-excerpt.json"]);
            var logEntries = log.RootElement.GetProperty("Entries");
            Check(
                "session log is newest-first and bounded to 200 entries",
                log.RootElement.GetProperty("NewestFirst").GetBoolean()
                && logEntries.GetArrayLength()
                    == PrivacySafeSupportBundleWriter.MaximumSessionLogEntries
                && logEntries[0].GetProperty("Message").GetString()!.Contains("entry=000", StringComparison.Ordinal)
                && logEntries[199].GetProperty("Message").GetString()!.Contains("entry=199", StringComparison.Ordinal),
                $"count={logEntries.GetArrayLength()}");

            using var sourceIdentity = JsonDocument.Parse(
                entries["source-identity.json"]);
            Check(
                "source identity keeps hash size unit and explicitly excludes bytes and path",
                sourceIdentity.RootElement.GetProperty("Sha256").GetString()
                    == fixture.SourceSha256
                && sourceIdentity.RootElement.GetProperty("ByteLength").GetInt64()
                    == fixture.SourceByteLength
                && !sourceIdentity.RootElement.GetProperty("SourceBytesIncluded").GetBoolean()
                && sourceIdentity.RootElement.GetProperty("Path").GetString()
                    == "<omitted-path>",
                sourceIdentity.RootElement.ToString());

            using var sourceQuality = JsonDocument.Parse(
                entries["source-quality.json"]);
            var retainedDiagnostics = sourceQuality.RootElement
                .GetProperty("Evidence")
                .GetProperty("Report")
                .GetProperty("GridDiagnostics");
            var retainedChecks = retainedDiagnostics
                .GetProperty("Checks")
                .EnumerateArray()
                .ToArray();
            var expectedDiagnostics = fixture.Record.SourceQualityEvidence!
                .Report!.GridDiagnostics!;
            Check(
                "exact recorded Source Quality identity is retained with its path omitted",
                sourceQuality.RootElement.GetProperty("State").GetString() == "Available"
                && sourceQuality.RootElement.GetProperty("Evidence")
                    .GetProperty("SourceQualitySha256").GetString()
                    == fixture.SourceQualitySha256
                && sourceQuality.RootElement.GetProperty("Evidence")
                    .GetProperty("Report").GetProperty("Source")
                    .GetProperty("Path").GetString() == "<omitted-path>",
                $"quality={fixture.SourceQualitySha256}");
            Check(
                "all four persisted grid diagnostics survive sanitization without private identity",
                retainedDiagnostics.GetProperty("State").GetString()
                    == expectedDiagnostics.State.ToString()
                && retainedDiagnostics.GetProperty("DeclaredCellCount").GetInt64()
                    == expectedDiagnostics.DeclaredCellCount
                && retainedDiagnostics.GetProperty("ObservedSampleCount").GetInt64()
                    == expectedDiagnostics.ObservedSampleCount
                && retainedDiagnostics.GetProperty("UniqueLocatorCount").GetInt64()
                    == expectedDiagnostics.UniqueLocatorCount
                && retainedChecks.Length == expectedDiagnostics.Checks.Count
                && retainedChecks.Zip(expectedDiagnostics.Checks).All(pair =>
                    pair.First.GetProperty("Code").GetString()
                        == pair.Second.Code.ToString()
                    && pair.First.GetProperty("State").GetString()
                        == pair.Second.State.ToString()
                    && pair.First.GetProperty("AffectedCount").GetInt64()
                        == pair.Second.AffectedCount
                    && pair.First.GetProperty("Message").GetString()
                        == pair.Second.Message)
                && !retainedDiagnostics.GetRawText().Contains(
                    privateRoot,
                    StringComparison.OrdinalIgnoreCase)
                && !retainedDiagnostics.GetRawText().Contains(
                    Environment.UserName,
                    StringComparison.OrdinalIgnoreCase)
                && !retainedDiagnostics.GetRawText().Contains(
                    Environment.MachineName,
                    StringComparison.OrdinalIgnoreCase),
                $"checks={retainedChecks.Length};state={retainedDiagnostics.GetProperty("State").GetString()}");

            using var currentResult = JsonDocument.Parse(
                entries["current-result.json"]);
            Check(
                "current result keeps decision metrics overlays and timing without environment or artifact paths",
                currentResult.RootElement.GetProperty("Status").GetString() == "Pass"
                && currentResult.RootElement.GetProperty("Metrics").GetArrayLength() == 1
                && currentResult.RootElement.GetProperty("Overlays").GetArrayLength() == 1
                && currentResult.RootElement.GetProperty("Timing").GetProperty("State").GetString() == "Available"
                && !currentResult.RootElement.TryGetProperty("Artifacts", out _)
                && !currentResult.RootElement.TryGetProperty("ExecutionEnvironment", out _),
                currentResult.RootElement.GetProperty("RunId").GetString() ?? string.Empty);

            var passSteps = currentResult.RootElement.GetProperty("Steps");
            var failSteps = fixture.Record.Steps!.ToArray();
            failSteps[0] = failSteps[0] with
            {
                Status = ResultStatus.Fail,
                Message = "Valid sample count 2 is below the 3..4 sample limits. Next action: inspect the missing-value mask and source coverage.",
                Metrics = [new InspectionRunMetric("Valid samples", MetricKind.Count, 2, "samples", ResultStatus.Fail)]
            };
            var failRecord = fixture.Record with
            {
                RunId = "run-support-fail",
                Status = ResultStatus.Fail,
                Message = "Filter coverage failed at step step.private. Review valid sample count 2 against the 3..4 sample limits.",
                Metrics = [new InspectionRunMetric("Valid samples", MetricKind.Count, 2, "samples", ResultStatus.Fail)],
                Steps = failSteps
            };
            var failPath = WriteRunRecord(root, "fail-run-record.json", failRecord);
            var failBundle = PrivacySafeSupportBundleWriter.Write(failPath, exportRoot, []);
            var failEntries = ReadEntries(failBundle);
            using var failResult = JsonDocument.Parse(failEntries["current-result.json"]);
            var failMetricStep = failResult.RootElement.GetProperty("Steps")[0];
            Check(
                "Pass and Fail bundles expose step metric limits and algorithm identity for offline triage",
                currentResult.RootElement.GetProperty("Status").GetString() == "Pass"
                && passSteps[0].GetProperty("Status").GetString() == "Pass"
                && passSteps[0].GetProperty("Metrics")[0].GetProperty("Value").GetDouble() == 4
                && passSteps[0].GetProperty("Message").GetString()!.Contains("3..4", StringComparison.Ordinal)
                && failResult.RootElement.GetProperty("Status").GetString() == "Fail"
                && failMetricStep.GetProperty("Status").GetString() == "Fail"
                && failMetricStep.GetProperty("Message").GetString()!.Contains("3..4", StringComparison.Ordinal)
                && failMetricStep.GetProperty("Metrics")[0].GetProperty("Status").GetString() == "Fail"
                && failMetricStep.GetProperty("SemanticFingerprint").GetString()!.Length == 64
                && failMetricStep.GetProperty("AlgorithmEvidence").GetProperty("SdkPackageId").GetString() == "OpenVisionLab.Vision3D",
                $"pass={currentResult.RootElement.GetProperty("Status").GetString()};fail={failResult.RootElement.GetProperty("Status").GetString()};limits=3..4 samples");

            var errorMessage = "Filter step stopped because source coverage could not produce a valid sample count. Repair: inspect Source Quality and the missing-value mask, then run Preview explicitly.";
            var errorStep = fixture.Record.Steps![0] with
            {
                Status = ResultStatus.Error,
                Message = errorMessage,
                Metrics = []
            };
            var errorRecord = fixture.Record with
            {
                RunId = "run-support-step-error",
                Status = ResultStatus.Error,
                Message = errorMessage,
                Metrics = [],
                Steps = [errorStep]
            };
            var errorPath = WriteRunRecord(root, "step-error-run-record.json", errorRecord);
            var errorBundle = PrivacySafeSupportBundleWriter.Write(errorPath, exportRoot, []);
            var errorEntries = ReadEntries(errorBundle);
            using var errorResult = JsonDocument.Parse(errorEntries["current-result.json"]);
            var retainedErrorStep = errorResult.RootElement.GetProperty("Steps")[0];
            Check(
                "controlled Step Error keeps the failing step cause repair action and algorithm identity",
                errorResult.RootElement.GetProperty("Status").GetString() == "Error"
                && retainedErrorStep.GetProperty("Id").GetString() == "step.private"
                && retainedErrorStep.GetProperty("Status").GetString() == "Error"
                && retainedErrorStep.GetProperty("Message").GetString() == errorMessage
                && retainedErrorStep.GetProperty("AlgorithmEvidence").GetProperty("AlgorithmDefinitionVersion").GetString() == "filter-fixture-v1"
                && retainedErrorStep.GetProperty("Message").GetString()!.Contains("run Preview explicitly", StringComparison.Ordinal),
                retainedErrorStep.GetProperty("Message").GetString() ?? string.Empty);

            var rejectedRecipeSha256 = new string('A', 64);
            var rejectedSourceSha256 = new string('B', 64);
            var rejectionMessage = $"Recipe/source identity rejected at {privateRoot}; operator={Environment.UserName}; machine={Environment.MachineName}; expected recipe {fixture.Record.Recipe.Sha256} and source {fixture.Record.Source.Sha256}, actual recipe {rejectedRecipeSha256} and source {rejectedSourceSha256}. Next action: reopen the recorded recipe and exact source before Run.";
            var rejectedSource = fixture.Record.Source with
            {
                Path = Path.Combine(privateRoot, "rejected-private-source.C3D"),
                Sha256 = rejectedSourceSha256
            };
            var rejectedRecord = fixture.Record with
            {
                RunId = "run-support-identity-rejection",
                Recipe = fixture.Record.Recipe with
                {
                    Path = Path.Combine(privateRoot, "missing-private-recipe.ov3d-recipe.json"),
                    Sha256 = rejectedRecipeSha256
                },
                Source = rejectedSource,
                Status = ResultStatus.Error,
                Message = rejectionMessage,
                Metrics = [],
                Steps =
                [
                    fixture.Record.Steps![0] with
                    {
                        Status = ResultStatus.Error,
                        Message = rejectionMessage,
                        Metrics = []
                    }
                ],
                SourceQualityEvidence = InspectionRunSourceQualityEvidence.Unavailable(
                    $"Identity rejection prevented Source Quality admission at {privateRoot}; operator={Environment.UserName}; machine={Environment.MachineName}.")
            };
            var rejectedPath = WriteRunRecord(root, "identity-rejection-run-record.json", rejectedRecord);
            var rejectedBundle = PrivacySafeSupportBundleWriter.Write(rejectedPath, exportRoot, []);
            var rejectedEntries = ReadEntries(rejectedBundle);
            using var rejectedRecipe = JsonDocument.Parse(rejectedEntries["recipe.json"]);
            using var rejectedQuality = JsonDocument.Parse(rejectedEntries["source-quality.json"]);
            using var rejectedResult = JsonDocument.Parse(rejectedEntries["current-result.json"]);
            Check(
                "identity rejection bundle exposes recorded hashes rejection reason and next action",
                rejectedRecipe.RootElement.GetProperty("State").GetString() == "Unavailable"
                && rejectedQuality.RootElement.GetProperty("State").GetString() == "Unavailable"
                && rejectedResult.RootElement.GetProperty("Status").GetString() == "Error"
                && rejectedResult.RootElement.GetProperty("Recipe").GetProperty("Sha256").GetString() == rejectedRecipeSha256
                && rejectedResult.RootElement.GetProperty("Source").GetProperty("Sha256").GetString() == rejectedSourceSha256
                && rejectedResult.RootElement.GetProperty("Message").GetString()!.Contains("Next action", StringComparison.Ordinal)
                && rejectedResult.RootElement.GetProperty("Steps")[0].GetProperty("AlgorithmEvidence").GetProperty("SdkPackageVersion").GetString() == "1.0.0",
                $"recipe={rejectedRecipe.RootElement.GetProperty("State").GetString()};quality={rejectedQuality.RootElement.GetProperty("State").GetString()};status={rejectedResult.RootElement.GetProperty("Status").GetString()}");
            var rejectedText = string.Join(
                "\n",
                rejectedEntries.Values.Select(bytes => Encoding.UTF8.GetString(bytes)));
            Check(
                "identity rejection adversarial free text omits private paths labeled user and machine identity and raw bytes",
                !rejectedText.Contains(privateRoot, StringComparison.OrdinalIgnoreCase)
                && !rejectedText.Contains($"operator={Environment.UserName}", StringComparison.OrdinalIgnoreCase)
                && !rejectedText.Contains($"machine={Environment.MachineName}", StringComparison.OrdinalIgnoreCase)
                && !rejectedText.Contains(fixture.RawSourceMarker, StringComparison.Ordinal)
                && rejectedResult.RootElement.GetProperty("Message").GetString()!.Contains("<omitted>", StringComparison.Ordinal),
                "private path, labeled operator/machine, and raw marker absent");

            var tamperedPath = Path.Combine(root, "tampered-support.zip");
            File.Copy(first, tamperedPath);
            using (var tamperedArchive = ZipFile.Open(tamperedPath, ZipArchiveMode.Update))
            {
                var originalResultEntry = tamperedArchive.GetEntry("current-result.json")!;
                originalResultEntry.Delete();
                var replacement = tamperedArchive.CreateEntry("current-result.json");
                using var writer = new StreamWriter(replacement.Open(), Encoding.UTF8);
                writer.Write(Encoding.UTF8.GetString(entries["current-result.json"]));
                writer.Write(' ');
            }

            var tamperedEntries = ReadEntries(tamperedPath);
            using var tamperedManifest = JsonDocument.Parse(tamperedEntries["manifest.json"]);
            var tamperDetected = tamperedManifest.RootElement
                .GetProperty("Payloads")
                .EnumerateArray()
                .Any(payload =>
                {
                    var name = payload.GetProperty("Entry").GetString()!;
                    var bytes = tamperedEntries[name];
                    return payload.GetProperty("Length").GetInt32() != bytes.Length
                        || !string.Equals(
                            payload.GetProperty("Sha256").GetString(),
                            Convert.ToHexString(SHA256.HashData(bytes)),
                            StringComparison.OrdinalIgnoreCase);
                });
            Check(
                "manifest length and SHA-256 detect payload tampering",
                tamperDetected,
                $"detected={tamperDetected}");

            var blockedTargetRoot = Path.Combine(root, "blocked-target-root");
            File.WriteAllText(blockedTargetRoot, "This file blocks directory creation.");
            var exportCountBeforeWriteFailure = Directory.GetFiles(exportRoot, "*.zip").Length;
            var writeFailed = false;
            try
            {
                PrivacySafeSupportBundleWriter.Write(fixture.RunRecordPath, blockedTargetRoot, []);
            }
            catch (IOException)
            {
                writeFailed = true;
            }

            var recoveryBundle = PrivacySafeSupportBundleWriter.Write(fixture.RunRecordPath, exportRoot, []);
            Check(
                "write failure publishes no ZIP or staging file and a later valid export recovers",
                writeFailed
                && Directory.GetFiles(exportRoot, "*.zip").Length == exportCountBeforeWriteFailure + 1
                && Directory.GetFiles(exportRoot, "*.staging.*", SearchOption.TopDirectoryOnly).Length == 0
                && File.Exists(recoveryBundle),
                $"failed={writeFailed};recovered={File.Exists(recoveryBundle)};staging={Directory.GetFiles(exportRoot, "*.staging.*", SearchOption.TopDirectoryOnly).Length}");

            var legacy = CreateLegacyFixture(root, fixture);
            var legacyBundle = PrivacySafeSupportBundleWriter.Write(
                legacy,
                exportRoot,
                []);
            var legacyEntries = ReadEntries(legacyBundle);
            using var legacyRecipe = JsonDocument.Parse(legacyEntries["recipe.json"]);
            using var legacyQuality = JsonDocument.Parse(legacyEntries["source-quality.json"]);
            Check(
                "missing recipe and legacy Source Quality are explicit unavailable payloads",
                legacyRecipe.RootElement.GetProperty("State").GetString() == "Unavailable"
                && legacyQuality.RootElement.GetProperty("State").GetString() == "Unavailable"
                && legacyRecipe.RootElement.GetProperty("Message").GetString()!.Contains("unavailable", StringComparison.OrdinalIgnoreCase)
                && legacyQuality.RootElement.GetProperty("Message").GetString()!.Contains("legacy", StringComparison.OrdinalIgnoreCase),
                "recipe=Unavailable;sourceQuality=Unavailable");

            var invalid = CreateInvalidQualityFixture(root, fixture);
            var exportCountBeforeInvalid = Directory.GetFiles(exportRoot, "*.zip").Length;
            var invalidRejected = false;
            try
            {
                PrivacySafeSupportBundleWriter.Write(invalid, exportRoot, []);
            }
            catch (InvalidDataException)
            {
                invalidRejected = true;
            }
            Check(
                "invalid Source Quality fails closed without leaving a ZIP",
                invalidRejected
                && Directory.GetFiles(exportRoot, "*.zip").Length == exportCountBeforeInvalid,
                $"rejected={invalidRejected};zipCount={Directory.GetFiles(exportRoot, "*.zip").Length}");
            Check(
                "rejected export leaves no sibling staging ZIP",
                Directory.GetFiles(exportRoot, "*.staging.*", SearchOption.TopDirectoryOnly).Length == 0,
                $"staging={Directory.GetFiles(exportRoot, "*.staging.*", SearchOption.TopDirectoryOnly).Length}");

            var recentPath = Path.Combine(root, "recent.json");
            var viewModel = new ShellMainWindowViewModel(
                runRecordPath: fixture.RunRecordPath,
                recentRunRecordsPath: recentPath);
            var stepCount = viewModel.Workbench.PipelineSteps.Count;
            var logCount = viewModel.Workbench.RunLog.Count;
            var dirty = viewModel.Workbench.IsDirty;
            var vmExported = viewModel.ExportPrivacySafeSupportBundle(
                exportRoot,
                out var vmPath);
            Check(
                "ViewModel export is enabled and presentation-only",
                viewModel.ExportPrivacySafeSupportBundleCommand.CanExecute(null)
                && vmExported
                && File.Exists(vmPath)
                && viewModel.Workbench.PipelineSteps.Count == stepCount
                && viewModel.Workbench.RunLog.Count == logCount
                && viewModel.Workbench.IsDirty == dirty
                && !viewModel.Workbench.IsSelectedStepPreviewRunning
                && !viewModel.Workbench.IsValidationSetRunning,
                $"exported={vmExported};steps={stepCount}->{viewModel.Workbench.PipelineSteps.Count};logs={logCount}->{viewModel.Workbench.RunLog.Count};dirty={dirty}->{viewModel.Workbench.IsDirty}");

            var requestCount = 0;
            viewModel.ExportPrivacySafeSupportBundleRequested += (_, _) => requestCount++;
            viewModel.ExportPrivacySafeSupportBundleCommand.Execute(null);
            Check(
                "command raises one explicit folder-selection request and does not auto-export",
                requestCount == 1
                && Directory.GetFiles(exportRoot, "*.zip").Length
                    == exportCountBeforeInvalid + 1,
                $"requests={requestCount};zipCount={Directory.GetFiles(exportRoot, "*.zip").Length}");
        }
        catch (Exception exception)
        {
            lines.Add($"FAIL | unexpected exception | {exception.GetType().Name}: {exception.Message}");
        }

        var outputDirectory = Path.GetDirectoryName(Path.GetFullPath(reportPath));
        if (!string.IsNullOrWhiteSpace(outputDirectory))
        {
            Directory.CreateDirectory(outputDirectory);
        }

        var succeeded = passed == total
            && total > 0
            && !lines.Any(line => line.StartsWith(
                "FAIL | unexpected exception",
                StringComparison.Ordinal));
        lines.Add($"Result: {(succeeded ? "Pass" : "Fail")} ({passed}/{total} checks)");
        File.WriteAllLines(reportPath, lines);
        summary = $"Privacy-safe support bundle verification: {(succeeded ? "Pass" : "Fail")} ({passed}/{total} checks)";
        return succeeded;
    }

    private static Fixture CreateFixture(string root)
    {
        var rawSourceMarker = "RAW_3D_SOURCE_BYTES_SECRET_MARKER";
        var sourcePath = Path.Combine(root, "private-source.C3D");
        File.WriteAllText(sourcePath, rawSourceMarker);
        var sourceBytes = File.ReadAllBytes(sourcePath);
        var sourceSha256 = Convert.ToHexString(SHA256.HashData(sourceBytes));
        var recipePath = Path.Combine(root, "private-recipe.ov3d-recipe.json");
        var document = new ToolRecipeDocument(
            ToolRecipeDocument.CurrentSchemaVersion,
            "Operator private recipe name",
            new ToolRecipeSource(
                "source.private",
                "Private source file name",
                "C3D",
                "raw-height",
                "frame.private",
                sourcePath,
                sourceBytes.LongLength,
                sourceSha256,
                2,
                2,
                new ToolRecipeAcquisitionProvenance(
                    ToolRecipeAcquisitionProvenanceState.Available,
                    $"operator={Environment.UserName};path={sourcePath}",
                    $"machine={Environment.MachineName}")),
            [],
            [
                new ToolRecipeStep(
                    "step.private",
                    "filter",
                    "MarkerPrivateTool",
                    1,
                    ["source.private"],
                    "result.private",
                    [
                        new ToolRecipeParameter("Method", "Median"),
                        new ToolRecipeParameter("KernelSize", "3"),
                        new ToolRecipeParameter("MissingValuePolicy", "PreserveMask"),
                        new ToolRecipeParameter("BoundaryPolicy", "AvailableNeighbors")
                    ])
            ], Category: "MarkerCategory", InspectionTarget: "MarkerTarget", Description: "MarkerOperatorNote");
        ToolRecipeDocumentStore.Save(recipePath, document);
        var recipeSha256 = Convert.ToHexString(
            SHA256.HashData(File.ReadAllBytes(recipePath)));
        var source = new InspectionRunSource(
            "source.private",
            sourcePath,
            sourceSha256,
            sourceBytes.LongLength,
            "raw-height");
        var report = new SourceQualityReport(
            SourceQualityReport.CurrentSchemaVersion,
            new SourceQualitySourceIdentity(
                source.EntityId,
                "C3D",
                sourcePath,
                source.ByteLength,
                source.Sha256,
                source.Sha256),
            new SourceQualityGrid(2, 2, 4),
            new SourceQualityCoverage(
                4,
                4,
                0,
                1.0,
                0.0,
                "explicit-mask",
                new SourceQualityInvalidCellMaskIdentity(
                    "1.0",
                    "packed-bit-lsb0",
                    1,
                    Convert.ToHexString(SHA256.HashData([0])))),
            new SourceQualityHeightStatistics("raw-height", 1, 4, 2.5, null),
            new SourceQualityCoordinateContext(
                "raw-height",
                "frame.private",
                "c3d-grid-index"),
            $"path={sourcePath};operator={Environment.UserName}",
            false,
            [
                new SourceQualityChannelAvailability(
                    SourceQualityChannel.Height,
                    SourceQualityChannelState.Available,
                    $"source={sourcePath}")
            ])
        {
            GridDiagnostics = new SourceQualityGridDiagnostics(
                SourceQualityGridDiagnostics.CurrentSchemaVersion,
                SourceQualityGridDiagnosticState.Pass,
                4,
                4,
                4,
                [
                    new SourceQualityGridDiagnosticCheck(
                        SourceQualityGridDiagnosticCode.Topology,
                        SourceQualityGridDiagnosticState.Pass,
                        0,
                        null,
                        null,
                        null,
                        null,
                        "Declared grid topology matches the observed samples."),
                    new SourceQualityGridDiagnosticCheck(
                        SourceQualityGridDiagnosticCode.LocatorMonotonicity,
                        SourceQualityGridDiagnosticState.Pass,
                        0,
                        null,
                        null,
                        null,
                        null,
                        "Grid locators are monotonic in row-major order."),
                    new SourceQualityGridDiagnosticCheck(
                        SourceQualityGridDiagnosticCode.DuplicateLocator,
                        SourceQualityGridDiagnosticState.Pass,
                        0,
                        null,
                        null,
                        null,
                        null,
                        "Grid locators are unique."),
                    new SourceQualityGridDiagnosticCheck(
                        SourceQualityGridDiagnosticCode.CoordinateFiniteness,
                        SourceQualityGridDiagnosticState.Pass,
                        0,
                        null,
                        null,
                        null,
                        null,
                        "Grid coordinates are finite.")
                ])
        };
        var quality = InspectionRunSourceQualityEvidence.Available(source, report);
        var runRecordPath = Path.Combine(root, "private-run-record.json");
        var timing = InspectionRunTiming.Available(
            InspectionRunTiming.StopwatchClock,
            2.5,
            [new InspectionRunStageTiming(InspectionRunTiming.ToolExecutionStage, 2.5)],
            "Recorded from the ordered run.");
        var record = new InspectionRunRecord(
            InspectionRunRecord.CurrentSchemaVersion,
            "run-private-support",
            new DateTimeOffset(2026, 8, 18, 4, 0, 0, TimeSpan.Zero),
            new InspectionRunRecipe(
                "tool-recipe",
                ToolRecipeDocument.CurrentSchemaVersion,
                recipePath,
                recipeSha256),
            source,
            "Median Filter Coverage",
            ResultStatus.Pass,
            $"Valid sample count 4 is within the 3..4 sample limits; evidence path={root}; operator={Environment.UserName}; machine={Environment.MachineName}.",
            2.5,
            [new InspectionRunMetric("Valid samples", MetricKind.Count, 4, "samples", ResultStatus.Pass)],
            [new InspectionRunOverlay("overlay.private", OverlayKind.Point, "Private overlay", ResultStatus.Pass, source.EntityId)],
            "NotCompared",
            new InspectionRunArtifacts(
                Path.Combine(root, "runner.txt"),
                null,
                null,
                runRecordPath,
                Path.Combine(root, "run.html"),
                Path.Combine(root, "run.csv")))
        {
            SourceQualityEvidence = quality,
            Steps =
            [
                new InspectionRunStepResult(
                    0,
                    "step.private",
                    "filter",
                    "Filter",
                    [source.EntityId],
                    "result.private",
                    ResultStatus.Pass,
                    "Valid sample count 4 is within the 3..4 sample limits.",
                    2.5,
                    [new InspectionRunMetric("Valid samples", MetricKind.Count, 4, "samples", ResultStatus.Pass)],
                    [])
                {
                    SemanticFingerprint = new string('1', 64),
                    AlgorithmEvidence = new InspectionRunAlgorithmEvidence(
                        "filter-fixture-v1",
                        "OpenVisionLab.Vision3D",
                        "1.0.0")
                }
            ],
            Timing = timing,
            ExecutionEnvironment = new InspectionRunEnvironment(
                "OpenVisionLab 3D Studio",
                "private",
                "1.0",
                "commit",
                "clean",
                ".NET",
                Environment.UserName,
                Environment.MachineName)
        };
        File.WriteAllText(
            runRecordPath,
            JsonSerializer.Serialize(record, JsonOptions));
        return new Fixture(
            runRecordPath,
            sourceSha256,
            sourceBytes.LongLength,
            quality.SourceQualitySha256,
            rawSourceMarker,
            record);
    }

    private static string CreateLegacyFixture(string root, Fixture fixture)
    {
        var path = Path.Combine(root, "legacy-run-record.json");
        var record = fixture.Record with
        {
            RunId = "run-legacy-support",
            Recipe = fixture.Record.Recipe with
            {
                Path = Path.Combine(root, "missing.recipe.json")
            },
            SourceQualityEvidence = null
        };
        File.WriteAllText(path, JsonSerializer.Serialize(record, JsonOptions));
        return path;
    }

    private static string CreateInvalidQualityFixture(
        string root,
        Fixture fixture)
    {
        var path = Path.Combine(root, "invalid-quality-run-record.json");
        var evidence = fixture.Record.SourceQualityEvidence! with
        {
            SourceQualitySha256 = new string('0', 64)
        };
        var record = fixture.Record with
        {
            RunId = "run-invalid-quality",
            SourceQualityEvidence = evidence
        };
        File.WriteAllText(path, JsonSerializer.Serialize(record, JsonOptions));
        return path;
    }

    private static string WriteRunRecord(
        string root,
        string fileName,
        InspectionRunRecord record)
    {
        var path = Path.Combine(root, fileName);
        File.WriteAllText(path, JsonSerializer.Serialize(record, JsonOptions));
        return path;
    }

    private static Dictionary<string, byte[]> ReadEntries(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        return archive.Entries.ToDictionary(
            entry => entry.FullName,
            entry =>
            {
                using var stream = entry.Open();
                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                return memory.ToArray();
            },
            StringComparer.Ordinal);
    }

    private sealed record Fixture(
        string RunRecordPath,
        string SourceSha256,
        long SourceByteLength,
        string SourceQualitySha256,
        string RawSourceMarker,
        InspectionRunRecord Record);
}
