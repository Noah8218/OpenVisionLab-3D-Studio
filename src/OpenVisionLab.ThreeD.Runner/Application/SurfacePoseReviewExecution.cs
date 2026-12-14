using System.Globalization;
using System.Text.Json;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

internal static class SurfacePoseReviewExecution
{
    public const string Usage = "--review-surface-pose <execution.json> --surface-match-model <model.json> --surface-match-scene <scene.json> [--retain-fraction <fraction>] [--pose-truth <truth.json> [--recipe <recipe>]] --report <new.html|truth-result.json>";

    public static int Run(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1])
                || args[i + 1].StartsWith("--", StringComparison.Ordinal) || !options.TryAdd(args[i], args[i + 1]))
                return InvalidUsage();
        }

        double? retain = null;
        if (options.Remove("--retain-fraction", out var fraction))
        {
            if (!double.TryParse(fraction, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                || !double.IsFinite(number) || number <= 0 || number > 1)
                return InvalidUsage();
            retain = number;
        }

        options.Remove("--pose-truth", out var truth);
        options.Remove("--recipe", out var recipe);
        if (options.Count != 4 || truth is null && recipe is not null || !options.TryGetValue("--review-surface-pose", out var execution)
            || !options.TryGetValue("--surface-match-model", out var model)
            || !options.TryGetValue("--surface-match-scene", out var scene)
            || !options.TryGetValue("--report", out var path)
            || !path.EndsWith(truth is null ? ".html" : ".json", StringComparison.OrdinalIgnoreCase))
            return InvalidUsage();

        try
        {
            if (File.Exists(path))
                throw new IOException();
            if (truth is not null)
                SurfacePoseReviewReport.WriteTruth(path, model, scene, execution, retain, truth, recipe);
            else
                SurfacePoseReviewReport.Write(path, SurfaceModelArtifactStore.Load(model), PreparedSceneArtifactStore.Load(scene),
                    SurfaceMatchExecutionArtifactStore.Load(execution), retain);
            Console.WriteLine("3D 정렬 보정안 비교 보고서 저장 완료 · 보정안 미적용");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException
            or JsonException or InvalidOperationException or OverflowException or NotSupportedException)
        {
            Console.Error.WriteLine(ex is IOException or UnauthorizedAccessException
                ? "입력 읽기 또는 새 보고서 저장 실패"
                : "모델·장면·실행 기록 불일치 또는 정밀화 조건 오류");
            return 1;
        }
    }

    private static int InvalidUsage()
    {
        Console.Error.WriteLine($"Usage: OpenVisionLab.ThreeD.Runner {Usage} (0 < fraction <= 1)");
        return 2;
    }
}
