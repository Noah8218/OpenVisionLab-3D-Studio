using System.Globalization;
using OpenVisionLab.Logging.Controls.Infrastructure;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using Plan = OpenVisionLab.ThreeD.Reporting.RunRecords.ProfileFeatureReport.Plan;
using Window = OpenVisionLab.ThreeD.Reporting.RunRecords.ProfileFeatureReport.Window;

namespace OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

/// <summary>Editable distances along the saved A–B line. Measurement stays with ProfileFeatureTool.</summary>
internal sealed class ProfileStepSettings : BindableObject
{
    private string searchStart = "", searchEnd = "", leftStart = "", leftEnd = "", rightStart = "", rightEnd = "";
    private string minimumSupport = "3", maximumFitRms = "", maximumExtension = "", minimumSlopeDifference = "0";
    private bool rising = true, includeAngles;

    public string SearchStart { get => searchStart; set => SetProperty(ref searchStart, value); }
    public string SearchEnd { get => searchEnd; set => SetProperty(ref searchEnd, value); }
    public string LeftStart { get => leftStart; set => SetProperty(ref leftStart, value); }
    public string LeftEnd { get => leftEnd; set => SetProperty(ref leftEnd, value); }
    public string RightStart { get => rightStart; set => SetProperty(ref rightStart, value); }
    public string RightEnd { get => rightEnd; set => SetProperty(ref rightEnd, value); }
    public string MinimumSupport { get => minimumSupport; set => SetProperty(ref minimumSupport, value); }
    public string MaximumFitRms { get => maximumFitRms; set => SetProperty(ref maximumFitRms, value); }
    public string MaximumExtension { get => maximumExtension; set => SetProperty(ref maximumExtension, value); }
    public bool Rising { get => rising; set => SetProperty(ref rising, value); }

    // Preserve the schema fields shared with other modes; Step does not use them.
    public string MinimumSlopeDifference { get => minimumSlopeDifference; set => SetProperty(ref minimumSlopeDifference, value); }
    public bool IncludeAngles { get => includeAngles; set => SetProperty(ref includeAngles, value); }

    public void SetRange(int range, double start, double end)
    {
        if (!double.IsFinite(start) || !double.IsFinite(end)) return;
        if (end < start) (start, end) = (end, start);
        switch (range)
        {
            case 0: SearchStart = Text(start); SearchEnd = Text(end); break;
            case 1: LeftStart = Text(start); LeftEnd = Text(end); break;
            case 2: RightStart = Text(start); RightEnd = Text(end); break;
        }
    }

    public bool TryGetRange(int range, out double start, out double end)
    {
        var (a, b) = range switch
        {
            0 => (SearchStart, SearchEnd),
            1 => (LeftStart, LeftEnd),
            2 => (RightStart, RightEnd),
            _ => ("", "")
        };
        end = 0;
        return Number(a, out start) && Number(b, out end) && start >= 0 && start < end;
    }

    internal void Restore(Plan? saved)
    {
        SearchStart = Text(saved?.FirstSearch.Start);
        SearchEnd = Text(saved?.FirstSearch.End);
        LeftStart = Text(saved?.LeftFit?.Start);
        LeftEnd = Text(saved?.LeftFit?.End);
        RightStart = Text(saved?.RightFit?.Start);
        RightEnd = Text(saved?.RightFit?.End);
        MinimumSupport = saved?.MinimumSupport.ToString(CultureInfo.CurrentCulture) ?? "3";
        MaximumFitRms = Text(saved?.MaximumFitRms);
        MaximumExtension = Text(saved?.MaximumExtension);
        MinimumSlopeDifference = Text(saved?.MinimumSlopeDifference ?? 0);
        IncludeAngles = saved?.IncludeAngles ?? false;
        Rising = saved?.FirstDirection != "Falling";
    }

    internal Plan? ToPlan(string hash, double length)
    {
        if (!TryGetRange(0, out var a, out var b) || !TryGetRange(1, out var c, out var d)
            || !TryGetRange(2, out var e, out var f) || !int.TryParse(MinimumSupport, out var support)
            || !Number(MaximumFitRms, out var rms) || !Number(MaximumExtension, out var extension)
            || !Number(MinimumSlopeDifference, out var slope)) return null;
        var plan = new Plan(1, hash, "Step", new Window(a, b), Rising ? "Rising" : "Falling",
            support, rms, extension, slope, IncludeAngles, LeftFit: new Window(c, d), RightFit: new Window(e, f));
        return ProfileFeatureReport.ValidStep(plan, length) ? plan : null;
    }

    private static string Text(double? value) => value?.ToString("R", CultureInfo.CurrentCulture) ?? "";
    private static bool Number(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) && double.IsFinite(value);
}
