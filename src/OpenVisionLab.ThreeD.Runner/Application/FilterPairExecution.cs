using System.Text.Json;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

internal static class FilterPairExecution
{
    private const string Recipes = "--raw-recipe <raw.json> --filtered-recipe <filtered.json> [--outlier-recipe <removal.json>]";
    public const string TemplateUsage = "--filter-pair-template <records-dir> " + Recipes + " --step <stepId> --output <new.html|new.json>";
    public const string Usage = "--compare-filter-results <manifest.json> --records <records-dir> " + Recipes
        + " [--locate-filter-source <original.c3d> ...] --report <new.html>";

    public static int Run(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sources = new List<string>();
        for (var i = 0; i < args.Length; i += 2)
        {
            if (i + 1 == args.Length || string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                return InvalidUsage();
            if (args[i].Equals("--locate-filter-source", StringComparison.OrdinalIgnoreCase))
                sources.Add(args[i + 1]);
            else if (!options.TryAdd(args[i], args[i + 1]))
                return InvalidUsage();
        }

        if (!options.Remove("--raw-recipe", out var raw) || !options.Remove("--filtered-recipe", out var filtered))
            return InvalidUsage();
        options.Remove("--outlier-recipe", out var outlier);
        try
        {
            if (options.Remove("--filter-pair-template", out var folder))
            {
                if (sources.Count != 0 || options.Count != 2 || !options.TryGetValue("--step", out var step) || !options.TryGetValue("--output", out var output))
                    return InvalidUsage();
                FilterPairReport.CreateTemplate(folder, raw, filtered, outlier, step, output);
                Console.WriteLine("라벨 입력표 저장");
            }
            else
            {
                if (options.Count != 3 || !options.TryGetValue("--compare-filter-results", out var manifest)
                    || !options.TryGetValue("--records", out var records) || !options.TryGetValue("--report", out var report))
                    return InvalidUsage();
                FilterPairReport.CompareWithSources(records, raw, filtered, outlier, manifest, sources, report);
                Console.WriteLine("필터 전후 비교 보고서 저장 완료");
            }
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException
            or InvalidOperationException or ArgumentException or OverflowException or NotSupportedException)
        {
            Console.Error.WriteLine(ex switch
            {
                IOException or UnauthorizedAccessException => "입력 읽기 또는 새 파일 저장 실패",
                JsonException => "검사 기록·레시피·라벨 형식 오류",
                _ => "필터 전후 검사 기록, 측정 조건 또는 정답 불일치"
            });
            return 1;
        }
    }

    private static int InvalidUsage()
    {
        Console.Error.WriteLine($"Usage: {TemplateUsage}{Environment.NewLine}   or: {Usage}");
        return 2;
    }
}
