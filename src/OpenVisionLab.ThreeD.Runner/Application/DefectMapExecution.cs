using System.Text.Json;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using static RunnerApplication;

internal static class DefectMapExecution
{
    public const string Usage = "--defect-map <layout.json> --record <record> --recipe <recipe> --report <new.html>";
    public const string TemplateUsage = "--defect-map-template <stepId> --record <record> --recipe <recipe> --output <new.json>";

    public static int Run(string[] args)
    {
        var template = args.Contains("--defect-map-template", StringComparer.OrdinalIgnoreCase);
        var input = ReadOption(args, template ? "--defect-map-template" : "--defect-map");
        var record = ReadOption(args, "--record");
        var recipe = ReadOption(args, "--recipe");
        var output = ReadOption(args, template ? "--output" : "--report");
        if (args.Length != 8 || input is null || record is null || recipe is null || output is null
            || args.Where((_, i) => i % 2 == 1).Any(value => string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal)))
        {
            Console.Error.WriteLine($"사용법: OpenVisionLab.ThreeD.Runner {(template ? TemplateUsage : Usage)}");
            return 2;
        }

        try
        {
            if (template)
            {
                DefectMapReport.WriteTemplate(input, record, recipe, output);
                Console.WriteLine("불량 맵 양식 저장 완료 · 방향, 원점, 셀별 위치를 입력하세요.");
            }
            else
            {
                DefectMapReport.Write(input, record, recipe, output);
                Console.WriteLine("웨이퍼·패널 불량 맵 저장 완료");
            }
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or ArgumentException or NotSupportedException or InvalidOperationException or OverflowException)
        {
            Console.Error.WriteLine(exception switch
            {
                IOException or UnauthorizedAccessException => template ? "입력 읽기 또는 보고서 저장 실패" : "입력 읽기 또는 새 HTML 저장 실패",
                JsonException => template ? "검사 기록·레시피 JSON 오류" : "JSON 오류 또는 배치 입력 누락",
                _ => template ? "검사 기록·레시피·셀별 검사 단계 불일치" : "배치 오류 또는 검사 기록·레시피 불일치"
            });
            return 1;
        }
    }
}
