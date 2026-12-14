using System.Text.Json;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

internal static class RoundFeatureFitExecution
{
    public const string Usage = "--round-fit <plan.json> --points <points.json> --report <new.json>";

    public static int Run(string[] args)
    {
        if (args.Length != 6) return InvalidUsage();
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i += 2)
        {
            var value = args[i + 1];
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal)
                || !options.TryAdd(args[i], value)) return InvalidUsage();
        }
        if (!options.TryGetValue("--round-fit", out var plan) || !options.TryGetValue("--points", out var points)
            || !options.TryGetValue("--report", out var output)) return InvalidUsage();
        try
        {
            RoundFeatureFitReport.Write(plan, points, output);
            Console.WriteLine("원·구 피팅 보고서 저장 완료");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or ArgumentException or NotSupportedException or OverflowException or InvalidOperationException)
        {
            Console.Error.WriteLine(ex is IOException or UnauthorizedAccessException
                ? "입력 읽기 또는 보고서 저장 실패" : "XYZ 원본·단위·좌표계·선택점과 피팅 조건 확인 필요");
            return 1;
        }

        int InvalidUsage()
        {
            Console.Error.WriteLine($"Usage: OpenVisionLab.ThreeD.Runner {Usage}");
            return 2;
        }
    }
}
