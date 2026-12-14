using System.Text.Json;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

internal static class SignedRegionExecution
{
    public const string Usage = "--signed-regions <plan.json> --signed-delta <map.sdelta.json> [--truth <labels.json>] --report <new.json>";

    public static int Run(string[] args)
    {
        if (args.Length is not (6 or 8)) return InvalidUsage();
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i += 2)
        {
            var value = args[i + 1];
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal)
                || !options.TryAdd(args[i], value)) return InvalidUsage();
        }
        options.Remove("--truth", out var truth);
        if (options.Count != 3 || !options.TryGetValue("--signed-regions", out var plan)
            || !options.TryGetValue("--signed-delta", out var sidecar) || !options.TryGetValue("--report", out var output))
            return InvalidUsage();
        try
        {
            SignedRegionReport.Write(plan, sidecar, truth, output);
            Console.WriteLine("표면 편차 개체 보고서 저장 완료");
            return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException
            or ArgumentException or InvalidOperationException or NotSupportedException or OverflowException)
        {
            Console.Error.WriteLine(e switch
            {
                IOException or UnauthorizedAccessException => "입력 읽기 또는 보고서 저장 실패",
                JsonException => "편차 맵·정답 또는 측정 계획 형식 오류",
                _ => "편차 맵·정답·측정 조건 확인 필요"
            });
            return 1;
        }

        int InvalidUsage()
        {
            Console.Error.WriteLine($"Usage: OpenVisionLab.ThreeD.Runner {Usage}");
            return 2;
        }
    }
}
