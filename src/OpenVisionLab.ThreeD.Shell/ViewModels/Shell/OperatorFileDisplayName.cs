using System.IO;

namespace OpenVisionLab.ThreeD.Shell;

internal static class OperatorFileDisplayName
{
    private static readonly string[] RecipeFileSuffixes = [".ov3d-recipe.json", ".ov3d-teach.json", ".json"];

    internal static string FromPath(string path)
    {
        var name = Path.GetFileName(path);
        foreach (var suffix in RecipeFileSuffixes)
        {
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return name.Length == suffix.Length ? "—" : name[..^suffix.Length];
            }
        }

        return name.Length == 0 ? "—" : name;
    }
}
