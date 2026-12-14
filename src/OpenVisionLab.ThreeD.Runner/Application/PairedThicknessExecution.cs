using System.Text.Json;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

internal static class PairedThicknessExecution
{
    public const string Usage = "--paired-thickness <plan.json> --registration <binding.json> --front <front.C3D> --back <back.C3D> --report <new.json>";

    public static int Run(string[] args)
    {
        if (args.Length != 10) return InvalidUsage();
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i += 2)
        {
            var value = args[i + 1];
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal)
                || !options.TryAdd(args[i], value)) return InvalidUsage();
        }
        if (!options.TryGetValue("--paired-thickness", out var plan) || !options.TryGetValue("--registration", out var registration)
            || !options.TryGetValue("--front", out var front) || !options.TryGetValue("--back", out var back)
            || !options.TryGetValue("--report", out var report)) return InvalidUsage();
        try
        {
            PairedThicknessReport.Write(plan, registration, front, back, report);
            Console.WriteLine("양면 두께 보고서 저장 완료");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or ArgumentException or NotSupportedException or OverflowException or InvalidOperationException)
        {
            Console.Error.WriteLine(ex is IOException or UnauthorizedAccessException
                ? "입력 읽기 또는 보고서 저장 실패" : "양면 원본·시편·좌표계·Calibration·측정 조건 확인 필요");
            return 1;
        }

        int InvalidUsage()
        {
            Console.Error.WriteLine($"Usage: OpenVisionLab.ThreeD.Runner {Usage}");
            return 2;
        }
    }
}
