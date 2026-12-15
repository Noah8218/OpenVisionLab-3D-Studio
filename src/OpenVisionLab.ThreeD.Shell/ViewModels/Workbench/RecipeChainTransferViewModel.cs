using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using OpenVisionLab.Logging.Controls.Infrastructure;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;

namespace OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

/// <summary>Reviews saved files in isolation. Only SaveAsync writes, and only to a new file.</summary>
internal sealed class RecipeChainTransferViewModel(bool import) : BindableObject
{
    private static readonly StringComparer Identity = StringComparer.OrdinalIgnoreCase;
    private ToolRecipeDocument? recipe;
    private ToolRecipeChainStore.Chain? chain;
    private string recipeHash = "";
    private string chainHash = "";
    private string outputPath = "";
    private string status = "";
    private bool busy;

    public sealed class Step(RecipeChainTransferViewModel owner, ToolRecipeStep step, int number, string detail) : BindableObject
    {
        private bool selected;
        public string Id => step.Id;
        public string Title => $"{number:00}  {step.ToolName}";
        public string Detail => detail;
        public bool Selected
        {
            get => owner.Import || selected;
            set
            {
                if (!owner.Import && !owner.IsBusy && SetProperty(ref selected, value)) owner.Changed();
            }
        }
    }

    public sealed record Option(string Id, string Title, string Geometry);

    public sealed class Port(RecipeChainTransferViewModel owner, string id, string title, Option[] options) : BindableObject
    {
        private Option? selected;
        public string Id => id;
        public string Title => title;
        public IReadOnlyList<Option> Options => options;
        public Option? Selected
        {
            get => selected;
            set
            {
                if (owner.IsBusy || value is not null && !Options.Contains(value)) return;
                if (SetProperty(ref selected, value)) owner.Changed();
            }
        }
    }

    public bool Import => import;
    public string RecipePath { get; private set; } = "";
    public string ChainPath { get; private set; } = "";
    public string Unit => recipe?.Source.Unit ?? "";
    public string FrameId => recipe?.Source.FrameId ?? "";
    public string ChainUnit => chain?.Unit ?? "";
    public string ChainFrameId => chain?.FrameId ?? "";
    public string Coordinates
    {
        get
        {
            if (recipe is null && chain is null) return "";
            static string DisplayFrame(string frame) => frame == "frame.c3d-grid-index" ? "C3D Grid" : frame;
            if (recipe is null) return $"{ChainUnit}  ·  {DisplayFrame(ChainFrameId)}";
            if (chain is not null && (Unit != ChainUnit || FrameId != ChainFrameId))
                return $"{ChainUnit}  ·  {ChainFrameId}   →   {Unit}  ·  {FrameId}";
            return $"{Unit}  ·  {DisplayFrame(FrameId)}";
        }
    }
    public IReadOnlyList<Step> Steps { get; private set; } = [];
    public IReadOnlyList<Port> Ports { get; private set; } = [];
    public string Status { get => status; private set => SetProperty(ref status, value); }
    public string OutputPath { get => outputPath; private set => SetProperty(ref outputPath, value); }
    public bool CanSave => !IsBusy && Problem() is null;
    public bool IsBusy
    {
        get => busy;
        private set
        {
            if (SetProperty(ref busy, value)) OnPropertyChanged(nameof(CanSave));
        }
    }

    public Task LoadRecipeAsync(string path) => LoadAsync(path, false);
    public Task LoadChainAsync(string path) => Import ? LoadAsync(path, true) : Task.CompletedTask;

    private async Task LoadAsync(string path, bool loadChain)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(path)) return;
        IsBusy = true;
        Status = Localize("읽는 중", "Loading");
        try
        {
            var fullPath = Path.GetFullPath(path);
            var nextRecipe = recipe;
            var nextChain = chain;
            string hash;
            if (loadChain)
            {
                (nextChain, hash) = await Task.Run(() =>
                {
                    using var file = File.OpenRead(fullPath);
                    var parsed = ToolRecipeChainStore.ReadChain(file);
                    file.Position = 0;
                    return (parsed, Convert.ToHexString(SHA256.HashData(file)));
                });
            }
            else
            {
                (nextRecipe, hash) = await Task.Run(() =>
                {
                    var doc = ToolRecipeDocumentStore.Load(fullPath, out var hash);
                    if (!Identity.Equals(doc.Source.Format, "C3D")) throw new InvalidDataException();
                    return (doc, hash);
                });
            }

            // Do not replace a reviewed mapping until the new file and all its rows are readable.
            var rows = BuildRows(nextRecipe, nextChain);
            if (loadChain) (chain, chainHash, ChainPath) = (nextChain, hash, fullPath);
            else (recipe, recipeHash, RecipePath) = (nextRecipe, hash, fullPath);
            (Steps, Ports) = rows;
            OutputPath = "";
            foreach (var name in new[] { nameof(RecipePath), nameof(ChainPath), nameof(Unit), nameof(FrameId),
                nameof(ChainUnit), nameof(ChainFrameId), nameof(Coordinates), nameof(Steps), nameof(Ports) })
                OnPropertyChanged(name);
            Status = Problem() ?? "";
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            Status = loadChain ? Localize("검사 단계 파일 읽기 실패", "Cannot read step file")
                : Localize("C3D 레시피 읽기 실패", "Cannot read C3D recipe");
        }
        finally { IsBusy = false; }
    }

    private (Step[], Port[]) BuildRows(ToolRecipeDocument? recipe, ToolRecipeChainStore.Chain? chain)
    {
        IReadOnlyList<ToolRecipeStep> steps = Import ? chain?.Steps ?? [] : recipe?.Steps ?? [];
        var names = steps.Select((step, index) => (step.OutputEntityId, Title: $"{index + 1:00}  {step.ToolName}"))
            .ToDictionary(pair => pair.OutputEntityId, pair => pair.Title, Identity);
        if (!Import)
            foreach (var roi in recipe?.Selections ?? []) names[roi.Id] = roi.Name;
        var stepRows = steps.Select((step, index) => new Step(this, step, index + 1,
            string.Join(" · ", step.InputEntityIds.Select(id => names.GetValueOrDefault(id))
                .Prepend(Conditions(step)).Where(text => !string.IsNullOrEmpty(text))))).ToArray();
        var target = recipe;
        ToolRecipeSelection[] choices = target is null ? [] : (target.Selections ?? [])
            .Where(roi => ToolRecipeChainStore.IsSourceRoi(target.Source, roi)).ToArray();
        var portRows = (chain?.RoiPorts ?? []).Select(port =>
        {
            var roles = steps.SelectMany((step, index) => step.InputEntityIds.Select((id, input) =>
                Identity.Equals(id, port.Id) ? $"{index + 1:00}  {Role(step.ToolId, input)}" : null)).OfType<string>();
            var options = choices.Where(roi => roi.Kind == port.Kind)
                .Select(roi => new Option(roi.Id, roi.Name, roi.GridRectangle is { } r
                    ? $"X {r.Column}  Y {r.Row}  ·  {r.ColumnCount} × {r.RowCount}" : roi.Kind)).ToArray();
            return new Port(this, port.Id, string.Join(" / ", roles), options);
        }).ToArray();
        return (stepRows, portRows);
    }

    private static string Conditions(ToolRecipeStep step)
    {
        string? Parameter(string name) => step.Parameters?.FirstOrDefault(p => p.Name == name)?.Value;
        if (step.AcceptanceLimitsConfigured == false) return Localize("허용 범위 미설정", "No limits set");
        return step.ToolId switch
        {
            "thickness" when Parameter("MinimumThickness") is { } lower && Parameter("MaximumThickness") is { } upper
                => $"{lower} ~ {upper}",
            "warpage" when Parameter("MaximumPeakToValley") is { } pv && Parameter("MaximumRms") is { } rms
                => $"PV ≤ {pv} · RMS ≤ {rms}",
            "filter" when Parameter("KernelSize") is { } kernel => $"Median {kernel} × {kernel}",
            _ => ""
        };
    }

    private static string Role(string toolId, int index) =>
        ToolRecipeSelectionContract.TryGetRequirement(toolId, index, out var requirement) ? requirement.Role switch
        {
            ToolRecipeSelectionRoles.ReferenceRegion when toolId == "level-surface" => $"{Localize("기준 ROI", "Reference ROI")} {index}",
            ToolRecipeSelectionRoles.ReferenceRegion => Localize("기준 ROI", "Reference ROI"),
            ToolRecipeSelectionRoles.MeasurementRegion => Localize("측정 ROI", "Measurement ROI"),
            ToolRecipeSelectionRoles.InspectionRegion => Localize("검사 ROI", "Inspection ROI"),
            _ => $"ROI {index}"
        } : $"ROI {index}";

    private void Changed()
    {
        OutputPath = "";
        Status = Problem() ?? "";
        OnPropertyChanged(nameof(CanSave));
    }

    private string? Problem()
    {
        if (recipe is null) return Localize("레시피 선택", "Select recipe");
        if (Import)
        {
            if (chain is null) return Localize("검사 단계 파일 선택", "Select step file");
            if (Unit != ChainUnit) return Localize("단위 불일치", "Unit mismatch");
            if (FrameId != ChainFrameId) return Localize("좌표계 불일치", "Frame mismatch");
            if (Ports.Any(port => port.Options.Count == 0)) return Localize("연결 가능한 원본 ROI 없음", "No compatible source ROI");
            if (Ports.Any(port => port.Selected is null)) return Localize("대상 ROI 선택", "Select target ROIs");
            if (Ports.Select(port => port.Selected!.Id).Distinct(Identity).Count() != Ports.Count)
                return Localize("대상 ROI 중복", "Duplicate target ROI");
            return null;
        }

        if (!Steps.Any(row => row.Selected)) return Localize("검사 단계 선택", "Select steps");
        if (recipe.GroupCalculation is { } group && Steps.Any(row => row.Selected && group.StepIds.Contains(row.Id, Identity)))
            return Localize("그룹 계산에 포함된 단계", "Step used by a group calculation");
        var inputs = new HashSet<string>(Identity) { recipe.Source.Id };
        foreach (var roi in recipe.Selections ?? [])
            if (ToolRecipeChainStore.IsSourceRoi(recipe.Source, roi)) inputs.Add(roi.Id);
        for (var i = 0; i < Steps.Count; i++)
        {
            if (!Steps[i].Selected) continue;
            var step = recipe.Steps[i];
            if (!ToolRecipeChainStore.SupportsTool(step.ToolId))
                return $"{Steps[i].Title} · {Localize("내보내기 미지원", "Export unavailable")}";
            foreach (var id in step.InputEntityIds)
            {
                if (inputs.Contains(id)) continue;
                var producer = recipe.Steps.FirstOrDefault(candidate => Identity.Equals(candidate.OutputEntityId, id));
                if (producer is null) return Localize("원본 ROI 연결 필요", "Source ROI required");
                if (!producer.OutputEnabled) return Localize("선행 단계 출력 꺼짐", "Upstream output disabled");
                var prefix = Localize("선행 단계 누락", "Missing upstream step");
                return $"{prefix} · {Steps.First(row => Identity.Equals(row.Id, producer.Id)).Title}";
            }
            if (step.OutputEnabled) inputs.Add(step.OutputEntityId);
        }
        return null;
    }

    public async Task<bool> SaveAsync(string path)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(path)) return false;
        OutputPath = "";
        if (Problem() is { } problem)
        {
            Status = problem;
            return false;
        }
        IsBusy = true;
        try
        {
            var output = Path.GetFullPath(path);
            if (!Identity.Equals(Path.GetExtension(output), ".json") || Path.Exists(output))
            {
                Status = Localize("새 파일명 필요", "Choose a new file name");
                return false;
            }
            if (Import && !Identity.Equals(Path.GetDirectoryName(output), Path.GetDirectoryName(RecipePath)))
            {
                Status = Localize("대상 레시피 폴더에 저장", "Save in the target recipe folder");
                return false;
            }
            var selected = Steps.Where(step => step.Selected).Select(step => step.Id).ToArray();
            var rois = Ports.ToDictionary(port => port.Id, port => port.Selected!.Id, Identity);
            Status = Localize("저장 중", "Saving");
            await Task.Run(() =>
            {
                // Keep both files read-only until the store has finished using the reviewed bytes.
                using var target = File.OpenRead(RecipePath);
                using var transfer = Import ? File.OpenRead(ChainPath) : null;
                ToolRecipeDocumentStore.VerifyUnchangedTarget(RecipePath, recipeHash);
                if (Import)
                {
                    ToolRecipeDocumentStore.VerifyUnchangedTarget(ChainPath, chainHash);
                    ToolRecipeChainStore.Import(ChainPath, RecipePath, Unit, rois, output);
                }
                else ToolRecipeChainStore.Export(RecipePath, selected, output);
            });
            OutputPath = output;
            Status = Localize("저장됨", "Saved");
            return true;
        }
        catch (ToolRecipeSaveConflictException)
        {
            Status = Localize("입력 파일 변경 · 다시 열기", "Input changed · reopen file");
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            Status = ex is InvalidDataException
                ? Localize("단계 연결 또는 ROI 확인 필요", "Check step connections and ROIs")
                : Localize("저장 실패 · 파일과 경로 확인", "Save failed · check files and paths");
        }
        finally { IsBusy = false; }
        return false;
    }

    private static bool IsFileError(Exception ex) => ex is InvalidDataException or IOException or UnauthorizedAccessException
        or ArgumentException or JsonException or NotSupportedException or InvalidOperationException or OverflowException or FormatException;

    private static string Localize(string ko, string en) => OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English ? en : ko;
}
