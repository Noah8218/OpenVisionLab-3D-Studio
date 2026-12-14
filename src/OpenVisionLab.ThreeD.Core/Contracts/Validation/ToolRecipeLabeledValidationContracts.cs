using System.Text.Json.Serialization;

namespace OpenVisionLab.ThreeD.Core;

public enum ToolRecipeValidationSampleRole
{
    Good,
    Bad,
    HeldOut
}

public enum ToolRecipeValidationExpectation { Unset, Ok, Ng }
public enum ToolRecipeValidationUsage { Adjustment, HeldOut }

public sealed record ToolRecipeValidationInspectionOrigin(
    string RunId,
    string RunRecordSha256,
    string RecipeSha256,
    ResultStatus Status)
{
    internal ToolRecipeValidationInspectionOrigin Normalize()
    {
        if (string.IsNullOrWhiteSpace(RunId) || RunId != RunId.Trim() || RunId.Any(char.IsControl)
            || !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(RunRecordSha256)
            || !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(RecipeSha256)
            || Status is not (ResultStatus.Fail or ResultStatus.Error))
        {
            throw new InvalidDataException("Validation sample inspection origin requires a Run ID, complete SHA-256 identities, and a Fail or Error status.");
        }

        return this with { RunRecordSha256 = RunRecordSha256.ToUpperInvariant(), RecipeSha256 = RecipeSha256.ToUpperInvariant() };
    }
}

public sealed record ToolRecipeValidationSampleLineage(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SpecimenId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? LotId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RootSourceSha256 = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ToolRecipeValidationInspectionOrigin? InspectionOrigin { get; init; }

    public ToolRecipeValidationSampleLineage Normalize()
    {
        var root = RootSourceSha256?.Trim();
        if (root is not null && !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(root))
            throw new InvalidDataException("Validation sample lineage.rootSourceSha256 must contain exactly 64 hexadecimal characters.");
        return new(NormalizeId(SpecimenId, "specimenId"), NormalizeId(LotId, "lotId"), root?.ToUpperInvariant())
        {
            InspectionOrigin = InspectionOrigin?.Normalize()
        };
    }

    public static bool IdentityEquals(ToolRecipeValidationSampleLineage? left, ToolRecipeValidationSampleLineage? right) =>
        string.Equals(left?.SpecimenId, right?.SpecimenId, StringComparison.OrdinalIgnoreCase)
        && string.Equals(left?.LotId, right?.LotId, StringComparison.OrdinalIgnoreCase)
        && string.Equals(left?.RootSourceSha256, right?.RootSourceSha256, StringComparison.OrdinalIgnoreCase);

    private static string? NormalizeId(string? value, string field)
    {
        if (value is null) return null;
        var id = value.Trim();
        if (id.Length == 0 || id.Any(char.IsControl))
            throw new InvalidDataException($"Validation sample lineage.{field} requires a nonempty ID without control characters.");
        return id;
    }
}

public sealed record ToolRecipeValidationSampleDefinition(
    int Order,
    string SourcePath,
    ToolRecipeValidationSampleRole Role)
{
    public ToolRecipeValidationExpectation? Expectation { get; init; }
    public ToolRecipeValidationUsage? Usage { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExpectedSourceSha256 { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ToolRecipeValidationSampleLineage? Lineage { get; init; }

    public static bool IsValidSourceSha256(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);

    [JsonIgnore] public ToolRecipeValidationExpectation EffectiveExpectation => ResolveExpectation(Role, Expectation);
    [JsonIgnore] public ToolRecipeValidationUsage EffectiveUsage => ResolveUsage(Role, Usage);
    [JsonIgnore] public ToolRecipeValidationSampleRole DevelopmentRole => ResolveDevelopmentRole(EffectiveExpectation, EffectiveUsage);

    public static ToolRecipeValidationExpectation ResolveExpectation(ToolRecipeValidationSampleRole role, ToolRecipeValidationExpectation? expectation) => expectation ?? role switch
    {
        ToolRecipeValidationSampleRole.Good => ToolRecipeValidationExpectation.Ok,
        ToolRecipeValidationSampleRole.Bad => ToolRecipeValidationExpectation.Ng,
        _ => ToolRecipeValidationExpectation.Unset
    };
    public static ToolRecipeValidationUsage ResolveUsage(ToolRecipeValidationSampleRole role, ToolRecipeValidationUsage? usage) => usage
        ?? (role == ToolRecipeValidationSampleRole.HeldOut ? ToolRecipeValidationUsage.HeldOut : ToolRecipeValidationUsage.Adjustment);
    public static ToolRecipeValidationSampleRole ResolveDevelopmentRole(ToolRecipeValidationExpectation expectation, ToolRecipeValidationUsage usage) =>
        usage == ToolRecipeValidationUsage.HeldOut || expectation == ToolRecipeValidationExpectation.Unset ? ToolRecipeValidationSampleRole.HeldOut
            : expectation == ToolRecipeValidationExpectation.Ok ? ToolRecipeValidationSampleRole.Good : ToolRecipeValidationSampleRole.Bad;
}

/// <summary>
/// Durable sample-role manifest stored beside a recipe. It references sample
/// files but never changes their bytes or the authored recipe graph.
/// </summary>
public sealed record ToolRecipeValidationSetDefinition(
    string SchemaVersion,
    string RecipeName,
    string RecipeSourceSha256,
    IReadOnlyList<ToolRecipeValidationSampleDefinition> Samples)
{
    public const string CurrentSchemaVersion = "2.0";
    public string? RecipeContentSha256 { get; init; }
    public string? CalculationContextSha256 { get; init; }
}

public enum ToolRecipeEvidenceScope
{
    StepMetric,
    RegionMetric
}

public sealed record ToolRecipeRoleMetricStatistics(
    ToolRecipeValidationSampleRole Role,
    int SampleCount,
    int ValueCount,
    double? Minimum,
    double? Maximum,
    double? Mean,
    double? StandardDeviation,
    bool IncludedInDevelopment);

public sealed record ToolRecipeLabeledMetricDistribution(
    ToolRecipeEvidenceScope Scope,
    string OwnerId,
    string OwnerName,
    string MetricName,
    string Unit,
    IReadOnlyList<ToolRecipeRoleMetricStatistics> RoleStatistics);

public sealed record ToolRecipeLabeledEvidenceReport(
    string ContractVersion,
    ResultStatus Status,
    string Message,
    int GoodSampleCount,
    int BadSampleCount,
    int HeldOutSampleCount,
    IReadOnlyList<ToolRecipeLabeledMetricDistribution> Distributions,
    IReadOnlyList<string> Warnings)
{
    public const string CurrentContractVersion = "1.0";
}
