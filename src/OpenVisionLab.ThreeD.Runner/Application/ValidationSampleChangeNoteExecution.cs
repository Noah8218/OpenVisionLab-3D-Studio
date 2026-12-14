using System.Security.Cryptography;
using System.Text.Json;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

internal static class ValidationSampleChangeNoteExecution
{
    public const string Usage = "--validation-note <before/validation-sample.json> --after <after/validation-sample.json> --reason <text> --report <new.json>";

    public static int Run(string[] args)
    {
        if (!TryReadArguments(args, out var options))
        {
            Console.Error.WriteLine($"Usage: OpenVisionLab.ThreeD.Runner {Usage}");
            return 2;
        }

        try
        {
            var before = ReadArchive(options["--validation-note"]);
            var after = ReadArchive(options["--after"]);
            var report = Path.GetFullPath(options["--report"]);
            ValidationSampleRunSnapshotStore.WriteChangeNote(report, options["--reason"], before, after);
            Console.WriteLine($"Validation change note written to {report}");
            return 0;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidDataException or IOException
            or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            Console.Error.WriteLine($"Validation change note: {exception.Message}");
            return 4;
        }
    }

    private static ValidationSampleRunAnchor ReadArchive(string path)
    {
        var snapshotPath = Path.GetFullPath(path);
        if (!string.Equals(Path.GetFileName(snapshotPath), ValidationSampleRunSnapshotStore.FileName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Expected a saved validation-sample.json file.");
        }

        var directory = Path.GetDirectoryName(snapshotPath)!;
        const string runRecordFile = "run-record.json";
        const string recipeFile = "recipe.ov3d-recipe.json";
        var runRecordPath = Path.Combine(directory, runRecordFile);
        var recipePath = Path.Combine(directory, recipeFile);

        // Read-sharing handles keep the archive identities stable while the existing
        // readers validate the local siblings and the exact bytes are captured.
        using var runRecordBytes = File.OpenRead(runRecordPath);
        using var recipeBytes = File.OpenRead(recipePath);
        var record = InspectionRunRecordJson.Read(runRecordPath);
        var recipe = ToolRecipeDocumentStore.Load(recipePath, out var recipeSha256);
        if (!string.Equals(record.Recipe.RecipeType, "tool-recipe", StringComparison.Ordinal)
            || !string.Equals(Path.GetFileName(record.Recipe.Path), recipeFile, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetFileName(record.Artifacts.RunRecordJson), runRecordFile, StringComparison.OrdinalIgnoreCase)
            || record.Recipe.Version != recipe.SchemaVersion
            || !string.Equals(record.Recipe.Sha256, recipeSha256, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(record.Source.Sha256, recipe.Source.ContentSha256, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(record.Source.EntityId, recipe.Source.Id, StringComparison.OrdinalIgnoreCase)
            || record.Source.ByteLength != recipe.Source.ByteLength
            || record.Source.Unit != recipe.Source.Unit || record.Source.FrameId != recipe.Source.FrameId)
        {
            throw new InvalidDataException("The Run Record and saved recipe snapshot have different identities.");
        }

        var snapshot = ValidationSampleRunSnapshotStore.Read(snapshotPath, record, recipePath, out var snapshotSha256);
        return new ValidationSampleRunAnchor(snapshot, snapshotSha256, Convert.ToHexString(SHA256.HashData(runRecordBytes)));
    }

    private static bool TryReadArguments(string[] args, out Dictionary<string, string> options)
    {
        options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (args.Length != 8)
        {
            return false;
        }

        for (var index = 0; index < args.Length; index += 2)
        {
            var name = args[index].ToLowerInvariant();
            var value = args[index + 1];
            if (name is not ("--validation-note" or "--after" or "--reason" or "--report")
                || string.IsNullOrWhiteSpace(value) || name != "--reason" && value.StartsWith("--", StringComparison.Ordinal)
                || !options.TryAdd(name, value))
            {
                return false;
            }
        }

        return true;
    }
}
