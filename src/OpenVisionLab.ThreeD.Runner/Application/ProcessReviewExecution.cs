using System.Globalization;
using System.Text.Json;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

internal static class ProcessReviewExecution
{
    public const string BaselineUsage = "--process-baseline <records-dir> --recipe <recipe.json> --step <id> --metric <name> [--lsl <value>] [--usl <value>] [--max-gap-seconds <seconds>] --output <new.json>";
    public const string Usage = "--process-review <baseline.json> --baseline-records <dir> --records <later-dir> --recipe <recipe.json> [--process-study <study.json> --study-sha256 <hash>] --report <new.html|study-result.json>";

    public static int Run(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i += 2)
        {
            if (i + 1 == args.Length || string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal)
                || !options.TryAdd(args[i], args[i + 1]))
                return InvalidUsage();
        }

        if (!options.Remove("--recipe", out var recipe)) return InvalidUsage();
        try
        {
            if (options.Remove("--process-baseline", out var directory))
            {
                var lower = Number("--lsl");
                var upper = Number("--usl");
                var gap = Number("--max-gap-seconds");
                if (options.Count != 3 || !options.TryGetValue("--step", out var step) || !options.TryGetValue("--metric", out var metric)
                    || !options.TryGetValue("--output", out var output) || lower >= upper || gap <= 0)
                    return InvalidUsage();
                ProcessReview.SaveBaseline(directory, recipe, step, metric, lower, upper, gap, output);
                Console.WriteLine("기준 기간 저장 완료");
            }
            else
            {
                if (!options.TryGetValue("--process-review", out var baseline)
                    || !options.TryGetValue("--baseline-records", out var original) || !options.TryGetValue("--records", out var later)
                    || !options.TryGetValue("--report", out var output))
                    return InvalidUsage();
                if (options.Count == 4)
                    ProcessReview.Compare(baseline, original, later, recipe, output);
                else if (options.Count == 6 && options.TryGetValue("--process-study", out var study)
                    && options.TryGetValue("--study-sha256", out var hash))
                    ProcessReview.CompareStudy(baseline, original, later, recipe, study, hash, output);
                else return InvalidUsage();
                Console.WriteLine("공정 기록 비교 보고서 저장 완료");
            }
            return 0;
        }
        catch (FormatException) { return InvalidUsage(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException
            or InvalidOperationException or ArgumentException or OverflowException or NotSupportedException)
        {
            Console.Error.WriteLine(ex switch
            {
                IOException or UnauthorizedAccessException => "입력 읽기 또는 새 파일 저장 실패",
                JsonException => "기준 기간·레시피·검사 기록 JSON 오류",
                _ => "기준 기간 변경, 중복·누락 기록 또는 측정 조건 불일치"
            });
            return 1;
        }

        double? Number(string key)
        {
            if (!options.Remove(key, out var text)) return null;
            var value = double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
            return double.IsFinite(value) ? value : throw new FormatException();
        }
    }

    private static int InvalidUsage()
    {
        Console.Error.WriteLine($"Usage: {BaselineUsage}{Environment.NewLine}   or: {Usage}");
        return 2;
    }
}
