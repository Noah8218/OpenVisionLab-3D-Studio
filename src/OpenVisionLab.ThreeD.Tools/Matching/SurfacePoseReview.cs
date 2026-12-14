using OpenVisionLab.ThreeD.Core;
using Sdk = OpenVisionLab.Vision3D.FeatureExtraction;

namespace OpenVisionLab.ThreeD.Tools;

public sealed record SurfacePoseError(double RotationDegrees, double Translation, double MaximumWorkPointError,
    IReadOnlyList<double?> WorkPointErrors, bool WithinReferenceLimits);

/// <summary>Diagnostic comparison of two poses. Neither is published as an inspection output.</summary>
public sealed record SurfacePoseReview(
    RigidPose3D Candidate,
    SurfaceCoverageEvaluation Coverage,
    string StopReason,
    int AcceptedIterations,
    double? InitialTrimmedRmse,
    double? TrimmedRmse,
    int RetainedCount,
    int ComparedCandidates,
    bool? Ambiguous,
    bool ReferenceAgrees,
    bool FullFitImproved)
{
    public const int ComparisonBudget = 4096;
    public const double MinimumImprovement = 1e-8; // In the shared model and scene unit.

    public bool CanReviewImprovement => FullFitImproved && Ambiguous == false && ReferenceAgrees;

    /// <summary>Compares fixed Cartesian points, without identifying rotations modulo the model's symmetry.</summary>
    public static SurfacePoseError CompareToReference(RigidPose3D reference, RigidPose3D pose,
        IReadOnlyList<SurfaceModelPoint3> points, double translationLimit, double rotationLimitDegrees, double pointLimit)
    {
        if (reference.Unit != pose.Unit || reference.SourceFrameId != pose.SourceFrameId || reference.TargetFrameId != pose.TargetFrameId)
            throw new InvalidDataException("Pose units or source and target frames differ.");
        var result = Sdk.WorkPointPoseComparison.Evaluate(
            VisionSdkSurfaceMatching.Pose(reference), VisionSdkSurfaceMatching.Pose(pose),
            new Sdk.RigidPoseSymmetryEquivalenceOptions
            {
                Symmetry = new Sdk.RigidPoseSymmetry(Sdk.RigidPoseSymmetryKind.None, Sdk.RigidPoseSymmetryAxis.None, 1),
                MaximumTranslationDifference = translationLimit,
                MaximumRotationDifferenceDegrees = rotationLimitDegrees,
                RigidTransformTolerance = 1e-9
            }, points.Select(VisionSdkSurfaceMatching.Point).ToArray(), pointLimit);
        if (!result.Pose.Success || result.MaximumWorkPointError is not { } maximum
            || result.WorkPointErrors.Count != points.Count || result.WorkPointErrors.Any(v => v is null || !double.IsFinite(v.Value)))
            throw new InvalidDataException("A rigid reference pose and finite model work points are required.");
        return new SurfacePoseError(result.Pose.RotationDifferenceDegrees, result.Pose.TranslationDifference,
            maximum, result.WorkPointErrors, result.Accepted);
    }

    public static SurfacePoseReview Evaluate(
        SurfaceModelArtifact model, PreparedSceneArtifact scene, SurfaceMatchExecutionArtifact execution, double? retainFraction)
    {
        var seed = execution.PoseResult;
        if (!SurfaceMatchExecutionArtifactValidator.Inspect(execution).IsValid
            || execution.ModelContentSha256 != model.ContentSha256 || execution.SceneContentSha256 != scene.ContentSha256
            || seed.State != RigidSurfacePoseSearchState.Matched || seed.Pose is not { } pose
            || pose.SourceFrameId != model.FrameId || pose.TargetFrameId != scene.FrameId
            || pose.Unit != model.Unit || pose.Unit != scene.Unit || !pose.IsRigid(1e-9)
            || seed.Parameters is null || SurfaceMatchExecutor.Execute(model, scene, seed.Parameters).ContentSha256 != execution.ContentSha256)
        {
            throw new InvalidDataException("The supplied model and scene did not reproduce the saved pose and coverage.");
        }

        var source = VisionSdkSurfaceMatching.ModelSamples(model);
        var target = VisionSdkSurfaceMatching.SceneSamples(scene);
        var options = VisionSdkSurfaceMatching.SearchOptions(seed.Parameters);
        options.RefinementOptions = new Sdk.SurfacePoseRefinementOptions
        {
            UseSpatiallyBalancedFit = true,
            MinimumRmseImprovement = MinimumImprovement,
            RetainedCorrespondenceFraction = retainFraction,
            MinimumRetainedCorrespondenceCount = retainFraction.HasValue ? 4 : null
        };
        var trial = new Sdk.DeterministicSurfacePoseRefinementTool().Execute(
            source, target, VisionSdkSurfaceMatching.Pose(pose), options);
        if (!trial.Success || trial.Pose is null || !trial.Pose.IsRigid(1e-9))
        {
            throw new InvalidDataException("The SDK could not refine the saved pose.");
        }

        // Compare alternate sample-pair translations in the recorded domain, never assume uniqueness on budget exhaustion.
        var count = 0;
        bool? ambiguous = null;
        var referenceAgrees = false;
        if (1L + (long)source.Length * target.Length <= ComparisonBudget / seed.EvaluatedCandidateCount)
        {
            options.UseSamplePairTranslationCandidates = true;
            options.MaximumCandidateCount = ComparisonBudget;
            options.AmbiguityOptions = new Sdk.SurfacePoseAmbiguityOptions
            {
                MinimumRotationSeparationDegrees = 1e-5,
                MinimumTranslationSeparation = 1e-9,
                MaximumTranslationSeparation = double.MaxValue,
                MaximumRmseDifference = options.MaximumCorrespondenceDistance,
                MaximumRefinedCandidateCount = ComparisonBudget
            };
            var search = new Sdk.DeterministicRigidSurfacePoseSearchTool().Execute(source, target, options);
            count = search.EvaluatedCandidateCount;
            if (search.Success && search.Matched && search.FinalAmbiguityEvidence is
                { ComparisonComplete: true, IsRefinedComparison: true } final)
            {
                ambiguous = final.IsAmbiguous;
                var comparison = new Sdk.RigidPoseSymmetryEquivalenceTool().Execute(
                    trial.Pose, final.ReferencePose, new Sdk.RigidPoseSymmetryEquivalenceOptions
                    {
                        Symmetry = new Sdk.RigidPoseSymmetry(Sdk.RigidPoseSymmetryKind.None, Sdk.RigidPoseSymmetryAxis.None, 1),
                        MaximumTranslationDifference = 1e-9,
                        MaximumRotationDifferenceDegrees = 1e-5,
                        RigidTransformTolerance = 1e-9
                    });
                referenceAgrees = comparison.Success && comparison.Equivalent;
            }
        }

        var coverage = VisionSdkSurfaceMatching.Coverage(trial.Coverage);
        var fullFitImproved = trial.Improved && coverage.MatchedModelSampleCount >= seed.Coverage.MatchedModelSampleCount
            && coverage.InlierRmse + MinimumImprovement < seed.Coverage.InlierRmse;
        return new SurfacePoseReview(
            VisionSdkSurfaceMatching.Pose(trial.Pose, pose.Unit, pose.SourceFrameId, pose.TargetFrameId),
            coverage, trial.StopReason.ToString(), trial.AcceptedIterationCount, trial.InitialTrimmedRmse, trial.TrimmedRmse,
            trial.RetainedCorrespondenceCount, count, ambiguous, referenceAgrees, fullFitImproved);
    }
}
