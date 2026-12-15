using System.Text.Json;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

internal static class ProfileFeatureExecution
{
    public const string Usage = "--profile-features <features.json> --line-plan <line.json> --recipe <recipe.json> --report <new.html|new.json>";

    public static int Run(string[] args)
    {
        if (args.Length != 8) return InvalidUsage();
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i += 2)
        {
            var value = args[i + 1];
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal)
                || !options.TryAdd(args[i], value)) return InvalidUsage();
        }
        if (!options.TryGetValue("--profile-features", out var features) || !options.TryGetValue("--line-plan", out var line)
            || !options.TryGetValue("--recipe", out var recipe) || !options.TryGetValue("--report", out var report)) return InvalidUsage();

        try
        {
            ProfileFeatureReport.Write(features, line, recipe, report);
            Console.WriteLine("Profile 보고서 저장 완료");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or ArgumentException or NotSupportedException or OverflowException or InvalidOperationException)
        {
            Console.Error.WriteLine(ex switch
            {
                IOException or UnauthorizedAccessException => "입력 읽기 또는 보고서 저장 실패",
                JsonException => "Profile 측정 조건 또는 레시피 형식 오류",
                _ => "Profile 원본·탐색 방향·측정 구간과 기준값 확인 필요"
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
