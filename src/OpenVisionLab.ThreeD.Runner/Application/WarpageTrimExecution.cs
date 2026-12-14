using System.Text.Json;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

internal static class WarpageTrimExecution
{
    public const string Usage = "--warpage-trim <legacy-c3d-warpage-recipe.json> --plan <plan.json> --report <new.json> [--nine-point-recipe <ov3d-recipe.json>]";

    public static int Run(string[] args)
    {
        if (args.Length is not (6 or 8)) return InvalidUsage();
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i += 2)
        {
            var value = args[i + 1];
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal)
                || !options.TryAdd(args[i], value)) return InvalidUsage();
        }
        options.Remove("--nine-point-recipe", out var ninePointRecipe);
        if (options.Count != 3 || !options.TryGetValue("--warpage-trim", out var recipe)
            || !options.TryGetValue("--plan", out var plan) || !options.TryGetValue("--report", out var report))
            return InvalidUsage();

        try
        {
            WarpageTrimReport.Write(recipe, plan, report, ninePointRecipe);
            Console.WriteLine("절사 PV 보고서 저장 완료 · 기존 PV·RMS 판정 유지");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or ArgumentException or NotSupportedException or OverflowException or InvalidOperationException)
        {
            Console.Error.WriteLine(ex switch
            {
                IOException or UnauthorizedAccessException => "입력 읽기 또는 보고서 저장 실패",
                JsonException => "절사 계획 또는 레시피 형식 오류",
                _ => "Warpage 측정 조건·원본·절사율·9점 보정 자료 확인 필요"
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
