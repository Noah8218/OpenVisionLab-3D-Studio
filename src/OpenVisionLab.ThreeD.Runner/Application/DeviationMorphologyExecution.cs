using System.Text.Json;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

internal static class DeviationMorphologyExecution
{
    public const string Usage = "--deviation-morphology <plan.json> --region-plan <regions.json> --signed-delta <map.sdelta.json> [--class-truth <labels.json> --truth-sha256 <hash>] --report <new.json>";

    public static int Run(string[] args)
    {
        if (args.Length is not (8 or 12)) return InvalidUsage();
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i += 2)
        {
            var value = args[i + 1];
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal)
                || !options.TryAdd(args[i], value)) return InvalidUsage();
        }
        if (options.Remove("--class-truth", out var truth) != options.Remove("--truth-sha256", out var sha)
            || options.Count != 4) return InvalidUsage();
        if (!options.TryGetValue("--deviation-morphology", out var plan) || !options.TryGetValue("--region-plan", out var regions)
            || !options.TryGetValue("--signed-delta", out var sidecar) || !options.TryGetValue("--report", out var output))
            return InvalidUsage();
        try
        {
            DeviationMorphologyReport.Write(plan, regions, sidecar, output, truth, sha);
            Console.WriteLine("표면 결함 분류 보고서 저장 완료");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or ArgumentException or NotSupportedException or OverflowException or InvalidOperationException)
        {
            Console.Error.WriteLine(ex is IOException or UnauthorizedAccessException
                ? "입력 읽기 또는 보고서 저장 실패" : "편차 맵·개체 검출·분류 조건 확인 필요");
            return 1;
        }

        int InvalidUsage()
        {
            Console.Error.WriteLine($"Usage: OpenVisionLab.ThreeD.Runner {Usage}");
            return 2;
        }
    }
}
