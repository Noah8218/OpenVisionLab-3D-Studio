using System.IO;
using System.Text.Json;
using OpenVisionLab;
using OpenVisionLab.Logging.Controls.Infrastructure;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using static OpenVisionLab.ThreeD.Reporting.RunRecords.ObjectValidationReport;

namespace OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

internal sealed class PadReviewViewModel : BindableObject
{
    public sealed record Entry(PadRow Pad)
    {
        public string Expected => Pad.Expected == "Unset" ? "—" : Pad.Expected;
        public string Actual => Pad.Actual switch
        {
            "OK" or "NG" => Pad.Actual,
            "Warning" => L("경고", "Warning"),
            "Error" => L("오류", "Error"),
            _ => L("미측정", "No data")
        };
        public bool Matched => Pad.Expected == Pad.Actual;
        public string Category => (Pad.Expected, Pad.Actual) switch
        {
            ("OK", "NG") => L("과검", "False reject"),
            ("NG", "OK") => L("미검", "Escape"),
            _ when Matched => L("일치", "Match"),
            _ => L("제외", "Excluded")
        };
        private static string Brief(string name) => name.Length <= 7 ? name : name[..2] + "…" + name[^3..];
        public string ShortName => $"{Brief(Pad.Specimen)} · {Brief(Pad.Name)}";
        public string Identity => $"{Pad.Specimen}  ·  {Pad.Name}";
        public bool LongName => Pad.Specimen.Length > 7 || Pad.Name.Length > 7 || Context.Length > 28;
        public string ShortContext => Context.Length <= 28 ? Context : Context[..12] + "…" + Context[^10..];
        public string Context => string.Join("  ·  ", new[] { Pad.Usage, Pad.Lot, Pad.Defect }.Where(s => !string.IsNullOrEmpty(s)));
    }

    public sealed record Region(int X, int Y, int Width, int Height, bool Current);

    private PadReview? review;
    private string labels = "";
    private string[] records = [];
    private string query = "";
    private int scope;
    private bool busy;
    private string status = "";
    private Entry? selected;
    private Entry[] entries = [];
    private bool inViewer;
    private readonly Dictionary<string, string> locatedSources = new(StringComparer.OrdinalIgnoreCase);

    public string Recipe { get; private set; } = "";
    public string RecipeName => Path.GetFileNameWithoutExtension(Recipe);
    public string LabelName => Path.GetFileNameWithoutExtension(labels);
    public string LabelPath => labels;
    public IReadOnlyList<string> Paths => records;
    public string RecordNames => string.Join(Environment.NewLine, records.Take(8)) + (records.Length > 8 ? "…" : "");
    public bool CanClear => !Busy && records.Length != 0;
    public string RecordCount => records.Length == 0 ? "" : $"{records.Length}";
    public bool Busy { get => busy; private set { SetProperty(ref busy, value); Notify(nameof(Ready), nameof(CanBrowse), nameof(CanClear), nameof(CanEditLabels)); } }
    public bool CanBrowse => !Busy;
    public bool CanEditLabels => !Busy && Recipe.Length > 0 && records.Length > 0;
    public bool Ready => CanEditLabels && labels.Length > 0;
    public bool Loaded => review is not null;
    public string Status { get => status; private set => SetProperty(ref status, value); }
    public int Scope { get => scope; set { if (value >= 0 && SetProperty(ref scope, value)) Filter(); } }
    public string Query { get => query; set { if (SetProperty(ref query, value)) Filter(); } }
    public Entry[] Rows { get; private set; } = [];
    public string PadSummary => Counts(review?.Pads);
    public string FileSummary => Counts(review?.Files);
    public string Empty => !Loaded ? "" : Rows.Length != 0 ? "" : query.Trim().Length > 0
        ? L("검색 결과 없음", "No results") : Scope == 0 ? L("불일치·제외 없음", "No mismatches or exclusions") : L("기록 없음", "No records");

    public Entry? Selected
    {
        get => selected;
        set
        {
            if (!SetProperty(ref selected, value)) return;
            Regions = value?.Pad.X is null ? [] : entries.Where(e => e.Pad.Specimen == value.Pad.Specimen
                && e.Pad is { X: not null, Y: not null, Width: > 0, Height: > 0 })
                .Select(e => new Region(e.Pad.X!.Value, e.Pad.Y!.Value, e.Pad.Width!.Value, e.Pad.Height!.Value, e == value))
                .OrderBy(r => r.Current).ToArray();
            Notify(nameof(Regions), nameof(HasSelection), nameof(Mean), nameof(Limits), nameof(Location), nameof(HasMap),
                nameof(CanView), nameof(HasPrevious), nameof(HasNext), nameof(Decision), nameof(Position));
        }
    }

    public bool HasSelection => Selected is not null;
    public bool CanView => Selected?.Pad.Source is not null && HasMap;
    public bool InViewer
    {
        get => inViewer;
        set { if (SetProperty(ref inViewer, value)) OnPropertyChanged(nameof(InList)); }
    }
    public bool InList => !InViewer;
    private int Index => Selected is null ? -1 : Array.IndexOf(Rows, Selected);
    public bool HasPrevious => Index > 0;
    public bool HasNext => Index >= 0 && Index + 1 < Rows.Length;
    public string Position => $"{Index + 1} / {Rows.Length}";
    public string Decision => Selected is { } item
        ? $"{L("정답", "Label")} {item.Expected}   ·   {L("판정", "Result")} {item.Actual}   ·   {item.Category}" : "";

    public void Move(int direction)
    {
        if (direction == 1 && HasNext || direction == -1 && HasPrevious) Selected = Rows[Index + direction];
    }

    public string? ResolveSource(PadSource source)
    {
        if (locatedSources.TryGetValue(source.Sha256, out var path)) return path;
        // A saved path is untrusted. Network locations require an explicit file selection.
        return Path.IsPathFullyQualified(source.Path) && !source.Path.StartsWith(@"\\", StringComparison.Ordinal)
            && !source.Path.StartsWith("//", StringComparison.Ordinal) ? source.Path : null;
    }

    public void RememberSource(PadSource source, string path) => locatedSources[source.Sha256] = path;
    public bool HasMap => Regions.Count > 0;
    public IReadOnlyList<Region> Regions { get; private set; } = [];
    public double GridWidth => review?.Width ?? 1;
    public double GridHeight => review?.Height ?? 1;
    private string Unit => review?.Unit == "raw-height" ? L(" (원본값)", " (raw)") : " " + review?.Unit;
    public string Mean => selected?.Pad.Mean is { } v ? $"{v:R}{Unit}" : "—";
    public string Limits => selected?.Pad is { } p && (p.Lower.HasValue || p.Upper.HasValue)
        ? $"{p.Lower?.ToString("R") ?? "—"} ~ {p.Upper?.ToString("R") ?? "—"}{Unit}" : "—";
    public string Location => selected?.Pad is { X: not null, Y: not null } p
        ? $"{(p.Recorded ? L("측정 ROI", "Measured ROI") : L("레시피 ROI", "Recipe ROI"))}  ·  X {p.X}   Y {p.Y}  ·  {p.Width} × {p.Height}"
        : L("위치 기록 없음", "No recorded position");

    public void SetInput(string field, string[] paths)
    {
        if (Busy) return;
        switch (field)
        {
            case "Recipe": Recipe = paths[0]; break;
            case "Labels": labels = paths[0]; break;
            case "Records": records = paths.Length == 0 ? [] : records.Concat(paths).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(); break;
            default: throw new ArgumentException(nameof(field));
        }
        Notify(nameof(Recipe), nameof(RecipeName), nameof(LabelName), nameof(LabelPath), nameof(Paths), nameof(CanClear), nameof(RecordNames), nameof(RecordCount), nameof(Ready), nameof(CanEditLabels));
        SetReview(null);
    }

    public async Task LoadAsync()
    {
        if (!Ready) return;
        Busy = true;
        SetReview(null);
        Status = L("기록 읽는 중", "Reading records");
        try
        {
            var result = await Task.Run(() => ObjectValidationReport.Review(labels, Recipe, records));
            SetReview(result);
            var source = result.Origin == "synthetic" ? L("예제 라벨", "Example labels") : L("기준 라벨", "Reference labels");
            Status = result.Withheld is null ? source : source + "  ·  " + L(result.Withheld, result.Withheld switch
            {
                "Tuning 시편 미등록" => "No Tuning samples",
                "Tuning·Test 로트 중복" => "Shared Tuning and Test lot",
                _ => "Repeated source"
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or JsonException or InvalidOperationException or NotSupportedException or OverflowException)
        {
            Status = ex switch
            {
                IOException or UnauthorizedAccessException => L("파일 읽기 실패", "Cannot read files"),
                JsonException => L("파일 형식 오류", "Invalid file format"),
                _ => L("레시피·라벨·검사 기록 불일치 또는 중복", "Mismatched or duplicate recipe, labels or records")
            };
        }
        finally { Busy = false; }
    }

    private void SetReview(PadReview? result)
    {
        locatedSources.Clear();
        review = result;
        Status = "";
        entries = result?.Rows.Select(row => new Entry(row)).ToArray() ?? [];
        query = "";
        scope = 0;
        Selected = null;
        Notify(nameof(Loaded), nameof(PadSummary), nameof(FileSummary), nameof(GridWidth), nameof(GridHeight), nameof(Query), nameof(Scope));
        Filter();
    }

    private void Filter()
    {
        var term = Query.Trim();
        var previous = Selected;
        Rows = entries.Where(e => e.Pad.Usage == (Scope == 2 ? "Tuning" : "Test")
            && (Scope != 0 || !e.Matched)
            && (term.Length == 0 || e.Identity.Contains(term, StringComparison.OrdinalIgnoreCase)
                || e.Context.Contains(term, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(e => e.Pad.Actual is "OK" or "NG" && !e.Matched && e.Pad.Expected != "Unset" ? 0 : 1).ToArray();
        Notify(nameof(Rows), nameof(Empty), nameof(Position), nameof(HasNext), nameof(HasPrevious));
        Selected = previous is not null && Rows.Contains(previous) ? previous : Rows.FirstOrDefault();
    }

    private static string Ratio(int count, int total) => total == 0 ? "—" : $"{count}/{total}";
    private static string Counts(PadCounts? c) => c is null ? "—"
        : $"{L("과검", "False reject")}  {Ratio(c.Reject, c.Good)}      {L("미검", "Escape")}  {Ratio(c.Escape, c.Bad)}      {L("제외", "Excluded")}  {c.Total - c.Judged}";

    private static string L(string ko, string en) => OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English ? en : ko;

    private void Notify(params string[] names)
    {
        foreach (var name in names) OnPropertyChanged(name);
    }
}
