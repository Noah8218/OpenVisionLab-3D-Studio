using System.Text.Json;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

internal static class ApertureExecution
{
    public const string Usage = "--aperture <plan.json> --grid-plan <grid.json> --recipe <recipe> --observations <points.json> --report <new.json>";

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
        if (!options.TryGetValue("--aperture", out var plan) || !options.TryGetValue("--grid-plan", out var grid)
            || !options.TryGetValue("--recipe", out var recipe) || !options.TryGetValue("--observations", out var observations)
            || !options.TryGetValue("--report", out var report)) return InvalidUsage();
        try
        {
            ApertureReport.Write(plan, grid, recipe, observations, report);
            Console.WriteLine("비아·개구 깊이 보고서 저장 완료");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or ArgumentException or NotSupportedException or OverflowException or InvalidOperationException)
        {
            Console.Error.WriteLine(ex switch
            {
                IOException or UnauthorizedAccessException => "입력 읽기 또는 보고서 저장 실패",
                JsonException => "배열·관측점 또는 개구 측정 계획 형식 오류",
                _ => "원본·배열 위치·바닥 관측 영역과 개구 측정 조건 확인 필요"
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
