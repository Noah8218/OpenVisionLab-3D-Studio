using System.Security.Cryptography;
using System.Text.Json;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

internal static class InspectionValidationTransferExecution
{
    internal const string Usage = "--add-inspection-to-validation <run-record.json> --recipe <saved recipe> --source <selected C3D> --usage Tuning|Test";

    internal static int Run(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index + 1 < args.Length; index += 2)
        {
            if (string.IsNullOrWhiteSpace(args[index + 1]) || args[index + 1].StartsWith("--", StringComparison.Ordinal)
                || !options.TryAdd(args[index], args[index + 1]))
            {
                Console.Error.WriteLine($"Usage: OpenVisionLab.ThreeD.Runner {Usage}");
                return 2;
            }
        }

        if (args.Length != 8 || !options.TryGetValue("--add-inspection-to-validation", out var runPath)
            || !options.TryGetValue("--recipe", out var recipePath) || !options.TryGetValue("--source", out var sourcePath)
            || !options.TryGetValue("--usage", out var usageText))
        {
            Console.Error.WriteLine($"Usage: OpenVisionLab.ThreeD.Runner {Usage}");
            return 2;
        }

        var usage = usageText.ToUpperInvariant() switch
        {
            "TUNING" => ToolRecipeValidationUsage.Adjustment,
            "TEST" => ToolRecipeValidationUsage.HeldOut,
            _ => (ToolRecipeValidationUsage?)null
        };
        if (usage is null)
        {
            Console.Error.WriteLine("Choose Tuning or Test for --usage.");
            return 2;
        }

        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += onCancel;
        try
        {
            var output = Execute(runPath, recipePath, sourcePath, usage.Value, cancellation.Token);
            Console.WriteLine($"Added one sample with expectation unset: {output}");
            return 0;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Inspection transfer canceled.");
            return 1;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or NotSupportedException or JsonException or OverflowException)
        {
            Console.Error.WriteLine($"Inspection transfer failed: {exception.Message}");
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    internal static string Execute(string runPath, string recipePath, string sourcePath, ToolRecipeValidationUsage usage,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        runPath = ResolvePath(runPath);
        recipePath = ResolvePath(recipePath);
        sourcePath = ResolvePath(sourcePath);
        if (!Enum.IsDefined(usage))
        {
            throw new ArgumentOutOfRangeException(nameof(usage));
        }

        using var runStream = File.OpenRead(runPath);
        using var recipeStream = File.OpenRead(recipePath);
        using var sourceStream = File.OpenRead(sourcePath);
        var record = InspectionRunRecordJson.Read(runPath);
        var recipe = ToolRecipeDocumentStore.Load(recipePath);
        var runHash = Hash(runStream);
        var recipeHash = Hash(recipeStream);
        if (record.WorkflowKind != RunRecordWorkflowKind.Inspection || record.Status is not (ResultStatus.Fail or ResultStatus.Error)
            || !MatchesPath(record.Artifacts.RunRecordJson, runPath))
        {
            throw new InvalidDataException("Select a saved inspection Run Record with a Fail or Error result.");
        }

        if (record.Recipe.RecipeType != "tool-recipe" || !MatchesPath(record.Recipe.Path, recipePath)
            || record.Recipe.Version != recipe.SchemaVersion || !SameIdentity(record.Recipe.Sha256, recipeHash)
            || !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(recipe.Source.ContentSha256))
        {
            throw new InvalidDataException("The saved recipe path, content, or version differs from the inspection recipe.");
        }

        var source = ToolRecipeSelectionSourceBindingVerifier.ReadIdentity(sourcePath);
        if (!MatchesPath(record.Source.Path, sourcePath) || !SameIdentity(source.ContentSha256, record.Source.Sha256)
            || record.Source.ByteLength != sourceStream.Length || record.Source.EntityId != recipe.Source.Id
            || record.Source.Unit != recipe.Source.Unit || record.Source.FrameId != recipe.Source.FrameId
            || !string.Equals(recipe.Source.Format, "C3D", StringComparison.OrdinalIgnoreCase)
            || recipe.Source.GridWidth != source.GridWidth || recipe.Source.GridHeight != source.GridHeight)
        {
            throw new InvalidDataException("The selected C3D path, bytes, grid, or recorded source identity differs from the inspection input.");
        }

        var context = ToolRecipeValidationSetDefinitionStore.CreateCalculationContextSha256(recipe);
        var separateSet = $"Start a separate set at '{recipePath}.inspection-transfer.validation-set.json' to preserve the existing set.";
        ToolRecipeValidationSetDefinition? definition;
        string? currentManifestHash;
        try
        {
            definition = ToolRecipeValidationSetDefinitionStore.LoadForRecipe(recipePath, out currentManifestHash);
        }
        catch (Exception exception) when (exception is InvalidDataException or JsonException)
        {
            throw new InvalidDataException($"The existing Validation Set format is incompatible. {separateSet}", exception);
        }

        if (definition is not null && (!SameIdentity(definition.RecipeSourceSha256, recipe.Source.ContentSha256)
            || !SameIdentity(definition.RecipeContentSha256, recipeHash) || !SameIdentity(definition.CalculationContextSha256, context)))
        {
            throw new InvalidDataException($"The existing Validation Set belongs to a different or unpinned recipe context. {separateSet}");
        }

        definition ??= new(ToolRecipeValidationSetDefinition.CurrentSchemaVersion, recipe.Name, recipe.Source.ContentSha256!, [])
        {
            RecipeContentSha256 = recipeHash,
            CalculationContextSha256 = context
        };
        foreach (var sample in definition.Samples)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var origin = sample.Lineage?.InspectionOrigin;
            if (MatchesPath(sample.SourcePath, sourcePath) || SameIdentity(sample.ExpectedSourceSha256, source.ContentSha256)
                || (origin is not null && (SameIdentity(origin.RunId, record.RunId) || SameIdentity(origin.RunRecordSha256, runHash))))
            {
                throw new InvalidDataException("The selected input or inspection run already belongs to the Validation Set.");
            }

            if (File.Exists(sample.SourcePath))
            {
                using var existingSource = File.OpenRead(sample.SourcePath);
                if (SameIdentity(Hash(existingSource), source.ContentSha256))
                {
                    throw new InvalidDataException("The selected input content already belongs to the Validation Set at another path.");
                }
            }
            else if (sample.ExpectedSourceSha256 is null)
            {
                throw new InvalidDataException("The Validation Set includes an unavailable sample without a pinned identity. Verify its identity before adding a sample.");
            }
        }

        var appended = new ToolRecipeValidationSampleDefinition(definition.Samples.Count + 1, sourcePath, ToolRecipeValidationSampleRole.HeldOut)
        {
            ExpectedSourceSha256 = source.ContentSha256,
            Expectation = ToolRecipeValidationExpectation.Unset,
            Usage = usage,
            Lineage = new ToolRecipeValidationSampleLineage
            {
                InspectionOrigin = new(record.RunId, runHash, recipeHash, record.Status)
            }
        };
        ToolRecipeValidationSetDefinitionStore.SaveForRecipeIfUnchanged(recipePath,
            definition with { Samples = [.. definition.Samples, appended] }, currentManifestHash, cancellationToken);
        return ToolRecipeValidationSetDefinitionStore.GetPathForRecipe(recipePath);
    }

    private static string ResolvePath(string path)
    {
        if (Path.IsPathRooted(path) && !Path.IsPathFullyQualified(path))
        {
            throw new InvalidDataException("Use a fully qualified path or a path relative to the working directory.");
        }

        return Path.GetFullPath(path);
    }

    private static bool MatchesPath(string? recordedPath, string selectedPath) =>
        recordedPath is not null && Path.IsPathFullyQualified(recordedPath)
        && string.Equals(Path.GetFullPath(recordedPath), selectedPath, StringComparison.OrdinalIgnoreCase);

    private static bool SameIdentity(string? left, string? right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static string Hash(Stream stream) => Convert.ToHexString(SHA256.HashData(stream));
}
