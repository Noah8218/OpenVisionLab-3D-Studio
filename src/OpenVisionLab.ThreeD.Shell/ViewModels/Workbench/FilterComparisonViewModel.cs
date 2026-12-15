using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using OpenVisionLab;
using OpenVisionLab.Logging.Controls.Infrastructure;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

namespace OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

/// <summary>One offline comparison session. Only explicit saves read the inspection records.</summary>
internal sealed class FilterComparisonViewModel : BindableObject
{
    public sealed record StepChoice(string Id, string DisplayName);

    private string rawRecipe = "";
    private string rawHash = "";
    private string filterRecipe = "";
    private string outlierRecipe = "";
    private string recordsFolder = "";
    private string labels = "";
    private string selectedStepId = "";
    private string status = Localize("원본 레시피 선택", "Select the original recipe.");
    private string? outputPath;
    private string? outputHash;
    private bool savedForm;
    public string OpenCaption => OutputPath is null ? Localize("열기", "Open")
        : savedForm ? Localize("입력표 열기", "Open form") : Localize("보고서 열기", "Open report");
    private bool isBusy;

    public IReadOnlyList<string> Sources { get; private set; } = [];
    public bool HasSources => Sources.Count > 0;
    public string SourceNames => Sources.Count switch
    {
        0 => "",
        1 => Path.GetFileName(Sources[0]),
        _ => string.Format(System.Globalization.CultureInfo.CurrentCulture, Localize("{0}개 선택", "{0} files selected"), Sources.Count)
    };
    public string SourcePaths => string.Join(Environment.NewLine, Sources);
    public string RawRecipe => rawRecipe;
    public string FilterRecipe { get => filterRecipe; set => SetInput(ref filterRecipe, value); }
    public string OutlierRecipe { get => outlierRecipe; set => SetInput(ref outlierRecipe, value); }
    public string RecordsFolder { get => recordsFolder; set => SetInput(ref recordsFolder, value); }
    public string Labels { get => labels; set => SetInput(ref labels, value); }
    public string SelectedStepId { get => selectedStepId; set => SetInput(ref selectedStepId, value); }
    public IReadOnlyList<StepChoice> Steps { get; private set; } = [];
    public string Status { get => status; private set => SetProperty(ref status, value); }
    public string? OutputPath { get => outputPath; private set => SetProperty(ref outputPath, value); }
    public bool IsBusy { get => isBusy; private set { if (SetProperty(ref isBusy, value)) RefreshActions(); } }
    public bool CanOpenOutput => !IsBusy && OutputPath is not null;
    public bool CanCreate => !IsBusy && RequiredInput(false) is null;
    public bool CanCompare => !IsBusy && RequiredInput(true) is null;

    public async Task LoadRecipeAsync(string path)
    {
        if (IsBusy) return;
        if (string.IsNullOrWhiteSpace(path))
        {
            ClearOutput(Localize("레시피 선택 취소", "Recipe selection cancelled."));
            return;
        }
        IsBusy = true;
        try
        {
            ClearOutput(Localize("원본 레시피 읽는 중", "Reading the original recipe…"));
            SetProperty(ref rawRecipe, path, nameof(RawRecipe));
            SetSteps("", []);
            var loaded = await Task.Run(() =>
            {
                var recipe = ToolRecipeDocumentStore.Load(path, out var hash);
                var choices = recipe.Steps.Select((step, i) => (step, number: i + 1))
                    .Where(x => recipe.Source is { Format: "C3D", GridWidth: > 0, GridHeight: > 0 }
                        && x.step.ToolId is "thickness" or "warpage" && x.step.OutputEnabled
                        && x.step.AcceptanceLimitsConfigured != false && x.step.InputEntityIds.Count >= 2
                        && x.step.InputEntityIds[0] == recipe.Source.Id
                        && ToolRecipeValidator.ValidateForStepExecution(recipe, x.step.Id).IsValid)
                    .Select(x => new StepChoice(x.step.Id, $"{x.number}. {x.step.ToolName}"))
                    .ToArray();
                return (hash, choices);
            });
            SetSteps(loaded.hash, loaded.choices);
            Status = NextAction();
        }
        catch (Exception ex) when (IsInputFailure(ex))
        {
            Status = Localize("원본 레시피 읽기 실패", "Could not read the original recipe.");
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> SaveAsync(string output, bool compare)
    {
        if (IsBusy) return false;
        ClearOutput("");
        if (string.IsNullOrWhiteSpace(output))
        {
            Status = Localize("저장 취소", "Save cancelled.");
            return false;
        }
        if (RequiredInput(compare) is { } reason)
        {
            Status = reason;
            return false;
        }
        if (!output.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
        {
            Status = Localize("새 HTML 파일 선택", "Choose a new HTML file.");
            return false;
        }

        var raw = RawRecipe;
        var expectedHash = rawHash;
        var filtered = FilterRecipe;
        var outlier = string.IsNullOrWhiteSpace(OutlierRecipe) ? null : OutlierRecipe;
        var records = RecordsFolder;
        var stepId = SelectedStepId;
        var manifest = compare ? Labels : null;
        var sources = Sources;
        IsBusy = true;
        try
        {
            Status = Localize("저장 중", "Saving…");
            var destination = Path.GetFullPath(output);
            var savedHash = await Task.Run<string?>(() =>
            {
                if (Path.Exists(destination)) throw new IOException();
                if (!File.Exists(raw)) return null;
                // Hold the inputs read-only across the identity check and the report owner's own reads.
                using var original = File.OpenRead(raw);
                if (Hash(original) != expectedHash) return null;
                using var filterFile = File.OpenRead(filtered);
                using var outlierFile = outlier is null ? null : File.OpenRead(outlier);
                var hashes = new HashSet<string>(StringComparer.Ordinal) { expectedHash };
                if (!hashes.Add(Hash(filterFile)) || outlierFile is not null && !hashes.Add(Hash(outlierFile)))
                    throw new InvalidDataException("Duplicate recipe.");

                if (manifest is null)
                    return FilterPairReport.CreateTemplateWithHash(records, raw, filtered, outlier, stepId, destination);

                using var labelsFile = File.OpenRead(manifest);
                using var document = JsonDocument.Parse(labelsFile);
                if (document.RootElement.ValueKind != JsonValueKind.Object
                    || !document.RootElement.TryGetProperty("stepId", out var id) || id.ValueKind != JsonValueKind.String
                    || id.GetString() != stepId)
                    throw new InvalidDataException("Label step mismatch.");
                return FilterPairReport.CompareWithSourcesAndHash(records, raw, filtered, outlier, manifest, sources, destination);
            });
            if (savedHash is null)
            {
                SetSteps("", []);
                Status = Localize("원본 레시피 변경 또는 누락 · 다시 열기", "The original recipe changed or is missing. Reopen it.");
                return false;
            }
            outputHash = savedHash;
            savedForm = !compare;
            OutputPath = destination;
            Status = Localize("저장됨", "Saved");
            return true;
        }
        catch (Exception ex) when (IsInputFailure(ex))
        {
            if (ex.Data[typeof(FilterPairReport.SourceIssue)] is FilterPairReport.SourceIssue issue)
            {
                Status = issue switch
                {
                    FilterPairReport.SourceIssue.Duplicate => Localize("원본 C3D 중복", "Duplicate C3D source"),
                    FilterPairReport.SourceIssue.Unmatched => Localize("검사 기록과 원본 C3D 불일치", "C3D source does not match the records"),
                    FilterPairReport.SourceIssue.NoCell => Localize("Median 비교 · 라벨 좌표 없음", "Median comparison · no label coordinates"),
                    _ => Localize("원본 C3D 확인 실패", "Cannot verify C3D source")
                };
                return false;
            }
            Status = ex is IOException && Path.Exists(output)
                ? Localize("파일 이름 중복 · 다른 이름 선택", "File already exists. Choose a different name.")
                : ex is IOException or UnauthorizedAccessException
                ? Localize("입력 또는 저장 경로 오류", "Check the input and save locations.")
                : compare ? Localize("레시피·기록·라벨 확인 필요", "Check the recipes, records and labels.")
                : Localize("레시피·기록 확인 필요", "Check the recipes and records.");
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task OpenOutputAsync(Action<string> open)
    {
        if (!CanOpenOutput || OutputPath is not { } path || outputHash is null) return;
        IsBusy = true;
        try
        {
            // Keep the read handle until the browser launch request returns.
            using var file = await Task.Run(() => File.OpenRead(path));
            if (Convert.ToHexString(await SHA256.HashDataAsync(file)) != outputHash)
            {
                ClearOutput(Localize("저장 파일 변경 · 다시 저장", "Saved file changed. Save again."));
                return;
            }
            open(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ClearOutput(Localize("저장 파일 열기 실패", "Could not open the saved file."));
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void SetSteps(string hash, IReadOnlyList<StepChoice> choices)
    {
        ResetSources([]);
        rawHash = hash;
        Steps = choices;
        selectedStepId = choices.Count == 1 ? choices[0].Id : "";
        OnPropertyChanged(nameof(Steps));
        OnPropertyChanged(nameof(SelectedStepId));
    }

    private void SetInput(ref string field, string? value, [CallerMemberName] string propertyName = "")
    {
        if (IsBusy || !SetProperty(ref field, value ?? "", propertyName)) return;
        ResetSources([]);
        ClearOutput(NextAction());
    }

    public void SetSources(IReadOnlyList<string> paths)
    {
        if (IsBusy) return;
        ResetSources(paths);
        ClearOutput(NextAction());
    }

    private void ResetSources(IReadOnlyList<string> paths)
    {
        if (!HasSources && paths.Count == 0) return;
        Sources = paths.Count == 0 ? [] : Array.AsReadOnly(paths.ToArray());
        OnPropertyChanged(nameof(Sources));
        OnPropertyChanged(nameof(HasSources));
        OnPropertyChanged(nameof(SourceNames));
        OnPropertyChanged(nameof(SourcePaths));
    }

    private void ClearOutput(string message)
    {
        outputHash = null;
        OutputPath = null;
        Status = message;
        RefreshActions();
    }

    private void RefreshActions()
    {
        OnPropertyChanged(nameof(CanCreate));
        OnPropertyChanged(nameof(CanCompare));
        OnPropertyChanged(nameof(CanOpenOutput));
        OnPropertyChanged(nameof(OpenCaption));
    }

    private string NextAction()
    {
        var compare = !string.IsNullOrWhiteSpace(Labels);
        return RequiredInput(compare) ?? (compare
            ? Localize("비교 가능", "Ready to compare")
            : Localize("입력표 저장 가능", "Ready to save the label form"));
    }

    private string? RequiredInput(bool compare)
    {
        if (rawHash.Length == 0) return Localize("원본 레시피 선택", "Select the original recipe.");
        if (Steps.Count == 0) return Localize("비교 가능한 두께·휨 단계 없음", "No eligible Thickness or Warpage steps.");
        if (!Steps.Any(s => s.Id == SelectedStepId)) return Localize("측정 단계 선택", "Select a measurement step.");
        if (string.IsNullOrWhiteSpace(FilterRecipe)) return Localize("필터 레시피 선택", "Select a filtered recipe.");
        if (string.IsNullOrWhiteSpace(RecordsFolder)) return Localize("검사 기록 폴더 선택", "Select the inspection records folder.");
        if (compare && !Labels.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            return Localize("저장한 라벨 파일 선택", "Select the saved labels file.");
        try
        {
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(RawRecipe) };
            if (!paths.Add(Path.GetFullPath(FilterRecipe))
                || !string.IsNullOrWhiteSpace(OutlierRecipe) && !paths.Add(Path.GetFullPath(OutlierRecipe))
                || compare && !paths.Add(Path.GetFullPath(Labels)))
                return Localize("서로 다른 파일 선택", "Choose different files.");
        }
        catch (Exception ex) when (IsInputFailure(ex))
        {
            return Localize("입력 경로 오류", "Check the input locations.");
        }
        return null;
    }

    private static string Hash(Stream file) => Convert.ToHexString(SHA256.HashData(file));
    private static bool IsInputFailure(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException
        or JsonException or ArgumentException or InvalidOperationException or NotSupportedException or OverflowException or FormatException;

    private static string Localize(string korean, string english) =>
        OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English ? english : korean;
}
