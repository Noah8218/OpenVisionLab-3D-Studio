using System.Text.Json;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

internal static class PathSectionExecution
{
    public const string Usage = "--path-sections <plan.json> --recipe <recipe> --report <new.json>";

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
        if (!options.TryGetValue("--path-sections", out var plan) || !options.TryGetValue("--recipe", out var recipe)
            || !options.TryGetValue("--report", out var report)) return InvalidUsage();
        try
        {
            PathSectionReport.Write(plan, recipe, report);
            Console.WriteLine("경로별 Profile 보고서 저장 완료");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or ArgumentException or NotSupportedException or OverflowException or InvalidOperationException)
        {
            Console.Error.WriteLine(ex is IOException or UnauthorizedAccessException
                ? "입력 읽기 또는 보고서 저장 실패" : "Profile 경로·원본·피치·폭·간격 확인 필요");
            return 1;
        }

        int InvalidUsage()
        {
            Console.Error.WriteLine($"Usage: OpenVisionLab.ThreeD.Runner {Usage}");
            return 2;
        }
    }
}
