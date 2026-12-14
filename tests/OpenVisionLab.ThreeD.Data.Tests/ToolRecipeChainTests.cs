using System.Text.Json.Nodes;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using Xunit;

namespace OpenVisionLab.ThreeD.Data.Tests;

public sealed class ToolRecipeChainTests
{
    private readonly string root = Directory.CreateTempSubdirectory("recipe-chain-").FullName;
    private readonly Dictionary<string, string> reviewed = new() { ["base"] = "target.base", ["pad"] = "target.pad" };

    [Fact]
    public void PartialChainCanBeInsertedTwiceAndOneCopyRemovedAfterReopen()
    {
        var donor = CreateRecipe("");
        var target = CreateRecipe("target.");
        var chain = Path.Combine(root, "chain.json");
        var once = Path.Combine(root, "once.json");
        var twice = Path.Combine(root, "twice.json");
        var remaining = Path.Combine(root, "remaining.json");
        var targetBytes = File.ReadAllBytes(target);
        ToolRecipeChainStore.Export(donor, ["regions", "filter", "thickness"], chain);
        var json = File.ReadAllText(chain);
        Assert.DoesNotContain("sample.c3d", json);
        Assert.DoesNotContain("\"path\"", json);
        Assert.DoesNotContain("unselected", json);
        Assert.DoesNotContain("contentSha256", json);
        Assert.DoesNotContain("gridRectangle", json);
        File.Delete(Path.Combine(root, "sample.c3d"));

        ToolRecipeChainStore.Import(chain, target, "raw-height", reviewed, once);
        ToolRecipeChainStore.Import(chain, once, "raw-height", reviewed, twice);
        var document = ToolRecipeDocumentStore.Load(twice);
        Assert.Equal(10, document.Steps.Count);
        Assert.Equal(2, document.Selections!.Count);
        Assert.Equal(ToolRecipeDocumentStore.Load(target).Source, document.Source);
        Assert.Equal(3, document.Steps.Select(step => step.Group!.Id).Distinct().Count());
        foreach (var copy in document.Steps.Skip(4).Chunk(3))
        {
            Assert.Equal(["target.source"], copy[0].InputEntityIds);
            Assert.Equal([copy[0].OutputEntityId], copy[1].InputEntityIds);
            Assert.Equal(["target.source", "target.base", "target.pad"], copy[2].InputEntityIds);
            Assert.Equal(new ToolRecipeDualRoiRouting("target.base", "target.pad"), copy[2].DualRoiRouting);
            Assert.Equal(document.Steps[2].Parameters, copy[2].Parameters);
            Assert.All(copy, step => Assert.Equal(copy[0].Group, step.Group));
        }
        var remove = document.Steps[4].Group!.Id;
        var kept = document.Steps.Where(step => step.Group!.Id != remove).ToArray();
        ToolRecipeDocumentStore.SaveNew(remaining, document with { Steps = kept });
        var reopened = ToolRecipeDocumentStore.Load(remaining);
        Assert.Equal(7, reopened.Steps.Count);
        Assert.Equal(document.Steps[7].Id, reopened.Steps[4].Id);
        Assert.Equal([reopened.Steps[4].OutputEntityId], reopened.Steps[5].InputEntityIds);
        Assert.True(ToolRecipeValidator.Validate(reopened).IsValid);
        Assert.Equal(targetBytes, File.ReadAllBytes(target));
        Assert.Equal(json, File.ReadAllText(chain));
        Assert.Equal(7, Directory.GetFiles(root).Length);
    }

    [Fact]
    public void MissingInputsStaleSelectionsUnsafeParametersAndCollisionsDoNotWrite()
    {
        var donor = CreateRecipe("");
        var target = CreateRecipe("target.");
        var chain = Path.Combine(root, "chain.json");
        var rejected = Path.Combine(root, "rejected.json");
        var output = Path.Combine(root, "new.json");
        var targetBytes = File.ReadAllBytes(target);
        Assert.Throws<InvalidDataException>(() => ToolRecipeChainStore.Export(donor, ["regions"], output));
        Assert.Throws<InvalidDataException>(() => ToolRecipeChainStore.Export(donor, ["regions", "REGIONS"], output));
        ToolRecipeChainStore.Export(donor, ["filter", "regions", "thickness"], chain);
        Assert.Throws<InvalidDataException>(() => ToolRecipeChainStore.Export(donor, ["filter"], chain));
        Assert.Throws<InvalidDataException>(() => ToolRecipeChainStore.Import(chain, target, "mm", reviewed, output));
        Assert.Throws<InvalidDataException>(() => ToolRecipeChainStore.Import(chain, target, "raw-height", new Dictionary<string, string>(), output));
        Assert.Throws<InvalidDataException>(() => ToolRecipeChainStore.Import(chain, target, "raw-height",
            new Dictionary<string, string>(reviewed) { ["pad"] = "target.base" }, output));
        Assert.Throws<InvalidDataException>(() => ToolRecipeChainStore.Import(chain, target, "raw-height", reviewed, target));
        Assert.Throws<InvalidDataException>(() => ToolRecipeChainStore.Import(chain, target, "raw-height", reviewed, Path.Combine(root, "other", "new.json")));

        void Reject(Action<JsonNode> change)
        {
            var node = JsonNode.Parse(File.ReadAllText(chain))!;
            change(node);
            File.WriteAllText(rejected, node.ToJsonString());
            Assert.Throws<InvalidDataException>(() => ToolRecipeChainStore.Import(rejected, target, "raw-height", reviewed, output));
            Assert.False(File.Exists(output));
        }
        Reject(node => node["frameId"] = "different");
        Reject(node => node["steps"]![0]!["outputEnabled"] = false);
        Reject(node => node["steps"]![0]!["id"] = "regions");
        Reject(node => node["steps"]![1]!["inputEntityIds"]![0] = "target.filtered");
        Reject(node => node["steps"]![1]!["inputEntityIds"]![0] = "source");
        Reject(node => node["steps"]![2]!["parameters"]![0]!["value"] = @"..\source.c3d");
        Reject(node => node["steps"]![2]!["parameters"]![0]!["value"] = "source.c3d");
        Reject(node => node["steps"]![2]!["dualRoiRouting"]!["firstRegionSelectionId"] = "pad");

        var path = Path.Combine(root, "target.sample.c3d");
        var raw = File.ReadAllBytes(path);
        File.WriteAllBytes(path, File.ReadAllBytes(Path.Combine(root, "sample.c3d")));
        Assert.Throws<InvalidDataException>(() => ToolRecipeChainStore.Import(chain, target, "raw-height", reviewed, output));
        Assert.False(File.Exists(output));
        File.WriteAllBytes(path, raw);
        ToolRecipeChainStore.Import(chain, target, "raw-height", reviewed, output);
        Assert.Equal(7, ToolRecipeDocumentStore.Load(output).Steps.Count);
        Assert.Equal(targetBytes, File.ReadAllBytes(target));
    }

    private string CreateRecipe(string prefix)
    {
        var snapshot = C3DHeightFieldSnapshot.CreateForVerification(prefix + "source", 4, 4,
            Enumerable.Range(prefix.Length + 1, 16).Select(number => (double)number).ToArray());
        var path = Path.Combine(root, prefix + "sample.c3d");
        snapshot.SaveC3D(path);
        var source = new ToolRecipeSource(snapshot.EntityId, path, "C3D", snapshot.Unit, snapshot.FrameId,
            Path.GetFileName(path), snapshot.ByteLength, snapshot.ContentSha256, snapshot.Width, snapshot.Height);
        var binding = ToolRecipeSelectionSourceBindingVerifier.ReadIdentity(path);
        var plane = new ToolRecipeSelection(prefix + "base", "Base", ToolRecipeSelectionKinds.GridRectangle,
            source.Id, source.FrameId, binding, new(0, 0, 2, 4), null, null);
        var pad = plane with { Id = prefix + "pad", GridRectangle = new(2, 0, 2, 4) };
        var group = new ToolRecipeStepGroup("shared", "Pads");
        var filter = new ToolRecipeStep("filter", "filter", "Filter", 1, [source.Id], prefix + "filtered",
            [new("Method", "Median"), new("KernelSize", "3"), new("MissingValuePolicy", "PreserveMask"),
             new("BoundaryPolicy", "AvailableNeighbors")], Group: group);
        var document = new ToolRecipeDocument(ToolRecipeDocument.CurrentSchemaVersion, "Chain", source, [],
            [
                filter,
                new("regions", "connected-region", "Regions", 1, [filter.OutputEntityId], "detected",
                    [new("Connectivity", "Four"), new("OriginX", "0"), new("OriginY", "0"),
                     new("ColumnPitch", "1"), new("RowPitch", "1"), new("AreaUnit", "cell")], Group: group),
                new("thickness", "thickness", "Thickness", 3, [source.Id, plane.Id, pad.Id], "measured",
                    [new("MinimumThickness", "0"), new("MaximumThickness", "10"), new("MinimumValidSampleCount", "1")],
                    new(plane.Id, pad.Id), Group: group),
                filter with { Id = "unselected", OutputEntityId = "unused" }
            ], [plane, pad]);
        var recipe = Path.Combine(root, prefix + "recipe.json");
        ToolRecipeDocumentStore.SaveNew(recipe, document);
        return recipe;
    }
}
