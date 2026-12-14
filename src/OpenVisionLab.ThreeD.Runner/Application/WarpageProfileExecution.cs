using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Tools;

internal static class WarpageProfileExecution
{
    public const string Usage = "--warpage-profile <legacy-c3d-warpage-recipe.json> --zones <zones.json> --report <new.json>";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        WriteIndented = true
    };

    public static int Run(string[] args)
    {
        if (!TryReadArguments(args, out var options))
        {
            Console.Error.WriteLine($"Usage: OpenVisionLab.ThreeD.Runner {Usage}");
            return 2;
        }

        try
        {
            var reportPath = Path.GetFullPath(options["--report"]);
            if (!Path.GetExtension(reportPath).Equals(".json", StringComparison.OrdinalIgnoreCase)
                || File.Exists(reportPath) || Directory.Exists(reportPath))
            {
                throw new IOException("The Warpage profile report must be a new .json file.");
            }

            var recipePath = Path.GetFullPath(options["--warpage-profile"]);
            var recipe = C3DWarpageRecipe.Load(recipePath);
            if (!recipe.OutputEnabled || !recipe.Step.Enabled
                || recipe.Source.Unit != "raw-height" || recipe.Step.Unit != "raw-height")
            {
                throw new InvalidDataException("The Warpage profile requires an enabled legacy Warpage step and raw-height source and step units.");
            }

            var zonesPath = Path.GetFullPath(options["--zones"]);
            var specification = ReadZones(zonesPath, recipe.Step.FrameId, recipe.Step.Roi);
            var sourcePath = Path.GetFullPath(recipe.Source.Path, Path.GetDirectoryName(recipePath)!);
            var grid = C3DHeightGrid.Load(sourcePath, maxRenderedPoints: 0);
            if (!string.Equals(grid.ContentSha256, specification.SourceSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("The zones sourceSha256 does not match the loaded C3D bytes.");
            }

            var roi = recipe.Step.Roi;
            if (!Contains(new C3DGridRoi(0, 0, grid.Height, grid.Width), roi))
            {
                throw new InvalidDataException("The global Warpage ROI lies outside the source grid.");
            }

            var zones = specification.Regions.Select(region => new C3DWarpageProfileZone(
                region!.Id, new C3DGridRoi(region.Row, region.Column, region.RowCount, region.ColumnCount))).ToArray();
            var profile = C3DWarpageProfile.Evaluate(grid, recipe.Step, zones);
            var original = profile.OriginalWarpage;
            WriteNewReport(reportPath, new
            {
                schemaVersion = 1,
                purpose = "read-only fixed-datum Warpage diagnosis",
                recipePath,
                recipeVersion = recipe.Version,
                stepId = recipe.Step.Id,
                sourcePath,
                sourceEntityId = recipe.Source.EntityId,
                sourceSha256 = grid.ContentSha256,
                frameId = recipe.Step.FrameId,
                unit = recipe.Step.Unit,
                grid = new { rows = grid.Height, columns = grid.Width },
                gridRoi = roi,
                excludedEdgeCells = new
                {
                    top = roi.Row, bottom = grid.Height - roi.Row - roi.RowCount,
                    left = roi.Column, right = grid.Width - roi.Column - roi.ColumnCount
                },
                axes = new
                {
                    x = "column increasing right", y = "raw height increasing upward",
                    z = "row increasing downward in the source grid", indexBase = 0,
                    planarCoordinates = "source grid indices at unit pitch; no physical calibration"
                },
                originalWarpage = new
                {
                    status = original.Result.Status.ToString(),
                    original.Result.Message,
                    original.PackageResultStatus,
                    original.PackageErrorCode,
                    original.HasMeasurement,
                    original.ValidSampleCount,
                    peakToValley = original.HasMeasurement ? original.PeakToValley : (double?)null,
                    rms = original.HasMeasurement ? original.Rms : (double?)null,
                    recipe.Step.Acceptance
                },
                profile.Plane,
                profile.Global,
                profile.Regions,
                diagonals = new { profile.TopLeftToBottomRight, profile.TopRightToBottomLeft }
            });
            Console.WriteLine($"Warpage profile written to {reportPath}");
            return 0;
        }
        catch (Exception exception) when (
            exception is ArgumentException or IOException or InvalidDataException
                or UnauthorizedAccessException or JsonException or OverflowException)
        {
            Console.Error.WriteLine($"Warpage profile: {exception.Message}");
            return 4;
        }
    }

    private static bool TryReadArguments(string[] args, out Dictionary<string, string> options)
    {
        options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (args.Length != 6)
        {
            return false;
        }

        for (var index = 0; index < args.Length; index += 2)
        {
            var name = args[index];
            var value = args[index + 1];
            if (!name.Equals("--warpage-profile", StringComparison.OrdinalIgnoreCase)
                && !name.Equals("--zones", StringComparison.OrdinalIgnoreCase)
                && !name.Equals("--report", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal)
                || !options.TryAdd(name, value))
            {
                return false;
            }
        }

        return true;
    }

    private static ZonesSpecification ReadZones(string path, string frameId, C3DGridRoi globalRoi)
    {
        using var input = File.OpenRead(path);
        var specification = JsonSerializer.Deserialize<ZonesSpecification>(input, JsonOptions);
        if (specification?.SourceSha256 is not { Length: 64 } sha || !sha.All(Uri.IsHexDigit)
            || !string.Equals(specification.FrameId, frameId, StringComparison.Ordinal)
            || specification.Regions is not { Length: > 0 })
        {
            throw new InvalidDataException("Zones require a 64-hex sourceSha256, the recipe frameId, and nonempty regions.");
        }

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var region in specification.Regions)
        {
            if (region is null || string.IsNullOrWhiteSpace(region.Id) || region.Id != region.Id.Trim() || !ids.Add(region.Id)
                || !Contains(globalRoi, new C3DGridRoi(region.Row, region.Column, region.RowCount, region.ColumnCount)))
            {
                throw new InvalidDataException("Each zone requires a unique nonblank ID and a positive rectangle inside the global Warpage ROI.");
            }
        }

        return specification;
    }

    private static bool Contains(C3DGridRoi outer, C3DGridRoi inner) =>
        inner.Row >= outer.Row && inner.Column >= outer.Column
        && inner.RowCount > 0 && inner.ColumnCount > 0
        && (long)inner.Row + inner.RowCount <= (long)outer.Row + outer.RowCount
        && (long)inner.Column + inner.ColumnCount <= (long)outer.Column + outer.ColumnCount;

    private static void WriteNewReport<T>(string path, T report)
    {
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $".warpage-profile-{Guid.NewGuid():N}.tmp");
        var ownsTemporary = false;
        try
        {
            using (var output = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemporary = true;
                JsonSerializer.Serialize(output, report, JsonOptions);
            }

            File.Move(temporaryPath, path, overwrite: false);
            ownsTemporary = false;
        }
        finally
        {
            if (ownsTemporary)
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private sealed record ZonesSpecification(
        [property: JsonRequired] string SourceSha256,
        [property: JsonRequired] string FrameId,
        [property: JsonRequired] ZoneRectangle?[] Regions);

    private sealed record ZoneRectangle(
        [property: JsonRequired] string Id,
        [property: JsonRequired] int Row,
        [property: JsonRequired] int Column,
        [property: JsonRequired] int RowCount,
        [property: JsonRequired] int ColumnCount);
}
