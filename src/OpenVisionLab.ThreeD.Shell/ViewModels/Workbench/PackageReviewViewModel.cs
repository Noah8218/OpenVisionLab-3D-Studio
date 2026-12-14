using System.IO;
using System.Text.Json;
using OpenVisionLab;
using OpenVisionLab.Logging.Controls.Infrastructure;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

namespace OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

internal sealed class PackageReviewViewModel : BindableObject
{
    public sealed record Entry(PackageReviewRow Row)
    {
        public string Id => Row.DesignId ?? Row.ObservationId!;
        public string Label => Row.Status == "Ambiguous" ? $"{Id} · {Row.ObservationId}" : Id;
        public bool Bridge => Row.Relation == "Bridge";
        private string Code => Row.Status switch
        {
            not "Matched" => Row.Status,
            _ when Bridge => "Bridge",
            _ when Row.BelowMinimumVolume == true => "LowVolume",
            _ when Row.Relation == "Touching" => "Touching",
            _ when Row.WindowStatus is "Unresolved" or "InsufficientNeckSupport" or "Clipped" or "NoData" or "NumericFailure"
                => "Unresolved",
            _ when Row.HeightStatus is not null && !Row.Height.HasValue
                || Row.ContourStatus is not null && !Row.MajorDiameter.HasValue => "NoReading",
            _ => "Matched"
        };
        public bool Issue => Code is not ("Omitted" or "Matched");
        public string State => Code switch
        {
            "Ambiguous" => L("후보 중복", "Duplicate"),
            "Missing" => L("누락", "Missing"),
            "NoData" => L("값 없음", "No data"),
            "Omitted" => L("설계 제외", "Omitted"),
            "Extra" => L("추가 검출", "Extra"),
            "LowVolume" => L("체적 부족", "Low volume"),
            "Touching" => L("접촉", "Touching"),
            "Unresolved" => L("분리 불가", "Unresolved"),
            "NoReading" => L("미측정", "No reading"),
            "Bridge" => "Bridge",
            _ => L("대응", "Matched")
        };
        public string Coordinates => $"X {Row.X:0.###}   Y {Row.Y:0.###} px";
        public string Identity => Row.DesignId is null ? Id : Row.ObservationId is null ? Id : $"{Id}  ·  {Row.ObservationId}";
    }

    private Dictionary<string, string> inputs = [];
    private Entry[] entries = [];
    private Entry? selected;
    private string query = "";
    private string status = "";
    private bool busy;
    private bool in3D;

    public PackageReviewSnapshot? Snapshot { get; private set; }
    public IReadOnlyList<Entry> All => entries;
    public IReadOnlyList<Entry> Rows { get; private set; } = [];
    public int ExecutionCount { get; private set; }
    public bool Loaded => Snapshot is not null;
    public bool Busy { get => busy; private set { SetProperty(ref busy, value); Notify(nameof(Idle), nameof(CanRun), nameof(CanSave)); } }
    public bool Idle => !Busy;
    public bool CanRun => Idle && inputs.ContainsKey("grid") && inputs.ContainsKey("recipe") && inputs.ContainsKey("points")
        && inputs.ContainsKey("components") == inputs.ContainsKey("delta");
    public sealed record Input(string Key, string Title, string? Path, string Name);
    public IReadOnlyList<Input> Files => new[]
    {
        Field("recipe", L("레시피", "Recipe")), Field("grid", L("배열", "Grid")), Field("points", L("관측 자료", "Observations")),
        Field("height", L("높이", "Height")), Field("contour", L("직경·Pitch", "Diameter / pitch")),
        Field("components", "Bridge"), Field("delta", L("높이 차이", "Height delta"))
    };

    private Input Field(string key, string caption)
    {
        var path = inputs.GetValueOrDefault(key);
        var paired = key is "components" or "delta" && (inputs.ContainsKey("components") || inputs.ContainsKey("delta"));
        var required = key is "recipe" or "grid" or "points" || paired;
        var name = Path.GetFileNameWithoutExtension(path);
        if (name?.EndsWith(".sdelta", StringComparison.OrdinalIgnoreCase) == true) name = Path.GetFileNameWithoutExtension(name);
        return new(key, caption, path, name ?? (required ? L("필수", "Required") : "—"));
    }
    public bool CanSave => Idle && Loaded;
    public string Status { get => status; private set => SetProperty(ref status, value); }
    public string Summary { get; private set; } = "";
    public string InputNames => string.Join(Environment.NewLine, inputs.Values);
    public bool In3D { get => in3D; set { if (SetProperty(ref in3D, value)) Notify(nameof(InMap)); } }
    public bool InMap => !In3D;
    public string Query { get => query; set { if (SetProperty(ref query, value)) Filter(); } }
    public Entry? Selected
    {
        get => selected;
        set
        {
            if (ReferenceEquals(selected, value)) return;
            selected = value;
            // The Viewer reads both endpoints synchronously when selection changes.
            Link = value is { Bridge: true, Row.WindowId: { } window }
                ? entries.FirstOrDefault(e => e != value && e.Row.WindowId == window && e.Bridge)
                : value?.Row.NearestId is { } nearest ? entries.FirstOrDefault(e => e.Row.DesignId == nearest) : null;
            Notify(nameof(Selected), nameof(Height), nameof(Diameter), nameof(Pitch), nameof(Volume), nameof(Link), nameof(LinkText),
                nameof(HasLink), nameof(HasSelection), nameof(Component), nameof(Empty));
        }
    }
    public bool HasSelection => Selected is not null;
    public bool Empty => !HasSelection;
    public Entry? Link { get; private set; }
    public bool HasLink => Link is not null;
    public string LinkText => Link is null ? "" : $"{(Selected!.Bridge ? "Bridge" : L("최근접", "Nearest"))}  →  {Link.Id}";
    public string Height => Selected?.Row is { } r ? Value(r.Height, Snapshot!.HeightUnit, r.HeightStatus) : "—";
    public string Diameter => Selected?.Row is { } r
        ? r.MajorDiameter is { } major && r.MinorDiameter is { } minor && major != minor
            ? $"{major:G6} × {minor:G6} {Snapshot!.PlanarUnit}" : Value(r.MajorDiameter, Snapshot!.PlanarUnit, r.ContourStatus) : "—";
    public string Pitch => Value(Selected?.Row.Pitch, Snapshot?.PlanarUnit, null);
    public string Volume => Value(Selected?.Row.Volume, Snapshot?.VolumeUnit, null);
    public string Component => Selected?.Row is { WindowId: { } id } r ? r.WindowStatus switch
    {
        "InsufficientNeckSupport" => L("연결부 데이터 부족", "Insufficient neck data"),
        "Unresolved" => L("후보 확인 필요", "Unresolved candidates"),
        "Clipped" => L("영역 밖", "Clipped"),
        _ => id
    } : "";

    public async Task ChooseAsync(string[] paths, string? field = null)
    {
        if (field is null) inputs = [];
        Apply(null);
        await WorkAsync(() =>
        {
            var selected = new Dictionary<string, string>(inputs);
            if (field is not null)
            {
                selected.Remove(field);
                if (paths.Length == 0) return selected;
                if (paths.Length != 1 || Kind(paths[0]) != field) throw new InvalidDataException();
            }
            foreach (var path in paths)
            {
                var kind = Kind(path);
                if (!selected.TryAdd(kind, path)) throw new InvalidDataException();
            }
            return selected;
        }, chosen =>
        {
            inputs = chosen;
            Status = inputs.ContainsKey("components") != inputs.ContainsKey("delta")
                ? L("Bridge · 높이 차이 파일 필요", "Bridge and height delta required") : "";
        }, L("배열·레시피·관측 자료 또는 선택 항목 확인", "Check grid, recipe, observations and optional plans"));
    }

    public async Task RunAsync()
    {
        if (!CanRun) return;
        Apply(null);
        ExecutionCount++;
        await WorkAsync(() => PackageReviewSnapshot.Capture(PackageReview.Load(inputs["grid"], inputs["recipe"], inputs["points"],
            inputs.GetValueOrDefault("height"), inputs.GetValueOrDefault("contour"), inputs.GetValueOrDefault("components"),
            inputs.GetValueOrDefault("delta"))), result =>
        {
            Apply(result);
            Status = Path.GetFileName(result.SourcePath);
        }, L("입력 파일·배열 설정 불일치", "Input or grid mismatch"));
    }

    public Task SaveAsync(string path) => WorkAsync(() =>
    {
        Snapshot!.Save(path);
        return path;
    }, saved => Status = Path.GetFileNameWithoutExtension(saved) + L(" 저장됨", " saved"),
        L("저장 실패 · 새 파일명 확인", "Save failed · use a new name"));

    public Task OpenAsync(string path) => WorkAsync(() => PackageReviewSnapshot.Open(path), result =>
    {
        inputs = [];
        Apply(result);
        Status = L("저장 기록 · ", "Saved record · ") + Path.GetFileName(result.SourcePath);
    }, L("기록 확인 실패", "Cannot verify record"));

    private async Task WorkAsync<T>(Func<T> action, Action<T> success, string failure)
    {
        Busy = true;
        Status = L("처리 중", "Working");
        try { success(await Task.Run(action)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException
            or ArgumentException or InvalidOperationException or OverflowException or NotSupportedException or FormatException)
        {
            Status = failure;
        }
        finally { Busy = false; Notify(nameof(InputNames), nameof(Files)); }
    }

    private static string Kind(string path)
    {
        if (path.EndsWith(".sdelta.json", StringComparison.OrdinalIgnoreCase)) return "delta";
        using var stream = File.OpenRead(path);
        using var doc = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var keys = doc.RootElement.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (keys.Contains("source") && keys.Contains("steps")) return "recipe";
        if (keys.Contains("observationsSha256") && keys.Contains("sites")) return "grid";
        if (keys.Contains("points") || keys.Contains("regions")) return "points";
        if (keys.Contains("currentSourceContentSha256") && keys.Contains("values")) return "delta";
        if (keys.Contains("gridPlanSha256"))
        {
            if (keys.Contains("windows")) return "components";
            if (keys.Contains("sites")) return keys.Contains("model") ? "contour" : "height";
        }
        throw new InvalidDataException();
    }

    private void Apply(PackageReviewSnapshot? result)
    {
        In3D = false;
        Snapshot = result;
        entries = result?.Rows.Select(r => new Entry(r)).OrderByDescending(e => e.Issue).ToArray() ?? [];
        var missing = entries.Count(e => e.Row.Status == "Missing");
        var duplicates = entries.Where(e => e.Row.Status == "Ambiguous").Select(e => e.Id).Distinct().Count();
        var bridges = entries.Where(e => e.Bridge).Select(e => e.Row.WindowId).Distinct().Count();
        Summary = result is null ? "" : $"{L("누락", "Missing")} {missing}     {L("중복", "Duplicate")} {duplicates}     Bridge {(result.VolumeUnit is null ? "—" : bridges.ToString())}";
        query = "";
        Selected = null;
        Filter();
        Notify(nameof(Snapshot), nameof(All), nameof(Loaded), nameof(Summary), nameof(Query));
    }

    private void Filter()
    {
        var old = Selected;
        var term = Query.Trim();
        Rows = entries.Where(e => term.Length == 0 || e.Identity.Contains(term, StringComparison.OrdinalIgnoreCase)
            || e.State.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
        Notify(nameof(Rows));
        Selected = old is not null && Rows.Contains(old) ? old : Rows.FirstOrDefault();
    }

    private static string Value(double? number, string? unit, string? reason)
    {
        if (number is { } v)
        {
            var suffix = unit switch
            {
                "raw-height" => L("원본값", "raw"),
                "raw-height*px^2" => L("원본값·px²", "raw·px²"),
                _ => unit
            };
            return $"{v:G7} {suffix}".Trim();
        }
        return reason switch
        {
            null or "Measured" or "Matched" => "—",
            "Merged" => L("영역 합쳐짐", "Merged"),
            "Clipped" or "OutsideGrid" => L("영역 밖", "Outside grid"),
            "NoData" => L("값 없음", "No data"),
            "BelowLevel" => L("기준 높이 미만", "Below level"),
            "SaturatedCore" => L("포화", "Saturated"),
            "InsufficientArc" => L("윤곽 부족", "Insufficient arc"),
            "InsufficientRing" => L("기준점 부족", "Insufficient ring"),
            "NeighborOverlap" => L("이웃 영역 겹침", "Neighbor overlap"),
            "InsufficientCore" => L("측정점 부족", "Insufficient samples"),
            "CoreRmsExceeded" or "RingRmsExceeded" or "FitErrorExceeded" => L("오차 초과", "Fit error"),
            "NonPositiveHeight" => L("높이 0 이하", "Non-positive height"),
            _ => L("측정 불가", "Unavailable")
        };
    }

    private static string L(string ko, string en) => OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English ? en : ko;

    private void Notify(params string[] names)
    {
        foreach (var name in names) OnPropertyChanged(name);
    }
}
