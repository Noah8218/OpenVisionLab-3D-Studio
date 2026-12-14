using System.Text.Json;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

internal static class GridIndexExecution
{
    public const string Usage = "--grid-index <plan.json> --recipe <recipe> --observations <observations.json> --report <new.html|new.csv>";

    public static int Run(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i + 1 < args.Length; i += 2)
        {
            if (string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal)
                || !options.TryAdd(args[i], args[i + 1]))
                break;
        }
        if (args.Length != 8 || !options.TryGetValue("--grid-index", out var plan)
            || !options.TryGetValue("--recipe", out var recipe) || !options.TryGetValue("--observations", out var observations)
            || !options.TryGetValue("--report", out var output))
        {
            Console.Error.WriteLine($"OpenVisionLab.ThreeD.Runner {Usage}");
            return 2;
        }

        try
        {
            GridIndexReport.Write(plan, recipe, observations, output);
            Console.WriteLine("배열 위치 대조 보고서 저장 완료");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or JsonException or InvalidOperationException or NotSupportedException or OverflowException)
        {
            Console.Error.WriteLine(ex is InvalidDataException ? ex.Message : "배열 설정·관측 자료 또는 저장 경로 확인 필요");
            return 1;
        }
    }
}
