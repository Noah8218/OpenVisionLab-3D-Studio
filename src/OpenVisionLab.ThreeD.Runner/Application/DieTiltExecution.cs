using System.Text.Json;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

internal static class DieTiltExecution
{
    public const string Usage = "--die-tilt <plan.json> --points <points.json> --report <new.json>";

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
        if (!options.TryGetValue("--die-tilt", out var plan) || !options.TryGetValue("--points", out var points)
            || !options.TryGetValue("--report", out var report)) return InvalidUsage();

        try
        {
            DieTiltReport.Write(plan, points, report);
            Console.WriteLine("다이 기울기·단차 보고서 저장 완료");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or ArgumentException or NotSupportedException or OverflowException or InvalidOperationException)
        {
            Console.Error.WriteLine(ex switch
            {
                IOException or UnauthorizedAccessException => "입력 읽기 또는 보고서 저장 실패",
                JsonException => "XYZ 또는 단차 계획 형식 오류",
                _ => "XYZ 원본·단위·좌표계와 기판·다이 기준점 확인 필요"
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
