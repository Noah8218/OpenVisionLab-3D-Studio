using System.Text;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Core;

namespace OpenVisionLab.ThreeD.Data;

public static class ToolRecipeValidationSetDefinitionStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
        WriteIndented = true
    };
    private static readonly JsonSerializerOptions SnapshotOptions = new(JsonOptions)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };

    public static string GetPathForRecipe(string recipePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipePath);
        return $"{Path.GetFullPath(recipePath)}.validation-set.json";
    }

    private static string GetRecipeDirectory(string fullRecipePath) =>
        Path.GetDirectoryName(fullRecipePath) ?? Environment.CurrentDirectory;

    public static void SaveForRecipe(
        string recipePath,
        ToolRecipeValidationSetDefinition definition) =>
        Save(recipePath, definition, requireUnchanged: false, expectedManifestSha256: null, CancellationToken.None);

    public static void SaveForRecipeIfUnchanged(
        string recipePath,
        ToolRecipeValidationSetDefinition definition,
        string? expectedManifestSha256,
        CancellationToken cancellationToken = default) =>
        Save(recipePath, definition, requireUnchanged: true, expectedManifestSha256, cancellationToken);

    private static void Save(
        string recipePath,
        ToolRecipeValidationSetDefinition definition,
        bool requireUnchanged,
        string? expectedManifestSha256,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definition);
        RequireSamples(definition);
        if (definition.Samples.Any(sample => !Enum.IsDefined(sample.Role)))
        {
            throw new InvalidDataException("Validation Set samples require contiguous order, unique paths, and a Good, Bad, or HeldOut role.");
        }

        definition = definition with
        {
            SchemaVersion = ToolRecipeValidationSetDefinition.CurrentSchemaVersion,
            Samples = definition.Samples.Select(sample => sample with { Expectation = sample.EffectiveExpectation, Usage = sample.EffectiveUsage, Role = sample.DevelopmentRole }).ToArray()
        };
        Validate(definition);
        var fullRecipePath = Path.GetFullPath(recipePath);
        var recipeDirectory = GetRecipeDirectory(fullRecipePath);
        var portable = definition with
        {
            SchemaVersion = ToolRecipeValidationSetDefinition.CurrentSchemaVersion,
            Samples = definition.Samples
                .OrderBy(sample => sample.Order)
                .Select(sample => sample with
                {
                    Role = sample.DevelopmentRole,
                    Expectation = sample.EffectiveExpectation,
                    Usage = sample.EffectiveUsage,
                    Lineage = sample.Lineage?.Normalize(),
                    SourcePath = Path.GetRelativePath(
                        recipeDirectory,
                        Path.GetFullPath(sample.SourcePath))
                })
                .ToArray()
        };
        WriteAtomic(GetPathForRecipe(fullRecipePath), portable, requireUnchanged, expectedManifestSha256, cancellationToken);
    }

    public static ToolRecipeValidationSetDefinition? LoadForRecipe(
        string recipePath) => Load(recipePath, captureHash: false, out _);

    public static ToolRecipeValidationSetDefinition? LoadForRecipe(
        string recipePath,
        out string? manifestSha256) => Load(recipePath, captureHash: true, out manifestSha256);

    private static ToolRecipeValidationSetDefinition? Load(
        string recipePath,
        bool captureHash,
        out string? manifestSha256)
    {
        manifestSha256 = null;
        var fullRecipePath = Path.GetFullPath(recipePath);
        var manifestPath = GetPathForRecipe(fullRecipePath);
        if (!File.Exists(manifestPath))
        {
            return null;
        }

        using var stream = File.OpenRead(manifestPath);
        var definition =
            JsonSerializer.Deserialize<ToolRecipeValidationSetDefinition>(
                stream,
                captureHash ? SnapshotOptions : JsonOptions)
            ?? throw new InvalidDataException(
                "Validation Set role manifest JSON is empty.");
        if (captureHash)
        {
            stream.Position = 0;
            manifestSha256 = Convert.ToHexString(SHA256.HashData(stream));
        }
        Validate(definition);
        var recipeDirectory = GetRecipeDirectory(fullRecipePath);
        return definition with
        {
            SchemaVersion = ToolRecipeValidationSetDefinition.CurrentSchemaVersion,
            Samples = definition.Samples
                .OrderBy(sample => sample.Order)
                .Select(sample => sample with
                {
                    Role = sample.DevelopmentRole,
                    Expectation = sample.EffectiveExpectation,
                    Usage = sample.EffectiveUsage,
                    Lineage = sample.Lineage?.Normalize(),
                    SourcePath = Path.IsPathFullyQualified(sample.SourcePath)
                        ? Path.GetFullPath(sample.SourcePath)
                        : Path.GetFullPath(
                            Path.Combine(recipeDirectory, sample.SourcePath))
                })
                .ToArray()
        };
    }

    public static string CreateCalculationContextSha256(ToolRecipeDocument document) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", document.Steps.Select(step => document.CreateStepExecutionContext(step.Id))))));

    public static void Validate(ToolRecipeValidationSetDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        RequireSamples(definition);
        if (definition.SchemaVersion is not ("1.0" or ToolRecipeValidationSetDefinition.CurrentSchemaVersion)
            || string.IsNullOrWhiteSpace(definition.RecipeName)
            || string.IsNullOrWhiteSpace(definition.RecipeSourceSha256)
            || definition.RecipeContentSha256 is { } recipeSha && (recipeSha.Length != 64 || !recipeSha.All(Uri.IsHexDigit))
            || definition.CalculationContextSha256 is { } contextSha && (contextSha.Length != 64 || !contextSha.All(Uri.IsHexDigit)))
        {
            throw new InvalidDataException(
                "Validation Set role manifest identity is incomplete or unsupported.");
        }

        var expectedOrder = 1;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sample in definition.Samples.OrderBy(sample => sample.Order))
        {
            _ = sample.Lineage?.Normalize();
            if (sample.ExpectedSourceSha256 is not null
                && !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(sample.ExpectedSourceSha256))
            {
                throw new InvalidDataException($"Validation Set sample {sample.Order} expectedSourceSha256 must contain exactly 64 hexadecimal characters.");
            }
            if (sample.Order != expectedOrder++
                || string.IsNullOrWhiteSpace(sample.SourcePath)
                || !Enum.IsDefined(sample.Role)
                || sample.Expectation is { } expectation && !Enum.IsDefined(expectation)
                || sample.Usage is { } usage && !Enum.IsDefined(usage)
                || definition.SchemaVersion == ToolRecipeValidationSetDefinition.CurrentSchemaVersion && (sample.Expectation is null || sample.Usage is null)
                || !paths.Add(sample.SourcePath))
            {
                throw new InvalidDataException(
                    "Validation Set samples require contiguous order, unique paths, and a Good, Bad, or HeldOut role.");
            }
        }
    }

    private static void RequireSamples(ToolRecipeValidationSetDefinition definition)
    {
        if (definition.Samples is null || definition.Samples.Any(sample => sample is null))
        {
            throw new InvalidDataException("Validation Set role manifest identity is incomplete or unsupported.");
        }
    }

    private static void WriteAtomic(
        string path,
        ToolRecipeValidationSetDefinition definition,
        bool requireUnchanged,
        string? expectedManifestSha256,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = $"{path}.tmp.{Guid.NewGuid():N}";
        try
        {
            var bytes = new UTF8Encoding(false).GetBytes(
                JsonSerializer.Serialize(definition, JsonOptions));
            using (var stream = new FileStream(
                       temporaryPath,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None,
                       4096,
                       FileOptions.WriteThrough))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            if (!requireUnchanged)
            {
                File.Move(temporaryPath, path, overwrite: true);
                return;
            }

            using var gate = new FileStream($"{path}.inspection-transfer.lock", FileMode.CreateNew,
                FileAccess.Write, FileShare.None, bufferSize: 4096, FileOptions.DeleteOnClose);
            var current = File.Exists(path) ? ReadSha256(path) : null;
            if (!string.Equals(expectedManifestSha256, current, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("The Validation Set changed after it was opened. Reopen it and retry.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (expectedManifestSha256 is null)
            {
                File.Move(temporaryPath, path, overwrite: false);
            }
            else
            {
                File.Replace(temporaryPath, path, destinationBackupFileName: null);
            }
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static string ReadSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
