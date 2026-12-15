using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenVisionLab;
using OpenVisionLab.Logging.Controls.Infrastructure;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using static OpenVisionLab.ThreeD.Reporting.RunRecords.C3DLineProfileReport;

namespace OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

internal sealed class ProfileReviewViewModel : BindableObject
{
    private ProfileDraft? draft;
    private ProfileFeatureReport.Plan? savedStep;
    private string? featureHash;
    private string recipe = "", plan = "", comparison = "", feature = "", pathPlan = "";
    private string ax = "", ay = "", bx = "", by = "", count = "101", width = "0", offsets = "1", support = "1", level = "0";
    private bool partial = true, busy, in3D, picking;
    private string status = "";
    private int sampleIndex, sectionIndex;
    private int[] crossings = [], gaps = [];
    private BitmapSource? image;

    public ProfileReviewViewModel()
    {
        Step.PropertyChanged += (_, _) =>
        {
            if (!EditingStep || Busy) return;
            OnPropertyChanged(nameof(CanSaveStep));
            Status = CanSaveStep ? SourceName : L("Step Height 구간·피팅 조건 확인", "Check step ranges and fit settings");
        };
    }

    public ProfileStepSettings Step { get; } = new();
    public bool EditingStep { get; private set; }
    public bool HasStepResult => savedStep is not null && Primary?.Feature is not null;
    public bool CanEditStep => Idle && !Picking && CanFeature && Primary is { Samples.Count: > 1, TotalLength: > 0 }
        && draft?.PlanHash is { } hash && Result?.PlanHash == hash;
    public bool CanSaveStep => Idle && !Picking && EditingStep && StepPlan() is not null;
    public ProfileReviewResult? Result { get; private set; }
    public C3DHeightFieldSnapshot? Source => draft?.Source;
    public BitmapSource? Image => image;
    public bool Busy { get => busy; private set { SetProperty(ref busy, value); Notify(nameof(Idle), nameof(CanRun), nameof(CanSave), nameof(CanEditStep), nameof(CanSaveStep)); } }
    public bool Idle => !Busy;
    public bool Loaded => draft is not null;
    public bool IsLine => pathPlan.Length == 0;
    public bool HasPath => !IsLine;
    public bool In3D { get => in3D; set { if (SetProperty(ref in3D, value)) OnPropertyChanged(nameof(InMap)); } }
    public bool InMap => !In3D;
    public bool Picking { get => picking; set { if (SetProperty(ref picking, value)) Notify(nameof(CanSave), nameof(CanRun), nameof(CanEditStep), nameof(CanSaveStep)); } }
    public bool CanSave => Idle && !Picking && !EditingStep && Loaded && IsLine && TryLine(out _);
    public bool CanRun => Idle && Loaded && (HasPath || CanSave);
    public bool CanFeature => !EditingStep && IsLine && plan.Length > 0;
    public bool CanCompare => !EditingStep && IsLine && draft?.Grid is { PlanarUnit: "grid-index", HeightUnit: "raw-height" };
    public bool HasCompare => comparison.Length > 0;
    public bool HasFeature => feature.Length > 0;
    public string SourceName => (Path.GetFileName(Source?.SourcePath) ?? "") + (comparison.Length > 0 ? $"  /  {CompareName}" : "");
    public string CompareName => Path.GetFileName(comparison);
    public string PlanName => Path.GetFileNameWithoutExtension(HasPath ? pathPlan : plan);
    public string FeatureName => Path.GetFileNameWithoutExtension(feature);
    public string Status { get => status; private set => SetProperty(ref status, value); }
    public int ExecutionCount { get; private set; }
    public string AX { get => ax; set => Edit(ref ax, value); }
    public string AY { get => ay; set => Edit(ref ay, value); }
    public string BX { get => bx; set => Edit(ref bx, value); }
    public string BY { get => by; set => Edit(ref by, value); }
    public string CountText { get => count; set => Edit(ref count, value); }
    public string WidthText { get => width; set => Edit(ref width, value); }
    public string OffsetsText { get => offsets; set => Edit(ref offsets, value); }
    public string SupportText { get => support; set => Edit(ref support, value); }
    public string LevelText { get => level; set => Edit(ref level, value); }
    public bool Partial { get => partial; set { if (SetProperty(ref partial, value)) InvalidateLine(); } }
    public ProfileTrace? Primary => Result?.Sections is { Count: > 0 } sections ? sections[sectionIndex].Trace : Result?.Primary;
    public int SampleIndex
    {
        get => sampleIndex;
        set
        {
            if (SetProperty(ref sampleIndex, Math.Clamp(value, 0, Math.Max(0, (Primary?.Samples.Count ?? 0) - 1))))
                Notify(nameof(Readout), nameof(HasPrevious), nameof(HasNext));
        }
    }
    public int SectionIndex
    {
        get => sectionIndex;
        set
        {
            if (Result?.Sections is not { Count: > 0 } sections || !SetProperty(ref sectionIndex, Math.Clamp(value, 0, sections.Count - 1))) return;
            sampleIndex = 0;
            RefreshTrace();
        }
    }
    public bool HasPeak => Result is { PeakSection: not null, PeakSample: not null };
    public string SectionPosition => Result?.Sections is { Count: > 0 } sections
        ? $"{L("경로 거리", "Path distance")}  {sections[sectionIndex].Distance:G6} {XYUnit}\nX {sections[sectionIndex].X:G6}   Y {sections[sectionIndex].Y:G6}" : "";

    public void GoToPeak()
    {
        if (Result is not { Sections: { } sections, PeakSection: { } index, PeakSample: { } peak }) return;
        var position = sections.ToList().FindIndex(s => s.Index == index);
        if (position < 0) return;
        SectionIndex = position;
        SampleIndex = peak;
    }

    public string SectionText => Result?.Sections is { Count: > 0 } s ? $"{sectionIndex + 1} / {s.Count}" : "—";
    public bool PreviousSection => HasPath && sectionIndex > 0;
    public bool NextSection => Result?.Sections is { } s && sectionIndex + 1 < s.Count;
    public bool HasPrevious => SampleIndex > 0;
    public bool HasNext => SampleIndex + 1 < (Primary?.Samples.Count ?? 0);
    public string XYUnit => (Result?.Grid ?? draft?.Grid)?.PlanarUnit is { } u && u != "grid-index" ? u : "px";
    public string ZUnit => Source?.Unit == "raw-height" ? L("원본값", "raw") : Source?.Unit ?? "";
    public string Readout
    {
        get
        {
            if (Primary is not { Samples.Count: > 0 } t) return "";
            var p = t.Samples[SampleIndex];
            string Z(double? z) => z?.ToString("G7") ?? "—";
            var other = Result?.Comparison is { } b ? $"    {L("비교", "Compare")} {Z(b.Samples[SampleIndex].Z)}" : "";
            return $"{SampleIndex + 1}/{t.Samples.Count}    X {p.X:0.###}  Y {p.Y:0.###}    {L("거리", "Distance")} {p.Distance:0.###} {XYUnit}    Z {Z(p.Z)}{other}  ({ZUnit})";
        }
    }
    public string BandCaption => $"{L("띠 폭", "Band width")} ({XYUnit})";
    public bool BandEnabled => Number(width, out var value) && value > 0;
    public bool HasCrossings => crossings.Length > 0;
    public bool HasGaps => gaps.Length > 0;
    public bool HasResult => Result is not null;
    public string Summary { get; private set; } = "";

    public void Jump(bool excluded)
    {
        var indices = excluded ? gaps : crossings;
        if (indices.Length == 0) return;
        SampleIndex = indices.FirstOrDefault(i => i > SampleIndex, indices[0]);
    }

    public void ReturnToLine()
    {
        pathPlan = "";
        ClearTrace();
        RefreshPlan();
        Status = SourceName;
    }
    public string FeatureText
    {
        get
        {
            if (Primary?.Feature is not { } f) return "";
            if (f.Status.ToString() != "Measured") return f.Status.ToString() switch
            {
                "MissingCrossing" => L("교차점 없음", "No crossing"),
                "AmbiguousCrossing" => L("교차점 중복", "Multiple crossings"),
                "UnsupportedSegment" => L("Profile 끊김", "Unsupported segment"),
                "InsufficientSupport" => L("샘플 부족", "Insufficient samples"),
                "FitErrorExceeded" => L("피팅 오차 초과", "Fit RMS exceeded"),
                "ExtensionExceeded" => L("연장 범위 초과", "Extension limit exceeded"),
                "Plateau" => L("기준 높이와 겹침", "Level plateau"),
                _ => L("측정 불가", "No measurement")
            };
            var items = new List<string>();
            void Add(string label, double? value, string unit)
            {
                if (value is { } n && double.IsFinite(n)) items.Add($"{label} {n:G6} {unit}");
            }
            Add("Step Height", f.StepHeight, ZUnit);
            Add(L("폭", "Width"), f.Width, XYUnit);
            Add(L("깊이", "Depth"), f.Depth, ZUnit);
            Add(L("각도", "Angle"), f.OpeningDegrees, "°");
            return string.Join("    ", items);
        }
    }

    public void Pick(int column, int row)
    {
        if (Busy || !IsLine || Source is null || column < 0 || row < 0 || column >= Source.Width || row >= Source.Height) return;
        if (AX.Length == 0 || AY.Length == 0 || BX.Length > 0 && BY.Length > 0)
            SetEnds(column.ToString(), row.ToString(), "", "");
        else SetEnds(AX, AY, column.ToString(), row.ToString());
    }

    public void SetEnds(string x1, string y1, string x2, string y2)
    {
        if ((ax, ay, bx, by) == (x1, y1, x2, y2)) return;
        (ax, ay, bx, by) = (x1, y1, x2, y2);
        InvalidateLine();
        Notify(nameof(AX), nameof(AY), nameof(BX), nameof(BY));
    }

    public bool TryLine(out ViewerLine line)
    {
        line = null!;
        if (Source is not { } s || !int.TryParse(ax, out var x1) || !int.TryParse(ay, out var y1)
            || !int.TryParse(bx, out var x2) || !int.TryParse(by, out var y2)
            || x1 < 0 || x1 >= s.Width || x2 < 0 || x2 >= s.Width || y1 < 0 || y1 >= s.Height || y2 < 0 || y2 >= s.Height
            || (x1, y1) == (x2, y2) || !int.TryParse(count, out var n) || n is < 2 or > OpenVisionLab.Vision3D.FeatureExtraction.HeightMapLineProfileTool.MaximumSampleCount
            || !Number(width, out var w) || w < 0 || !Number(level, out var z)) return false;
        BandSettings? band = null;
        if (w > 0)
        {
            if (!int.TryParse(offsets, out var k) || !int.TryParse(support, out var m)
                || k is < 2 or > OpenVisionLab.Vision3D.FeatureExtraction.HeightMapLineProfileTool.MaximumBandOffsetCount
                || (long)n * k > OpenVisionLab.Vision3D.FeatureExtraction.HeightMapLineProfileTool.MaximumBandObservationCount
                || m < 1 || m > k) return false;
            band = new(w, k, m);
        }
        line = new(y1, x1, y2, x2, n, z, partial, band);
        return true;
    }

    public void BeginStep()
    {
        if (!CanEditStep || Result is not { } current) return;
        Step.Restore(savedStep);
        // Retain the displayed trace for picking, but never show a previous measurement against edited windows.
        if (current.Primary.Feature is not null)
        {
            Result = current with { Primary = current.Primary with { Feature = null } };
            Notify(nameof(Result), nameof(Primary), nameof(FeatureText));
        }
        EditingStep = true;
        Status = SourceName;
        RefreshPlan();
    }

    public void CancelStep()
    {
        if (Busy || !EditingStep) return;
        EditingStep = false;
        Step.Restore(savedStep);
        Status = SourceName;
        RefreshPlan();
    }

    private ProfileFeatureReport.Plan? StepPlan() =>
        draft?.PlanHash is { } hash && plan.Length > 0 && IsLine && Result is { } current && current.PlanHash == hash
            ? Step.ToPlan(hash, current.Primary.TotalLength) : null;

    public async Task SaveStepAsync(string path)
    {
        if (Busy || Picking || !EditingStep || string.IsNullOrWhiteSpace(path)) return;
        if (StepPlan() is not { } settings)
        {
            Status = L("Step Height 구간·피팅 조건 확인", "Check step ranges and fit settings");
            return;
        }
        var length = Result!.Primary.TotalLength;
        await Work(async () =>
        {
            var hash = await Task.Run(() => ProfileFeatureReport.SaveStep(path, recipe, plan, settings, length));
            feature = path;
            featureHash = hash;
            savedStep = settings;
            EditingStep = false;
            Status = L("저장됨", "Saved");
        });
    }

    private void ClearFeature()
    {
        EditingStep = false;
        feature = "";
        featureHash = null;
        savedStep = null;
        Step.Restore(null);
    }

    public async Task ChooseAsync(string field, string path)
    {
        if (Busy) return;
        await Work(async () =>
        {
            if (field == "Compare")
            {
                if (EditingStep) return;
                comparison = path;
                ClearTrace();
            }
            else if (field == "Feature")
            {
                ClearTrace();
                ClearFeature();
                if (path.Length > 0)
                {
                    if (!CanFeature || draft?.PlanHash is not { } lineHash) throw new InvalidDataException();
                    var loaded = await Task.Run(() => ProfileFeatureReport.OpenSettings(path, plan, lineHash));
                    feature = path;
                    featureHash = loaded.Hash;
                    savedStep = loaded.Plan.Mode == "Step" ? loaded.Plan : null;
                    Step.Restore(savedStep);
                }
            }
            else if (field == "Path")
            {
                pathPlan = path;
                comparison = "";
                ClearFeature();
                ClearTrace();
            }
            else
            {
                var file = field == "Recipe" ? path : recipe;
                var saved = field == "Plan" ? path : null;
                var loaded = await Task.Run(() =>
                {
                    var data = ProfileReview.Open(file, saved);
                    var frame = C3DHeightImageFrame.Create(data.Source);
                    var bitmap = BitmapSource.Create(data.Source.Width, data.Source.Height, 96, 96, PixelFormats.Bgra32,
                        null, frame.Bgra32Pixels.ToArray(), data.Source.Width * 4);
                    bitmap.Freeze();
                    return (data, bitmap);
                });
                recipe = file;
                draft = loaded.data;
                image = loaded.bitmap;
                plan = saved ?? "";
                pathPlan = comparison = "";
                ClearFeature();
                var line = draft.Line;
                ax = line?.FirstColumn.ToString() ?? "";
                ay = line?.FirstRow.ToString() ?? "";
                bx = line?.SecondColumn.ToString() ?? "";
                by = line?.SecondRow.ToString() ?? "";
                width = line?.Band?.Width.ToString("R") ?? "0";
                offsets = line?.Band?.OffsetCount.ToString() ?? "3";
                support = line?.Band?.MinimumSupport.ToString() ?? "2";
                count = line?.SampleCount.ToString() ?? "101";
                level = line?.Level.ToString("R") ?? "0";
                partial = line?.AllowPartialCoverage ?? true;
                ClearTrace();
                Notify(nameof(Image), nameof(Source), nameof(SourceName), nameof(Loaded), nameof(AX), nameof(AY), nameof(BX),
                    nameof(BY), nameof(WidthText), nameof(OffsetsText), nameof(SupportText), nameof(CountText), nameof(LevelText), nameof(Partial));
            }
            Status = SourceName;
        });
    }

    public async Task SaveAsync(string path)
    {
        if (!CanSave || draft is null || !TryLine(out var line)) return;
        await Work(async () =>
        {
            var hash = await Task.Run(() => ProfileReview.Save(path, recipe, draft, line));
            if (draft.PlanHash != hash) ClearFeature();
            if (Result is { } current && current.PlanHash != hash) ClearTrace();
            draft = draft with { Line = line, PlanHash = hash };
            plan = path;
            Status = L("저장됨", "Saved");
        });
    }

    public async Task RunAsync()
    {
        if (!CanRun || draft is null) return;
        await Work(async () =>
        {
            ClearTrace();
            ExecutionCount++;
            var result = await Task.Run(() =>
            {
                if (HasPath) return ProfileReview.LoadPath(recipe, pathPlan);
                if (plan.Length > 0) return ProfileReview.Load(recipe, plan, Optional(comparison), Optional(feature), draft.PlanHash, featureHash);
                if (!TryLine(out var line)) throw new InvalidDataException();
                return ProfileReview.LoadDraft(recipe, draft, line, Optional(comparison));
            });
            if (result.Source.ContentSha256 != draft.Source.ContentSha256) throw new InvalidDataException();
            Result = result;
            RefreshTrace();
            Status = Primary?.Status == "InsufficientCoverage" ? L("측정 구간 부족", "Insufficient coverage") : SourceName;
        });
    }

    private async Task Work(Func<Task> action)
    {
        Busy = true;
        Status = L("처리 중", "Working");
        try { await action(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or InvalidOperationException or NotSupportedException or FormatException or JsonException or OverflowException)
        {
            Status = error switch
            {
                InvalidDataException { Message: "Comparison source dimensions differ." } => L("비교 시편 해상도 불일치", "Comparison size mismatch"),
                InvalidDataException { Message: "The line profile plan changed." } => L("Profile 변경 · 다시 열기", "Line changed · reopen"),
                InvalidDataException { Message: "Feature settings refer to a different line." } => L("측정 조건과 Profile 불일치", "Feature plan mismatch"),
                InvalidDataException { Message: "Invalid Viewer endpoints or sampling settings." } => L("A–B 위치·샘플 수 확인", "Check endpoints and samples"),
                InvalidDataException { Message: "A Viewer endpoint must identify one exact grid cell." } => L("격자점 밖의 A–B 좌표", "Endpoints off grid"),
                InvalidDataException { Message: "Feature settings changed." } => L("측정 조건 변경 · 다시 열기", "Feature settings changed · reopen"),
                InvalidDataException { Message: "Invalid step settings." } => L("Step Height 구간·피팅 조건 확인", "Check step ranges and fit settings"),
                IOException { Message: "A new step file is required." } => L("새 파일명 필요", "Choose a new file name"),
                JsonException => L("파일 형식 오류", "Invalid file format"),
                UnauthorizedAccessException or IOException => L("파일 읽기·저장 실패", "Cannot read or save file"),
                _ => L("Profile 설정·입력 파일 확인 실패", "Check profile settings and inputs")
            };
        }
        finally { Busy = false; RefreshPlan(); }
    }

    private void Edit(ref string target, string value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (SetProperty(ref target, value, name)) InvalidateLine();
    }

    private void InvalidateLine()
    {
        plan = "";
        ClearFeature();
        ClearTrace();
        RefreshPlan();
        Status = SourceName;
    }

    private void RefreshPlan() => Notify(nameof(EditingStep), nameof(CanEditStep), nameof(CanSaveStep),
        nameof(IsLine), nameof(BandEnabled), nameof(BandCaption), nameof(HasPath), nameof(CanCompare), nameof(CanFeature),
        nameof(PlanName), nameof(SourceName), nameof(CompareName), nameof(FeatureName), nameof(HasCompare), nameof(HasFeature), nameof(CanRun), nameof(CanSave), nameof(XYUnit), nameof(ZUnit));

    private void ClearTrace()
    {
        Result = null;
        sampleIndex = sectionIndex = 0;
        RefreshTrace();
    }

    private void RefreshTrace()
    {
        var positions = new SortedSet<int>();
        var excluded = new SortedSet<int>();
        string Collect(ProfileTrace trace)
        {
            // The chart cursor uses the nearest displayed sample. The candidate is never rounded for measurement.
            if (trace.TotalLength > 0 && trace.Samples.Count > 0)
                foreach (var c in trace.Candidates)
                    positions.Add((int)Math.Round(Math.Clamp(c.Distance / trace.TotalLength, 0, 1) * (trace.Samples.Count - 1)));
            var count = 0;
            for (var i = 1; i < trace.Samples.Count; i++)
            {
                if (trace.Samples[i].FromPreviousSupported != false || i > 1 && trace.Samples[i - 1].FromPreviousSupported == false) continue;
                excluded.Add(i);
                count++;
            }
            return $"{L("교차점", "Crossings")} {trace.Candidates.Count}  ·  {L("제외", "Gaps")} {count}";
        }
        Summary = Primary is { } trace ? Collect(trace) : HasResult ? L("측정 구간 없음", "No measured section") : "";
        if (Result?.Comparison is { } other) Summary += $"     {L("비교", "Compare")}  {Collect(other)}";
        crossings = positions.ToArray();
        gaps = excluded.ToArray();
        Notify(nameof(Result), nameof(Primary), nameof(SampleIndex), nameof(SectionIndex), nameof(SectionText), nameof(SectionPosition), nameof(HasPeak), nameof(HasResult),
            nameof(HasCrossings), nameof(HasGaps), nameof(HasNext), nameof(HasPrevious), nameof(PreviousSection), nameof(NextSection),
            nameof(Summary), nameof(Readout), nameof(FeatureText), nameof(XYUnit));
    }

    private void Notify(params string[] names)
    {
        foreach (var name in names) OnPropertyChanged(name);
    }

    private static string? Optional(string value) => value.Length == 0 ? null : value;
    private static bool Number(string text, out double value) => double.TryParse(text, NumberStyles.Float,
        CultureInfo.CurrentCulture, out value) && double.IsFinite(value);
    private static string L(string ko, string en) => OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English ? en : ko;
}
