using System.Text.Json;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

internal static class LineProfileExecution
{
    public const string Usage = "--line-profile <plan.json> --recipe <recipe.json> --output <new.csv|new.html>";

    public static int Run(string[] args)
    {
        if (args.Length != 6) return InvalidUsage();
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i += 2)
        {
            var value = args[i + 1];
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal)
                || !options.TryAdd(args[i], value)) return InvalidUsage();
        }
        if (!options.TryGetValue("--line-profile", out var plan) || !options.TryGetValue("--recipe", out var recipe)
            || !options.TryGetValue("--output", out var output)) return InvalidUsage();

        try
        {
            var status = C3DLineProfileReport.Write(plan, recipe, output);
            Console.WriteLine($"A–B Profile 보고서 저장 완료 · {status}");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or ArgumentException or NotSupportedException or OverflowException or InvalidOperationException)
        {
            Console.Error.WriteLine(ex switch
            {
                IOException or UnauthorizedAccessException => "입력 읽기 또는 새 CSV·HTML 저장 실패",
                JsonException => "Profile 또는 레시피 형식 오류",
                ArgumentException { ParamName: "band" } => "띠 폭·측정선 수·최소 개수와 Profile 좌표 확인 필요",
                ArgumentException => "Profile 좌표·피치·샘플 수·기준 높이 확인 필요",
                _ => "레시피·원본·Profile 불일치"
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
