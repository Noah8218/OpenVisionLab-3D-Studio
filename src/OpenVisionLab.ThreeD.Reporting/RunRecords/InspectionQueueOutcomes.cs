using System.Text.Json;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Tools;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

public static class InspectionQueueOutcomes
{
    public static void Write(string? checkpointPath, string recipePath, IReadOnlyList<string> recordPaths, string output)
    {
        if (!Path.GetExtension(output).Equals(".json", StringComparison.OrdinalIgnoreCase) || File.Exists(output))
            throw new IOException("A new JSON file is required.");

        var recipe = ToolRecipeDocumentStore.Load(recipePath, out var hash);
        var records = recordPaths.Select(path => InspectionRunRecordJson.ReadEvidence(path, out _)).ToArray();
        var entries = checkpointPath is null
            ? SelectedRecords(recipePath, records)
            : Match(checkpointPath, recipePath, hash, records).Files;
        var byId = records.ToDictionary(record => record.RunId);
        foreach (var record in records)
        {
            if (record.WorkflowKind != RunRecordWorkflowKind.Inspection)
                throw new InvalidDataException("Expected an inspection record.");

            // A damaged input can stop replay before the first step.
            if (record.Status == ResultStatus.Error && record.Steps is { Count: 0 })
            {
                InspectionRunRecordReports.ValidateInspectionEvidence(record, null, null);
                if (record.Recipe.RecipeType != "tool-recipe" || record.Recipe.Version != recipe.SchemaVersion
                    || !string.Equals(record.Recipe.Sha256, hash, StringComparison.OrdinalIgnoreCase)
                    || record.Source.EntityId != recipe.Source.Id || record.Source.FrameId != recipe.Source.FrameId
                    || record.Source.Unit != recipe.Source.Unit || record.Metrics.Count != 0)
                    throw new InvalidDataException("Mismatched input error.");
                continue;
            }

            var steps = InspectionRunRecordReports.ValidateInspectionEvidence(record, recipe, hash);
            if (record.Status != ResultStatus.Error && !ToolRecipeOrderedGraphExecution.MatchesCompletedStatus(recipe, steps, record.Status))
                throw new InvalidDataException("Incomplete or inconsistent inspection.");
        }

        var files = entries.Select((file, index) =>
        {
            var status = file.RunId is null ? (ResultStatus?)null : byId[file.RunId].Status;
            var execution = status switch
            {
                ResultStatus.Pass or ResultStatus.Fail => "Completed",
                ResultStatus.Error => "Error",
                ResultStatus.Warning => "Warning",
                null when file.RequiresReview => "Review",
                null => file.PendingState?.ToString() ?? "Unknown",
                _ => throw new InvalidDataException("Unsupported inspection status.")
            };
            return new
            {
                index = index + 1, fileName = Path.GetFileName(file.SourcePath), sourceSha256 = file.Sha256,
                target = checkpointPath is null ? (bool?)null : file.Target, file.RunId, execution,
                verdict = status switch { ResultStatus.Pass => "OK", ResultStatus.Fail => "NG", _ => (string?)null }
            };
        }).ToArray();
        var ok = files.Count(file => file.verdict == "OK");
        var ng = files.Count(file => file.verdict == "NG");
        var summary = new
        {
            schemaVersion = 1, scope = checkpointPath is null ? "SelectedRecords" : "Queue",
            recipeSha256 = hash, total = files.Length, judged = ok + ng, ok, ng,
            errors = files.Count(file => file.execution == "Error"),
            cancelled = files.Count(file => file.execution == "Cancelled"), files
        };
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        InspectionRunRecordReports.WriteAtomically(output,
            writer => writer.Write(JsonSerializer.Serialize(summary, JsonSerializerOptions.Web)), overwrite: false);
    }

    // A finished queue may have no checkpoint. Never infer which other files were scheduled.
    private static InspectionQueueEntry[] SelectedRecords(string recipePath, InspectionRunRecord[] records)
    {
        if (records.Length == 0) throw new InvalidDataException("No records selected.");
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fullRecipePath = Path.GetFullPath(recipePath);
        return records.Select(record =>
        {
            if (!string.Equals(record.Recipe.Path, fullRecipePath, StringComparison.OrdinalIgnoreCase)
                || !Path.IsPathFullyQualified(record.Source.Path)
                || !string.Equals(Path.GetExtension(record.Source.Path), ".c3d", StringComparison.OrdinalIgnoreCase)
                || !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(record.Source.Sha256)
                || !paths.Add(Path.GetFullPath(record.Source.Path)) || !ids.Add(record.RunId))
                throw new InvalidDataException("Duplicate or mismatched inspection.");
            return new InspectionQueueEntry(record.Source.Path, record.Source.Sha256, false, record.RunId);
        }).ToArray();
    }

    internal static InspectionQueueCheckpoint Match(string path, string recipePath, string hash, IEnumerable<InspectionRunRecord> runs)
    {
        using var input = File.OpenRead(path);
        var checkpoint = InspectionQueueCheckpoint.Read(input);
        if (!string.Equals(checkpoint.RecipePath, Path.GetFullPath(recipePath), StringComparison.OrdinalIgnoreCase)
            || !string.Equals(checkpoint.RecipeSha256, hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The queue refers to a different recipe.");

        var records = runs.ToDictionary(run => run.RunId);
        foreach (var file in checkpoint.Files)
        {
            if (file.RunId is null) continue;
            if (!records.Remove(file.RunId, out var record)
                || !string.Equals(record.Recipe.Path, checkpoint.RecipePath, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(record.Source.Path, file.SourcePath, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(record.Source.Sha256, file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The queue and inspection records do not match.");
        }
        if (records.Count > 0) throw new InvalidDataException("Inspection record outside the queue.");
        return checkpoint;
    }
}
