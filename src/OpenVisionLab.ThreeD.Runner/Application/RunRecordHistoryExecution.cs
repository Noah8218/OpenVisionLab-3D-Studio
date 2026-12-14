using System.Globalization;
using System.Text;
using System.Text.Json;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

internal static class RunRecordHistoryExecution
{
    private static readonly JsonSerializerOptions AnalysisOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    public static int Run(
        string rootPath,
        string? reportPath,
        RunRecordHistoryQueryOptions? options = null,
        string? csvReportPath = null,
        string? jsonReportPath = null,
        string? htmlReportPath = null)
    {
        try
        {
            EnsureDistinctReportPaths(rootPath, reportPath, csvReportPath, jsonReportPath, options?.LotsPath, htmlReportPath);
            var result = RunRecordHistoryQuery.Read(rootPath, options);
            var overwrite = htmlReportPath is null;
            var html = htmlReportPath is null ? null : RunRecordHistoryHtml.Create(result);
            if (reportPath is not null) WriteAtomically(reportPath, CreateLines(result), overwrite);
            if (csvReportPath is not null) WriteAtomically(csvReportPath, CreateCsvLines(result), overwrite);
            if (jsonReportPath is not null) WriteAtomically(jsonReportPath, [CreateJson(result)], overwrite);
            if (htmlReportPath is not null) WriteAtomically(htmlReportPath, [html!], overwrite: false);

            Console.WriteLine(
                $"Run Record history: {result.Records.Count} record(s), "
                + $"{result.Issues.Count} issue(s), "
                + $"{result.StagingPathCount} staging path(s) ignored.");
            return 0;
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or InvalidDataException
                or ArgumentException
                or NotSupportedException
                or JsonException)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }

    public static int RunReferenceTrend(string manifestPath, string reportPath)
    {
        try
        {
            if (!string.Equals(Path.GetExtension(reportPath), ".html", StringComparison.OrdinalIgnoreCase)
                || File.Exists(reportPath) || Directory.Exists(reportPath))
            {
                throw new InvalidDataException("Choose a new .html file for the reference trend.");
            }

            var html = ReferenceTrendReport.Create(manifestPath);
            WriteAtomically(reportPath, [html], overwrite: false);
            Console.WriteLine($"Reference trend: {Path.GetFullPath(reportPath)}");
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or InvalidDataException or ArgumentException or NotSupportedException or JsonException)
        {
            Console.Error.WriteLine($"Reference trend: {exception.Message}");
            return 1;
        }
    }

    private static void EnsureDistinctReportPaths(
        string rootPath,
        string? reportPath,
        string? csvReportPath,
        string? jsonReportPath,
        string? lotsPath,
        string? htmlReportPath)
    {
        if (htmlReportPath is null) ArgumentException.ThrowIfNullOrWhiteSpace(reportPath);
        else if (!string.Equals(Path.GetExtension(htmlReportPath), ".html", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a new .html file for the history report.");

        var fullPaths = new[] { reportPath, csvReportPath, jsonReportPath, htmlReportPath }
            .Where(path => path is not null)
            .Select(path => Path.GetFullPath(path!))
            .ToArray();
        if (fullPaths.Length != fullPaths.Distinct(StringComparer.OrdinalIgnoreCase).Count())
        {
            throw new ArgumentException(
                "Run Record history report output paths must be different.",
                nameof(csvReportPath));
        }

        var fullRootPath = Path.GetFullPath(rootPath);
        foreach (var fullPath in fullPaths)
        {
            if (htmlReportPath is not null && (File.Exists(fullPath) || Directory.Exists(fullPath)
                || fullPath[Path.GetPathRoot(fullPath)!.Length..].Contains(':')))
                throw new ArgumentException("History HTML and accompanying reports require new files.");

            if (lotsPath is not null && string.Equals(fullPath, Path.GetFullPath(lotsPath), StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Run Record history reports must not replace the lot manifest.");

            if (!string.Equals(Path.GetFileName(fullPath), "run-record.json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var relativePath = Path.GetRelativePath(fullRootPath, fullPath);
            if (!Path.IsPathRooted(relativePath)
                && relativePath != ".."
                && !relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    "Run Record history reports must not replace source run-record.json files inside the history directory.",
                    nameof(reportPath));
            }
        }
    }

    private static void WriteAtomically(
        string reportPath,
        IEnumerable<string> lines,
        bool overwrite = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportPath);
        ArgumentNullException.ThrowIfNull(lines);

        var fullReportPath = Path.GetFullPath(reportPath);
        Directory.CreateDirectory(
            Path.GetDirectoryName(fullReportPath) ?? Environment.CurrentDirectory);
        var temporaryPath = $"{fullReportPath}.tmp.{Guid.NewGuid():N}";
        try
        {
            using (var stream = new FileStream(
                       temporaryPath,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None,
                       bufferSize: 4096,
                       FileOptions.WriteThrough))
            using (var writer = new StreamWriter(
                       stream,
                       new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                       bufferSize: 4096,
                       leaveOpen: true))
            {
                foreach (var line in lines)
                {
                    writer.WriteLine(line);
                }

                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, fullReportPath, overwrite);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static IEnumerable<string> CreateCsvLines(
        RunRecordHistoryQueryResult result)
    {
        yield return string.Join(",", new[]
        {
            "RunId",
            "RecordedAtUtc",
            "Status",
            "ToolName",
            "RecipePath",
            "SourceEntityId",
            "SourcePath",
            "ElapsedMilliseconds",
            "StepCount",
            "JsonPath"
        }.Select(CsvEscape));

        foreach (var record in result.Records)
        {
            yield return string.Join(",", new[]
            {
                record.RunId,
                record.RecordedAtUtc.ToString("O", CultureInfo.InvariantCulture),
                record.Status.ToString(),
                record.ToolName,
                record.RecipePath,
                record.SourceEntityId,
                record.SourcePath,
                record.ElapsedMilliseconds.ToString("G17", CultureInfo.InvariantCulture),
                record.StepCount.ToString(CultureInfo.InvariantCulture),
                record.JsonPath
            }.Select(CsvEscape));
        }
    }

    private static string CreateJson(RunRecordHistoryQueryResult result)
    {
        var summary = RunRecordHistoryQuery.Summarize(result);
        var projection = new
        {
            schemaVersion = result.Analysis is null ? 1 : 2,
            rootPath = result.RootPath,
            candidateCount = result.CandidateCount,
            stagingPathCount = result.StagingPathCount,
            filteredOutRecordCount = result.FilteredOutRecordCount,
            filter = new
            {
                status = result.Filter.Status?.ToString(),
                toolName = result.Filter.ToolName,
                fromUtc = FormatJsonTimestamp(result.Filter.FromUtc),
                toUtc = FormatJsonTimestamp(result.Filter.ToUtc)
            },
            summary = new
            {
                recordCount = summary.RecordCount,
                totalElapsedMilliseconds = summary.TotalElapsedMilliseconds,
                minimumElapsedMilliseconds = summary.MinimumElapsedMilliseconds,
                maximumElapsedMilliseconds = summary.MaximumElapsedMilliseconds,
                averageElapsedMilliseconds = summary.AverageElapsedMilliseconds,
                earliestRecordedAtUtc = FormatJsonTimestamp(summary.EarliestRecordedAtUtc),
                latestRecordedAtUtc = FormatJsonTimestamp(summary.LatestRecordedAtUtc),
                distinctToolCount = summary.DistinctToolCount,
                distinctRecipeCount = summary.DistinctRecipeCount,
                distinctSourceCount = summary.DistinctSourceCount,
                elapsedSaturated = summary.ElapsedSaturated
            },
            records = result.Records.Select(record => new
            {
                jsonPath = record.JsonPath,
                schemaVersion = record.SchemaVersion,
                runId = record.RunId,
                recordedAtUtc = record.RecordedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                status = record.Status.ToString(),
                toolName = record.ToolName,
                recipePath = record.RecipePath,
                sourceEntityId = record.SourceEntityId,
                sourcePath = record.SourcePath,
                elapsedMilliseconds = record.ElapsedMilliseconds,
                stepCount = record.StepCount
            }).ToArray(),
            issues = result.Issues.Select(issue => new
            {
                jsonPath = issue.JsonPath,
                reason = issue.Reason
            }).ToArray()
        };

        var output = new JsonSerializerOptions { WriteIndented = true };
        if (result.Analysis is null) return JsonSerializer.Serialize(projection, output);

        var document = JsonSerializer.SerializeToNode(projection)!;
        document["analysis"] = JsonSerializer.SerializeToNode(result.Analysis, AnalysisOptions);
        var records = document["records"]!.AsArray();
        for (var i = 0; i < result.Records.Count; i++)
            records[i]!["detail"] = JsonSerializer.SerializeToNode(result.Records[i].Detail, AnalysisOptions);
        return document.ToJsonString(output);
    }

    private static IEnumerable<string> CreateLines(
        RunRecordHistoryQueryResult result)
    {
        var summary = RunRecordHistoryQuery.Summarize(result);
        yield return "OpenVisionLab 3D Run Record history";
        yield return $"Root|{Escape(result.RootPath)}";
        yield return $"CandidateJson|{result.CandidateCount.ToString(CultureInfo.InvariantCulture)}";
        yield return $"StagingIgnored|{result.StagingPathCount.ToString(CultureInfo.InvariantCulture)}";
        yield return $"Records|{result.Records.Count.ToString(CultureInfo.InvariantCulture)}";
        yield return $"Issues|{result.Issues.Count.ToString(CultureInfo.InvariantCulture)}";
        yield return $"Filter|status={FormatFilter(result.Filter.Status?.ToString())}|tool={FormatFilter(result.Filter.ToolName)}|fromUtc={FormatFilter(result.Filter.FromUtc)}|toUtc={FormatFilter(result.Filter.ToUtc)}";
        yield return $"FilteredOut|{result.FilteredOutRecordCount.ToString(CultureInfo.InvariantCulture)}";
        if (result.Analysis is { } analysis)
            yield return $"Analysis|{Escape(JsonSerializer.Serialize(analysis, AnalysisOptions))}";
        yield return string.Create(
            CultureInfo.InvariantCulture,
            $"ElapsedSummary|records={summary.RecordCount}|totalMs={Format(summary.TotalElapsedMilliseconds)}|minMs={FormatNullable(summary.MinimumElapsedMilliseconds)}|maxMs={FormatNullable(summary.MaximumElapsedMilliseconds)}|averageMs={FormatNullable(summary.AverageElapsedMilliseconds)}|saturated={summary.ElapsedSaturated}");
        yield return $"RecordedAtRange|earliestUtc={FormatNullable(summary.EarliestRecordedAtUtc)}|latestUtc={FormatNullable(summary.LatestRecordedAtUtc)}";
        yield return $"Distinct|tools={summary.DistinctToolCount.ToString(CultureInfo.InvariantCulture)}|recipes={summary.DistinctRecipeCount.ToString(CultureInfo.InvariantCulture)}|sources={summary.DistinctSourceCount.ToString(CultureInfo.InvariantCulture)}";
        foreach (var status in Enum.GetValues<ResultStatus>())
        {
            var count = result.Records.Count(record => record.Status == status);
            yield return $"Status|{status}|{count.ToString(CultureInfo.InvariantCulture)}";
        }

        foreach (var record in result.Records)
        {
            if (record.Detail is { } detail)
                yield return $"Detail|runId={Escape(record.RunId)}|{Escape(JsonSerializer.Serialize(detail, AnalysisOptions))}";
            yield return string.Create(
                CultureInfo.InvariantCulture,
                $"Record|runId={Escape(record.RunId)}|schema={Escape(record.SchemaVersion)}|recordedAtUtc={record.RecordedAtUtc:O}|status={record.Status}|tool={Escape(record.ToolName)}|recipe={Escape(record.RecipePath)}|sourceEntity={Escape(record.SourceEntityId)}|source={Escape(record.SourcePath)}|elapsedMs={record.ElapsedMilliseconds:G17}|steps={record.StepCount}|json={Escape(record.JsonPath)}");
        }

        foreach (var issue in result.Issues)
        {
            yield return $"Issue|json={Escape(issue.JsonPath)}|reason={Escape(issue.Reason)}";
        }
    }

    private static string Escape(string value) =>
        value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("|", "\\|", StringComparison.Ordinal)
            .Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal);

    private static string CsvEscape(string value) =>
        $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    private static string Format(double value) =>
        value.ToString("G17", CultureInfo.InvariantCulture);

    private static string FormatNullable(double? value) =>
        value is { } number ? Format(number) : "none";

    private static string FormatNullable(DateTimeOffset? value) =>
        value is { } timestamp
            ? timestamp.ToString("O", CultureInfo.InvariantCulture)
            : "none";

    private static string? FormatJsonTimestamp(DateTimeOffset? value) =>
        value is { } timestamp
            ? timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
            : null;

    private static string FormatFilter(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "Any" : Escape(value);

    private static string FormatFilter(DateTimeOffset? value) =>
        value is { } timestamp
            ? timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
            : "Any";
}
