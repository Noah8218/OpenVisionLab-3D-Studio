using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Tools;

internal sealed record ValidationSampleRate(int Numerator, int MeasuredLabeledDenominator, double? Percentage);

internal sealed record ValidationSampleOutcomes(
    int SampleCount, int OkToPass, int OkToFail, int NgToPass, int NgToFail,
    int UnsetExpectationCount, int WarningCount, int ErrorCount, int NotRunCount,
    ValidationSampleRate FalseReject, ValidationSampleRate FalseAccept);

internal sealed record ValidationLotOutcomes(string LotId, ValidationSampleOutcomes Outcomes);

internal sealed record ValidationUsageOutcomes(
    ToolRecipeValidationUsage Usage,
    bool PercentagesEligible,
    IReadOnlyList<string> PercentageWithheldReasons,
    ValidationSampleOutcomes Overall,
    IReadOnlyList<ValidationLotOutcomes> Lots);

internal sealed record LabeledValidationOutcomes(ValidationUsageOutcomes Adjustment, ValidationUsageOutcomes HeldOut)
{
    public string Scope => "ValidationSamples";
}

internal sealed record ThresholdCorrectionOutcomes(
    ValidationUsageOutcomes BeforeCorrectionAdjustment,
    ValidationUsageOutcomes CorrectedHeldOut,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ValidationUsageOutcomes? CorrectedAdjustment)
{
    public string Scope => "ValidationSamples";
}

internal static class ToolRecipeValidationOutcomeReporting
{
    public static (ToolRecipeValidationContentSeparationReport Content, ToolRecipeValidationGroupSeparationReport Group, LabeledValidationOutcomes Outcomes)
        ForLabeled(ToolRecipeValidationSetResult execution)
    {
        var samples = execution.Samples.ToArray();
        var (content, group) = ToolRecipeValidationGroupSeparation.AnalyzeTogether(samples);
        return (content, group, new(
            Summarize(samples, ToolRecipeValidationUsage.Adjustment, ["DescriptiveTuningOnly"]),
            Summarize(samples, ToolRecipeValidationUsage.HeldOut, TestWithheldReasons(content, group))));
    }

    public static (ToolRecipeValidationContentSeparationReport Content, ToolRecipeValidationGroupSeparationReport Group, ThresholdCorrectionOutcomes Outcomes)
        ForThresholdCorrection(ToolRecipeValidationSetResult development, ToolRecipeValidationSetResult? correctedDevelopment,
            ToolRecipeValidationSetResult heldOut)
    {
        var before = development.Samples.ToArray();
        var test = heldOut.Samples.ToArray();
        var (content, group) = ToolRecipeValidationGroupSeparation.AnalyzeTogether([.. before, .. test]);
        var corrected = correctedDevelopment is null ? null
            : Summarize(correctedDevelopment.Samples, ToolRecipeValidationUsage.Adjustment, ["DescriptiveTuningOnly"]);
        return (content, group, new(
            Summarize(before, ToolRecipeValidationUsage.Adjustment, ["DescriptiveTuningOnly"]),
            Summarize(test, ToolRecipeValidationUsage.HeldOut, TestWithheldReasons(content, group)), corrected));
    }

    private static IReadOnlyList<string> TestWithheldReasons(
        ToolRecipeValidationContentSeparationReport content, ToolRecipeValidationGroupSeparationReport group)
    {
        var reasons = new List<string>(2);
        if (!content.EligibleForContentSeparatedEvaluation) reasons.Add("ContentSeparationIneligible");
        if (!group.EligibleForGroupSeparatedEvaluation) reasons.Add("GroupSeparationIneligible");
        return reasons.AsReadOnly();
    }

    private static ValidationUsageOutcomes Summarize(IEnumerable<ToolRecipeValidationSampleResult> samples,
        ToolRecipeValidationUsage usage, IReadOnlyList<string> withheldReasons)
    {
        var split = samples.Where(sample => sample.EffectiveUsage == usage).ToArray();
        var percentagesEligible = withheldReasons.Count == 0;
        var lots = split.Where(sample => !string.IsNullOrWhiteSpace(sample.Lineage?.LotId))
            .GroupBy(sample => sample.Lineage!.LotId!.Trim(), StringComparer.OrdinalIgnoreCase)
            .OrderBy(lot => lot.Key, StringComparer.OrdinalIgnoreCase)
            .Select(lot => new ValidationLotOutcomes(lot.Key, Count(lot, percentagesEligible)))
            .ToArray();
        return new(usage, percentagesEligible, withheldReasons, Count(split, percentagesEligible), Array.AsReadOnly(lots));
    }

    private static ValidationSampleOutcomes Count(IEnumerable<ToolRecipeValidationSampleResult> samples, bool percentagesEligible)
    {
        var sampleCount = 0;
        var okToPass = 0;
        var okToFail = 0;
        var ngToPass = 0;
        var ngToFail = 0;
        var unset = 0;
        var warning = 0;
        var error = 0;
        var notRun = 0;
        foreach (var sample in samples)
        {
            sampleCount++;
            if (sample.EffectiveExpectation == ToolRecipeValidationExpectation.Unset) unset++;
            switch (sample.EffectiveExpectation, sample.Status)
            {
                case (ToolRecipeValidationExpectation.Ok, ResultStatus.Pass): okToPass++; break;
                case (ToolRecipeValidationExpectation.Ok, ResultStatus.Fail): okToFail++; break;
                case (ToolRecipeValidationExpectation.Ng, ResultStatus.Pass): ngToPass++; break;
                case (ToolRecipeValidationExpectation.Ng, ResultStatus.Fail): ngToFail++; break;
                case (_, ResultStatus.Warning): warning++; break;
                case (_, ResultStatus.Error): error++; break;
                case (_, ResultStatus.NotRun): notRun++; break;
            }
        }

        return new(sampleCount, okToPass, okToFail, ngToPass, ngToFail, unset, warning, error, notRun,
            Rate(okToFail, okToPass + okToFail), Rate(ngToPass, ngToPass + ngToFail));

        ValidationSampleRate Rate(int numerator, int denominator) =>
            new(numerator, denominator, percentagesEligible && denominator != 0 ? 100d * numerator / denominator : null);
    }
}
