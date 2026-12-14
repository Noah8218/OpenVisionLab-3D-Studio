using System.Text.Json;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

internal static class SeededComponentExecution
{
    public const string Usage = "--seeded-components <plan.json> --grid-plan <grid.json> --recipe <recipe> --observations <points.json> --delta <signed.sdelta.json> --report <new.json>";

    public static int Run(string[] args)
    {
        if (args.Length != 12) return InvalidUsage();
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i += 2)
        {
            var value = args[i + 1];
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal)
                || !options.TryAdd(args[i], value)) return InvalidUsage();
        }
        if (!options.TryGetValue("--seeded-components", out var plan) || !options.TryGetValue("--grid-plan", out var grid)
            || !options.TryGetValue("--recipe", out var recipe) || !options.TryGetValue("--observations", out var points)
            || !options.TryGetValue("--delta", out var delta) || !options.TryGetValue("--report", out var report)) return InvalidUsage();

        try
        {
            SeededComponentReport.Write(plan, grid, recipe, points, delta, report);
            Console.WriteLine("영역 분리·브리지·체적 보고서 저장 완료");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or ArgumentException or NotSupportedException or OverflowException or InvalidOperationException)
        {
            Console.Error.WriteLine(ex switch
            {
                IOException or UnauthorizedAccessException => "입력 읽기 또는 보고서 저장 실패",
                JsonException => "배열·관측 자료 또는 영역 분리 계획 형식 오류",
                _ => "원본·높이 차이·영역 위치와 브리지 측정 조건 확인 필요"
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
