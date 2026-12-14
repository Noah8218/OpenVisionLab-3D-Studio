using System.Globalization;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Tools;

internal static class MeasurementMethodReport
{
    internal static IEnumerable<string> Describe(ToolRecipeOrderedGraphStepResult step)
    {
        if (step.RuntimeOutput is not ToolRecipeHeightMeasurementOutput
            || step.Result.Status is ResultStatus.Error or ResultStatus.NotRun)
            yield break;

        var method = step.ToolId switch
        {
            "plane-flatness" => "heightAxis=declared-Y|deviation=signed-orthogonal|range=max-min|minimumZone=not-computed",
            "volume" => "heightAxis=grid-H|deviation=vertical|sampleArea=pitchU*pitchV|net=above-below|spill=not-computed",
            _ => null
        };
        if (method is null) yield break;

        yield return $"MeasurementMethod|order={step.Order}|toolId={step.ToolId}|fit=least-squares-reference-plane|{method}";
        foreach (var metric in step.Result.Metrics)
        {
            if (metric.Name is "Reference-plane deviation range" or "Minimum signed deviation" or "Maximum signed deviation"
                or "Above-plane volume" or "Below-plane volume" or "Signed net volume")
            {
                var unit = metric.Unit.Replace('|', '/').Replace('\r', ' ').Replace('\n', ' ');
                yield return $"MeasurementValue|order={step.Order}|name={metric.Name}|value={metric.Value.ToString("R", CultureInfo.InvariantCulture)}|unit={unit}";
            }
        }
    }
}
