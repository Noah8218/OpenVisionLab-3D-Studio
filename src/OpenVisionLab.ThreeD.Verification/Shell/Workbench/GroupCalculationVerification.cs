using System.IO;
using System.Text.Json;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

namespace OpenVisionLab.ThreeD.Verification.Shell.Workbench;

internal static class GroupCalculationVerification
{
    public static bool Verify(string recipe, string report, out string summary)
    {
        var root = Path.GetDirectoryName(Path.GetFullPath(report))!;
        Directory.CreateDirectory(root);
        string FileName(string file) => Path.Combine(root, file);
        var checks = new List<string>();
        void Check(string name, bool ok)
        {
            if (!ok) throw new InvalidDataException(name);
            checks.Add("Pass|" + name);
        }

        try
        {
            var original = ToolRecipeDocumentStore.Load(recipe, out var before);
            var binding = original.GroupCalculation ?? throw new InvalidDataException("Expected an embedded calculation.");
            var serialized = JsonSerializer.Serialize(binding);
            using var vm = new ToolWorkbenchViewModel(FileName("recent.json"));
            Check("open", vm.TryOpenTeachingRecipe(recipe, out var message));
            Check("loaded binding", serialized == JsonSerializer.Serialize(vm.RecipeSession.GroupCalculation));
            var copy = FileName("saved.ov3d-recipe.json");
            Check("save as", vm.TrySaveTeachingRecipe(copy, out message));
            var saved = ToolRecipeDocumentStore.Load(copy);
            Check("read back", serialized == JsonSerializer.Serialize(saved.GroupCalculation));
            Check("new recipe", Reset());
            Check("reopen", vm.TryOpenTeachingRecipe(copy, out message));
            Check("reopened binding", serialized == JsonSerializer.Serialize(vm.RecipeSession.GroupCalculation));
            Check("idle", !vm.IsValidationSetRunning && !vm.HasPendingOrderedRunRecordSave);
            ToolRecipeDocumentStore.Load(recipe, out var after);
            Check("original unchanged", before == after);
            var unbound = FileName("plain.ov3d-recipe.json");
            ToolRecipeDocumentStore.SaveNew(unbound, saved with { GroupCalculation = null });
            Check("plain", vm.TryOpenTeachingRecipe(unbound, out message) && vm.RecipeSession.GroupCalculation is null);
            bool Reset()
            {
                vm.CreateNewTeachingRecipe();
                return vm.RecipeSession.GroupCalculation is null;
            }
        }
        catch (Exception ex)
        {
            checks.Add("Fail|" + ex);
        }

        bool success = checks.All(row => row.StartsWith("Pass|", StringComparison.Ordinal));
        summary = $"GroupCalculation|pass={success}|checks={checks.Count}";
        using var log = new StreamWriter(new FileStream(report, FileMode.CreateNew, FileAccess.Write, FileShare.None));
        log.WriteLine(summary);
        foreach (string row in checks) log.WriteLine(row);
        return success;
    }
}
