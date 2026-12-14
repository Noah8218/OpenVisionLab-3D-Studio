using System.Text.Json;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

internal static class ObjectValidationExecution
{
    public const string OutcomesUsage = "--inspection-outcomes <queue.json|records> --recipe <recipe> [--record <record> ...] --output <new.json>";
    public const string TemplateUsage = "--object-label-template <groupId> --recipe <recipe> --record <record> [--record <record> ...] --output <new.json>";
    public const string Usage = "--object-validation <labels.json> --recipe <recipe> --record <record> [--record <record> ...] [--queue-checkpoint <queue.json>] [--independent-trials] --report <new.html>";

    public static int Run(string[] args)
    {
        var outcomes = args.Contains("--inspection-outcomes", StringComparer.OrdinalIgnoreCase);
        var template = args.Contains("--object-label-template", StringComparer.OrdinalIgnoreCase);
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var records = new List<string>();
        var independentTrials = false;
        for (var i = 0; i < args.Length; i++)
        {
            var key = args[i];
            if (key.Equals("--independent-trials", StringComparison.OrdinalIgnoreCase))
            {
                if (outcomes || template || independentTrials) return InvalidUsage();
                independentTrials = true;
                continue;
            }
            if (++i == args.Length) return InvalidUsage();
            var value = args[i];
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal)) return InvalidUsage();
            if (key.Equals("--record", StringComparison.OrdinalIgnoreCase))
                records.Add(value);
            else if (!options.TryAdd(key, value))
                return InvalidUsage();
        }
        if (options.Remove("--queue-checkpoint", out var checkpoint) && (template || outcomes)) return InvalidUsage();
        if (options.Count != 3 || (!outcomes && records.Count == 0) || !options.TryGetValue("--recipe", out var recipe)
            || !options.TryGetValue(outcomes ? "--inspection-outcomes" : template ? "--object-label-template" : "--object-validation", out var input)
            || !options.TryGetValue(outcomes || template ? "--output" : "--report", out var output))
            return InvalidUsage();

        try
        {
            if (outcomes)
            {
                InspectionQueueOutcomes.Write(input.Equals("records", StringComparison.OrdinalIgnoreCase) ? null : input,
                    recipe, records, output);
                return 0;
            }
            if (template)
                ObjectValidationReport.WriteTemplate(input, recipe, records, output);
            else
                ObjectValidationReport.Write(input, recipe, records, output, checkpoint, independentTrials);
            Console.WriteLine(template ? "개체별 정답 양식 저장 완료" : "개체별 검증 보고서 저장 완료");
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or JsonException or InvalidOperationException or NotSupportedException or OverflowException)
        {
            if (outcomes)
            {
                Console.Error.WriteLine("Inspection export failed. Check queue, recipe, records and output path.");
                return 1;
            }
            Console.Error.WriteLine(exception switch
            {
                IOException or UnauthorizedAccessException => "입력 읽기 또는 새 파일 저장 실패",
                JsonException => "입력 형식 오류",
                _ when checkpoint is not null => "검사 목록·정답·검사 기록 불일치 또는 중복 입력",
                _ => template ? "묶음·검사 기록 불일치 또는 중복 입력" : "정답·검사 기록 불일치 또는 중복 입력"
            });
            return 1;
        }

        int InvalidUsage()
        {
            Console.Error.WriteLine($"OpenVisionLab.ThreeD.Runner {(outcomes ? OutcomesUsage : template ? TemplateUsage : Usage)}");
            return 2;
        }
    }
}
