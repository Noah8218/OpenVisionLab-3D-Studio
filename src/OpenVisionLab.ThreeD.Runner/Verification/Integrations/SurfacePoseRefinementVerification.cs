using OpenVisionLab.Vision3D.FeatureExtraction;
using Stop = OpenVisionLab.Vision3D.FeatureExtraction.SurfacePoseRefinementStopReason;

// Synthetic model-to-scene poses in mm. No recipe, inspection result or source is updated.
internal static class SurfacePoseRefinementVerification
{
    private static readonly RigidSurfacePose Truth = new(
        0.36, -0.48, 0.80,
        0.80, 0.60, 0.00,
        -0.48, 0.64, 0.60,
        4, -2, 1);

    // Equal point counts, different support: a tetrahedron followed by four points on one line.
    private static readonly ThreeDPoint[] Points =
    [
        new(0, 0, 0), new(1, 0, 0), new(0, 2, 0), new(0, 0, 3),
        new(2, 0, 0), new(3, 0, 0), new(4, 0, 0), new(5, 0, 0)
    ];

    public static (bool Passed, string Evidence) Full() => Verify(Points, 8, Stop.NoImprovement, improve: true);
    public static (bool Passed, string Evidence) Partial() => Verify(Points[..4], 4, Stop.NoImprovement, improve: true);
    public static (bool Passed, string Evidence) Collinear() => Verify(Points[4..], 4, Stop.AlignmentRejected);
    public static (bool Passed, string Evidence) Exact() => Verify(Points, 8, Stop.NoImprovement, seed: Truth);

    public static (bool Passed, string Evidence) Divergent() =>
        Verify(Points, 0, Stop.InsufficientCorrespondences, seed: new RigidSurfacePose(
            1, 0, 0, 0, 1, 0, 0, 0, 1, 70, 2, 3));

    public static (bool Passed, string Evidence) Worsening()
    {
        // Seven exact samples and one displaced by 0.48 mm. Trimming can hide a worse full fit.
        var scene = Points.Select(Truth.Transform).ToArray();
        var last = scene[^1];
        scene[^1] = new ThreeDPoint(last.X + 0.48, last.Y, last.Z);
        var seed = ConstrainedSeed(0.06);
        var result = Refine(scene, seed, RefinementOptions(0.875));
        if (!result.Success || result.Pose is null)
        {
            return (false, result.Message);
        }

        var passed = result.Improved && result.RetainedCorrespondenceCount == 7
            && result.TrimmedRmse < result.InitialTrimmedRmse
            && result.InitialCoverage.MatchedModelSampleCount == 8 && result.Coverage.MatchedModelSampleCount == 8
            && result.Coverage.InlierRmse > result.InitialCoverage.InlierRmse
            && !ImprovesFullFit(result);
        return (passed, $"trimmedMm={result.InitialTrimmedRmse:R}->{result.TrimmedRmse:R};{Evidence(seed, result)}");
    }

    public static (bool Passed, string Evidence) Repeated()
    {
        var pair = Points.Concat(Points.Select(p => new ThreeDPoint(p.X + 20, p.Y, p.Z)));
        var search = new DeterministicRigidSurfacePoseSearchTool().Execute(
            Samples(Points), Samples(pair), new DeterministicRigidSurfacePoseSearchOptions
            {
                RotationStepXDegrees = 1, RotationStepYDegrees = 1, RotationStepZDegrees = 1,
                MinimumTranslationX = -1, MaximumTranslationX = 21,
                MinimumTranslationY = -1, MaximumTranslationY = 1,
                MinimumTranslationZ = -1, MaximumTranslationZ = 1,
                MaximumCorrespondenceDistance = 0.5,
                MinimumMatchedSampleCount = 4,
                MaximumCandidateCount = 200,
                UseSamplePairTranslationCandidates = true,
                RefinementOptions = RefinementOptions(),
                AmbiguityOptions = new SurfacePoseAmbiguityOptions
                {
                    MinimumRotationSeparationDegrees = 5,
                    MinimumTranslationSeparation = 10,
                    MaximumTranslationSeparation = 21,
                    MaximumRmseDifference = 1e-8,
                    MaximumRefinedCandidateCount = 200
                }
            });
        var final = search.FinalAmbiguityEvidence;
        var passed = search.Success && search.Matched && search.AmbiguityEvidence?.IsAmbiguous == true
            && final is { IsAmbiguous: true, ComparisonComplete: true, IsRefinedComparison: true, TranslationSeparation: 20 };
        return (passed, $"matched={search.Matched};candidates={search.EvaluatedCandidateCount};initialAmbiguous={search.AmbiguityEvidence?.IsAmbiguous};"
            + $"finalAmbiguous={final?.IsAmbiguous};separationMm={final?.TranslationSeparation};complete={final?.ComparisonComplete};reviewOnly=true");
    }

    private static (bool Passed, string Evidence) Verify(
        ThreeDPoint[] visible, int support, Stop stop, bool improve = false, RigidSurfacePose? seed = null)
    {
        seed ??= ConstrainedSeed();
        var result = Refine(visible.Select(Truth.Transform), seed, RefinementOptions());
        if (!result.Success || result.Pose is null)
        {
            return (false, result.Message);
        }

        var comparison = new RigidPoseSymmetryEquivalenceTool().Execute(
            improve ? Truth : seed, result.Pose, new RigidPoseSymmetryEquivalenceOptions
            {
                Symmetry = new RigidPoseSymmetry(RigidPoseSymmetryKind.None, RigidPoseSymmetryAxis.None, 1),
                MaximumTranslationDifference = 1e-9,
                MaximumRotationDifferenceDegrees = 1e-5,
                RigidTransformTolerance = 1e-9
            });
        var before = result.InitialCoverage;
        var after = result.Coverage;
        var passed = comparison.Success && comparison.Equivalent
            && result.StopReason == stop && result.Improved == improve && ImprovesFullFit(result) == improve
            && before.MatchedModelSampleCount == support && after.MatchedModelSampleCount == support
            && (improve
                ? result.AcceptedIterationCount > 0 && before.InlierRmse > 0.1 && after.InlierRmse < 1e-9
                : result.AcceptedIterationCount == 0 && after.InlierRmse.Equals(before.InlierRmse));
        return (passed, Evidence(seed, result));
    }

    private static SurfacePoseRefinementResult Refine(
        IEnumerable<ThreeDPoint> scene, RigidSurfacePose seed, SurfacePoseRefinementOptions options) =>
        new DeterministicSurfacePoseRefinementTool().Execute(
            Samples(Points), Samples(scene), seed,
            new DeterministicRigidSurfacePoseSearchOptions
            {
                MinimumRotationXDegrees = -180, MaximumRotationXDegrees = 180, RotationStepXDegrees = 90,
                MinimumRotationYDegrees = -90, MaximumRotationYDegrees = 90, RotationStepYDegrees = 90,
                MinimumRotationZDegrees = -180, MaximumRotationZDegrees = 180, RotationStepZDegrees = 90,
                MinimumTranslationX = -100, MaximumTranslationX = 100,
                MinimumTranslationY = -100, MaximumTranslationY = 100,
                MinimumTranslationZ = -100, MaximumTranslationZ = 100,
                MaximumCorrespondenceDistance = 0.5,
                MinimumMatchedSampleCount = 4,
                MaximumCandidateCount = 100,
                RefinementOptions = options
            });

    private static bool ImprovesFullFit(SurfacePoseRefinementResult result) =>
        result.Improved && result.InitialCoverage.HasInlierRmse && result.Coverage.HasInlierRmse
        && result.Coverage.MatchedModelSampleCount >= result.InitialCoverage.MatchedModelSampleCount
        && result.Coverage.InlierRmse < result.InitialCoverage.InlierRmse;

    private static string Evidence(RigidSurfacePose seed, SurfacePoseRefinementResult result) =>
        $"support={result.InitialCoverage.MatchedModelSampleCount}->{result.Coverage.MatchedModelSampleCount}/{Points.Length};"
        + $"rmseMm={result.InitialCoverage.InlierRmse:R}->{result.Coverage.InlierRmse:R};stop={result.StopReason};sdkImproved={result.Improved};"
        + $"acceptedIterations={result.AcceptedIterationCount};initial={Pose(seed)};candidate={Pose(result.Pose)};"
        + $"reviewOnly=true;retain={(ImprovesFullFit(result) ? "candidate" : "initial")}";

    private static RigidSurfacePose ConstrainedSeed(double offset = 0.12)
    {
        // Known landmark bias leaves a residual against the independent scene.
        var pairs = Points.Take(4).Select(point =>
        {
            var p = Truth.Transform(point);
            return new ConstrainedBestFitRigidCorrespondence(point, new ThreeDPoint(p.X + offset, p.Y, p.Z));
        }).ToArray();
        var fit = new ConstrainedBestFitRigidAlignmentTool().Execute(pairs, new ConstrainedBestFitRigidAlignmentOptions
        {
            MaximumCorrespondenceCount = 4,
            MinimumNormalizedLineSpread = 1e-12,
            ArithmeticResidualWarning = 1e-9
        });
        if (!fit.Success || fit.Pose is not { } p)
        {
            throw new InvalidDataException(fit.Message);
        }

        return new RigidSurfacePose(
            p.M11, p.M12, p.M13, p.M21, p.M22, p.M23, p.M31, p.M32, p.M33,
            p.TranslationX, p.TranslationY, p.TranslationZ);
    }

    private static SurfacePoseRefinementOptions RefinementOptions(double? retainedFraction = null) =>
        new()
        {
            UseSpatiallyBalancedFit = true,
            MaximumIterations = 5,
            MinimumRmseImprovement = 1e-8,
            RetainedCorrespondenceFraction = retainedFraction,
            MinimumRetainedCorrespondenceCount = retainedFraction.HasValue ? 4 : null
        };

    private static SurfaceMatchSample[] Samples(IEnumerable<ThreeDPoint> points) =>
        points.Select((p, i) => new SurfaceMatchSample(i, p)).ToArray();

    private static string Pose(RigidSurfacePose p) =>
        FormattableString.Invariant($"[{p.M11:R},{p.M12:R},{p.M13:R},{p.M21:R},{p.M22:R},{p.M23:R},{p.M31:R},{p.M32:R},{p.M33:R},{p.TranslationX:R},{p.TranslationY:R},{p.TranslationZ:R}]");
}
