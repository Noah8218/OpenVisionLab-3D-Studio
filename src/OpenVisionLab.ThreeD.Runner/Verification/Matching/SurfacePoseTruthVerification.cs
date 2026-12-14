using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Tools;

internal static class SurfacePoseTruthVerification
{
    public static int Run(string reportPath)
    {
        if (Path.Exists(reportPath)) return 1;
        var root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath))!, $"pose-truth-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var results = new List<string>();
        try
        {
            var model = PrepareModel(SurfaceMatchingFoundationVerification.CreateNominalMesh(), new string('1', 64));
            var truth = new RigidPose3D("mm", model.FrameId, "scene-frame",
                0.36, -0.48, 0.80, 0.80, 0.60, 0, -0.48, 0.64, 0.60, 4, -2, 1);
            var initial = new RigidSurfacePoseSearchParameters(
                40, 50, 10, 25, 35, 10, 60, 70, 10, 2, 6, -4, 0, -1, 3, 1, 4, 100);
            var flat = new RigidSurfacePoseSearchParameters(0, 0, 1, 0, 0, 1, 0, 0, 1, -1, 1, -1, 1, -1, 1, 0.6, 4, 100);
            var identity = new RigidPose3D("mm", model.FrameId, "scene-frame", 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0);
            var samples = model.Samples.Select(p => p.Position).ToArray();
            var known = Fixture("known", model, samples.Select(truth.TransformPoint).ToArray(), truth, initial);
            var measured = Review(known);
            var candidate = measured["candidate"]!;
            Check("known-rigid", candidate["translation"]!.GetValue<double>() < 1e-8
                && candidate["rotationDegrees"]!.GetValue<double>() < 1e-5
                && candidate["maximumWorkPointError"]!.GetValue<double>() < 1e-8
                && measured["seed"]!["maximumWorkPointError"]!.GetValue<double>() > 1e-4
                && measured["eligibleForReview"]!.GetValue<bool>());
            Check("existing-output", SurfacePoseReviewExecution.Run(known) == 1);
            var old = known.Take(6).Concat(new[] { "--report", Path.Combine(root, "original.html") }).ToArray();
            Check("original-html", SurfacePoseReviewExecution.Run(old) == 0 && File.ReadAllText(old[^1]).Contains("RMSE"));

            var repeated = samples.Select(p => p with { X = p.X - 0.4 }).Concat(samples.Select(p => p with { X = p.X + 0.4 })).ToArray();
            var ambiguous = Review(Fixture("ambiguous", model, repeated, identity, flat));
            Check("ambiguous-held", ambiguous["ambiguous"]!.GetValue<bool>() && !ambiguous["eligibleForReview"]!.GetValue<bool>());
            samples[^1] = samples[^1] with { X = samples[^1].X + 0.48 };
            var rejected = Review(Fixture("worse", model, samples, identity, flat, retain: 0.8));
            Check("full-error-held", !rejected["fullFitImproved"]!.GetValue<bool>()
                && rejected["candidate"]!["inlierRmse"]!.GetValue<double>() > rejected["seed"]!["inlierRmse"]!.GetValue<double>()
                && !rejected["eligibleForReview"]!.GetValue<bool>());

            var recipe = Path.Combine(root, "recipe.json");
            var boxes = BoxModel(recipe);
            var bound = Fixture("boxes", boxes, boxes.Samples.Select(p => p.Position).ToArray(), identity, flat, recipe);
            var roi = Review(bound);
            Check("box-centers", roi["candidate"]!["points"]![0]!["selectionId"]!.GetValue<string>() == "box-0"
                && roi["candidate"]!["maximumWorkPointError"]!.GetValue<double>() < 1e-8
                && !roi["eligibleForReview"]!.GetValue<bool>());

            foreach (var field in new[] { "modelFileSha256", "sceneFileSha256", "executionFileSha256", "modelSourceSha256",
                "sceneRootSha256", "modelContentSha256", "sceneContentSha256", "executionContentSha256",
                "sourceFrameId", "targetFrameId", "unit", "direction" })
                Reject(known, field, data => data[field] = "other");
            Reject(known, "unsupported-dof", t => t["degreesOfFreedom"] = 6);
            Reject(known, "reflection", t => t["matrix"]![0] = -1);
            Reject(known, "non-affine", t => t["matrix"]![15] = 0);
            Reject(known, "duplicate-point", t => t["workPoints"]![1]!["vertexIndex"] = 0);
            Reject(known, "blank-evidence", t => t["evidenceId"] = "");
            Reject(known, "different-retain", t => t["retainFraction"] = 0.8);
            Reject(bound, "different-recipe", t => t["recipeSha256"] = new string('A', 64));
            Reject(bound, "different-calibration", t => t["calibrationId"] = "other");
            Reject(bound, "different-vertex", t => t["workPoints"]![0]!["vertexIndex"] = 1);
            Reject(bound, "deleted-selection", t => t["workPoints"]![0]!["selectionId"] = "other");
            var retry = known.ToArray();
            retry[^1] = Path.Combine(root, "recovered.json");
            Check("recovery", SurfacePoseReviewExecution.Run(retry) == 0 && Hash(retry[^1]) == Hash(known[^1]));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException or InvalidOperationException
            or JsonException or NotSupportedException or OverflowException)
        {
            results.Add($"Failure|{e.GetType().Name}|{e.Message}");
        }
        var failed = results.Count(line => !line.StartsWith("Pass|", StringComparison.Ordinal));
        var summary = $"SurfacePoseTruth|cases={results.Count}|failed={failed}|synthetic-only|directory={root}";
        using var file = new StreamWriter(new FileStream(reportPath, FileMode.CreateNew, FileAccess.Write));
        file.WriteLine(summary);
        foreach (var line in results) file.WriteLine(line);
        Console.WriteLine(summary);
        return failed == 0 ? 0 : 5;

        void Check(string id, bool passed) => results.Add($"{(passed ? "Pass" : "Fail")}|{id}");

        JsonNode Review(string[] args)
        {
            if (SurfacePoseReviewExecution.Run(args) != 0)
                throw new InvalidDataException($"Cannot review {args[^1]}");
            var value = JsonNode.Parse(File.ReadAllText(args[^1]))!;
            Check($"diagnostic-{Path.GetFileName(args[^1])}", value["diagnosticOnly"]!.GetValue<bool>()
                && !value["automaticApplication"]!.GetValue<bool>() && !value["sixDofQualified"]!.GetValue<bool>());
            return value;
        }

        void Reject(string[] args, string name, Action<JsonNode> change)
        {
            var attempt = args.ToArray();
            var index = Array.IndexOf(attempt, "--pose-truth") + 1;
            var reference = JsonNode.Parse(File.ReadAllText(args[index]))!;
            change(reference);
            attempt[index] = Path.Combine(root, $"{name}.truth.json");
            attempt[^1] = Path.Combine(root, $"{name}.rejected.json");
            File.WriteAllText(attempt[index], reference.ToJsonString());
            Check(name, SurfacePoseReviewExecution.Run(attempt) == 1 && !File.Exists(attempt[^1]));
        }

        string[] Fixture(string name, SurfaceModelArtifact model, SurfaceModelPoint3[] points, RigidPose3D reference,
            RigidSurfacePoseSearchParameters search, string? recipe = null, double? retain = null)
        {
            var scene = PreparedScenePreparation.Prepare(new PreparedScenePreparationRequest(
                "scene", "synthetic", PreparedSceneArtifact.CurrentCoordinateConvention,
                SurfaceMatchingFoundationVerification.CreateQuality("scene", "fixture://synthetic", "scene-frame", points), points,
                new PreparedScenePreparationParameters(PreparedScenePreparationParameters.DeterministicEvenPointSampling, points.Length)));
            var execution = SurfaceMatchExecutor.Execute(model, scene, search);
            string Name(string suffix) => Path.Combine(root, $"{name}.{suffix}.json");
            SurfaceModelArtifactStore.Save(Name("model"), model);
            PreparedSceneArtifactStore.Save(Name("scene"), scene);
            SurfaceMatchExecutionArtifactStore.Save(Name("execution"), execution);
            File.WriteAllText(Name("truth"), JsonSerializer.Serialize(new
            {
                schemaVersion = 1, origin = "synthetic", evidenceId = $"synthetic-{name}", direction = "model-to-scene",
                mode = recipe is null ? "ModelVertices" : "RecipeBoxCenters",
                modelFileSha256 = Hash(Name("model")), sceneFileSha256 = Hash(Name("scene")),
                executionFileSha256 = Hash(Name("execution")), modelContentSha256 = model.ContentSha256,
                sceneContentSha256 = scene.ContentSha256, executionContentSha256 = execution.ContentSha256,
                modelSourceSha256 = model.SourceContentSha256, sceneRootSha256 = scene.SourceQuality.Source.RootSourceSha256,
                recipeSha256 = recipe is null ? null : Hash(recipe), calibrationId = recipe is null ? null : "synthetic-calibration",
                unit = "mm", sourceFrameId = model.FrameId, targetFrameId = scene.FrameId,
                retainFraction = retain, matrix = reference.ToRowMajor4X4(),
                maximumTranslation = 0.001, maximumRotationDegrees = 0.001, maximumWorkPointError = 0.001,
                workPoints = new[] { 0, 3, 6 }.Select(i => new { id = $"P{i}", vertexIndex = i, selectionId = recipe is null ? null : $"box-{i}" })
            }));
            var args = new List<string> { "--review-surface-pose", Name("execution"), "--surface-match-model", Name("model"),
                "--surface-match-scene", Name("scene"), "--pose-truth", Name("truth") };
            if (recipe is not null) args.AddRange(["--recipe", recipe]);
            if (retain.HasValue) args.AddRange(["--retain-fraction", retain.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
            args.AddRange(["--report", Name("result")]);
            return args.ToArray();
        }
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static SurfaceModelArtifact PrepareModel(ImportedMesh mesh, string hash) =>
        SurfaceModelPreparation.Prepare(mesh, new SurfaceModelPreparationRequest("model", "synthetic", "source", hash, "mm", "model-frame",
            new SurfaceModelPreparationParameters(SurfaceModelPreparationParameters.DeterministicTriangleCentroidSampling, 5, 1e-9, 1e-6, 0.9)));

    private static SurfaceModelArtifact BoxModel(string path)
    {
        const int size = 14;
        var input = C3DHeightFieldSnapshot.CreateForVerification("source", size, size, Enumerable.Repeat(10d, size * size).ToArray(), "mm", "model-frame");
        input.SaveC3D(Path.Combine(Path.GetDirectoryName(path)!, "source.C3D"));
        var positions = new List<Vector3>();
        foreach (var (x, y) in new[] { (2, 2), (6, 2), (2, 8), (10, 5), (6, 10) })
            positions.AddRange([new(x - 1, y - 1, 10), new(x + 1, y - 1, 10), new(x, y + 2, 10)]);
        var mesh = ImportedMesh.CreateTriangleMesh("source.C3D", "synthetic", "C3D", positions.ToArray(),
            Enumerable.Range(0, positions.Count).ToArray(), Enumerable.Repeat(Vector3.UnitZ, positions.Count).ToArray());
        var model = PrepareModel(mesh, input.ContentSha256);
        var evidence = HeightMeasurementEvidence.CalibratedPhysical("synthetic-sensor", "synthetic-calibration", input.FrameId,
            "Synthetic grid, explicitly one millimetre per axis unit", DateTimeOffset.UtcNow.AddDays(1));
        var source = new ToolRecipeSource(input.EntityId, "synthetic", "C3D", input.Unit, input.FrameId, "source.C3D",
            input.ByteLength, input.ContentSha256, size, size, MeasurementEvidence: evidence, SensorId: evidence.SensorId);
        var binding = new ToolRecipeSelectionSourceBinding("C3D", input.ContentSha256, size, size);
        var boxes = new[] { 0, 3, 6 }.Select(i =>
        {
            var vertex = model.Points[i];
            var box = new ToolRecipeOrientedBox3D(new(vertex.X, vertex.Y, vertex.Z), new(1, 0, 0), new(0, 1, 0), new(0, 0, 1), new(1, 1, 1));
            return new ToolRecipeSelection($"box-{i}", "box", ToolRecipeSelectionKinds.OrientedBox3D, source.Id, source.FrameId,
                binding, null, null, null, OrientedBox3D: box);
        }).ToArray();
        ToolRecipeDocumentStore.Save(path, new(ToolRecipeDocument.CurrentSchemaVersion, "Synthetic", source, [], [], boxes));
        return model;
    }
}
