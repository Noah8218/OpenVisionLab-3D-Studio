using System.Globalization;
using System.Text.Json;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

internal static class MetricPlanExecution
{
    public const string CreateUsage = "--create-metric-plan <groupId> --metric <thickness-mean|thickness-minimum|thickness-maximum> [--group-deviation-limit <positive, thickness-mean only> | --left-step <id> --right-step <id>] --recipe <recipe> --record <record> --output <new.json>";
    public const string ReviewUsage = "--review-metric-plan <plan.json> --recipe <recipe> --record <record> [--record <record> ...] --report <new.html|v3.json>";
    public const string EmbedUsage = "--embed-metric-plan <plan> --recipe <recipe> --output <newRecipe>";
    public const string DetachUsage = "--detach-metric-plan <recipe> --output <newRecipe>";
    public const string EmbeddedUsage = "--review-embedded-metrics <recipe> --record <record> [--record <record> ...] --report <new.html|new.json>";

    public static int Run(string[] args)
    {
        var create = args.Contains("--create-metric-plan", StringComparer.OrdinalIgnoreCase);
        var embed = args.Contains("--embed-metric-plan", StringComparer.OrdinalIgnoreCase);
        var detach = args.Contains("--detach-metric-plan", StringComparer.OrdinalIgnoreCase);
        var embedded = args.Contains("--review-embedded-metrics", StringComparer.OrdinalIgnoreCase);
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var records = new List<string>();
        if (args.Length % 2 != 0) return Usage();
        for (var i = 0; i < args.Length; i += 2)
        {
            var value = args[i + 1];
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal)) return Usage();
            if (args[i].Equals("--record", StringComparison.OrdinalIgnoreCase))
                records.Add(value);
            else if (!options.TryAdd(args[i], value))
                return Usage();
        }

        try
        {
            if (embed)
            {
                if (records.Count != 0 || options.Count != 3 || !options.TryGetValue("--embed-metric-plan", out var pairPlan)
                    || !options.TryGetValue("--recipe", out var original) || !options.TryGetValue("--output", out var destination))
                    return Usage();
                GroupedMetricPlan.Embed(pairPlan, original, destination);
                Console.WriteLine("측정 계획을 포함한 레시피 저장 완료");
                return 0;
            }
            if (detach)
            {
                if (records.Count != 0 || options.Count != 2 || !options.TryGetValue("--detach-metric-plan", out var original)
                    || !options.TryGetValue("--output", out var destination))
                    return Usage();
                GroupedMetricPlan.Detach(original, destination);
                Console.WriteLine("측정 계획을 제외한 레시피 저장 완료");
                return 0;
            }
            if (embedded)
            {
                if (records.Count == 0 || options.Count != 2 || !options.TryGetValue("--review-embedded-metrics", out var original)
                    || !options.TryGetValue("--report", out var destination))
                    return Usage();
                GroupedMetricPlan.ReviewEmbedded(original, records, destination);
                Console.WriteLine("그룹별 두께 측정 보고서 저장 완료");
                return 0;
            }

            double? maximumSpread = null;
            if (options.Remove("--group-deviation-limit", out var limit))
            {
                if (!create || !double.TryParse(limit, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                    || !double.IsFinite(value) || value <= 0)
                    return Usage();
                maximumSpread = value;
            }
            options.Remove("--left-step", out var left);
            options.Remove("--right-step", out var right);
            if ((left is null) != (right is null) || left is not null && (!create || maximumSpread.HasValue))
                return Usage();
            if (!options.TryGetValue("--recipe", out var recipe)
                || !options.TryGetValue(create ? "--create-metric-plan" : "--review-metric-plan", out var input)
                || !options.TryGetValue(create ? "--output" : "--report", out var output)
                || (create ? records.Count != 1 || options.Count != 4 || !options.ContainsKey("--metric")
                           : records.Count == 0 || options.Count != 3))
                return Usage();

            if (left is not null && right is not null)
                GroupedMetricPlan.CreateDerived(input, options["--metric"], recipe, records[0], output, left, right);
            else if (create)
                GroupedMetricPlan.Create(input, options["--metric"], recipe, records[0], output, maximumSpread);
            else
                GroupedMetricPlan.Review(input, recipe, records, output);

            Console.WriteLine(create ? "그룹별 두께 측정 계획 저장 완료" : "그룹별 두께 측정 보고서 저장 완료");
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or JsonException or InvalidOperationException or NotSupportedException or OverflowException)
        {
            Console.Error.WriteLine(exception switch
            {
                IOException or UnauthorizedAccessException => "입력 또는 저장 경로 오류",
                JsonException => "입력 형식 오류",
                _ => create ? "묶음·측정 항목 오류 또는 검사 기록 불일치" : "계획·검사 기록 불일치 또는 측정값 오류"
            });
            return 1;
        }

        int Usage()
        {
            var usage = embed ? EmbedUsage : detach ? DetachUsage : embedded ? EmbeddedUsage : create ? CreateUsage : ReviewUsage;
            Console.Error.WriteLine($"OpenVisionLab.ThreeD.Runner {usage}");
            return 2;
        }
    }
}
