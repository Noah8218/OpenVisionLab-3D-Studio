using System.Globalization;
using System.Text.Json;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

internal static class CrossedStudyExecution
{
    public const string CreateUsage = "--msa-plan <new.csv> --operators <op1,op2> --parts <part1,part2> --repeats <count> [--days <yyyy-MM-dd,yyyy-MM-dd> --remounts <count>]";
    public const string ReviewUsage = "--msa-review <plan.csv> --study <study.json> --report <new.html>";

    public static int Run(string[] args)
    {
        var create = args.Contains("--msa-plan", StringComparer.OrdinalIgnoreCase);
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (create ? args.Length is not (8 or 12) : args.Length != 6) return Usage();
        for (var i = 0; i < args.Length; i += 2)
        {
            if (string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal)
                || !options.TryAdd(args[i], args[i + 1])) return Usage();
        }
        try
        {
            if (create)
            {
                if (!options.TryGetValue("--msa-plan", out var file) || !file.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)
                    || !options.TryGetValue("--operators", out var operators) || !options.TryGetValue("--parts", out var parts)
                    || !options.TryGetValue("--repeats", out var count)
                    || !int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out var repeats)) return Usage();
                var operatorCodes = operators.Split(',', StringSplitOptions.TrimEntries);
                var partCodes = parts.Split(',', StringSplitOptions.TrimEntries);
                if (options.Count == 4)
                    CrossedThicknessStudy.Create(file, operatorCodes, partCodes, repeats);
                else if (options.TryGetValue("--days", out var days) && options.TryGetValue("--remounts", out var mountCount)
                    && int.TryParse(mountCount, NumberStyles.None, CultureInfo.InvariantCulture, out var remounts))
                    CrossedThicknessStudy.CreateVariancePlan(file, operatorCodes, partCodes,
                        days.Split(',', StringSplitOptions.TrimEntries), remounts, repeats);
                else
                    return Usage();
                Console.WriteLine("측정 순서표 저장 완료");
            }
            else
            {
                if (!options.TryGetValue("--msa-review", out var plan) || !options.TryGetValue("--study", out var study)
                    || !options.TryGetValue("--report", out var output) || !output.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
                    return Usage();
                CrossedThicknessStudy.Review(plan, study, output);
                Console.WriteLine("반복 측정 보고서 저장 완료");
            }
            return 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException
            or FormatException or ArgumentException or NotSupportedException or OverflowException)
        {
            Console.Error.WriteLine(ex switch
            {
                FormatException => ex.Message,
                IOException or UnauthorizedAccessException => "측정 자료 읽기 또는 새 파일 저장 실패",
                _ => "반복 측정 자료 또는 원본 불일치"
            });
            return 1;
        }

        int Usage()
        {
            Console.Error.WriteLine($"Usage: OpenVisionLab.ThreeD.Runner {(create ? CreateUsage : ReviewUsage)}");
            return 2;
        }
    }
}
