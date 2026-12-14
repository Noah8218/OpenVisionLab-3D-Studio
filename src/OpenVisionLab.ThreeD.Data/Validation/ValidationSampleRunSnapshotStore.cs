using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Core;

namespace OpenVisionLab.ThreeD.Data;

public enum ValidationSampleRunVerdict
{
    Ok,
    Ng
}

/// <summary>Captures the labeled sample and actual verdict at an individual saved validation run.</summary>
public sealed record ValidationSampleRunSnapshot(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] string RunId,
    [property: JsonRequired] DateTimeOffset RecordedAtUtc,
    [property: JsonRequired] string SourceSha256,
    [property: JsonRequired] string RecipeSha256,
    [property: JsonRequired] int SampleOrder,
    [property: JsonRequired] ToolRecipeValidationSampleRole Role,
    [property: JsonRequired] ToolRecipeValidationExpectation Expectation,
    [property: JsonRequired] ToolRecipeValidationUsage Usage,
    [property: JsonRequired] string? ExpectedSourceSha256,
    [property: JsonRequired] ToolRecipeValidationSampleLineage? Lineage,
    [property: JsonRequired] ValidationSampleRunVerdict? ActualVerdict,
    [property: JsonRequired] ResultStatus Status,
    [property: JsonRequired] string? ChangeReason);

public sealed record ValidationSampleRunAnchor(
    ValidationSampleRunSnapshot Snapshot,
    string SnapshotSha256,
    string RunRecordSha256);

public sealed record ValidationSampleChangeNote(
    string SchemaVersion,
    DateTimeOffset RecordedAtUtc,
    string Reason,
    ValidationSampleRunAnchor Before,
    ValidationSampleRunAnchor After);

public static class ValidationSampleRunSnapshotStore
{
    public const string FileName = "validation-sample.json";
    private const string CurrentSchemaVersion = "1.0";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
        WriteIndented = true
    };

    public static ValidationSampleRunSnapshot Capture(
        InspectionRunRecord record,
        int order,
        ToolRecipeValidationSampleRole role,
        ToolRecipeValidationExpectation expectation,
        ToolRecipeValidationUsage usage,
        string? expectedSourceSha256,
        ToolRecipeValidationSampleLineage? lineage,
        ResultStatus status) =>
        new(CurrentSchemaVersion, record.RunId, record.RecordedAtUtc, record.Source.Sha256, record.Recipe.Sha256,
            order, role, expectation, usage, expectedSourceSha256, lineage?.Normalize(), ToVerdict(status), status, ChangeReason: null);

    /// <summary>Writes and verifies the snapshot in its caller's unpublished staging directory.</summary>
    public static void WriteStaged(
        string directory, ValidationSampleRunSnapshot snapshot, InspectionRunRecord record, string stagedRecipePath)
    {
        var path = Path.Combine(directory, FileName);
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, snapshot, JsonOptions);
        }

        if (Read(path, record, stagedRecipePath) != snapshot)
        {
            throw new InvalidDataException("Validation sample evidence did not round-trip.");
        }
    }

    /// <summary>Reads evidence and verifies its association with the saved Run Record and recipe bytes.</summary>
    public static ValidationSampleRunSnapshot Read(string path, InspectionRunRecord record, string recipeSnapshotPath) =>
        Read(path, record, recipeSnapshotPath, out _);

    public static ValidationSampleRunSnapshot Read(
        string path, InspectionRunRecord record, string recipeSnapshotPath, out string snapshotSha256)
    {
        using var stream = File.OpenRead(path);
        var snapshot = JsonSerializer.Deserialize<ValidationSampleRunSnapshot>(stream, JsonOptions)
            ?? throw new InvalidDataException("Validation sample evidence is empty.");
        if (snapshot.SchemaVersion != CurrentSchemaVersion
            || record.WorkflowKind != RunRecordWorkflowKind.Validation
            || string.IsNullOrWhiteSpace(snapshot.RunId) || snapshot.RunId != record.RunId
            || snapshot.RecordedAtUtc == default || snapshot.RecordedAtUtc.Offset != TimeSpan.Zero
            || snapshot.RecordedAtUtc != record.RecordedAtUtc
            || !IsSha256(snapshot.SourceSha256) || !SameHash(snapshot.SourceSha256, record.Source.Sha256)
            || !IsSha256(snapshot.RecipeSha256) || !SameHash(snapshot.RecipeSha256, record.Recipe.Sha256)
            || snapshot.SampleOrder < 1 || !Enum.IsDefined(snapshot.Role) || !Enum.IsDefined(snapshot.Expectation)
            || !Enum.IsDefined(snapshot.Usage)
            || snapshot.Role != ToolRecipeValidationSampleDefinition.ResolveDevelopmentRole(snapshot.Expectation, snapshot.Usage)
            || !Enum.IsDefined(snapshot.Status) || snapshot.Status != record.Status || snapshot.ActualVerdict != ToVerdict(snapshot.Status)
            || snapshot.ExpectedSourceSha256 is { } expected && (!IsSha256(expected) || !SameHash(expected, snapshot.SourceSha256))
            || snapshot.ChangeReason is { } reason && string.IsNullOrWhiteSpace(reason))
        {
            throw new InvalidDataException("Validation sample evidence does not match the saved execution.");
        }

        if (snapshot.Lineage is { } lineage && lineage.Normalize() != lineage)
        {
            throw new InvalidDataException("Validation sample lineage is not in its saved form.");
        }

        using var recipe = File.OpenRead(recipeSnapshotPath);
        if (!SameHash(Convert.ToHexString(SHA256.HashData(recipe)), snapshot.RecipeSha256))
        {
            throw new InvalidDataException("Validation sample recipe snapshot does not match the recorded SHA-256.");
        }

        stream.Position = 0;
        snapshotSha256 = Convert.ToHexString(SHA256.HashData(stream));
        return snapshot;
    }

    public static void WriteChangeNote(
        string path, string reason, ValidationSampleRunAnchor before, ValidationSampleRunAnchor after)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        var previous = before.Snapshot;
        var current = after.Snapshot;
        if (string.Equals(previous.RunId, current.RunId, StringComparison.OrdinalIgnoreCase)
            || current.RecordedAtUtc <= previous.RecordedAtUtc
            || !SameHash(previous.SourceSha256, current.SourceSha256)
            || !SameHash(previous.RecipeSha256, current.RecipeSha256))
        {
            throw new InvalidDataException(
                "A change note requires two distinct validation runs in chronological order for the same input and saved recipe.");
        }

        if ((previous.Role, previous.Expectation, previous.Usage) == (current.Role, current.Expectation, current.Usage))
        {
            throw new InvalidDataException("The two validation runs have no change in role, expectation, or usage.");
        }

        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath)!;
        if (!string.Equals(Path.GetExtension(fullPath), ".json", StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(fullPath).IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || File.Exists(fullPath) || Directory.Exists(fullPath))
        {
            throw new IOException("A validation change note requires a new .json report path.");
        }

        var report = new ValidationSampleChangeNote("1.0", DateTimeOffset.UtcNow, reason, before, after);
        Directory.CreateDirectory(directory);
        var stagedPath = Path.Combine(directory, $".validation-note-{Guid.NewGuid():N}.tmp");
        var staged = false;
        try
        {
            using (var stream = new FileStream(stagedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                staged = true;
                JsonSerializer.Serialize(stream, report, JsonOptions);
            }

            using (var stream = File.OpenRead(stagedPath))
            {
                if (JsonSerializer.Deserialize<ValidationSampleChangeNote>(stream, JsonOptions) != report)
                {
                    throw new InvalidDataException("The validation change note did not round-trip.");
                }
            }

            File.Move(stagedPath, fullPath, overwrite: false);
            staged = false;
        }
        finally
        {
            if (staged) File.Delete(stagedPath);
        }
    }

    private static bool IsSha256(string? value) => ToolRecipeValidationSampleDefinition.IsValidSourceSha256(value);
    private static bool SameHash(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static ValidationSampleRunVerdict? ToVerdict(ResultStatus status) => status switch
    {
        ResultStatus.Pass => ValidationSampleRunVerdict.Ok,
        ResultStatus.Fail => ValidationSampleRunVerdict.Ng,
        _ => null
    };
}
