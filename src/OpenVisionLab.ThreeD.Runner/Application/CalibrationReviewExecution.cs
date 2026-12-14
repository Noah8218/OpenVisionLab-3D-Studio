using System.Text.Json;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

internal static class CalibrationReviewExecution
{
    private const string Inputs = " --recipe <recipe> --record <record> [--record <record> ...] [--certificate <certificate.json> [--reference <reference.json> [--budget <budget.json>]]]";
    public const string TemplateUsage = "--calibration-template <stepId>" + Inputs + " --output <new.json>";
    public const string Usage = "--review-calibration <evidence.json>" + Inputs + " --report <new.html>";
    private const string PlanInputs = " --recipe <recipe> --certificate <certificate.json>";
    public const string FreezeUsage = "--freeze-calibration-plan <plan.json>" + PlanInputs + " --output <new.json>";
    public const string PlanUsage = "--review-calibration-plan <lock.json> --lock-sha256 <hash> --plan <plan.json>"
        + PlanInputs + " --record <record> [--record <record> ...] --report <new.html>";

    public static int Run(string[] args)
    {
        var template = args.Contains("--calibration-template", StringComparer.OrdinalIgnoreCase);
        var freeze = args.Contains("--freeze-calibration-plan", StringComparer.OrdinalIgnoreCase);
        var review = args.Contains("--review-calibration-plan", StringComparer.OrdinalIgnoreCase);
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var records = new List<string>();
        if (args.Length % 2 != 0) return InvalidUsage();
        for (var i = 0; i < args.Length; i += 2)
        {
            var value = args[i + 1];
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal)) return InvalidUsage();
            if (args[i].Equals("--record", StringComparison.OrdinalIgnoreCase))
                records.Add(value);
            else if (!options.TryAdd(args[i], value))
                return InvalidUsage();
        }
        options.Remove("--certificate", out var certificate);
        var command = freeze ? "--freeze-calibration-plan" : review ? "--review-calibration-plan"
            : template ? "--calibration-template" : "--review-calibration";
        if (!options.Remove("--recipe", out var recipe) || !options.Remove(command, out var input)
            || !options.Remove(freeze || template ? "--output" : "--report", out var output)
            || freeze != (records.Count == 0))
            return InvalidUsage();

        try
        {
            if (freeze || review)
            {
                if (certificate is null) return InvalidUsage();
                var inputs = new CalibrationReviewFiles(recipe, records, certificate);
                if (freeze && options.Count == 0)
                    Console.WriteLine(CalibrationReview.FreezePlan(input, inputs, output));
                else if (review && !freeze && options.Count == 2 && options.TryGetValue("--plan", out var plan)
                    && options.TryGetValue("--lock-sha256", out var hash))
                {
                    CalibrationReview.WritePlanReview(input, hash, plan, inputs, output);
                    Console.WriteLine("기준 시편 시험 계획 대조 보고서 저장 완료");
                }
                else return InvalidUsage();
                return 0;
            }

            options.Remove("--reference", out var reference);
            options.Remove("--budget", out var budget);
            if (options.Count != 0 || certificate is null && reference is not null || reference is null && budget is not null)
                return InvalidUsage();

            var files = new CalibrationReviewFiles(recipe, records, certificate, reference, budget);
            if (template)
                CalibrationReview.WriteTemplate(input, files, output);
            else
                CalibrationReview.Write(input, files, output);
            Console.WriteLine(template ? "Calibration 자료 목록 저장 완료" : "Calibration 검토 보고서 저장 완료");
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or JsonException or InvalidOperationException or NotSupportedException or OverflowException or FormatException)
        {
            Console.Error.WriteLine(exception switch
            {
                IOException or UnauthorizedAccessException => "입력 읽기 또는 새 파일 저장 실패",
                JsonException => "입력 형식 오류",
                _ => "레시피·검사 기록 또는 Calibration 자료 불일치"
            });
            return 1;
        }

        int InvalidUsage()
        {
            var usage = freeze ? FreezeUsage : review ? PlanUsage : template ? TemplateUsage : Usage;
            Console.Error.WriteLine($"OpenVisionLab.ThreeD.Runner {usage}");
            return 2;
        }
    }
}
