using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Tools;

internal static class SurfacePoseReviewVerification
{
    public static (bool Passed, string Evidence) Verify(string reportPath)
    {
        var directory = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath))!, $"pose-review-{Guid.NewGuid():N}");
        var model = SurfaceModelPreparation.Prepare(
            SurfaceMatchingFoundationVerification.CreateNominalMesh(),
            new SurfaceModelPreparationRequest("model", "private-model", "private-id", new string('1', 64), "mm", "private-frame",
                new SurfaceModelPreparationParameters(SurfaceModelPreparationParameters.DeterministicTriangleCentroidSampling, 5, 1e-9, 1e-6, 0.9)));
        var truth = new RigidPose3D("mm", model.FrameId, "private-target",
            0.36, -0.48, 0.80, 0.80, 0.60, 0.00, -0.48, 0.64, 0.60, 4, -2, 1);
        var transformed = model.Samples.Select(p => truth.TransformPoint(p.Position)).ToArray();
        var search = new RigidSurfacePoseSearchParameters(
            40, 50, 10, 25, 35, 10, 60, 70, 10, 2, 6, -4, 0, -1, 3, 1, 4, 100);
        var scene = Prepare(transformed);
        var execution = SurfaceMatchExecutor.Execute(model, scene, search);
        var review = SurfacePoseReview.Evaluate(model, scene, execution, null);
        string FileName(string name) => Path.Combine(directory, name);
        SurfaceModelArtifactStore.Save(FileName("model.json"), model);
        PreparedSceneArtifactStore.Save(FileName("scene.json"), scene);
        SurfaceMatchExecutionArtifactStore.Save(FileName("execution.json"), execution);
        string[] args = ["--review-surface-pose", FileName("execution.json"), "--surface-match-model", FileName("model.json"),
            "--surface-match-scene", FileName("scene.json"), "--report", FileName("review.html")];
        var saved = SurfacePoseReviewExecution.Run(args) == 0;
        var html = saved ? File.ReadAllText(args[^1]) : string.Empty;
        var anonymous = html.Contains(execution.ContentSha256) && html.Contains(model.ContentSha256) && html.Contains(scene.ContentSha256)
            && !html.Contains("private-") && !html.Contains(directory);
        var unchanged = SurfacePoseReviewExecution.Run(args) != 0 && File.ReadAllText(args[^1]) == html;
        var partial = Prepare(transformed[..4]);
        PreparedSceneArtifactStore.Save(FileName("other.json"), partial);
        args[5] = FileName("other.json");
        args[7] = FileName("invalid.html");
        var mismatch = SurfacePoseReviewExecution.Run(args) != 0 && !File.Exists(args[^1]);

        // An internally consistent SHA is insufficient if the saved pose cannot be reproduced.
        var seed = execution.PoseResult;
        var forged = RigidSurfacePoseSearchResult.Create(model.ContentSha256, scene.ContentSha256, search, seed.State,
            seed.EvaluatedCandidateCount, seed.Pose! with { TranslationX = 5.25 }, seed.Coverage, string.Empty);
        var forgedRejected = false;
        var stale = SurfaceMatchExecutionArtifact.Create(model, scene, forged);
        try
        {
            SurfacePoseReview.Evaluate(model, scene, stale, null);
        }
        catch (InvalidDataException)
        {
            forgedRejected = true;
        }

        var flat = new RigidSurfacePoseSearchParameters(0, 0, 1, 0, 0, 1, 0, 0, 1, -1, 1, -1, 1, -1, 1, 0.6, 4, 100);
        var points = model.Samples.Select(p => p.Position).ToArray();
        var exact = Prepare(points);
        var unchangedSeed = SurfacePoseReview.Evaluate(model, exact, SurfaceMatchExecutor.Execute(model, exact, flat), null);
        var repeated = Prepare(points.Select(p => p with { X = p.X - 0.4 }).Concat(points.Select(p => p with { X = p.X + 0.4 })).ToArray());
        var duplicates = SurfacePoseReview.Evaluate(model, repeated, SurfaceMatchExecutor.Execute(model, repeated, flat), null);
        points[^1] = points[^1] with { X = points[^1].X + 0.48 };
        var outlier = Prepare(points);
        var biased = SurfaceMatchExecutor.Execute(model, outlier, flat);
        PreparedSceneArtifactStore.Save(FileName("outlier.json"), outlier);
        SurfaceMatchExecutionArtifactStore.Save(FileName("biased.json"), biased);
        var trimmed = SurfacePoseReview.Evaluate(model, outlier, biased, 0.8);
        var worsening = trimmed.TrimmedRmse < trimmed.InitialTrimmedRmse
            && trimmed.Coverage.InlierRmse > biased.PoseResult.Coverage.InlierRmse && !trimmed.FullFitImproved && !trimmed.CanReviewImprovement;
        var passed = saved && anonymous && unchanged && mismatch && forgedRejected && review.CanReviewImprovement
            && !unchangedSeed.CanReviewImprovement && review.Coverage.InlierRmse < 1e-9 && duplicates.Ambiguous == true && !duplicates.CanReviewImprovement && worsening;
        return (passed, $"saved={saved};anonymous={anonymous};preserved={unchanged};mismatch={mismatch};replayRejected={forgedRejected};"
            + $"review={review.CanReviewImprovement};rmse={review.Coverage.InlierRmse};exactPreserved={!unchangedSeed.CanReviewImprovement};ambiguity={duplicates.Ambiguous};worsening={worsening};directory={directory}");
    }

    private static PreparedSceneArtifact Prepare(SurfaceModelPoint3[] points) =>
        PreparedScenePreparation.Prepare(new PreparedScenePreparationRequest(
            "scene", "private-name", PreparedSceneArtifact.CurrentCoordinateConvention,
            SurfaceMatchingFoundationVerification.CreateQuality("scene", "fixture://private-path", "private-target", points), points,
            new PreparedScenePreparationParameters(PreparedScenePreparationParameters.DeterministicEvenPointSampling, points.Length)));
}
