using System.Text.Json;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

internal static class MeshCoverageExecution
{
    public const string Usage = "--mesh-coverage <plan.json> --nominal-stl <reference.stl> --actual-stl <measured.stl> --report <new.html|new.json>";

    public static int Run(string[] args)
    {
        if (args.Length != 8) return InvalidUsage();
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i += 2)
            if (string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal)
                || !options.TryAdd(args[i], args[i + 1])) return InvalidUsage();
        if (!options.TryGetValue("--mesh-coverage", out var plan)
            || !options.TryGetValue("--nominal-stl", out var nominal)
            || !options.TryGetValue("--actual-stl", out var actual)
            || !options.TryGetValue("--report", out var output)) return InvalidUsage();
        try
        {
            MeshCoverageReport.Write(plan, nominal, actual, output);
            Console.WriteLine("메시 비교 보고서 저장");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or ArgumentException or InvalidOperationException or NotSupportedException or OverflowException)
        {
            Console.Error.WriteLine(ex is IOException or UnauthorizedAccessException
                ? "입력 또는 저장 경로 오류" : "STL·좌표계·비교 조건 오류");
            return 1;
        }

        static int InvalidUsage()
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }
    }
}
