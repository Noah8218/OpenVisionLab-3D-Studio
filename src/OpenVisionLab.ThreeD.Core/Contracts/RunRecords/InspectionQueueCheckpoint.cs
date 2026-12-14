using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenVisionLab.ThreeD.Core;

[JsonConverter(typeof(JsonStringEnumConverter<InspectionQueuePendingState>))]
public enum InspectionQueuePendingState { Untested, Cancelled, Error }

public sealed record InspectionQueueEntry(
    string SourcePath, string? Sha256, bool Target, string? RunId, bool Cancelled = false,
    [property: JsonRequired] bool RequiresReview = false,
    InspectionQueuePendingState? PendingState = null);

public sealed record InspectionQueueCheckpoint(string RecipePath, string RecipeSha256, InspectionQueueEntry[] Files)
{
    public const int MaximumBytes = 4 * 1024 * 1024;

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter<InspectionQueuePendingState>(allowIntegerValues: false) }
    };

    public static InspectionQueueCheckpoint Read(Stream input)
    {
        if (input.Length > MaximumBytes) throw new InvalidDataException();
        var checkpoint = JsonSerializer.Deserialize<InspectionQueueCheckpoint>(input, ReadOptions);
        if (checkpoint?.Files is not { Length: > 0 } || !IsHash(checkpoint.RecipeSha256)
            || string.IsNullOrWhiteSpace(checkpoint.RecipePath) || !Path.IsPathFullyQualified(checkpoint.RecipePath))
            throw new InvalidDataException();

        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var runs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < checkpoint.Files.Length; index++)
        {
            var file = checkpoint.Files[index];
            if (file is null || string.IsNullOrWhiteSpace(file.SourcePath)
                || !Path.IsPathFullyQualified(file.SourcePath)
                || !string.Equals(Path.GetExtension(file.SourcePath), ".c3d", StringComparison.OrdinalIgnoreCase)
                || !paths.Add(Path.GetFullPath(file.SourcePath))
                || file.Sha256 is not null && !IsHash(file.Sha256)
                || file.RunId is { } id && (file.RequiresReview || file.Sha256 is null || !id.StartsWith("run-", StringComparison.Ordinal)
                    || id.Length == 4 || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-') || !runs.Add(id))
                || (file.RunId is not null || file.RequiresReview) && (file.PendingState is not null || file.Cancelled)
                || file.PendingState is { } state && (!Enum.IsDefined(state) || file.Cancelled != (state == InspectionQueuePendingState.Cancelled)))
                throw new InvalidDataException();

            // Legacy checkpoints only recorded cancellation. A missing Run ID alone proves no outcome.
            if (file.PendingState is null && file.Cancelled)
                checkpoint.Files[index] = file with { PendingState = InspectionQueuePendingState.Cancelled };
        }
        return checkpoint;
    }

    private static bool IsHash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);
}
