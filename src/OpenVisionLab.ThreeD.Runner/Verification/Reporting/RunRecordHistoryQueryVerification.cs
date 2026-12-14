using System.Text;
using System.Text.Json;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

internal static class RunRecordHistoryQueryVerification
{
    public static int Run(string reportPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportPath);

        var reportDirectory = Path.GetDirectoryName(Path.GetFullPath(reportPath))!;
        var fixtureRoot = Path.Combine(
            reportDirectory,
            $"run-record-history-query-fixture-{Guid.NewGuid():N}");
        var checks = new List<VerificationCase>();
        try
        {
            Directory.CreateDirectory(fixtureRoot);
            var newRecord = WriteRecord(
                fixtureRoot,
                "run-new",
                new DateTimeOffset(2026, 9, 10, 6, 4, 0, TimeSpan.Zero),
                ResultStatus.Pass,
                "Tool|new",
                "recipe|new.json",
                "source\nnew.C3D",
                5.0);
            var tieB = WriteRecord(
                fixtureRoot,
                "run-tie-b",
                new DateTimeOffset(2026, 9, 10, 6, 3, 0, TimeSpan.Zero),
                ResultStatus.Warning,
                "Tool B",
                elapsedMilliseconds: 2.5);
            var tieA = WriteRecord(
                fixtureRoot,
                "run-tie-a",
                new DateTimeOffset(2026, 9, 10, 6, 3, 0, TimeSpan.Zero),
                ResultStatus.Fail,
                "Tool A",
                elapsedMilliseconds: 7.5);
            WriteRecord(
                fixtureRoot,
                "run-old",
                new DateTimeOffset(2026, 9, 10, 6, 2, 0, TimeSpan.Zero),
                ResultStatus.Pass,
                "Tool old",
                elapsedMilliseconds: 0.5);
            WriteRecord(
                fixtureRoot,
                "run-old.staging.fixture",
                new DateTimeOffset(2026, 9, 10, 6, 5, 0, TimeSpan.Zero),
                ResultStatus.Error,
                "Staging tool",
                elapsedMilliseconds: 11.0);
            var invalidDirectory = Path.Combine(fixtureRoot, "invalid");
            Directory.CreateDirectory(invalidDirectory);
            var invalidPath = Path.Combine(invalidDirectory, "run-record.json");
            File.WriteAllText(invalidPath, "{ invalid", new UTF8Encoding(false));

            var query = RunRecordHistoryQuery.Read(fixtureRoot);
            checks.Add(Check(
                "valid-record-count-excludes-staging-and-invalid",
                query.Records.Count == 4
                && query.CandidateCount == 6
                && query.StagingPathCount == 1
                && query.Issues.Count == 1,
                $"records={query.Records.Count};candidates={query.CandidateCount};staging={query.StagingPathCount};issues={query.Issues.Count}"));
            checks.Add(Check(
                "record-order-is-newest-then-run-id",
                query.Records.Select(record => record.RunId).SequenceEqual(
                [
                    "run-new",
                    "run-tie-a",
                    "run-tie-b",
                    "run-old"
                ]),
                string.Join(",", query.Records.Select(record => record.RunId))));
            checks.Add(Check(
                "projection-retains-status-tool-and-step-count",
                query.Records[0].Status == ResultStatus.Pass
                && query.Records[0].ToolName == "Tool|new"
                && query.Records[0].StepCount == 1
                && query.Records[0].RecipePath.EndsWith(
                    "recipe|new.json",
                    StringComparison.Ordinal)
                && query.Records[0].SourcePath.Contains(
                    "source\nnew.C3D",
                    StringComparison.Ordinal),
                $"status={query.Records[0].Status};tool={query.Records[0].ToolName};steps={query.Records[0].StepCount}"));
            checks.Add(Check(
                "query-does-not-load-recipe-or-source-files",
                query.Records.All(record =>
                    !File.Exists(record.RecipePath)
                    && !File.Exists(record.SourcePath)),
                "all projected source and recipe paths remain absent"));
            checks.Add(Check(
                "malformed-record-is-reported-with-path",
                query.Issues[0].JsonPath == Path.GetFullPath(invalidPath)
                && query.Issues[0].Reason.Contains(
                    "JsonException",
                    StringComparison.Ordinal),
                query.Issues[0].Reason));
            checks.Add(Check(
                "status-filter-is-inclusive-and-retains-issues",
                RunRecordHistoryQuery.Read(
                    fixtureRoot,
                    new RunRecordHistoryQueryOptions(Status: ResultStatus.Pass)) is { Records.Count: 2, FilteredOutRecordCount: 2 } statusQuery
                && statusQuery.Records.All(record => record.Status == ResultStatus.Pass)
                && statusQuery.Issues.Count == 1,
                "status=Pass returns both valid pass records and preserves malformed issues"));
            checks.Add(Check(
                "exact-tool-filter-is-ordinal",
                RunRecordHistoryQuery.Read(
                    fixtureRoot,
                    new RunRecordHistoryQueryOptions(ToolName: "Tool A")) is { Records.Count: 1, FilteredOutRecordCount: 3 } toolQuery
                && toolQuery.Records[0].RunId == "run-tie-a",
                "tool=Tool A returns only run-tie-a"));
            checks.Add(Check(
                "utc-window-is-inclusive",
                RunRecordHistoryQuery.Read(
                    fixtureRoot,
                    new RunRecordHistoryQueryOptions(
                        FromUtc: new DateTimeOffset(2026, 9, 10, 6, 3, 0, TimeSpan.Zero),
                        ToUtc: new DateTimeOffset(2026, 9, 10, 6, 4, 0, TimeSpan.Zero))) is { Records.Count: 3, FilteredOutRecordCount: 1 } timeQuery
                && timeQuery.Records.Select(record => record.RunId).SequenceEqual(
                ["run-new", "run-tie-a", "run-tie-b"]),
                "from/to boundaries include both endpoints"));
            checks.Add(Check(
                "invalid-utc-window-fails-closed",
                Throws<ArgumentException>(() => RunRecordHistoryQuery.Read(
                    fixtureRoot,
                    new RunRecordHistoryQueryOptions(
                        FromUtc: new DateTimeOffset(2026, 9, 10, 6, 4, 0, TimeSpan.Zero),
                        ToUtc: new DateTimeOffset(2026, 9, 10, 6, 3, 0, TimeSpan.Zero)))),
                "from after to is rejected"));
            var batchSummary = RunRecordHistoryQuery.Summarize(query);
            checks.Add(Check(
                "batch-summary-is-deterministic-and-excludes-invalid-records",
                batchSummary.RecordCount == 4
                && batchSummary.TotalElapsedMilliseconds == 15.5
                && batchSummary.MinimumElapsedMilliseconds == 0.5
                && batchSummary.MaximumElapsedMilliseconds == 7.5
                && batchSummary.AverageElapsedMilliseconds == 3.875
                && batchSummary.EarliestRecordedAtUtc == new DateTimeOffset(2026, 9, 10, 6, 2, 0, TimeSpan.Zero)
                && batchSummary.LatestRecordedAtUtc == new DateTimeOffset(2026, 9, 10, 6, 4, 0, TimeSpan.Zero)
                && batchSummary.DistinctToolCount == 4
                && batchSummary.DistinctRecipeCount == 4
                && batchSummary.DistinctSourceCount == 4
                && !batchSummary.ElapsedSaturated,
                $"records={batchSummary.RecordCount};total={batchSummary.TotalElapsedMilliseconds};average={batchSummary.AverageElapsedMilliseconds};tools={batchSummary.DistinctToolCount}"));
            var emptySummary = RunRecordHistoryQuery.Summarize(
                new RunRecordHistoryQueryResult(
                    fixtureRoot,
                    0,
                    0,
                    [],
                    [],
                    0,
                    new RunRecordHistoryQueryOptions()));
            checks.Add(Check(
                "empty-batch-summary-is-explicit",
                emptySummary.RecordCount == 0
                && emptySummary.TotalElapsedMilliseconds == 0.0
                && emptySummary.MinimumElapsedMilliseconds is null
                && emptySummary.MaximumElapsedMilliseconds is null
                && emptySummary.AverageElapsedMilliseconds is null
                && emptySummary.EarliestRecordedAtUtc is null
                && emptySummary.LatestRecordedAtUtc is null
                && !emptySummary.ElapsedSaturated,
                "empty summary has no fabricated range or timing"));

            var missingRoot = Path.Combine(fixtureRoot, "missing-root");
            checks.Add(Check(
                "missing-root-fails-closed",
                Throws<DirectoryNotFoundException>(
                    () => RunRecordHistoryQuery.Read(missingRoot)),
                missingRoot));

            var summaryPath = Path.Combine(reportDirectory, "run-record-history-query-summary.txt");
            var firstExitCode = RunRecordHistoryExecution.Run(fixtureRoot, summaryPath);
            var firstSummary = File.ReadAllBytes(summaryPath);
            var secondExitCode = RunRecordHistoryExecution.Run(fixtureRoot, summaryPath);
            var secondSummary = File.ReadAllBytes(summaryPath);
            var summaryText = Encoding.UTF8.GetString(secondSummary);
            checks.Add(Check(
                "runner-command-writes-repeatable-summary",
                firstExitCode == 0
                && secondExitCode == 0
                && firstSummary.AsSpan().SequenceEqual(secondSummary)
                && summaryText.Contains("Records|4", StringComparison.Ordinal)
                && summaryText.Contains("StagingIgnored|1", StringComparison.Ordinal)
                && summaryText.Contains(
                    "Filter|status=Any|tool=Any|fromUtc=Any|toUtc=Any",
                    StringComparison.Ordinal)
                && summaryText.Contains("FilteredOut|0", StringComparison.Ordinal)
                && summaryText.Contains(
                    "ElapsedSummary|records=4|totalMs=15.5|minMs=0.5|maxMs=7.5|averageMs=3.875|saturated=False",
                    StringComparison.Ordinal)
                && summaryText.Contains(
                    "RecordedAtRange|earliestUtc=2026-09-10T06:02:00.0000000+00:00|latestUtc=2026-09-10T06:04:00.0000000+00:00",
                    StringComparison.Ordinal)
                && summaryText.Contains(
                    "Distinct|tools=4|recipes=4|sources=4",
                    StringComparison.Ordinal)
                && summaryText.Contains("Status|Pass|2", StringComparison.Ordinal)
                && summaryText.Contains("Status|Fail|1", StringComparison.Ordinal)
                && summaryText.Contains("Status|Warning|1", StringComparison.Ordinal),
                $"firstExit={firstExitCode};secondExit={secondExitCode};bytes={secondSummary.Length}"));
            var filteredSummaryPath = Path.Combine(
                reportDirectory,
                "run-record-history-query-filtered-summary.txt");
            var filteredExitCode = RunRecordHistoryExecution.Run(
                fixtureRoot,
                filteredSummaryPath,
                new RunRecordHistoryQueryOptions(Status: ResultStatus.Pass));
            var filteredSummary = File.ReadAllText(filteredSummaryPath);
            checks.Add(Check(
                "runner-filtered-summary-is-deterministic",
                filteredExitCode == 0
                && filteredSummary.Contains("Filter|status=Pass", StringComparison.Ordinal)
                && filteredSummary.Contains("FilteredOut|2", StringComparison.Ordinal)
                && filteredSummary.Contains("Records|2", StringComparison.Ordinal)
                && filteredSummary.Contains("Status|Pass|2", StringComparison.Ordinal)
                && !filteredSummary.Contains("run-tie-a", StringComparison.Ordinal),
                $"exit={filteredExitCode};bytes={filteredSummary.Length}"));
            var csvPath = Path.Combine(
                reportDirectory,
                "run-record-history.csv");
            var firstCsvExitCode = RunRecordHistoryExecution.Run(
                fixtureRoot,
                summaryPath,
                csvReportPath: csvPath);
            var firstCsv = File.ReadAllBytes(csvPath);
            var secondCsvExitCode = RunRecordHistoryExecution.Run(
                fixtureRoot,
                summaryPath,
                csvReportPath: csvPath);
            var secondCsv = File.ReadAllBytes(csvPath);
            var csvText = Encoding.UTF8.GetString(secondCsv);
            checks.Add(Check(
                "runner-history-csv-is-repeatable-and-escaped",
                firstCsvExitCode == 0
                && secondCsvExitCode == 0
                && firstCsv.AsSpan().SequenceEqual(secondCsv)
                && csvText.StartsWith("\"RunId\",\"RecordedAtUtc\",\"Status\"", StringComparison.Ordinal)
                && csvText.Contains("\"Tool|new\"", StringComparison.Ordinal)
                && csvText.Contains("source\nnew.C3D\",\"5\"", StringComparison.Ordinal)
                && csvText.Contains("\"run-new\"", StringComparison.Ordinal),
                $"firstExit={firstCsvExitCode};secondExit={secondCsvExitCode};bytes={secondCsv.Length}"));
            var filteredCsvPath = Path.Combine(
                reportDirectory,
                "run-record-history-filtered.csv");
            var filteredCsvExitCode = RunRecordHistoryExecution.Run(
                fixtureRoot,
                summaryPath,
                new RunRecordHistoryQueryOptions(Status: ResultStatus.Pass),
                filteredCsvPath);
            var filteredCsvText = File.ReadAllText(filteredCsvPath);
            checks.Add(Check(
                "runner-history-csv-respects-filter",
                filteredCsvExitCode == 0
                && filteredCsvText.Contains("\"run-new\"", StringComparison.Ordinal)
                && filteredCsvText.Contains("\"run-old\"", StringComparison.Ordinal)
                && !filteredCsvText.Contains("\"run-tie-a\"", StringComparison.Ordinal),
                $"exit={filteredCsvExitCode};bytes={filteredCsvText.Length}"));
            var jsonPath = Path.Combine(
                reportDirectory,
                "run-record-history.json");
            var firstJsonExitCode = RunRecordHistoryExecution.Run(
                fixtureRoot,
                summaryPath,
                jsonReportPath: jsonPath);
            var firstJson = File.ReadAllBytes(jsonPath);
            var secondJsonExitCode = RunRecordHistoryExecution.Run(
                fixtureRoot,
                summaryPath,
                jsonReportPath: jsonPath);
            var secondJson = File.ReadAllBytes(jsonPath);
            using var jsonDocument = JsonDocument.Parse(secondJson);
            var jsonRoot = jsonDocument.RootElement;
            var jsonRecords = jsonRoot.GetProperty("records");
            var jsonIssues = jsonRoot.GetProperty("issues");
            var jsonSummary = jsonRoot.GetProperty("summary");
            checks.Add(Check(
                "runner-history-json-is-repeatable-and-complete",
                firstJsonExitCode == 0
                && secondJsonExitCode == 0
                && firstJson.AsSpan().SequenceEqual(secondJson)
                && jsonRoot.GetProperty("schemaVersion").GetInt32() == 1
                && jsonRoot.GetProperty("candidateCount").GetInt32() == 6
                && jsonRoot.GetProperty("stagingPathCount").GetInt32() == 1
                && jsonRoot.GetProperty("filteredOutRecordCount").GetInt32() == 0
                && jsonRecords.GetArrayLength() == 4
                && jsonRecords[0].GetProperty("status").GetString() == "Pass"
                && jsonRecords[0].GetProperty("recordedAtUtc").GetString() == "2026-09-10T06:04:00.0000000+00:00"
                && jsonIssues.GetArrayLength() == 1
                && jsonSummary.GetProperty("recordCount").GetInt32() == 4
                && jsonSummary.GetProperty("distinctToolCount").GetInt32() == 4,
                $"firstExit={firstJsonExitCode};secondExit={secondJsonExitCode};bytes={secondJson.Length}"));
            var filteredJsonPath = Path.Combine(
                reportDirectory,
                "run-record-history-filtered.json");
            var filteredJsonExitCode = RunRecordHistoryExecution.Run(
                fixtureRoot,
                summaryPath,
                new RunRecordHistoryQueryOptions(Status: ResultStatus.Pass),
                jsonReportPath: filteredJsonPath);
            using var filteredJsonDocument = JsonDocument.Parse(
                File.ReadAllBytes(filteredJsonPath));
            var filteredJsonRoot = filteredJsonDocument.RootElement;
            var filteredJsonRecords = filteredJsonRoot.GetProperty("records");
            checks.Add(Check(
                "runner-history-json-respects-filter",
                filteredJsonExitCode == 0
                && filteredJsonRoot.GetProperty("filter").GetProperty("status").GetString() == "Pass"
                && filteredJsonRoot.GetProperty("filteredOutRecordCount").GetInt32() == 2
                && filteredJsonRecords.GetArrayLength() == 2
                && filteredJsonRecords.EnumerateArray().Any(
                    record => record.GetProperty("runId").GetString() == "run-new")
                && !filteredJsonRecords.EnumerateArray().Any(
                    record => record.GetProperty("runId").GetString() == "run-tie-a"),
                $"exit={filteredJsonExitCode};records={filteredJsonRecords.GetArrayLength()}"));
            var collisionPath = Path.Combine(
                reportDirectory,
                "run-record-history-collision.txt");
            const string collisionSentinel = "existing text report must remain";
            File.WriteAllText(collisionPath, collisionSentinel);
            var collisionExitCode = RunRecordHistoryExecution.Run(
                fixtureRoot,
                collisionPath,
                csvReportPath: collisionPath);
            var collisionText = File.ReadAllText(collisionPath);
            checks.Add(Check(
                "runner-history-rejects-text-csv-path-collision",
                collisionExitCode == 1
                && collisionText == collisionSentinel
                && !Directory.GetFiles(
                    reportDirectory,
                    "run-record-history-collision.txt.tmp.*")
                    .Any(),
                $"exit={collisionExitCode};textPreserved={collisionText == collisionSentinel}"));
            var jsonCollisionPath = Path.Combine(
                reportDirectory,
                "run-record-history-json-collision.txt");
            File.WriteAllText(jsonCollisionPath, collisionSentinel);
            var jsonCollisionExitCode = RunRecordHistoryExecution.Run(
                fixtureRoot,
                jsonCollisionPath,
                jsonReportPath: jsonCollisionPath);
            var jsonCollisionText = File.ReadAllText(jsonCollisionPath);
            checks.Add(Check(
                "runner-history-rejects-json-path-collision",
                jsonCollisionExitCode == 1
                && jsonCollisionText == collisionSentinel
                && !Directory.GetFiles(
                    reportDirectory,
                    "run-record-history-json-collision.txt.tmp.*")
                    .Any(),
                $"exit={jsonCollisionExitCode};textPreserved={jsonCollisionText == collisionSentinel}"));

            var protectedSources = new[] { newRecord, tieA, invalidPath }
                .ToDictionary(path => path, File.ReadAllBytes, StringComparer.OrdinalIgnoreCase);
            var protectedReports = new[] { summaryPath, csvPath, jsonPath }
                .ToDictionary(path => path, File.ReadAllBytes, StringComparer.OrdinalIgnoreCase);
            foreach (var (kind, sourcePath) in new[] { ("text", newRecord), ("csv", tieA), ("json", invalidPath) })
            {
                var sourceCollisionExit = RunRecordHistoryExecution.Run(
                    fixtureRoot,
                    kind == "text" ? sourcePath : summaryPath,
                    new RunRecordHistoryQueryOptions(Status: ResultStatus.Error),
                    csvReportPath: kind == "csv" ? sourcePath : csvPath,
                    jsonReportPath: kind == "json" ? sourcePath : jsonPath);
                var sourcesPreserved = protectedSources.All(item => File.ReadAllBytes(item.Key).AsSpan().SequenceEqual(item.Value));
                var reportsPreserved = protectedReports.All(item => File.ReadAllBytes(item.Key).AsSpan().SequenceEqual(item.Value));
                checks.Add(Check(
                    $"runner-history-rejects-{kind}-output-over-source",
                    sourceCollisionExit == 1 && sourcesPreserved && reportsPreserved,
                    $"exit={sourceCollisionExit};sourcesPreserved={sourcesPreserved};reportsPreserved={reportsPreserved};filteredOrMalformedSource=true"));
            }

            var newCandidatePath = Path.Combine(fixtureRoot, "new-report-candidate", "run-record.json");
            var newCandidateExit = RunRecordHistoryExecution.Run(fixtureRoot, summaryPath, jsonReportPath: newCandidatePath);
            checks.Add(Check(
                "runner-history-does-not-create-a-report-as-a-source-candidate",
                newCandidateExit == 1 && !File.Exists(newCandidatePath)
                && protectedReports.All(item => File.ReadAllBytes(item.Key).AsSpan().SequenceEqual(item.Value)),
                $"exit={newCandidateExit};candidateExists={File.Exists(newCandidatePath)}"));
            var outsideRootReportPath = Path.Combine(fixtureRoot + "-reports", "run-record.json");
            var recoveryExit = RunRecordHistoryExecution.Run(fixtureRoot, outsideRootReportPath);
            checks.Add(Check(
                "runner-history-recovers-with-same-named-output-outside-root",
                recoveryExit == 0 && File.ReadAllText(outsideRootReportPath).Contains("Records|4", StringComparison.Ordinal)
                && protectedSources.All(item => File.ReadAllBytes(item.Key).AsSpan().SequenceEqual(item.Value)),
                $"exit={recoveryExit};outsideRoot={outsideRootReportPath}"));
            checks.Add(Check(
                "runner-summary-escapes-delimiters-and-newlines",
                summaryText.Contains("tool=Tool\\|new", StringComparison.Ordinal)
                && summaryText.Contains("source\\nnew.C3D", StringComparison.Ordinal),
                "escaped tool delimiter and source newline are present"));
            checks.Add(Check(
                "query-result-is-repeatable",
                query.Records.SequenceEqual(RunRecordHistoryQuery.Read(fixtureRoot).Records)
                && query.Issues.SequenceEqual(RunRecordHistoryQuery.Read(fixtureRoot).Issues),
                "two independent reads have the same projection order"));
            checks.AddRange(VerifyRecoveryContracts(fixtureRoot));
            checks.AddRange(VerifyReferenceTrend(fixtureRoot));
            checks.AddRange(VerifyMetricHistory(fixtureRoot));
        }
        catch (Exception exception)
        {
            checks.Add(new VerificationCase(
                "unexpected-exception",
                false,
                $"{exception.GetType().Name}: {exception.Message}"));
        }
        finally
        {
            try
            {
                if (Directory.Exists(fixtureRoot))
                {
                    Directory.Delete(fixtureRoot, recursive: true);
                }
            }
            catch (Exception exception)
            {
                checks.Add(new VerificationCase(
                    "fixture-cleanup",
                    false,
                    $"{exception.GetType().Name}: {exception.Message}"));
            }
        }

        var passed = checks.Count(check => check.Passed);
        var lines = checks.Select(check =>
            $"{(check.Passed ? "PASS" : "FAIL")} | {check.Name} | {Clean(check.Evidence)}").ToList();
        lines.Add($"Run Record history query verification: {passed}/{checks.Count} passed");
        Directory.CreateDirectory(reportDirectory);
        File.WriteAllLines(reportPath, lines, new UTF8Encoding(false));
        Console.WriteLine(lines[^1]);
        return passed == checks.Count ? 0 : 5;
    }

    private static string WriteRecord(
        string root,
        string runId,
        DateTimeOffset recordedAtUtc,
        ResultStatus status,
        string toolName,
        string? recipeFileName = null,
        string? sourceFileName = null,
        double elapsedMilliseconds = 1.25)
    {
        var directory = Path.Combine(root, runId);
        Directory.CreateDirectory(directory);
        var jsonPath = Path.Combine(directory, "run-record.json");
        var record = new InspectionRunRecord(
            "1.9",
            runId,
            recordedAtUtc,
            new InspectionRunRecipe(
                "tool-recipe",
                "1.9",
                Path.Combine(directory, recipeFileName ?? "recipe.json"),
                new string('A', 64)),
            new InspectionRunSource(
                "source.c3d",
                Path.Combine(directory, sourceFileName ?? "source.C3D"),
                new string('B', 64),
                12,
                "mm"),
            toolName,
            status,
            "fixture",
            elapsedMilliseconds,
            [],
            [],
            "NotCompared",
            new InspectionRunArtifacts(
                Path.Combine(directory, "ordered-run.txt"),
                null,
                null,
                jsonPath,
                null,
                null))
        {
            Steps =
            [
                new InspectionRunStepResult(
                    0,
                    "step",
                    "tool",
                    toolName,
                    ["source.c3d"],
                    "output",
                    status,
                    "fixture",
                    elapsedMilliseconds,
                    [],
                    [])
            ]
        };
        InspectionRunRecordJson.Write(jsonPath, record);
        return jsonPath;
    }

    private static IEnumerable<VerificationCase> VerifyMetricHistory(string fixtureRoot)
    {
        var root = Path.Combine(fixtureRoot, "metric-history");
        var utc = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var lots = Path.Combine(root, "lots.json");
        var bindings = new List<object>();
        string Add(int index, double value, ResultStatus status = ResultStatus.Pass, string unit = "mm",
            string? lot = "A", string frame = "frame", char recipe = 'A')
        {
            var id = $"run-{index}";
            var path = WriteRecord(root, id, utc.AddHours(index), status, "Tool");
            var record = InspectionRunRecordJson.Read(path);
            InspectionRunRecordJson.Write(path, record with
            {
                WorkflowKind = RunRecordWorkflowKind.Inspection,
                Source = record.Source with { FrameId = frame },
                Recipe = record.Recipe with { Sha256 = new string(recipe, 64) },
                Steps = [record.Steps!.Single() with
                {
                    SemanticFingerprint = new string('E', 64),
                    Metrics = [new InspectionRunMetric("height", MetricKind.Length, value, unit, status)]
                }]
            });
            if (lot is not null)
            {
                var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
                bindings.Add(new { runId = id, runRecordSha256 = hash, lotId = lot });
            }
            return path;
        }

        var first = Add(0, 10);
        Add(1, 900, ResultStatus.Error);
        Add(2, 0);
        Add(3, 20, ResultStatus.Fail);
        Add(4, 500, unit: "µm");
        Add(5, 11.999999986566893, lot: "B");
        Add(6, 200, lot: null);
        Add(7, 100, frame: "other");
        Add(8, 80, recipe: 'C');
        Add(9, double.NaN);
        Add(10, 120, ResultStatus.NotRun);
        void WriteLots(IEnumerable<object> records) => File.WriteAllText(lots, JsonSerializer.Serialize(new { records }));
        WriteLots(bindings);
        var manifestBytes = File.ReadAllBytes(lots);
        var options = new RunRecordHistoryQueryOptions
        {
            LotsPath = lots, LotId = "a", StepId = "step", MetricName = "height", RecipeSha256 = new string('a', 64)
        };
        var result = RunRecordHistoryQuery.Read(root, options);
        var analysis = result.Analysis!;
        yield return Check("metric-history-separates-frame-unit-and-recipe",
            result is { FilteredOutRecordCount: 3, Issues.Count: 0 }
            && analysis is { TargetCount: 8, MeasuredCount: 5, ExcludedCount: 3, Groups.Length: 3 }
            && analysis.Groups.Single(x => x.Conditions.Unit == "µm") is { MeasuredCount: 1, Mean: 500, SampleStandardDeviation: null }
            && analysis.Groups.Single(x => x.Conditions.FrameId == "other") is { MeasuredCount: 1, Mean: 100, SampleStandardDeviation: null }
            && analysis.Groups.Single(x => x.MeasuredCount == 3) is { Minimum: 0, Maximum: 20, Mean: 10, SampleStandardDeviation: 10 },
            $"target={analysis.TargetCount};measured={analysis.MeasuredCount};excluded={analysis.ExcludedCount};groups={analysis.Groups.Length}");
        var all = RunRecordHistoryQuery.Read(root, options with { LotId = null, RecipeSha256 = null });
        var empty = RunRecordHistoryQuery.Read(root, options with { LotId = "absent" });
        var absent = RunRecordHistoryQuery.Read(root, options with { MetricName = "absent" });
        yield return Check("metric-history-keeps-unbound-empty-and-missing-distinct",
            all.Analysis is { UnboundCount: 1, Groups.Length: 6 }
            && all.Records.Single(x => x.Detail!.LotId is null).RunId == "run-6"
            && empty.Analysis is { TargetCount: 0, MeasuredCount: 0, Groups.Length: 0 }
            && absent.Analysis is { TargetCount: 8, MeasuredCount: 0, ExcludedCount: 8, Groups.Length: 0 },
            "unknown lot remains null; missing metric excluded; no invented zero");

        var quantileOptions = options with { QuantileTailFraction = 0.4 };
        var trimmed = RunRecordHistoryQuery.Read(root, quantileOptions).Analysis!;
        var raw = RunRecordHistoryQuery.Read(root, options with { QuantileTailFraction = 0 }).Analysis!;
        yield return Check("history-quantiles-isolate-measured-conditions",
            trimmed is { TargetCount: 8, MeasuredCount: 5, ExcludedCount: 3, Groups.Length: 3, QuantileTailFraction: 0.4 }
            && trimmed.Groups.Single(g => g.MeasuredCount == 3) is
            {
                Minimum: 0, Maximum: 20, Mean: 10, SampleStandardDeviation: 10,
                Quantiles: { Q1: 5, Median: 10, Q3: 15, Range: 20, ExcludedPerTail: 1, LowerQuantile: 10, UpperQuantile: 10, Spread: 0 }
            }
            && trimmed.Groups.Single(g => g.Conditions.Unit == "µm") is
            {
                SampleStandardDeviation: null, Quantiles: { Q1: 500, Median: 500, Q3: 500, ExcludedPerTail: 0, Spread: 0 }
            }
            && trimmed.Groups.Single(g => g.Conditions.FrameId == "other").Quantiles?.Median == 100
            && raw.Groups.Single(g => g.MeasuredCount == 3).Quantiles is
                { Q1: 5, Median: 10, Q3: 15, ExcludedPerTail: 0, LowerQuantile: 0, UpperQuantile: 20, Spread: 20 },
            "0, 10, NG 20; no error 900, NaN or NotRun 120; one rank per tail leaves 10; raw range retained");
        var noData = RunRecordHistoryQuery.Read(root, quantileOptions with { Status = ResultStatus.Error });
        var noValue = RunRecordHistoryQuery.Read(root, quantileOptions with { MetricName = "absent" });
        var noLot = RunRecordHistoryQuery.Read(root, quantileOptions with { LotId = "absent" });
        yield return Check("history-quantiles-empty-is-not-zero",
            noData.Analysis is { TargetCount: 1, MeasuredCount: 0, ExcludedCount: 1, Groups: [{ Quantiles: null }] }
            && noValue.Analysis is { TargetCount: 8, MeasuredCount: 0, ExcludedCount: 8, Groups.Length: 0 }
            && noLot.Analysis is { TargetCount: 0, MeasuredCount: 0, Groups.Length: 0 }
            && RunRecordHistoryHtml.Create(noData).Contains("중앙값\">—<", StringComparison.Ordinal)
            && RunRecordHistoryHtml.Create(noValue).Contains("측정 항목 확인 불가", StringComparison.Ordinal)
            && RunRecordHistoryHtml.Create(noLot).Contains("조회 결과 없음", StringComparison.Ordinal),
            "no valid measurement, missing metric and empty lot remain distinct");

        var text = Path.Combine(root, "history.txt");
        var json = Path.Combine(root, "history.json");
        string[] args = ["--run-record-history", root, "--report", text, "--history-json", json,
            "--history-lots", lots, "--history-lot", "A", "--history-step", "step", "--history-metric", "height",
            "--history-recipe-sha256", new string('A', 64), "--history-from-utc", "2026-12-01T09:00:00+09:00",
            "--history-to-utc", "2026-12-01T03:00:00Z"];
        var exit = RunnerCommandRouter.Run(args);
        using var report = JsonDocument.Parse(File.ReadAllBytes(json));
        var summary = report.RootElement.GetProperty("analysis");
        var rows = report.RootElement.GetProperty("records");
        yield return Check("metric-history-cli-inclusive-utc-and-original-path",
            exit == 0 && summary.GetProperty("targetCount").GetInt32() == 4
            && summary.GetProperty("groups")[0].GetProperty("sampleStandardDeviation").GetDouble() == 10
            && rows[0].GetProperty("status").GetString() == "Fail"
            && rows[2].GetProperty("detail").GetProperty("value").ValueKind == JsonValueKind.Null
            && rows[3].GetProperty("jsonPath").GetString() == first
            && File.ReadAllText(text).Contains("Analysis|", StringComparison.Ordinal),
            "10, error 900, 0, Fail 20; both endpoints included");
        var before = File.ReadAllBytes(text);
        var qText = Path.Combine(root, "quantiles.txt");
        var qJson = Path.Combine(root, "quantiles.json");
        var qHtml = Path.Combine(root, "quantiles.html");
        string[] qArgs = ["--run-record-history", root, "--history-html", qHtml, "--report", qText, "--history-json", qJson,
            "--history-quantile-tail", "0.4", .. args[6..]];
        var quantileExit = RunnerCommandRouter.Run(qArgs);
        using var parsed = JsonDocument.Parse(File.ReadAllBytes(qJson));
        var selected = parsed.RootElement.GetProperty("analysis");
        var qGroup = selected.GetProperty("groups")[0].GetProperty("quantiles");
        var qPage = File.ReadAllText(qHtml);
        yield return Check("history-quantiles-cli-linked-reports",
            quantileExit == 0 && !summary.TryGetProperty("quantileTailFraction", out _)
            && !summary.GetProperty("groups")[0].TryGetProperty("quantiles", out _)
            && selected.GetProperty("quantileTailFraction").GetDouble() == 0.4
            && selected.GetProperty("quantileSemantics").GetString() == "symmetric-rank-type7-quartiles-v1"
            && qGroup.GetProperty("q1").GetDouble() == 5 && qGroup.GetProperty("median").GetDouble() == 10
            && qGroup.GetProperty("q3").GetDouble() == 15 && qGroup.GetProperty("excludedPerTail").GetInt32() == 1
            && qGroup.GetProperty("spread").GetDouble() == 0
            && File.ReadAllText(qText).Contains("\"median\":10", StringComparison.Ordinal)
            && qPage.Contains("중앙값\">10<", StringComparison.Ordinal) && qPage.Contains("한쪽 제외 수\">1<", StringComparison.Ordinal)
            && qPage.Contains("href=\"#group-1\"", StringComparison.Ordinal) && qPage.Contains("href=\"#row-4\"", StringComparison.Ordinal)
            && !qPage.Contains(root, StringComparison.Ordinal) && !qPage.Contains("900", StringComparison.Ordinal),
            "opt-in groups linked to original rows; legacy fields absent by default");
        yield return Check("history-quantiles-refuse-invalid-tail-or-missing-metric",
            new[] { "0.5", "-0.1", "NaN", "Infinity", "abc" }.All(value =>
                RunnerCommandRouter.Run([.. args, "--history-quantile-tail", value]) == 2)
            && RunnerCommandRouter.Run([.. args, "--history-quantile-tail", "0", "--history-quantile-tail", "0.1"]) == 2
            && RunnerCommandRouter.Run(["--run-record-history", root, "--report", text, "--history-quantile-tail", "0"]) == 2
            && File.ReadAllBytes(text).SequenceEqual(before), "invalid filters never replace existing output");
        yield return Check("metric-history-invalid-options-and-output-collision",
            RunnerCommandRouter.Run([.. args, "--history-lot", "B"]) == 2
            && RunnerCommandRouter.Run([.. args, "--history-lot"]) == 2
            && RunnerCommandRouter.Run(["--run-record-history", root, "--report", text, "--history-lot", "A"]) == 2
            && RunnerCommandRouter.Run(["--run-record-history", root, "--report", text, "--history-step", "step"]) == 2
            && RunRecordHistoryExecution.Run(root, lots, options) == 1
            && File.ReadAllBytes(lots).SequenceEqual(manifestBytes) && File.ReadAllBytes(text).SequenceEqual(before),
            "missing, duplicate and partial arguments rejected; manifest and previous output preserved");
        WriteLots([.. bindings, bindings[0]]);
        var duplicate = RunRecordHistoryExecution.Run(root, text, options);
        WriteLots(bindings);
        var original = File.ReadAllBytes(first);
        File.AppendAllText(first, " ");
        var changed = RunRecordHistoryExecution.Run(root, text, options);
        File.WriteAllBytes(first, original);
        var copy = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "copy")).FullName, "run-record.json");
        File.Copy(first, copy);
        var duplicatedRun = RunRecordHistoryExecution.Run(root, text, options);
        var duplicateQuantile = RunRecordHistoryExecution.Run(root, text, quantileOptions);
        File.Delete(copy);
        yield return Check("metric-history-binding-and-run-identity-fail-closed",
            duplicate == 1 && changed == 1 && duplicatedRun == 1 && duplicateQuantile == 1 && File.ReadAllBytes(text).SequenceEqual(before)
            && RunnerCommandRouter.Run(args) == 0 && File.ReadAllBytes(text).SequenceEqual(before),
            $"duplicateBinding={duplicate};changedSha={changed};duplicateRun={duplicatedRun};recovery");

        var html = Path.Combine(root, "history.html");
        string[] htmlArgs = ["--run-record-history", root, "--history-html", html,
            "--history-metric", "height", "--history-step", "step", "--history-lots", lots];
        var htmlExit = RunnerCommandRouter.Run(htmlArgs);
        var page = File.ReadAllText(html);
        yield return Check("history-html-anonymous-rows-and-two-way-links",
            htmlExit == 0 && all.Records.Select((record, i) =>
                page.Contains($"href=\"#row-{i + 1}\"", StringComparison.Ordinal)
                && page.Contains($"id=\"row-{i + 1}\" tabindex=\"-1\"", StringComparison.Ordinal)
                && !page.Contains(record.RunId, StringComparison.Ordinal)
                && !page.Contains(record.Detail!.RunRecordSha256, StringComparison.Ordinal)).All(passed => passed)
            && Enumerable.Range(1, 6).All(i => page.Contains($"href=\"#group-{i}\"", StringComparison.Ordinal))
            && !page.Contains(root, StringComparison.Ordinal) && !page.Contains("900", StringComparison.Ordinal)
            && page.Contains("title=\"11.999999986566893\">12</data>", StringComparison.Ordinal)
            && page.Contains("측정값\">0<", StringComparison.Ordinal) && page.Contains("전체 판정\">NG<", StringComparison.Ordinal),
            "11 linked rows and 6 groups; no paths, hashes, Run IDs or invalid error value");
        var untouched = Path.Combine(root, "new.html");
        var companion = Path.Combine(root, "companion.txt");
        var fresh = htmlArgs.ToArray();
        fresh[3] = untouched;
        yield return Check("history-html-never-replaces-input-or-output",
            RunnerCommandRouter.Run([.. htmlArgs, "--report", companion]) == 1 && !File.Exists(companion)
            && RunnerCommandRouter.Run([.. fresh, "--history-json", first]) == 1
            && RunnerCommandRouter.Run([.. fresh, "--report", untouched]) == 1
            && RunnerCommandRouter.Run([.. fresh, "--history-csv", lots]) == 1
            && !File.Exists(untouched) && File.ReadAllText(html) == page
            && File.ReadAllBytes(first).SequenceEqual(original) && File.ReadAllBytes(lots).SequenceEqual(manifestBytes),
            "existing file, record, duplicate output, and lot manifest rejected before writing");
        yield return Check("history-html-requires-a-single-metric-selection",
            RunnerCommandRouter.Run([.. fresh, "--tool-recipe", first, "--report", companion]) == 2
            && RunnerCommandRouter.Run([.. fresh, "--history-step", "step"]) == 2
            && RunnerCommandRouter.Run([.. fresh, "--history-html", html]) == 2
            && RunnerCommandRouter.Run(fresh[..6]) == 2 && RunnerCommandRouter.Run(fresh[..4]) == 2
            && !File.Exists(untouched) && !File.Exists(companion),
            "mixed command, duplicate option, incomplete selection rejected");
        var hostileLabel = "<img src=x onerror=alert(1)>" + new string('한', 240);
        var noMetric = RunRecordHistoryHtml.Create(RunRecordHistoryQuery.Read(root, options with { MetricName = hostileLabel }));
        var noRows = RunRecordHistoryHtml.Create(empty);
        yield return Check("history-html-unavailable-values-and-label-escaping",
            noRows.Contains("조회 결과 없음", StringComparison.Ordinal) && !noRows.Contains("#row-", StringComparison.Ordinal)
            && noMetric.Contains(System.Net.WebUtility.HtmlEncode(hostileLabel), StringComparison.Ordinal)
            && !noMetric.Contains("<img", StringComparison.Ordinal)
            && noMetric.Contains("측정 항목 확인 불가", StringComparison.Ordinal)
            && noMetric.Contains("href=\"#row-8\"", StringComparison.Ordinal)
            && !noMetric.Contains("측정값\">0<", StringComparison.Ordinal),
            "empty selection is distinct from absent measurements; untrusted text encoded");
    }

    private static IEnumerable<VerificationCase> VerifyReferenceTrend(string fixtureRoot)
    {
        var root = Path.Combine(fixtureRoot, "reference-trend");
        var utc = new DateTimeOffset(2025, 1, 6, 8, 0, 0, TimeSpan.Zero);
        var sourcePath = WriteRecord(root, "template", utc, ResultStatus.Pass, "Tool");
        var template = InspectionRunRecordJson.Read(sourcePath);
        var step = template.Steps!.Single();
        var manifest = Path.Combine(root, "manifest.json");
        var output = Path.Combine(root, "trend.html");
        var records = new List<InspectionRunRecord>();
        const string reference = "coupon <A> & <script>";
        const string name = "Height deviation";
        var examples = new[]
        {
            (reference, "cal-1", .25), (reference, "cal-1", .25), (reference, "cal-1", .5),
            (reference, "cal-2", .75), (reference, "cal-1", -.125), ("coupon-B", "cal-1", .5)
        };
        for (int i = 0; i < examples.Length; i++)
        {
            var (_, calibration, value) = examples[i];
            var status = i == 2 ? ResultStatus.Fail : ResultStatus.Pass;
            var metric = new InspectionRunMetric(name, MetricKind.Deviation, value, "mm", status);
            var record = template with
            {
                RunId = $"run-{i}",
                WorkflowKind = RunRecordWorkflowKind.Inspection,
                RecordedAtUtc = utc.AddDays(i),
                Source = template.Source with
                {
                    Sha256 = new string((char)('A' + i), 64),
                    FrameId = "frame",
                    SensorId = "sensor",
                    MeasurementEvidence = HeightMeasurementEvidence.CalibratedPhysical(
                        "sensor", calibration, "frame", "synthetic metadata", utc.AddDays(10))
                },
                Metrics = [metric],
                Status = status,
                Steps = [step with { Status = status, SemanticFingerprint = new string('1', 64), Metrics = [metric] }]
            };
            records.Add(record);
            InspectionRunRecordJson.Write(Path.Combine(root, $"{record.RunId}.json"), record);
        }

        var rows = records.Select((record, i) => new
        {
            referenceId = examples[i].Item1,
            runId = record.RunId,
            sourceSha256 = record.Source.Sha256,
            path = $"{record.RunId}.json"
        }).Reverse().ToArray();
        void Save(object entries) => File.WriteAllText(manifest, JsonSerializer.Serialize(new { stepId = step.Id, metricName = name, records = entries }));
        Save(rows);
        var exit = RunRecordHistoryExecution.RunReferenceTrend(manifest, output);
        var html = File.ReadAllText(output);
        yield return Check("reference-trend-sorts-utc-and-breaks-on-return-to-calibration",
            exit == 0 && html.Split("<section>").Length == 5 && html.Split("<polyline ").Length == 2
            && html.Split("<circle ").Length == 4 && html.IndexOf("run-0", StringComparison.Ordinal) < html.IndexOf("run-2", StringComparison.Ordinal)
            && html.Contains("<strong>NG</strong>", StringComparison.Ordinal) && html.Contains("-0.125", StringComparison.Ordinal)
            && html.Contains("coupon &lt;A&gt; &amp; &lt;script&gt;", StringComparison.Ordinal) && !html.Contains("<script>", StringComparison.Ordinal),
            "fixed offset and change, calibration A-B-A, separate reference and escaped text");
        yield return Check("reference-trend-refuses-to-replace-report",
            RunRecordHistoryExecution.RunReferenceTrend(manifest, output) == 1
            && File.ReadAllText(output) == html && !Directory.EnumerateFiles(root, "*.tmp.*").Any(),
            "previous report remains intact");

        var invalid = Path.Combine(root, "invalid.html");
        bool Rejected() => RunRecordHistoryExecution.RunReferenceTrend(manifest, invalid) != 0 && !File.Exists(invalid);
        Save(new[] { rows[0], rows[0] });
        yield return Check("reference-trend-duplicate-run", Rejected(), "same run listed twice");
        Save(new[] { rows[0] with { sourceSha256 = new string('9', 64) } });
        yield return Check("reference-trend-wrong-source", Rejected(), "manifest hash does not match the record");
        Save(new[] { rows[0] with { runId = rows[1].runId } });
        yield return Check("reference-trend-wrong-run", Rejected(), "manifest runId does not match the record");
        Save(rows);
        var original = records[0];
        var firstStep = original.Steps!.Single();
        var firstMetric = firstStep.Metrics.Single();
        var source = original.Source;
        var calibrationEvidence = source.MeasurementEvidence!;
        var firstFile = Path.Combine(root, $"{original.RunId}.json");
        foreach (var (key, changed) in new (string, InspectionRunRecord)[]
        {
            ("utc-tie", original with { RecordedAtUtc = records[1].RecordedAtUtc.ToOffset(TimeSpan.FromHours(9)) }),
            ("missing-calibration", original with { Source = source with { MeasurementEvidence = null } }),
            ("expired-at-recording", original with { Source = source with { MeasurementEvidence = calibrationEvidence with { ExpiresAtUtc = utc } } }),
            ("sensor-mismatch", original with { Source = source with { SensorId = "other-sensor" } }),
            ("frame-mismatch", original with { Source = source with { FrameId = "other-frame" } }),
            ("raw", original with { Source = source with { Unit = "raw-height", MeasurementEvidence = HeightMeasurementEvidence.RawHeight() } }),
            ("invalid-quality", original with { SourceQualityEvidence = InspectionRunSourceQualityEvidence.Unavailable("") }),
            ("ambiguous-step", original with { Steps = [firstStep, firstStep] }),
            ("missing-condition", original with { Steps = [firstStep with { SemanticFingerprint = null }] }),
            ("missing-metric", original with { Steps = [firstStep with { Metrics = [] }] }),
            ("ambiguous-metric", original with { Steps = [firstStep with { Metrics = [firstMetric, firstMetric] }] }),
            ("wrong-kind", original with { Steps = [firstStep with { Metrics = [firstMetric with { Kind = MetricKind.Length }] }] }),
            ("wrong-unit", original with { Steps = [firstStep with { Metrics = [firstMetric with { Unit = "µm" }] }] }),
            ("nonfinite", original with { Steps = [firstStep with { Metrics = [firstMetric with { Value = double.NaN }] }] }),
            ("error", original with { Status = ResultStatus.Error })
        })
        {
            InspectionRunRecordJson.Write(firstFile, changed);
            yield return Check("reference-trend-rejects-" + key, Rejected(), "no partial output");
        }

        InspectionRunRecordJson.Write(firstFile, original);
        var recovery = Path.Combine(root, "recovered.html");
        yield return Check("reference-trend-recovery-preserves-input",
            RunRecordHistoryExecution.RunReferenceTrend(manifest, recovery) == 0 && File.ReadAllText(recovery) == html
            && InspectionRunRecordJson.Read(firstFile).Source == source,
            "matching evidence after valid retry");
    }

    private static IReadOnlyList<VerificationCase> VerifyRecoveryContracts(string fixtureRoot)
    {
        var recoveryRoot = Path.Combine(fixtureRoot, "recovery-contracts");
        Directory.CreateDirectory(recoveryRoot);
        var checks = new List<VerificationCase>();
        var sourcePath = Path.Combine(recoveryRoot, "source.C3D");
        var source = C3DHeightFieldSnapshot.CreateForVerification(
            "recovery-source",
            3,
            3,
            [1, 2, 4, 2, 4, 8, 3, 6, 12]);
        source.SaveC3D(sourcePath);
        var binding = ToolRecipeSelectionSourceBindingVerifier.ReadIdentity(sourcePath);
        var recipe = new ToolRecipeDocument(
            ToolRecipeDocument.CurrentSchemaVersion,
            "Recovery recipe",
            new ToolRecipeSource(
                source.EntityId,
                "Recovery source",
                "C3D",
                source.Unit,
                source.FrameId,
                sourcePath,
                source.ByteLength,
                binding.ContentSha256,
                binding.GridWidth,
                binding.GridHeight),
            [],
            [],
            [new ToolRecipeSelection(
                "selection.recovery",
                "Recovery selection",
                ToolRecipeSelectionKinds.GridRectangle,
                source.EntityId,
                source.FrameId,
                binding,
                new ToolRecipeGridRectangle(0, 0, 1, 1),
                null,
                null)]);
        var currentRecipePath = Path.Combine(recoveryRoot, "current.ov3d-recipe.json");
        ToolRecipeDocumentStore.Save(currentRecipePath, recipe);
        var currentRecipeBytes = File.ReadAllBytes(currentRecipePath);
        var reopenedCurrent = ToolRecipeDocumentStore.Load(currentRecipePath);
        checks.Add(Check(
            "current recipe reopens without mutation",
            reopenedCurrent.SchemaVersion == ToolRecipeDocument.CurrentSchemaVersion
            && reopenedCurrent.Selections is { Count: 1 }
            && File.ReadAllBytes(currentRecipePath).AsSpan().SequenceEqual(currentRecipeBytes),
            $"schema={reopenedCurrent.SchemaVersion};bytes={currentRecipeBytes.Length}"));

        var legacyRecipePath = Path.Combine(recoveryRoot, "legacy.ov3d-recipe.json");
        var legacyRecipe = recipe with
        {
            SchemaVersion = ToolRecipeDocument.LegacySchemaVersion,
            Selections = null,
            Source = recipe.Source with { Path = sourcePath }
        };
        ToolRecipeDocumentStore.Save(legacyRecipePath, legacyRecipe);
        var reopenedLegacy = ToolRecipeDocumentStore.Load(legacyRecipePath);
        checks.Add(Check(
            "legacy recipe reopens as a supported previous format",
            reopenedLegacy.SchemaVersion == ToolRecipeDocument.LegacySchemaVersion
            && reopenedLegacy.Selections is null,
            $"schema={reopenedLegacy.SchemaVersion}"));

        var currentText = File.ReadAllText(currentRecipePath, Encoding.UTF8);
        var futureRecipePath = Path.Combine(recoveryRoot, "future-recipe.ov3d-recipe.json");
        File.WriteAllText(
            futureRecipePath,
            currentText.Replace(
                $"\"schemaVersion\": \"{ToolRecipeDocument.CurrentSchemaVersion}\"",
                "\"schemaVersion\": \"9.9\"",
                StringComparison.Ordinal),
            new UTF8Encoding(false));
        checks.Add(Check(
            "future recipe schema is rejected without rewriting the original",
            ReadFailsAndPreserves<ToolRecipeDocument, InvalidDataException>(
                futureRecipePath,
                ToolRecipeDocumentStore.Load,
                out var futureRecipeDetail),
            futureRecipeDetail));

        var truncatedRecipePath = Path.Combine(recoveryRoot, "truncated-recipe.ov3d-recipe.json");
        File.WriteAllText(
            truncatedRecipePath,
            currentText[..(currentText.Length / 2)],
            new UTF8Encoding(false));
        checks.Add(Check(
            "truncated recipe is rejected without rewriting the original",
            ReadFailsAndPreserves<ToolRecipeDocument, JsonException>(
                truncatedRecipePath,
                ToolRecipeDocumentStore.Load,
                out var truncatedRecipeDetail),
            truncatedRecipeDetail));

        var unknownRecipePath = Path.Combine(recoveryRoot, "unknown-recipe.ov3d-recipe.json");
        File.WriteAllText(
            unknownRecipePath,
            currentText.Insert(1, "\"futureField\": { \"sentinel\": true },"),
            new UTF8Encoding(false));
        checks.Add(Check(
            "unknown recipe fields are rejected instead of silently discarded",
            ReadFailsAndPreserves<ToolRecipeDocument, JsonException>(
                unknownRecipePath,
                ToolRecipeDocumentStore.Load,
                out var unknownRecipeDetail),
            unknownRecipeDetail));

        var invalidRoiPath = Path.Combine(recoveryRoot, "invalid-roi-recipe.ov3d-recipe.json");
        File.WriteAllText(
            invalidRoiPath,
            currentText.Replace("\"rowCount\": 1", "\"rowCount\": 0", StringComparison.Ordinal),
            new UTF8Encoding(false));
        checks.Add(Check(
            "invalid recipe ROI is rejected without rewriting the original",
            ReadFailsAndPreserves<ToolRecipeDocument, InvalidDataException>(
                invalidRoiPath,
                ToolRecipeDocumentStore.Load,
                out var invalidRoiDetail),
            invalidRoiDetail));

        var invalidSourcePath = Path.Combine(recoveryRoot, "invalid-source-recipe.ov3d-recipe.json");
        File.WriteAllText(
            invalidSourcePath,
            currentText.Replace("\"id\": \"recovery-source\"", "\"id\": \"\"", StringComparison.Ordinal),
            new UTF8Encoding(false));
        checks.Add(Check(
            "invalid recipe source identity is rejected without rewriting the original",
            ReadFailsAndPreserves<ToolRecipeDocument, InvalidDataException>(
                invalidSourcePath,
                ToolRecipeDocumentStore.Load,
                out var invalidSourceDetail),
            invalidSourceDetail));

        var interruptedRecipeTempPath = currentRecipePath + ".tmp.interrupted";
        File.WriteAllText(interruptedRecipeTempPath, currentText[..(currentText.Length / 3)], new UTF8Encoding(false));
        var reopenedAfterRecipeTemp = ToolRecipeDocumentStore.Load(currentRecipePath);
        checks.Add(Check(
            "interrupted recipe temp does not replace a previous normal recipe",
            reopenedAfterRecipeTemp.SchemaVersion == ToolRecipeDocument.CurrentSchemaVersion
            && File.ReadAllBytes(currentRecipePath).AsSpan().SequenceEqual(currentRecipeBytes)
            && File.Exists(interruptedRecipeTempPath),
            $"finalBytes={File.ReadAllBytes(currentRecipePath).Length};tempPreserved={File.Exists(interruptedRecipeTempPath)}"));
        File.Delete(interruptedRecipeTempPath);

        var validReplacement = recipe with { Name = "Recovery retry" };
        var replacementSaveSucceeded = true;
        try
        {
            ToolRecipeDocumentStore.Save(currentRecipePath, validReplacement);
        }
        catch (Exception exception)
        {
            replacementSaveSucceeded = false;
            checks.Add(Check("recipe retry does not throw after interrupted temp", false, exception.Message));
        }

        checks.Add(Check(
            "recipe retry replaces the old file and cleans temp siblings",
            replacementSaveSucceeded
            && ToolRecipeDocumentStore.Load(currentRecipePath).Name == "Recovery retry"
            && !Directory.EnumerateFiles(recoveryRoot, "*.tmp.*", SearchOption.TopDirectoryOnly).Any(),
            $"retry={replacementSaveSucceeded};temps={Directory.EnumerateFiles(recoveryRoot, "*.tmp.*", SearchOption.TopDirectoryOnly).Count()}"));

        var runRecordPath = WriteRecord(
            recoveryRoot,
            "recovery-run",
            new DateTimeOffset(2026, 9, 15, 12, 0, 0, TimeSpan.Zero),
            ResultStatus.Pass,
            "Recovery tool");
        var runRecordText = File.ReadAllText(runRecordPath, Encoding.UTF8);
        var runRecordBytes = File.ReadAllBytes(runRecordPath);
        var legacyRunRecordPath = Path.Combine(recoveryRoot, "legacy-run-record.json");
        File.WriteAllText(
            legacyRunRecordPath,
            runRecordText.Replace("\"SchemaVersion\": \"1.9\"", "\"SchemaVersion\": \"1.2\"", StringComparison.Ordinal),
            new UTF8Encoding(false));
        checks.Add(Check(
            "legacy Run Record schema reopens as a supported previous format",
            InspectionRunRecordJson.Read(legacyRunRecordPath).SchemaVersion == "1.2",
            "schema=1.2"));

        var futureRunRecordPath = Path.Combine(recoveryRoot, "future-run-record.json");
        File.WriteAllText(
            futureRunRecordPath,
            runRecordText.Replace("\"SchemaVersion\": \"1.9\"", "\"SchemaVersion\": \"2.0\"", StringComparison.Ordinal),
            new UTF8Encoding(false));
        checks.Add(Check(
            "future Run Record schema is rejected without rewriting the original",
            ReadFailsAndPreserves<InspectionRunRecord, InvalidDataException>(
                futureRunRecordPath,
                InspectionRunRecordJson.Read,
                out var futureRunRecordDetail),
            futureRunRecordDetail));

        var truncatedRunRecordPath = Path.Combine(recoveryRoot, "truncated-run-record.json");
        File.WriteAllText(truncatedRunRecordPath, runRecordText[..(runRecordText.Length / 2)], new UTF8Encoding(false));
        checks.Add(Check(
            "truncated Run Record is rejected without rewriting the original",
            ReadFailsAndPreserves<InspectionRunRecord, JsonException>(
                truncatedRunRecordPath,
                InspectionRunRecordJson.Read,
                out var truncatedRunRecordDetail),
            truncatedRunRecordDetail));

        var unknownRunRecordPath = Path.Combine(recoveryRoot, "unknown-run-record.json");
        File.WriteAllText(
            unknownRunRecordPath,
            runRecordText.Insert(1, "\"FutureField\": { \"Sentinel\": true },"),
            new UTF8Encoding(false));
        checks.Add(Check(
            "unknown Run Record fields are rejected instead of silently discarded",
            ReadFailsAndPreserves<InspectionRunRecord, JsonException>(
                unknownRunRecordPath,
                InspectionRunRecordJson.Read,
                out var unknownRunRecordDetail),
            unknownRunRecordDetail));

        var missingRunIdPath = Path.Combine(recoveryRoot, "missing-run-id.json");
        File.WriteAllText(
            missingRunIdPath,
            runRecordText.Replace("\"RunId\": \"recovery-run\"", "\"RunId\": \"\"", StringComparison.Ordinal),
            new UTF8Encoding(false));
        checks.Add(Check(
            "missing required Run Record identity is rejected without rewriting the original",
            ReadFailsAndPreserves<InspectionRunRecord, InvalidDataException>(
                missingRunIdPath,
                InspectionRunRecordJson.Read,
                out var missingRunIdDetail),
            missingRunIdDetail));

        var interruptedRunRecordTempPath = runRecordPath + ".tmp.interrupted";
        File.WriteAllText(interruptedRunRecordTempPath, runRecordText[..(runRecordText.Length / 3)], new UTF8Encoding(false));
        var reopenedRunRecord = InspectionRunRecordJson.Read(runRecordPath);
        checks.Add(Check(
            "interrupted Run Record temp does not replace a previous normal record",
            reopenedRunRecord.RunId == "recovery-run"
            && File.ReadAllBytes(runRecordPath).AsSpan().SequenceEqual(runRecordBytes)
            && File.Exists(interruptedRunRecordTempPath),
            $"runId={reopenedRunRecord.RunId};tempPreserved={File.Exists(interruptedRunRecordTempPath)}"));

        return checks;
    }

    private static bool ReadFailsAndPreserves<TDocument, TException>(
        string path,
        Func<string, TDocument> read,
        out string detail)
        where TException : Exception
    {
        var before = File.ReadAllBytes(path);
        try
        {
            read(path);
            detail = "read unexpectedly succeeded";
            return false;
        }
        catch (TException exception)
        {
            var preserved = before.AsSpan().SequenceEqual(File.ReadAllBytes(path));
            detail = $"{exception.GetType().Name};bytesPreserved={preserved}";
            return preserved;
        }
    }

    private static VerificationCase Check(
        string name,
        bool passed,
        string evidence) =>
        new(name, passed, evidence);

    private static bool Throws<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
            return false;
        }
        catch (TException)
        {
            return true;
        }
    }

    private static string Clean(string value) =>
        value.Replace('|', '/').Replace('\r', ' ').Replace('\n', ' ');

    private sealed record VerificationCase(
        string Name,
        bool Passed,
        string Evidence);
}
