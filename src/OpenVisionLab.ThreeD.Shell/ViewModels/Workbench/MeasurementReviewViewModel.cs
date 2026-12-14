using System.IO;
using System.Text.Json;
using OpenVisionLab;
using OpenVisionLab.Logging.Controls.Infrastructure;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

namespace OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

internal sealed class MeasurementReviewViewModel : BindableObject
{
    public sealed record Field(string Key, string Label, string[] Paths, bool Required)
    {
        public string Display => Paths.Length switch
        {
            0 => Required ? L("필수", "Required") : "—",
            1 => DirectoryKey ? Path.GetFileName(Path.TrimEndingDirectorySeparator(Paths[0])) : Path.GetFileNameWithoutExtension(Paths[0]),
            _ => L($"{Paths.Length}건", $"{Paths.Length} files")
        };
        public bool DirectoryKey => Key is "before" or "after";
        public bool HasValue => Paths.Length > 0;
        public string Hint => string.Join(Environment.NewLine, Paths.Take(8)) + (Paths.Length > 8 ? "…" : "");
    }

    public sealed record Page(string Title, string[] Headers, IReadOnlyList<string[]> Rows);
    public sealed record Report(string Title, string Summary, string Notice, IReadOnlyList<Page> Pages);
    private sealed record Setup(int Version, int Mode, Dictionary<string, string[]> Paths);
    private readonly Dictionary<string, string[]>[] inputs = [new(), new(), new(), new()];
    private int modeIndex;
    private int pageIndex;
    private bool isBusy;
    private string digest = "";
    private string status = "";
    private Report? report;

    public string[] Modes { get; } = ["Calibration", L("기준 시편", "Reference"), "GR&R", L("공정능력", "Capability")];
    public int ModeIndex
    {
        get => modeIndex;
        set
        {
            if (IsBusy || value < 0 || value >= Modes.Length || modeIndex == value) return;
            modeIndex = value;
            digest = "";
            Reset();
            Notify(nameof(ModeIndex), nameof(Digest), nameof(NeedsDigest));
        }
    }
    private Dictionary<string, string[]> Inputs => inputs[modeIndex];
    public bool NeedsDigest => ModeIndex is 1 or 3;
    public string Digest
    {
        get => digest;
        set
        {
            if (IsBusy || !SetProperty(ref digest, value)) return;
            Reset();
        }
    }
    public sealed record Selection(string Key, string Label, string Path)
    {
        public string Name => Key is "before" or "after" ? System.IO.Path.GetFileName(Path) : System.IO.Path.GetFileNameWithoutExtension(Path);
        public string Directory
        {
            get
            {
                var directory = System.IO.Path.GetDirectoryName(Path) ?? "";
                if (directory.Length <= 44) return directory;
                var root = System.IO.Path.GetPathRoot(directory);
                var tail = directory.Split(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar).TakeLast(2);
                return root + "…" + System.IO.Path.DirectorySeparatorChar + string.Join(System.IO.Path.DirectorySeparatorChar, tail);
            }
        }
    }
    public Selection[] Selections => Fields.SelectMany(f => f.Paths.Select(p => new Selection(f.Key, f.Label, p))).ToArray();
    public bool ShowFiles => !HasResult && Inputs.Count > 0;
    public Field[] Fields => FieldsFor(ModeIndex);
    private Field[] FieldsFor(int mode) => mode switch
    {
        0 => [F("recipe", "레시피", "Recipe"), F("manifest", "검사 목록", "Manifest"),
              F("records", "검사 기록", "Run records"), F("certificate", "성적서", "Certificate", false),
              F("reference", "기준 시편", "Reference", false), F("budget", "불확도", "Uncertainty", false)],
        1 => [F("recipe", "레시피", "Recipe"), F("certificate", "성적서", "Certificate"),
              F("plan", "측정 계획", "Plan"), F("lock", "확정 기록", "Plan lock"), F("records", "검사 기록", "Run records")],
        2 => [F("order", "측정 순서", "Run order"), F("study", "측정 자료", "Study")],
        _ => [F("recipe", "레시피", "Recipe"), F("baseline", "기준 설정", "Baseline"),
              F("before", "기준 폴더", "Baseline runs"), F("after", "비교 폴더", "Later runs"), F("study", "분석 조건", "Study")]
    };
    public bool IsBusy { get => isBusy; private set { SetProperty(ref isBusy, value); Notify(nameof(Idle), nameof(CanReview), nameof(CanSave)); } }
    public bool Idle => !IsBusy;
    public bool CanReview => Idle && Fields.All(f => !f.Required || f.HasValue)
        && (!NeedsDigest || Digest.Trim() is { Length: 64 } key && key.All(char.IsAsciiHexDigit))
        && (!Inputs.ContainsKey("budget") || Inputs.ContainsKey("reference"))
        && (!Inputs.ContainsKey("reference") || Inputs.ContainsKey("certificate"));
    public bool CanSave => Idle && report is not null;
    public string Status { get => status; private set => SetProperty(ref status, value); }
    public string Headline => report?.Title ?? "";
    public string Summary => report?.Summary ?? "";
    public string Notice => report?.Notice ?? "";
    public bool HasNotice => Notice.Length != 0;
    public IReadOnlyList<Page> Pages => report?.Pages ?? [];
    public bool HasResult => report is not null;
    public int PageIndex
    {
        get => pageIndex;
        set
        {
            if (value >= 0 && value < Pages.Count && SetProperty(ref pageIndex, value)) OnPropertyChanged(nameof(Current));
        }
    }
    public Page? Current
    {
        get => pageIndex >= 0 && pageIndex < Pages.Count ? Pages[pageIndex] : null;
        set { if (value is not null) PageIndex = Pages.ToList().IndexOf(value); }
    }

    public void SetInput(string key, string[] paths)
    {
        if (IsBusy || !Fields.Any(f => f.Key == key)) return;
        if (paths.Length == 0) Inputs.Remove(key);
        else
        {
            if (paths.Any(string.IsNullOrWhiteSpace) || key != "records" && paths.Length != 1) throw new ArgumentException(nameof(paths));
            Inputs[key] = paths.ToArray();
        }
        if (key == "lock" || key == "study" && ModeIndex == 3)
        {
            digest = "";
            OnPropertyChanged(nameof(Digest));
        }
        Reset();
    }

    public void Clear()
    {
        if (IsBusy) return;
        Inputs.Clear();
        digest = "";
        OnPropertyChanged(nameof(Digest));
        Reset();
    }

    public async Task ReviewAsync()
    {
        if (!CanReview) return;
        var mode = ModeIndex;
        var keys = new Dictionary<string, string[]>(Inputs);
        var receipt = Digest.Trim();
        Reset();
        await WorkAsync(async () =>
        {
            report = await Task.Run(() => MeasurementReviewPages.Read(mode, keys, receipt));
            Status = "";
            Publish();
        });
    }

    // A setup stores only local file choices. An independent receipt is never derived from the file being checked.
    public Task SaveAsync(string path) => WorkAsync(async () =>
    {
        if (report is null || !path.EndsWith(".ovmeasure", StringComparison.OrdinalIgnoreCase)
            || Inputs.Values.SelectMany(paths => paths).Any(p => !LocalPath(p))) throw new InvalidDataException();
        var data = JsonSerializer.SerializeToUtf8Bytes(new Setup(1, ModeIndex, Inputs));
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true);
        await stream.WriteAsync(data);
        Status = L("설정 저장됨", "Setup saved");
    });

    public Task OpenAsync(string path) => WorkAsync(async () =>
    {
        await using var stream = File.OpenRead(path);
        var setup = await JsonSerializer.DeserializeAsync<Setup>(stream, new JsonSerializerOptions
        {
            AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
            UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
        });
        if (setup is not { Version: 1, Mode: >= 0 and < 4, Paths: not null }) throw new InvalidDataException();
        var allowed = FieldsFor(setup.Mode);
        foreach (var (key, paths) in setup.Paths)
        {
            if (!allowed.Any(f => f.Key == key) || paths is not { Length: > 0 } || key != "records" && paths.Length != 1
                || paths.Any(p => !LocalPath(p)))
                throw new InvalidDataException();
        }
        modeIndex = setup.Mode;
        inputs[modeIndex] = setup.Paths;
        digest = "";
        Reset();
        Notify(nameof(ModeIndex), nameof(Digest), nameof(NeedsDigest));
        Status = Path.GetFileNameWithoutExtension(path);
    });

    private static bool LocalPath(string p) => !string.IsNullOrWhiteSpace(p) && Path.IsPathFullyQualified(p)
        && char.IsAsciiLetter(p[0]) && p[1] == ':';

    private async Task WorkAsync(Func<Task> work)
    {
        if (IsBusy) return;
        IsBusy = true;
        Status = L("확인 중", "Checking");
        try { await work(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException
            or ArgumentException or FormatException or InvalidOperationException or NotSupportedException or OverflowException)
        {
            Status = ex switch
            {
                FileNotFoundException or DirectoryNotFoundException => L("파일 또는 폴더 없음", "File or folder missing"),
                IOException or UnauthorizedAccessException => L("파일 읽기·저장 실패", "Cannot read or save file"),
                JsonException or FormatException => L("파일 형식 오류", "Invalid file format"),
                InvalidDataException { Message: "The approved study changed." } => L("분석 조건과 승인값 불일치", "Study digest mismatch"),
                InvalidDataException { Message: "The frozen plan has changed." } => L("측정 계획·확정 기록 불일치", "Plan or receipt mismatch"),
                _ => L("측정 자료와 기준 불일치", "Evidence mismatch")
            };
        }
        finally { IsBusy = false; }
    }

    private Field F(string key, string ko, string en, bool required = true) => new(key, L(ko, en), Inputs.GetValueOrDefault(key) ?? [], required);
    private void Reset()
    {
        report = null;
        Status = "";
        Notify(nameof(Fields), nameof(CanReview));
        Publish();
    }

    private void Publish()
    {
        pageIndex = 0;
        Notify(nameof(ShowFiles), nameof(Selections), nameof(HasResult), nameof(Headline), nameof(Summary), nameof(Notice), nameof(HasNotice), nameof(Pages), nameof(PageIndex), nameof(Current), nameof(CanSave));
    }

    private void Notify(params string[] names)
    {
        foreach (var name in names) OnPropertyChanged(name);
    }

    internal static string L(string ko, string en) => OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English ? en : ko;
}
