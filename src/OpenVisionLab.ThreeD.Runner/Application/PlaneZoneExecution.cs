using System.Text.Json;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

internal static class PlaneZoneExecution
{
    public const string Usage = "--plane-zone <plan.json> --points <points.json> --report <new.json>";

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
        if (!options.TryGetValue("--plane-zone", out var plan) || !options.TryGetValue("--points", out var points)
            || !options.TryGetValue("--report", out var report)) return InvalidUsage();

        try
        {
            PlaneZoneReport.Write(plan, points, report);
            Console.WriteLine("최소영역 평탄도·평행도 보고서 저장 완료");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or ArgumentException or InvalidOperationException or NotSupportedException or OverflowException)
        {
            Console.Error.WriteLine(ex switch
            {
                IOException or UnauthorizedAccessException => "입력 또는 저장 경로 오류",
                JsonException => "XYZ 또는 기준면 계획 형식 오류",
                _ => "XYZ 원본·단위·기준면 방향과 측정점 배치 확인 필요"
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
