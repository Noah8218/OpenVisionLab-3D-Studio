using OpenVisionLab.ThreeD.Core;

namespace OpenVisionLab.ThreeD.Tools;

public sealed record ToolRecipeValidationGroupConflict(
    string Reason, string GroupId, IReadOnlyList<ToolRecipeValidationContentSample> Samples);

public sealed record ToolRecipeValidationGroupIncompleteSample(
    ToolRecipeValidationContentSample Sample, IReadOnlyList<string> Reasons);

public sealed record ToolRecipeValidationGroupSeparationReport(
    int AdjustmentSampleCount,
    int HeldOutSampleCount,
    IReadOnlyList<ToolRecipeValidationGroupConflict> CrossSplitGroupConflicts,
    IReadOnlyList<ToolRecipeValidationGroupIncompleteSample> IncompleteSamples,
    IReadOnlyList<string> IneligibilityReasons)
{
    public string Scope => "DeclaredSpecimenLotAndRawAncestor";
    public string AncestryBasis => "DeclaredRootAndConfirmedSelfSha256";
    public bool PhysicalIndependenceAssessed => false;
    public int CrossSplitGroupConflictCount => CrossSplitGroupConflicts.Count;
    public int IncompleteSampleCount => IncompleteSamples.Count;
    public bool EligibleForGroupSeparatedEvaluation => IneligibilityReasons.Count == 0;
}

/// <summary>Audits declared groups and captured source identities without opening or executing a sample.</summary>
public static class ToolRecipeValidationGroupSeparation
{
    public static ToolRecipeValidationGroupSeparationReport Analyze(ToolRecipeValidationSetResult execution) =>
        Analyze(execution.Samples, ToolRecipeValidationContentSeparation.Analyze(execution));

    public static ToolRecipeValidationGroupSeparationReport Analyze(
        ToolRecipeValidationSetResult developmentExecution, ToolRecipeValidationSetResult heldOutExecution) =>
        Analyze(developmentExecution.Samples.Concat(heldOutExecution.Samples),
            ToolRecipeValidationContentSeparation.Analyze(developmentExecution, heldOutExecution));

    public static (ToolRecipeValidationContentSeparationReport Content, ToolRecipeValidationGroupSeparationReport Group) AnalyzeTogether(
        IReadOnlyList<ToolRecipeValidationSampleResult> samples)
    {
        var snapshot = samples.ToArray();
        var content = ToolRecipeValidationContentSeparation.AnalyzeSamples(snapshot);
        return (content, Analyze(snapshot, content));
    }

    private static ToolRecipeValidationGroupSeparationReport Analyze(IEnumerable<ToolRecipeValidationSampleResult> samples,
        ToolRecipeValidationContentSeparationReport content)
    {
        var specimenGroups = new List<GroupMember>();
        var lotGroups = new List<GroupMember>();
        var rootGroups = new List<GroupMember>();
        var incomplete = new List<ToolRecipeValidationGroupIncompleteSample>();
        foreach (var sample in samples)
        {
            var member = new ToolRecipeValidationContentSample(sample.Order, sample.SourcePath, sample.EffectiveUsage);
            var issues = new List<string>();
            AddGroup(sample.Lineage?.SpecimenId, specimenGroups, member, issues, "MissingSpecimenId");
            AddGroup(sample.Lineage?.LotId, lotGroups, member, issues, "MissingLotId");
            if (sample.HasConfirmedSourceIdentity)
                rootGroups.Add(new(sample.SourceContentSha256, member));
            else
                issues.Add("UnconfirmedSourceIdentity");

            if (sample.Lineage?.RootSourceSha256 is { } root)
            {
                root = root.Trim();
                if (ToolRecipeValidationSampleDefinition.IsValidSourceSha256(root))
                    rootGroups.Add(new(root, member, DeclaredRoot: true));
                else
                    issues.Add("InvalidRootSourceSha256");
            }
            if (issues.Count > 0) incomplete.Add(new(member, issues.AsReadOnly()));
        }

        var conflicts = FindConflicts(specimenGroups, "SharedSpecimenId")
            .Concat(FindConflicts(lotGroups, "SharedLotId"))
            // An actual SHA without a declaration anchors that sample only; it
            // can match a declared derivative root without inferring its ancestry.
            .Concat(FindConflicts(rootGroups, "SharedRootSourceSha256", requireDeclaration: true))
            .ToArray();
        var reasons = new List<string>();
        if (!content.EligibleForContentSeparatedEvaluation) reasons.Add("ContentSeparationIneligible");
        if (incomplete.Count > 0) reasons.Add("IncompleteSourceGroups");
        if (conflicts.Length > 0) reasons.Add("CrossSplitGroupConflict");
        return new(content.AdjustmentSampleCount, content.HeldOutSampleCount, Array.AsReadOnly(conflicts),
            incomplete.AsReadOnly(), reasons.AsReadOnly());
    }

    private static void AddGroup(string? id, List<GroupMember> group, ToolRecipeValidationContentSample member,
        List<string> issues, string missingReason)
    {
        if (string.IsNullOrWhiteSpace(id)) issues.Add(missingReason);
        else group.Add(new(id.Trim(), member));
    }

    private static IEnumerable<ToolRecipeValidationGroupConflict> FindConflicts(IEnumerable<GroupMember> members,
        string reason, bool requireDeclaration = false) => members
        .Where(member => member.Sample.Usage is ToolRecipeValidationUsage.Adjustment or ToolRecipeValidationUsage.HeldOut)
        .GroupBy(member => member.Key, StringComparer.OrdinalIgnoreCase)
        .Where(group => (!requireDeclaration || group.Any(item => item.DeclaredRoot))
            && group.Any(item => item.Sample.Usage == ToolRecipeValidationUsage.Adjustment)
            && group.Any(item => item.Sample.Usage == ToolRecipeValidationUsage.HeldOut))
        .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
        .Select(group => new ToolRecipeValidationGroupConflict(reason, group.Key.ToUpperInvariant(),
            Array.AsReadOnly(group.Select(item => item.Sample).Distinct().OrderBy(item => item.Usage).ThenBy(item => item.Order)
                .ThenBy(item => item.SourcePath, StringComparer.OrdinalIgnoreCase).ToArray())));

    private sealed record GroupMember(string Key, ToolRecipeValidationContentSample Sample, bool DeclaredRoot = false);
}
