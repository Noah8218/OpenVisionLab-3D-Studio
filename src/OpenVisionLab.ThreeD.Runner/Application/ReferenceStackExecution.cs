using System.Text.Json;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

internal static class ReferenceStackExecution
{
    public const string Usage = "--reference-stack <tuning.json> --output <new.json> [--reference <frozen.json> --reference-sha256 <hash> --test <test.json>]";

    public static int Run(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (args.Length is not (4 or 10)) return InvalidUsage();
        for (int i = 0; i < args.Length; i += 2)
            if (string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal)
                || !options.TryAdd(args[i], args[i + 1])) return InvalidUsage();
        if (!options.TryGetValue("--reference-stack", out var plan) || !options.TryGetValue("--output", out var output))
            return InvalidUsage();
        try
        {
            if (options.Count == 2) ReferenceStackReport.Freeze(plan, output);
            else if (options.TryGetValue("--reference", out var reference)
                && options.TryGetValue("--reference-sha256", out var sha) && options.TryGetValue("--test", out var test))
                ReferenceStackReport.Compare(plan, reference, sha, test, output);
            else return InvalidUsage();
            Console.WriteLine(options.Count == 2 ? "기준면 저장" : "기준면 비교 결과 저장");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or ArgumentException or NotSupportedException or OverflowException or InvalidOperationException)
        {
            Console.Error.WriteLine(ex is IOException or UnauthorizedAccessException
                ? "입력 읽기 또는 저장 실패" : "기준면·시편·등록 좌표 불일치");
            return 1;
        }

        static int InvalidUsage()
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }
    }
}
