using OpenVisionLab.ThreeD.Core;

namespace OpenVisionLab.ThreeD.Tools;

public sealed record ToolRecipeValidationContentSample(int Order, string SourcePath, ToolRecipeValidationUsage Usage);

public sealed record ToolRecipeValidationContentConflict(
    string Sha256, IReadOnlyList<ToolRecipeValidationContentSample> Samples);

public sealed record ToolRecipeValidationContentIssue(ToolRecipeValidationContentSample Sample, string Reason);

public sealed record ToolRecipeValidationContentSeparationReport(
    int AdjustmentSampleCount,
    int HeldOutSampleCount,
    IReadOnlyList<ToolRecipeValidationContentConflict> CrossSplitDuplicates,
    IReadOnlyList<ToolRecipeValidationContentIssue> MissingIdentities,
    IReadOnlyList<ToolRecipeValidationContentIssue> SourceReplacements,
    IReadOnlyList<ToolRecipeValidationContentIssue> UnknownUsages,
    IReadOnlyList<string> IneligibilityReasons)
{
    public string Scope => "ExecutedSha256ContentSeparation";
    public bool PhysicalIndependenceAssessed => false;
    public int CrossSplitDuplicateHashCount => CrossSplitDuplicates.Count;
    public int MissingIdentityCount => MissingIdentities.Count;
    public int SourceReplacementCount => SourceReplacements.Count;
    public int UnknownUsageCount => UnknownUsages.Count;
    public bool EligibleForContentSeparatedEvaluation => IneligibilityReasons.Count == 0;
}

/// <summary>
/// Audits executed content identity across Adjustment and HeldOut usage using
/// captured sample results. It does not read files or change any verdict.
/// </summary>
public static class ToolRecipeValidationContentSeparation
{
    public static ToolRecipeValidationContentSeparationReport Analyze(ToolRecipeValidationSetResult execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        return AnalyzeSamples(execution.Samples);
    }

    public static ToolRecipeValidationContentSeparationReport Analyze(
        ToolRecipeValidationSetResult developmentExecution, ToolRecipeValidationSetResult heldOutExecution)
    {
        ArgumentNullException.ThrowIfNull(developmentExecution);
        ArgumentNullException.ThrowIfNull(heldOutExecution);
        return AnalyzeSamples(developmentExecution.Samples.Concat(heldOutExecution.Samples));
    }

    internal static ToolRecipeValidationContentSeparationReport AnalyzeSamples(IEnumerable<ToolRecipeValidationSampleResult> samples)
    {
        var identities = new Dictionary<string, List<ToolRecipeValidationContentSample>>(StringComparer.OrdinalIgnoreCase);
        var missingIdentities = new List<ToolRecipeValidationContentIssue>();
        var sourceReplacements = new List<ToolRecipeValidationContentIssue>();
        var unknownUsages = new List<ToolRecipeValidationContentIssue>();
        var adjustmentCount = 0;
        var heldOutCount = 0;
        foreach (var sample in samples)
        {
            var usage = sample.EffectiveUsage;
            var location = new ToolRecipeValidationContentSample(sample.Order, sample.SourcePath, usage);
            switch (usage)
            {
                case ToolRecipeValidationUsage.Adjustment: adjustmentCount++; break;
                case ToolRecipeValidationUsage.HeldOut: heldOutCount++; break;
                default:
                    unknownUsages.Add(new(location, "UnknownUsage"));
                    break;
            }

            var hash = sample.SourceContentSha256;
            if (sample.HasSourceIdentityMismatch)
            {
                sourceReplacements.Add(new(location, "PinnedSourceIdentityMismatch"));
                continue;
            }
            if (!ToolRecipeValidationSampleDefinition.IsValidSourceSha256(hash))
            {
                missingIdentities.Add(new(location, string.IsNullOrWhiteSpace(hash) ? "MissingExecutedSha256" : "InvalidExecutedSha256"));
                continue;
            }
            if (!identities.TryGetValue(hash, out var occurrences))
            {
                occurrences = [];
                identities.Add(hash, occurrences);
            }
            occurrences.Add(location);
        }

        var conflicts = identities
            .Where(group => group.Value.Any(sample => sample.Usage == ToolRecipeValidationUsage.Adjustment)
                && group.Value.Any(sample => sample.Usage == ToolRecipeValidationUsage.HeldOut))
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => new ToolRecipeValidationContentConflict(group.Key.ToUpperInvariant(),
                Array.AsReadOnly(group.Value.Where(sample => sample.Usage is ToolRecipeValidationUsage.Adjustment or ToolRecipeValidationUsage.HeldOut)
                    .OrderBy(sample => sample.Usage).ThenBy(sample => sample.Order).ThenBy(sample => sample.SourcePath, StringComparer.OrdinalIgnoreCase)
                    .ToArray())))
            .ToArray();
        var reasons = new List<string>();
        if (adjustmentCount == 0) reasons.Add("EmptyAdjustmentSplit");
        if (heldOutCount == 0) reasons.Add("EmptyHeldOutSplit");
        if (missingIdentities.Count > 0) reasons.Add("UnknownExecutedContentIdentity");
        if (sourceReplacements.Count > 0) reasons.Add("PinnedSourceIdentityMismatch");
        if (unknownUsages.Count > 0) reasons.Add("UnknownUsage");
        if (conflicts.Length > 0) reasons.Add("CrossSplitDuplicateContent");

        return new ToolRecipeValidationContentSeparationReport(adjustmentCount, heldOutCount, Array.AsReadOnly(conflicts),
            missingIdentities.AsReadOnly(), sourceReplacements.AsReadOnly(), unknownUsages.AsReadOnly(), reasons.AsReadOnly());
    }
}
