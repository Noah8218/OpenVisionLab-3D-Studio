using System.IO;
using System.Text.Json;
using OpenVisionLab.Logging.Controls.Infrastructure;
using Report = OpenVisionLab.ThreeD.Reporting.RunRecords.ObjectValidationReport;

namespace OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

/// <summary>Only file identities and operator-entered labels reach this view. Results belong to PadReview.</summary>
internal sealed class PadLabelEditorViewModel : BindableObject
{
    private string recipe = "";
    private string[] records = [];
    private Report.LabelInputs? inputs;
    private Choice? group;
    private Sample? sample;
    private Row? row;
    private string origin = "";
    private bool includeFiles;
    private bool dirty;
    private bool busy;
    private string status = "";
    private string finalPath = "";

    public sealed record Choice(string Id, string Title);

    public sealed class Sample : BindableObject
    {
        private readonly PadLabelEditorViewModel owner;
        private string lot;
        private string specimen;
        private string usage;
        private string fileExpected;

        internal Sample(PadLabelEditorViewModel owner, Report.LabelInput input, Row[] rows, Report.Sample? saved)
        {
            this.owner = owner;
            SourceName = input.SourceName;
            RecordSha256 = input.RecordSha256;
            SourceSha256 = input.SourceSha256;
            Rows = rows;
            lot = saved?.Lot ?? "";
            specimen = saved?.Specimen ?? "";
            usage = saved?.Usage ?? "";
            fileExpected = saved?.FileExpected ?? "";
        }

        public string SourceName { get; }
        public string RecordSha256 { get; }
        public string SourceSha256 { get; }
        public IReadOnlyList<Row> Rows { get; }
        public string Lot { get => lot; set { if (!owner.IsBusy && SetProperty(ref lot, value ?? "")) owner.Changed(); } }
        public string Specimen { get => specimen; set { if (!owner.IsBusy && SetProperty(ref specimen, value ?? "")) owner.Changed(); } }
        public string Usage { get => usage; set { if (!owner.IsBusy && SetProperty(ref usage, value ?? "")) owner.Changed(); } }
        public string FileExpected { get => fileExpected; set { if (!owner.IsBusy && SetProperty(ref fileExpected, value ?? "")) owner.Changed(); } }
    }

    public sealed class Row(PadLabelEditorViewModel owner, string stepId, int number, string[] names, int index, Report.Label? saved) : BindableObject
    {
        private string expected = saved?.Expected ?? "";
        private string defect = saved?.Defect ?? "";

        public string StepId => stepId;
        public int Number => number;
        public string Name
        {
            get => names[index];
            set
            {
                if (owner.IsBusy || !SetProperty(ref names[index], value ?? "")) return;
                owner.Changed();
            }
        }

        public string Expected
        {
            get => expected;
            set
            {
                if (owner.IsBusy || !SetProperty(ref expected, value ?? "")) return;
                if (!CanDefect) SetProperty(ref defect, "", nameof(Defect));
                OnPropertyChanged(nameof(CanDefect));
                owner.Changed();
            }
        }

        public bool CanDefect => Expected == "NG";
        public string Defect { get => defect; set { if (!owner.IsBusy && CanDefect && SetProperty(ref defect, value ?? "")) owner.Changed(); } }
    }

    public IReadOnlyList<Choice> Groups { get; private set; } = [];
    public Choice? SelectedGroup
    {
        get => group;
        set
        {
            if (value is null || value == group || !CanSelectGroup || !Groups.Contains(value)) return;
            Populate(inputs!, value, null);
        }
    }

    public IReadOnlyList<Sample> Samples { get; private set; } = [];
    public Sample? SelectedSample
    {
        get => sample;
        set
        {
            if (IsBusy || value is null || !Samples.Contains(value) || !SetProperty(ref sample, value)) return;
            row = Rows.FirstOrDefault();
            OnPropertyChanged(nameof(Rows));
            OnPropertyChanged(nameof(SelectedRow));
        }
    }

    public IReadOnlyList<Row> Rows => SelectedSample?.Rows ?? [];
    public Row? SelectedRow
    {
        get => row;
        set { if (!IsBusy && value is not null && Rows.Contains(value)) SetProperty(ref row, value); }
    }

    public string Origin { get => origin; set { if (CanEditLabels && SetProperty(ref origin, value ?? "")) Changed(); } }
    public bool IncludeFileLabels { get => includeFiles; set { if (CanEditLabels && SetProperty(ref includeFiles, value)) Changed(); } }
    public string FinalPath { get => finalPath; private set => SetProperty(ref finalPath, value); }
    public string Status { get => status; private set => SetProperty(ref status, value); }
    public bool IsDirty { get => dirty; private set => SetProperty(ref dirty, value); }
    public bool IsBusy { get => busy; private set { if (SetProperty(ref busy, value)) Refresh(); } }
    public bool CanSelectGroup => !IsBusy && !IsDirty && Groups.Count > 1;
    public bool CanEditLabels => !IsBusy && group is not null && sample is not null;
    public bool CanSaveDraft => CanEditLabels && row is not null;
    public bool CanSave => CanSaveDraft && Problem() is null;

    public async Task InitializeAsync(string recipePath, IReadOnlyList<string> paths)
    {
        if (IsBusy || IsDirty) return;
        IsBusy = true;
        try
        {
            var chosen = paths.ToArray();
            var loaded = await Task.Run(() => Report.ReadLabelInputs(recipePath, chosen));
            recipe = recipePath;
            records = chosen;
            inputs = loaded;
            Groups = loaded.Groups.Select(g => new Choice(g.Id, g.Name)).ToArray();
            OnPropertyChanged(nameof(Groups));
            Populate(loaded, Groups.Count == 1 ? Groups[0] : null, null);
        }
        catch (Exception ex) when (IsInputError(ex))
        {
            Status = L("레시피·그룹·기록 확인 실패", "Cannot verify recipe, group or records");
        }
        finally { IsBusy = false; }
    }

    public async Task<bool> OpenDraftAsync(string path)
    {
        if (IsBusy || inputs is null || string.IsNullOrWhiteSpace(path)) return false;
        IsBusy = true;
        try
        {
            var loaded = await Task.Run(() => Report.ReadLabelInputs(recipe, records));
            var draft = await Task.Run(() => Report.ReadDraft(path));
            var labels = draft.Labels;
            var choice = Groups.Single(g => g.Id == labels.GroupId);
            if (inputs.RecipeSha256 != loaded.RecipeSha256 || labels.RecipeSha256 != loaded.RecipeSha256
                || labels.SchemaVersion != 1 || labels.LabelOrigin is not ("" or "reference" or "synthetic")
                || !inputs.Records.Select(r => r.RecordSha256).ToHashSet().SetEquals(loaded.Records.Select(r => r.RecordSha256)))
                throw new InvalidDataException();
            Populate(loaded, choice, draft);
            return true;
        }
        catch (Exception ex) when (IsInputError(ex))
        {
            Status = L("임시 파일·레시피·기록 확인 실패", "Cannot verify draft, recipe or records");
            return false;
        }
        finally { IsBusy = false; }
    }

    public async Task<bool> SaveAsync(string path, bool draft)
    {
        if (!CanSaveDraft || string.IsNullOrWhiteSpace(path)) return false;
        if (!draft && Problem() is { } problem)
        {
            Status = problem;
            return false;
        }
        var sites = Rows.Select(r => new Report.Site(r.StepId, r.Name)).ToArray();
        var entries = Samples.Select(s => new Report.Sample(s.RecordSha256, s.SourceSha256, s.Usage, s.Lot, s.Specimen, null,
            s.Rows.Select(r => new Report.Label(r.StepId, r.Expected, r.Defect.Length == 0 ? null : r.Defect)).ToArray(),
            IncludeFileLabels || draft ? s.FileExpected : null)).ToArray();
        var labels = new Report.Manifest(1, inputs!.RecipeSha256, group!.Id, Origin, sites, entries);
        var data = new Report.LabelDraft("", labels, sample!.RecordSha256, row!.StepId, IncludeFileLabels);
        IsBusy = true;
        try
        {
            await Task.Run(() => Report.SaveLabels(recipe, records, data, path, !draft));
            IsDirty = false;
            FinalPath = draft ? "" : path;
            Status = draft ? L("임시 저장됨", "Draft saved") : L("라벨 저장됨", "Labels saved");
            return true;
        }
        catch (Exception ex) when (IsInputError(ex))
        {
            Status = Path.Exists(path) ? L("새 파일명 필요", "Choose a new file name")
                : L("저장 실패 · 입력 파일과 경로 확인", "Save failed · check input files and path");
            return false;
        }
        finally { IsBusy = false; }
    }

    private void Populate(Report.LabelInputs source, Choice? choice, Report.LabelDraft? draft)
    {
        var definition = source.Groups.SingleOrDefault(g => g.Id == choice?.Id);
        var labels = draft?.Labels;
        var sites = labels?.Objects ?? definition?.Sites ?? [];
        var saved = labels?.Records;
        if (labels is not null && (definition is null || saved is null || sites.Any(s => s is null) || saved.Any(s => s is null)
            || !sites.Select(s => s.StepId).SequenceEqual(definition.Sites.Select(s => s.StepId))
            || saved.Length != source.Records.Length)) throw new InvalidDataException();

        var names = sites.Select(s => s.Name).ToArray();
        var items = new List<Sample>();
        if (definition is not null)
        {
            var byHash = saved?.ToDictionary(s => s.RecordSha256);
            // Preserve the operator's draft order even when the record picker returns a different order.
            var ordered = source.Records;
            if (saved is not null)
            {
                var inputsByHash = source.Records.ToDictionary(input => input.RecordSha256);
                ordered = saved.Select(entry => inputsByHash.TryGetValue(entry.RecordSha256, out var input)
                    ? input : throw new InvalidDataException()).ToArray();
            }
            foreach (var input in ordered)
            {
                Report.Sample? item = null;
                if (byHash is not null && (!byHash.TryGetValue(input.RecordSha256, out item)
                    || item.SourceSha256 != input.SourceSha256 || item.RootSourceSha256 is not null
                    || item.Usage is not ("" or "Tuning" or "Test") || !ExpectedOrBlank(item.FileExpected)
                    || item.Labels.Any(l => l is null || !ExpectedOrBlank(l.Expected) || l.Defect is not null && l.Expected != "NG")
                    || !item.Labels.Select(l => l.StepId).SequenceEqual(sites.Select(s => s.StepId)))) throw new InvalidDataException();
                var rows = sites.Select((site, index) => new Row(this, site.StepId, definition.Numbers[index], names, index, item?.Labels[index])).ToArray();
                items.Add(new Sample(this, input, rows, item));
            }
        }
        // Finish validation before replacing a live edit session.
        var current = draft is null ? items.FirstOrDefault() : items.Single(s => s.RecordSha256 == draft.CurrentRecord);
        var currentRow = draft is null ? current?.Rows.FirstOrDefault() : current!.Rows.Single(r => r.StepId == draft.CurrentStep);
        group = choice;
        Samples = items;
        sample = current;
        row = currentRow;
        origin = labels?.LabelOrigin ?? "";
        includeFiles = draft?.IncludeFileLabels ?? false;
        IsDirty = false;
        FinalPath = "";
        foreach (var name in new[] { nameof(SelectedGroup), nameof(Samples), nameof(SelectedSample), nameof(Rows),
            nameof(SelectedRow), nameof(Origin), nameof(IncludeFileLabels) }) OnPropertyChanged(name);
        Changed(false);
    }

    private void Changed(bool edit = true)
    {
        if (edit)
        {
            IsDirty = true;
            FinalPath = "";
        }
        Status = Problem() ?? "";
        Refresh();
    }

    private void Refresh()
    {
        OnPropertyChanged(nameof(CanSelectGroup));
        OnPropertyChanged(nameof(CanEditLabels));
        OnPropertyChanged(nameof(CanSaveDraft));
        OnPropertyChanged(nameof(CanSave));
    }

    private string? Problem()
    {
        if (group is null) return L("그룹 선택", "Select group");
        if (Origin is not ("reference" or "synthetic")) return L("라벨 출처 선택", "Select label source");
        if (Rows.Any(r => !Report.ValidName(r.Name)) || Rows.Select(r => r.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Rows.Count)
            return L("패드 이름 누락 또는 중복", "Missing or duplicate pad name");
        var specimens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Samples)
        {
            string? issue = null;
            if (item.Usage is not ("Tuning" or "Test")) issue = L("Tuning/Test 선택", "Select Tuning or Test");
            else if (!Report.ValidName(item.Lot)) issue = L("로트 확인", "Check lot");
            else if (!Report.ValidName(item.Specimen) || !specimens.Add(item.Specimen)) issue = L("시편 이름 누락 또는 중복", "Missing or duplicate specimen");
            else if (lots.TryGetValue(item.Lot, out var use) && use != item.Usage) issue = L("Tuning·Test 로트 중복", "Lot shared by Tuning and Test");
            else if (item.Usage == "Test" && string.Equals(item.SourceSha256, inputs!.TeachingSha256, StringComparison.OrdinalIgnoreCase))
                issue = L("티칭 원본과 Test 중복", "Teaching input reused in Test");
            else if (IncludeFileLabels && !Expected(item.FileExpected)) issue = L("파일 라벨 선택", "Select file label");
            else if (item.Rows.Any(r => !Expected(r.Expected))) issue = L("패드 라벨 선택", "Select pad labels");
            else if (item.Rows.Any(r => r.Defect.Length > 0 && !Report.ValidName(r.Defect))) issue = L("결함명 확인", "Check defect name");
            if (issue is not null) return $"{item.SourceName} · {issue}";
            lots[item.Lot] = item.Usage;
        }
        return null;
    }

    private static bool Expected(string? value) => value is "OK" or "NG" or "Unset";
    private static bool ExpectedOrBlank(string? value) => value == "" || Expected(value);
    private static bool IsInputError(Exception ex) => ex is IOException or UnauthorizedAccessException or JsonException
        or InvalidDataException or InvalidOperationException or ArgumentException or NotSupportedException or FormatException or OverflowException;
    private static string L(string ko, string en) => OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English ? en : ko;
}
