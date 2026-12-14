using System.Text.Json;
using OpenVisionLab.ThreeD.Reporting.RunRecords;

internal static class DepositVolumeExecution
{
    public const string Usage = "--deposit-volume <plan.json> --signed-delta <map.sdelta.json> --report <new.json>";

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
        if (!options.TryGetValue("--deposit-volume", out var plan) || !options.TryGetValue("--signed-delta", out var delta)
            || !options.TryGetValue("--report", out var report)) return InvalidUsage();

        try
        {
            DepositVolumeReport.Write(plan, delta, report);
            Console.WriteLine("도포 체적 보고서 저장 완료");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or ArgumentException or InvalidOperationException or NotSupportedException or OverflowException)
        {
            Console.Error.WriteLine(ex switch
            {
                IOException or UnauthorizedAccessException => "입력 읽기 또는 보고서 저장 실패",
                JsonException => "높이 차이 또는 체적 측정 계획 형식 오류",
                _ => "높이 차이·패드 위치·피치와 넘침 기준 확인 필요"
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
