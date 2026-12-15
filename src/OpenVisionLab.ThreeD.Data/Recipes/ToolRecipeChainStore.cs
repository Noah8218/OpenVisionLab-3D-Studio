using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Core;

namespace OpenVisionLab.ThreeD.Data;

/// <summary>
/// A chain has no file, evidence or geometry bindings. Raw ROI ports must be
/// assigned to reviewed selections on the destination C3D when it is inserted.
/// </summary>
public static class ToolRecipeChainStore
{
    private const string Format = "ov3d-chain/1";
    private static readonly StringComparer Identity = StringComparer.OrdinalIgnoreCase;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
        WriteIndented = true
    };

    public sealed record RoiPort(string Id, string Kind);

    public sealed record Chain(string Schema, string SourceId, string Unit, string FrameId,
        RoiPort[] RoiPorts, ToolRecipeStep[] Steps);

    public static Chain ReadChain(Stream stream)
    {
        var chain = JsonSerializer.Deserialize<Chain>(stream, JsonOptions)
            ?? throw new InvalidDataException("Missing chain.");
        ValidateChain(chain);
        return chain;
    }

    public static void Export(string recipePath, IReadOnlyList<string> stepIds, string outputPath)
    {
        var output = NewJsonPath(outputPath);
        var recipe = ToolRecipeDocumentStore.Load(recipePath);
        var selected = stepIds.ToHashSet(Identity);
        if (recipe.GroupCalculation is { } calculation && calculation.StepIds.Any(selected.Contains))
            throw new InvalidDataException("The selected steps belong to a recipe-bound calculation.");
        var steps = recipe.Steps.Where(step => selected.Contains(step.Id)).ToArray();
        if (steps.Length == 0 || steps.Length != stepIds.Count)
            throw new InvalidDataException("Select existing, distinct step IDs.");

        var inputs = steps.SelectMany(step => step.InputEntityIds).ToHashSet(Identity);
        var selections = (recipe.Selections ?? []).Where(selection => inputs.Contains(selection.Id)).ToArray();
        var source = recipe.Source;
        var chain = new Chain(Format, source.Id, source.Unit, source.FrameId,
            selections.Select(selection => new RoiPort(selection.Id, selection.Kind)).ToArray(), steps);
        ValidateChain(chain);
        ValidateSlice(source, steps, selections);
        ToolRecipeDocumentStore.WriteJson(output, JsonSerializer.Serialize(chain, JsonOptions), overwrite: false);
    }

    public static void Import(string chainPath, string recipePath, string reviewedUnit,
        IReadOnlyDictionary<string, string> reviewedRois, string outputPath)
    {
        var output = NewJsonPath(outputPath);
        var target = Path.GetFullPath(recipePath);
        if (!Identity.Equals(Path.GetDirectoryName(target), Path.GetDirectoryName(output)))
            throw new InvalidDataException("Save beside the target recipe to preserve its relative source and sidecar paths.");

        using var stream = File.OpenRead(chainPath);
        var chain = ReadChain(stream);

        var recipe = ToolRecipeDocumentStore.Load(target);
        var source = recipe.Source;
        if (source.Unit != reviewedUnit || source.Unit != chain.Unit || source.FrameId != chain.FrameId)
            throw new InvalidDataException("The reviewed unit and coordinate frame must match the target and chain.");

        var ports = new Dictionary<string, string>(Identity) { [chain.SourceId] = source.Id };
        var selections = new List<ToolRecipeSelection>();
        var targetRois = (recipe.Selections ?? []).ToDictionary(selection => selection.Id, Identity);
        if (reviewedRois.Count != chain.RoiPorts.Length)
            throw new InvalidDataException("Review every ROI port exactly once.");
        foreach (var port in chain.RoiPorts)
        {
            if (!reviewedRois.TryGetValue(port.Id, out var id)
                || !targetRois.Remove(id, out var selection) || selection.Kind != port.Kind)
                throw new InvalidDataException($"Review a distinct compatible target ROI for '{port.Id}'.");
            selections.Add(selection);
            ports.Add(port.Id, selection.Id);
        }

        var groups = new Dictionary<string, ToolRecipeStepGroup>(Identity);
        var steps = new List<ToolRecipeStep>();
        foreach (var step in chain.Steps)
        {
            if (step.Group is { } group)
                groups.TryAdd(group.Id, group with { Id = $"group.{Guid.NewGuid():N}" });

            var inserted = step with
            {
                Id = $"step.{Guid.NewGuid():N}",
                OutputEntityId = $"out.{Guid.NewGuid():N}",
                InputEntityIds = step.InputEntityIds.Select(input => ports[input]).ToArray(),
                DualRoiRouting = step.DualRoiRouting is { } routing
                    ? new(ports[routing.FirstRegionSelectionId!], ports[routing.SecondRegionSelectionId!]) : null,
                Group = step.Group is null ? null : groups[step.Group.Id]
            };
            steps.Add(inserted);
            if (step.OutputEnabled) ports.Add(step.OutputEntityId, inserted.OutputEntityId);
        }

        ValidateSlice(source, steps, selections);
        ToolRecipeDocumentStore.SaveNew(output, recipe with { Steps = [.. recipe.Steps, .. steps] });
    }

    public static bool SupportsTool(string toolId) => toolId is
        "filter" or "remove-outlier-pixels" or "height-threshold-background-removal"
        or "level-surface" or "roi-crop" or "connected-region" or "connected-region-gate"
        or "grid-polygon-domain" or "domain-mask" or "thickness" or "warpage" or "completeness-grid";

    public static bool IsSourceRoi(ToolRecipeSource source, ToolRecipeSelection selection) =>
        Identity.Equals(selection.SourceBinding.Format, "C3D")
        && Identity.Equals(selection.SourceBinding.ContentSha256, source.ContentSha256)
        && selection.SourceBinding.GridWidth == source.GridWidth && selection.SourceBinding.GridHeight == source.GridHeight;

    // A fragment must stand alone even if the destination already has matching IDs.
    // Storage validation alone permits incomplete drafts and unrecognized parameters.
    private static void ValidateSlice(ToolRecipeSource source, IReadOnlyList<ToolRecipeStep> steps,
        IReadOnlyList<ToolRecipeSelection> selections)
    {
        if (!Identity.Equals(source.Format, "C3D") || selections.Any(selection => !IsSourceRoi(source, selection)))
            throw new InvalidDataException("Use current, source-owned C3D selections. Re-teach artifact ROIs separately.");

        var result = ToolRecipeValidator.Validate(new(ToolRecipeDocument.CurrentSchemaVersion, "Chain", source, [], steps, selections));
        if (!result.IsValid || result.Warnings.Count != 0)
            throw new InvalidDataException(string.Join(" ", result.Errors.Concat(result.Warnings)));
    }

    private static void ValidateChain(Chain chain)
    {
        if (chain.Schema != Format || chain.Steps.Length == 0
            || !Portable(chain.SourceId) || !Portable(chain.Unit) || !Portable(chain.FrameId))
            throw new InvalidDataException("Invalid chain header.");

        var ids = new HashSet<string>(Identity) { chain.SourceId };
        var available = new HashSet<string>(Identity) { chain.SourceId };
        var unused = new HashSet<string>(Identity);
        foreach (var port in chain.RoiPorts)
        {
            if (port is null || !Portable(port.Id) || !Portable(port.Kind) || !ids.Add(port.Id) || port.Id.IndexOfAny([',', '=']) >= 0)
                throw new InvalidDataException("Invalid or duplicate ROI port.");
            available.Add(port.Id);
            unused.Add(port.Id);
        }

        var groups = new Dictionary<string, string>(Identity);
        foreach (var step in chain.Steps)
        {
            if (step is null || step.InputEntityIds is null || !Portable(step.Id) || !ids.Add(step.Id)
                || !Portable(step.OutputEntityId) || !ids.Add(step.OutputEntityId) || !Portable(step.ToolName)
                || step.SignedDeltaSidecar is not null || step.MinimumInputCount <= 0
                || !SupportsTool(step.ToolId)
                || step.Parameters is null || step.Parameters.Any(parameter => parameter is null
                    || !Portable(parameter.Name) || !Portable(parameter.Value)
                    || Path.HasExtension(parameter.Value) && !double.TryParse(parameter.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out _)))
                throw new InvalidDataException("Use distinct IDs and portable C3D tools without paths or sidecars.");

            if (step.Group is { } group && (!Portable(group.Id) || !Portable(group.Name)
                || groups.TryGetValue(group.Id, out var name) && name != group.Name))
                throw new InvalidDataException("Invalid chain group.");
            if (step.Group is not null) groups[step.Group.Id] = step.Group.Name;

            if (step.InputEntityIds.Any(input => !available.Contains(input))
                || step.DualRoiRouting is { } routing && (step.InputEntityIds.Count != 3
                    || !Identity.Equals(routing.FirstRegionSelectionId, step.InputEntityIds[1])
                    || !Identity.Equals(routing.SecondRegionSelectionId, step.InputEntityIds[2])))
                throw new InvalidDataException("Missing, disabled or out-of-order dependency. Include all upstream steps and ROI ports.");
            unused.ExceptWith(step.InputEntityIds);
            if (step.OutputEnabled) available.Add(step.OutputEntityId);
        }
        if (unused.Count != 0) throw new InvalidDataException("Unused ROI port.");
    }

    private static bool Portable(string? value) => !string.IsNullOrWhiteSpace(value)
        && value.IndexOfAny(['/', '\\', ':']) < 0 && !value.Any(char.IsControl);

    private static string NewJsonPath(string path)
    {
        var output = Path.GetFullPath(path);
        if (!Identity.Equals(Path.GetExtension(output), ".json") || File.Exists(output) || Directory.Exists(output)
            || Path.GetFileName(output).IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException("Select a new .json file.");
        return output;
    }
}
