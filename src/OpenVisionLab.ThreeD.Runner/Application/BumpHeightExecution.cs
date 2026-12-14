using System.Text.Json;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

internal static class BumpHeightExecution
{
    public const string Usage = "--bump-height <plan.json> --grid-plan <grid.json> --recipe <recipe> --observations <observations.json> --report <new.html|new.json>";
    public const string ContourUsage = "--bump-contour <plan.json> --grid-plan <grid.json> --recipe <recipe> --observations <observations.json> --report <new.html|new.json>";

    public static int Run(string[] args)
    {
        var contour = args.Contains("--bump-contour", StringComparer.OrdinalIgnoreCase);
        if (contour && args.Contains("--bump-height", StringComparer.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("Use --bump-height or --bump-contour, one command at a time.");
            return 2;
        }
        if (args.Length != 10) return InvalidUsage();
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i += 2)
        {
            var value = args[i + 1];
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal)
                || !options.TryAdd(args[i], value)) return InvalidUsage();
        }
        if (!options.TryGetValue(contour ? "--bump-contour" : "--bump-height", out var plan) || !options.TryGetValue("--grid-plan", out var grid)
            || !options.TryGetValue("--recipe", out var recipe) || !options.TryGetValue("--observations", out var observations)
            || !options.TryGetValue("--report", out var report)) return InvalidUsage();

        try
        {
            if (contour)
                BumpContourReport.Write(plan, grid, recipe, observations, report);
            else
                BumpHeightReport.Write(plan, grid, recipe, observations, report);
            Console.WriteLine(contour ? "범프 윤곽 보고서 저장 완료" : "범프 높이 보고서 저장 완료");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or ArgumentException or NotSupportedException or OverflowException or InvalidOperationException)
        {
            Console.Error.WriteLine(ex switch
            {
                IOException or UnauthorizedAccessException => "입력 읽기 또는 보고서 저장 실패",
                JsonException => "배열·관측 자료 또는 범프 측정 계획 형식 오류",
                _ => "원본·배열 위치·관측 ID와 범프 측정 조건 확인 필요"
            });
            return 1;
        }

        int InvalidUsage()
        {
            Console.Error.WriteLine($"Usage: OpenVisionLab.ThreeD.Runner {(contour ? ContourUsage : Usage)}");
            return 2;
        }
    }
}
