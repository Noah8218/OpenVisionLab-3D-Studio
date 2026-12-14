using System.Globalization;
using System.Security.Cryptography;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Tools;

internal static class C3DSignedDeltaBackgroundSubtractionGoldenVerification
{
    public static int Run(string reportPath)
    {
        var fullReportPath = Path.GetFullPath(reportPath);
        var reportDirectory = Path.GetDirectoryName(fullReportPath) ?? Environment.CurrentDirectory;
        var fixtureDirectory = Path.Combine(reportDirectory, $"signed-delta-background-subtraction-{Guid.NewGuid():N}");
        Directory.CreateDirectory(fixtureDirectory);
        try
        {
            var checks = new[]
            {
                Check("direct-signed-delta-preserves-missing-and-sign", VerifyDirectSignedDelta),
                Check("finite-zero-remains-valid-not-missing", VerifyFiniteZero),
                Check("recipe-background-identity-fails-closed", () => VerifyStaleIdentity(fixtureDirectory)),
                Check("ordered-run-save-reopen-and-run-record-parity", () => VerifyOrderedParity(fixtureDirectory)),
                Check("same-file-distinct-entities-produce-zero", () => VerifySameFile(fixtureDirectory)),
                Check("swapped-inputs-reverse-sign-and-preserve-missing-mask", () => VerifySwappedInputs(fixtureDirectory)),
                Check("frame-mismatch-has-no-output", () => VerifyMetadataMismatch(fixtureDirectory, "frame")),
                Check("grid-size-mismatch-has-no-output", () => VerifyMetadataMismatch(fixtureDirectory, "grid-size")),
                Check("grid-origin-mismatch-has-no-output", () => VerifyMetadataMismatch(fixtureDirectory, "grid-origin")),
                Check("unit-mismatch-has-no-output", () => VerifyMetadataMismatch(fixtureDirectory, "unit")),
                Check("changed-background-bytes-fail-and-restored-bytes-reopen", () => VerifyBackgroundByteRecovery(fixtureDirectory))
            };
            var passed = checks.Count(item => item.Passed);
            var lines = new List<string>
            {
                $"C3DSignedDeltaBackgroundSubtractionGoldenVerification|{(passed == checks.Length ? "PASS" : "FAIL")}|cases={checks.Length}|passed={passed}|failed={checks.Length - passed}",
                $"Definition|tool={C3DSignedHeightDeltaRecipePolicy.ToolId}|subtraction={C3DSignedHeightDeltaRecipePolicy.SubtractionPolicyName}|missing={C3DSignedHeightDeltaRecipePolicy.MissingValuePolicyName}|zero={C3DSignedHeightDeltaRecipePolicy.ZeroDeltaPolicyName}|c3d-wire-zero=not-used",
            };
            lines.AddRange(checks.Select(item => $"Case|{item.Name}|{(item.Passed ? "PASS" : "FAIL")}|{item.Evidence}"));
            Directory.CreateDirectory(reportDirectory);
            File.WriteAllLines(fullReportPath, lines);
            Console.WriteLine($"C3D signed-delta background subtraction verification: {(passed == checks.Length ? "PASS" : "FAIL")} ({passed}/{checks.Length})");
            return passed == checks.Length ? 0 : 5;
        }
        finally
        {
            if (Directory.Exists(fixtureDirectory))
            {
                Directory.Delete(fixtureDirectory, true);
            }
        }
    }

    private static (bool Passed, string Evidence) VerifyDirectSignedDelta()
    {
        var current = C3DHeightFieldSnapshot.CreateForVerification(
            "current.signed.delta",
            3,
            2,
            [5d, 5d, double.NaN, 10d, 8d, 4d]);
        var background = C3DHeightFieldSnapshot.CreateForVerification(
            "background.signed.delta",
            3,
            2,
            [2d, 2d, 7d, double.NaN, 5d, 5d]);
        var evaluation = C3DHeightBackgroundSubtractionRule.EvaluateSignedDelta(
            new C3DHeightBackgroundSubtractionInput("step.signed.delta", current, background, "output.signed.delta"));
        var expected = new[] { 3d, 3d, double.NaN, double.NaN, 3d, -1d };
        var passed = evaluation.Result.Status == ResultStatus.Pass
            && evaluation.Output is { } output
            && output.TryValidate(out _)
            && output.MissingEitherSampleCount == 2
            && output.PairedValidSampleCount == 4
            && output.ZeroDeltaSampleCount == 0
            && output.PositiveDeltaSampleCount == 3
            && output.NegativeDeltaSampleCount == 1
            && SameValues(output.Values, expected)
            && output.CurrentSourceEntityId == current.EntityId
            && output.BackgroundEntityId == background.EntityId;
        return (passed, $"status={evaluation.Result.Status};hash={evaluation.Output?.ContentSha256};missing={evaluation.Output?.MissingEitherSampleCount};positive={evaluation.Output?.PositiveDeltaSampleCount};negative={evaluation.Output?.NegativeDeltaSampleCount}");
    }

    private static (bool Passed, string Evidence) VerifyFiniteZero()
    {
        var current = C3DHeightFieldSnapshot.CreateForVerification("current.signed.zero", 2, 1, [7d, 9d]);
        var background = C3DHeightFieldSnapshot.CreateForVerification("background.signed.zero", 2, 1, [7d, 4d]);
        var evaluation = C3DHeightBackgroundSubtractionRule.EvaluateSignedDelta(
            new C3DHeightBackgroundSubtractionInput("step.signed.zero", current, background, "output.signed.zero"));
        var passed = evaluation.Result.Status == ResultStatus.Pass
            && evaluation.Output is { } output
            && output.TryValidate(out _)
            && output.ZeroDeltaSampleCount == 1
            && output.MissingEitherSampleCount == 0
            && output.Values[0] == 0d
            && !double.IsNaN(output.Values[0]);
        return (passed, $"status={evaluation.Result.Status};zeroCount={evaluation.Output?.ZeroDeltaSampleCount};value0={evaluation.Output?.Values.FirstOrDefault():R};missing={evaluation.Output?.MissingEitherSampleCount}");
    }

    private static (bool Passed, string Evidence) VerifyStaleIdentity(string fixtureDirectory)
    {
        var current = C3DHeightFieldSnapshot.CreateForVerification("current.signed.stale", 2, 1, [5d, 6d]);
        var background = C3DHeightFieldSnapshot.CreateForVerification("background.signed.stale", 2, 1, [2d, 3d]);
        var currentPath = Path.Combine(fixtureDirectory, "stale-current.c3d");
        var backgroundPath = Path.Combine(fixtureDirectory, "stale-background.c3d");
        current.SaveC3D(currentPath);
        background.SaveC3D(backgroundPath);
        var recipe = CreateRecipe(current, background, currentPath, backgroundPath);
        var staleParameters = recipe.Steps[0].Parameters
            .Select(parameter => parameter.Name == C3DSignedHeightDeltaRecipePolicy.BackgroundContentSha256ParameterName
                ? parameter with { Value = new string('0', 64) }
                : parameter)
            .ToArray();
        var staleRecipe = recipe with { Steps = [recipe.Steps[0] with { Parameters = staleParameters }] };
        var result = ToolRecipeSignedDeltaBackgroundSubtractionExecution.Execute(staleRecipe, recipe.Steps[0].Id, current, fixtureDirectory);
        var passed = result.Result.Status == ResultStatus.Error
            && result.Output is null
            && (result.Result.Message.Contains("parameters", StringComparison.OrdinalIgnoreCase)
                || result.Result.Message.Contains("identity", StringComparison.OrdinalIgnoreCase));
        return (passed, $"status={result.Result.Status};message={result.Result.Message}");
    }

    private static (bool Passed, string Evidence) VerifyOrderedParity(string fixtureDirectory)
    {
        var current = C3DHeightFieldSnapshot.CreateForVerification("source.signed.ordered", 3, 2, [5d, 5d, double.NaN, 10d, 8d, 4d]);
        var background = C3DHeightFieldSnapshot.CreateForVerification("background.signed.ordered", 3, 2, [2d, 2d, 7d, double.NaN, 5d, 5d]);
        var currentPath = Path.Combine(fixtureDirectory, "current.c3d");
        var backgroundPath = Path.Combine(fixtureDirectory, "background.c3d");
        current.SaveC3D(currentPath);
        background.SaveC3D(backgroundPath);
        var recipe = CreateRecipe(current, background, Path.GetFileName(currentPath), Path.GetFileName(backgroundPath));
        var recipePath = Path.Combine(fixtureDirectory, "signed-delta.recipe.json");
        ToolRecipeDocumentStore.Save(recipePath, recipe);
        var reopened = ToolRecipeDocumentStore.Load(recipePath);
        var first = ToolRecipeOrderedGraphExecution.Execute(reopened, currentPath);
        var second = ToolRecipeOrderedGraphExecution.Execute(reopened, currentPath);
        var firstStep = first.Steps.SingleOrDefault(step => step.StepId == "step.signed.delta");
        var secondStep = second.Steps.SingleOrDefault(step => step.StepId == "step.signed.delta");
        var firstRecord = first.Status is ResultStatus.Pass or ResultStatus.Fail
            ? ToolRecipeOrderedGraphRunRecordProjection.Create(reopened, first).Single(step => step.Id == "step.signed.delta")
            : null;
        var passed = first.Status == ResultStatus.Pass
            && second.Status == ResultStatus.Pass
            && firstStep?.SignedDeltaBackgroundSubtraction is { } firstOutput
            && secondStep?.SignedDeltaBackgroundSubtraction is { } secondOutput
            && firstOutput.ContentSha256 == secondOutput.ContentSha256
            && firstStep.OutputContentSha256 == firstOutput.ContentSha256
            && firstRecord?.SignedDeltaBackgroundSubtraction?.ContentSha256 == firstOutput.ContentSha256
            && firstOutput.Values[0] == 3d
            && firstOutput.Values[2] is double value && double.IsNaN(value);
        return (passed, $"first={first.Status};second={second.Status};output={firstStep?.OutputContentSha256};record={firstRecord?.SignedDeltaBackgroundSubtraction?.ContentSha256};zero={firstStep?.SignedDeltaBackgroundSubtraction?.ZeroDeltaSampleCount};missing={firstStep?.SignedDeltaBackgroundSubtraction?.MissingEitherSampleCount}");
    }

    private static (bool Passed, string Evidence) VerifySameFile(string fixtureDirectory)
    {
        var fixture = C3DHeightFieldSnapshot.CreateForVerification("current.same-file", 2, 2, [5d, double.NaN, 9d, 7d]);
        var path = Path.Combine(fixtureDirectory, "same-file.c3d");
        fixture.SaveC3D(path);
        var current = Reopen(path, fixture.EntityId, fixture);
        var background = Reopen(path, "background.same-file", fixture);
        var recipe = CreateRecipe(current, background, path, path);
        var evaluation = ToolRecipeSignedDeltaBackgroundSubtractionExecution.Execute(recipe, recipe.Steps[0].Id);
        var unchanged = FileSha256(path) == fixture.ContentSha256;
        var passed = current.EntityId != background.EntityId
            && unchanged
            && MatchesDelta(evaluation, current, background, [0d, double.NaN, 0d, 0d], (3, 3, 3, 1, 0, 0, 3));
        return (passed, $"current={current.EntityId};background={background.EntityId};sourceSha256={fixture.ContentSha256};sourceUnchanged={unchanged};{Describe(evaluation)}");
    }

    private static (bool Passed, string Evidence) VerifySwappedInputs(string fixtureDirectory)
    {
        double[] currentValues = [11d, 4d, 8d, double.NaN, 6d, double.NaN, 12d, 2d];
        double[] backgroundValues = [7d, 9d, 8d, 3d, double.NaN, double.NaN, 10d, double.NaN];
        var currentFixture = C3DHeightFieldSnapshot.CreateForVerification("current.swap", 4, 2, currentValues);
        var backgroundFixture = C3DHeightFieldSnapshot.CreateForVerification("background.swap", 4, 2, backgroundValues);
        var currentPath = Path.Combine(fixtureDirectory, "swap-current.c3d");
        var backgroundPath = Path.Combine(fixtureDirectory, "swap-background.c3d");
        currentFixture.SaveC3D(currentPath);
        backgroundFixture.SaveC3D(backgroundPath);
        var current = Reopen(currentPath, currentFixture.EntityId, currentFixture);
        var background = Reopen(backgroundPath, backgroundFixture.EntityId, backgroundFixture);
        var forward = C3DHeightBackgroundSubtractionRule.EvaluateSignedDelta(
            new C3DHeightBackgroundSubtractionInput("step.swap.forward", current, background, "output.swap.forward"));
        var reverse = C3DHeightBackgroundSubtractionRule.EvaluateSignedDelta(
            new C3DHeightBackgroundSubtractionInput("step.swap.reverse", background, current, "output.swap.reverse"));
        var unchanged = SameValues(current.Values.ToArray(), currentValues)
            && SameValues(background.Values.ToArray(), backgroundValues)
            && FileSha256(currentPath) == currentFixture.ContentSha256
            && FileSha256(backgroundPath) == backgroundFixture.ContentSha256;
        var passed = unchanged
            && MatchesDelta(forward, current, background, [4d, -5d, 0d, double.NaN, double.NaN, double.NaN, 2d, double.NaN],
                (6, 5, 4, 4, 2, 1, 1))
            && MatchesDelta(reverse, background, current, [-4d, 5d, 0d, double.NaN, double.NaN, double.NaN, -2d, double.NaN],
                (5, 6, 4, 4, 1, 2, 1));
        return (passed, $"currentSha256={currentFixture.ContentSha256};backgroundSha256={backgroundFixture.ContentSha256};sourcesUnchanged={unchanged};forward={Describe(forward)};reverse={Describe(reverse)}");
    }

    private static (bool Passed, string Evidence) VerifyMetadataMismatch(string fixtureDirectory, string mismatch)
    {
        var current = C3DHeightFieldSnapshot.CreateForVerification("current.metadata", 2, 1, [5d, 6d]);
        var background = mismatch switch
        {
            "frame" => C3DHeightFieldSnapshot.CreateForVerification("background.frame", 2, 1, [2d, 3d], frameId: "frame.other"),
            "grid-size" => C3DHeightFieldSnapshot.CreateForVerification("background.grid-size", 1, 2, [2d, 3d]),
            "grid-origin" => CreateOffsetBackground(fixtureDirectory),
            "unit" => C3DHeightFieldSnapshot.CreateForVerification("background.unit", 2, 1, [2d, 3d], unit: "mm"),
            _ => throw new ArgumentOutOfRangeException(nameof(mismatch))
        };
        var evaluation = C3DHeightBackgroundSubtractionRule.EvaluateSignedDelta(
            new C3DHeightBackgroundSubtractionInput($"step.{mismatch}", current, background, $"output.{mismatch}"));
        var noOutput = evaluation.Output is null;
        var passed = evaluation.Result.Status == ResultStatus.Error && noOutput;
        return (passed, $"status={evaluation.Result.Status};noOutput={noOutput};"
            + $"currentGrid={current.Width}x{current.Height}@({current.GridOriginColumn},{current.GridOriginRow});"
            + $"backgroundGrid={background.Width}x{background.Height}@({background.GridOriginColumn},{background.GridOriginRow});"
            + $"currentUnit={current.Unit};backgroundUnit={background.Unit};currentFrame={current.FrameId};backgroundFrame={background.FrameId};"
            + $"message={evaluation.Result.Message}");
    }

    private static C3DHeightFieldSnapshot CreateOffsetBackground(string fixtureDirectory)
    {
        var background = C3DHeightFieldSnapshot.CreateForVerification("background.grid-origin", 2, 1, [2d, 3d]);
        var path = Path.Combine(fixtureDirectory, "origin-background.c3d");
        background.SaveC3D(path);
        return C3DHeightFieldSnapshot.LoadDerivedVerified(
            path, background.EntityId, background.Unit, background.FrameId, background.ByteLength,
            background.ContentSha256, background.RootSourceSha256, background.Width, background.Height,
            expectedGridOriginColumn: 1, expectedGridOriginRow: 0, provenance: "verification:offset-grid");
    }

    private static (bool Passed, string Evidence) VerifyBackgroundByteRecovery(string fixtureDirectory)
    {
        var current = C3DHeightFieldSnapshot.CreateForVerification("current.restored", 2, 1, [5d, 6d]);
        var background = C3DHeightFieldSnapshot.CreateForVerification("background.restored", 2, 1, [2d, 3d]);
        var currentPath = Path.Combine(fixtureDirectory, "recovery-current.c3d");
        var backgroundPath = Path.Combine(fixtureDirectory, "recovery-background.c3d");
        current.SaveC3D(currentPath);
        background.SaveC3D(backgroundPath);
        var recipe = CreateRecipe(current, background, Path.GetFileName(currentPath), Path.GetFileName(backgroundPath));
        var recipePath = Path.Combine(fixtureDirectory, "recovery.recipe.json");
        ToolRecipeDocumentStore.Save(recipePath, recipe);
        var originalBytes = File.ReadAllBytes(backgroundPath);
        var changed = C3DHeightFieldSnapshot.CreateForVerification("background.changed", 2, 1, [2d, 4d]);
        changed.SaveC3D(backgroundPath);
        var changedSha256 = FileSha256(backgroundPath);
        var rejected = ToolRecipeSignedDeltaBackgroundSubtractionExecution.Execute(
            ToolRecipeDocumentStore.Load(recipePath), recipe.Steps[0].Id, recipeDirectory: fixtureDirectory);
        var rejectedWithoutOutput = rejected.Result.Status == ResultStatus.Error
            && rejected.Output is null
            && rejected.Result.Message.Contains("byte identity", StringComparison.Ordinal)
            && FileSha256(backgroundPath) == changedSha256;

        File.WriteAllBytes(backgroundPath, originalBytes);
        var reopenedBackground = Reopen(backgroundPath, background.EntityId, background);
        var restoredSha256 = FileSha256(backgroundPath);
        var recovered = ToolRecipeSignedDeltaBackgroundSubtractionExecution.Execute(
            ToolRecipeDocumentStore.Load(recipePath), recipe.Steps[0].Id, recipeDirectory: fixtureDirectory);
        var unchanged = FileSha256(currentPath) == current.ContentSha256
            && FileSha256(backgroundPath) == background.ContentSha256;
        var passed = changed.ByteLength == background.ByteLength
            && changedSha256 != background.ContentSha256
            && rejectedWithoutOutput
            && restoredSha256 == background.ContentSha256
            && unchanged
            && SameValues(reopenedBackground.Values.ToArray(), [2d, 3d])
            && MatchesDelta(recovered, current, background, [3d, 3d], (2, 2, 2, 0, 2, 0, 0));
        return (passed, $"rejected={rejected.Result.Status};noOutput={rejected.Output is null};message={rejected.Result.Message};"
            + $"expectedSha256={background.ContentSha256};changedSha256={changedSha256};restoredSha256={restoredSha256};"
            + $"sourcesUnchangedAfterRecovery={unchanged};recovered={Describe(recovered)}");
    }

    private static bool MatchesDelta(
        C3DSignedHeightDeltaEvaluation evaluation,
        C3DHeightFieldSnapshot current,
        C3DHeightFieldSnapshot background,
        IReadOnlyList<double> expectedValues,
        (int Current, int Background, int Paired, int Missing, int Positive, int Negative, int Zero) expectedCounts) =>
        evaluation.Result.Status == ResultStatus.Pass
        && evaluation.Output is { } output
        && output.TryValidate(out _)
        && output.CurrentSourceEntityId == current.EntityId
        && output.BackgroundEntityId == background.EntityId
        && SameValues(output.Values, expectedValues)
        && (output.CurrentValidSampleCount, output.BackgroundValidSampleCount, output.PairedValidSampleCount,
            output.MissingEitherSampleCount, output.PositiveDeltaSampleCount, output.NegativeDeltaSampleCount,
            output.ZeroDeltaSampleCount) == expectedCounts;

    private static string Describe(C3DSignedHeightDeltaEvaluation evaluation)
    {
        if (evaluation.Output is not { } output)
        {
            return $"status={evaluation.Result.Status};message={evaluation.Result.Message}";
        }

        var values = string.Join(",", output.Values.Select(value => value.ToString("R", CultureInfo.InvariantCulture)));
        return $"status={evaluation.Result.Status};values=[{values}];currentValid={output.CurrentValidSampleCount};"
            + $"backgroundValid={output.BackgroundValidSampleCount};paired={output.PairedValidSampleCount};"
            + $"missing={output.MissingEitherSampleCount};positive={output.PositiveDeltaSampleCount};"
            + $"negative={output.NegativeDeltaSampleCount};zero={output.ZeroDeltaSampleCount}";
    }

    private static C3DHeightFieldSnapshot Reopen(string path, string entityId, C3DHeightFieldSnapshot expected) =>
        C3DHeightFieldSnapshot.LoadVerified(
            path, entityId, expected.Unit, expected.FrameId, expected.ByteLength,
            expected.ContentSha256, expected.Width, expected.Height);

    private static string FileSha256(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static ToolRecipeDocument CreateRecipe(
        C3DHeightFieldSnapshot current,
        C3DHeightFieldSnapshot background,
        string currentPath,
        string backgroundPath)
    {
        var source = new ToolRecipeSource(
            current.EntityId,
            "Signed Delta Source",
            "C3D",
            current.Unit,
            current.FrameId,
            currentPath,
            current.ByteLength,
            current.ContentSha256,
            current.Width,
            current.Height);
        var reference = new C3DSignedHeightDeltaReference(
            backgroundPath,
            background.EntityId,
            background.ByteLength,
            background.ContentSha256,
            background.Width,
            background.Height,
            background.Unit,
            background.FrameId);
        return new ToolRecipeDocument(
            ToolRecipeDocument.CurrentSchemaVersion,
            "Signed Delta Background Subtraction",
            source,
            [],
            [new ToolRecipeStep(
                "step.signed.delta",
                C3DSignedHeightDeltaRecipePolicy.ToolId,
                "Signed Delta Background Subtraction",
                1,
                [current.EntityId],
                "output.signed.delta",
                C3DSignedHeightDeltaRecipePolicy.ToParameters(reference))]);
    }

    private static (string Name, bool Passed, string Evidence) Check(
        string name,
        Func<(bool Passed, string Evidence)> check)
    {
        try
        {
            var result = check();
            return (name, result.Passed, result.Evidence);
        }
        catch (Exception exception)
        {
            return (name, false, $"exception={exception.GetType().Name}:{exception.Message}");
        }
    }

    private static bool SameValues(IReadOnlyList<double> actual, IReadOnlyList<double> expected)
    {
        if (actual.Count != expected.Count) return false;
        for (var index = 0; index < actual.Count; index++)
        {
            if (double.IsNaN(actual[index]) || double.IsNaN(expected[index]))
            {
                if (!double.IsNaN(actual[index]) || !double.IsNaN(expected[index])) return false;
            }
            else if (actual[index] != expected[index])
            {
                return false;
            }
        }

        return true;
    }
}
