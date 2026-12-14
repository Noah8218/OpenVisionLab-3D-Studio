using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Tools;
using OpenVisionLab.Vision3D.FeatureExtraction;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

/// <summary>Reviews repeatability or, with an explicit dated remount plan, crossed variance components.</summary>
public static class CrossedThicknessStudy
{
    private const string Header = "Order,Operator,Part,Repeat,RunId";
    private const string VarianceHeader = "Order,Operator,Part,Day,Remount,Repeat,RunId";
    private const int MaxRows = 10000;
    private sealed record Slot(string Operator, string Part, int Repeat, string? Day = null, int Remount = 0);

    public static void Create(string path, string[] operators, string[] parts, int repeats)
    {
        ValidateCodes(operators);
        ValidateCodes(parts);
        if (repeats < 2 || repeats > MaxRows / operators.Length / parts.Length)
            throw new FormatException("반복 수 2 이상 · 전체 10,000회 이하");

        var rows = new List<Slot>();
        for (var repeat = 1; repeat <= repeats; repeat++)
        {
            var block = (from op in operators from part in parts select new Slot(op, part, repeat)).ToArray();
            RandomNumberGenerator.Shuffle(block.AsSpan());
            rows.AddRange(block);
        }
        WritePlan(path, Header, rows);
    }

    public static void CreateVariancePlan(string path, string[] operators, string[] parts, string[] days, int remounts, int repeats)
    {
        ValidateCodes(operators);
        ValidateCodes(parts);
        ValidateDays(days);
        if (remounts < 2 || repeats < 2 || repeats > MaxRows / operators.Length / parts.Length / days.Length / remounts)
            throw new FormatException("장착·반복 각 2회 이상 · 전체 10,000회 이하");

        var rows = new List<Slot>();
        var block = (from op in operators from part in parts select (op, part)).ToArray();
        foreach (var day in days)
        for (var mount = 1; mount <= remounts; mount++)
        {
            // Shuffle mountings, keeping successive readings on the same mounting together.
            RandomNumberGenerator.Shuffle(block.AsSpan());
            foreach (var (op, part) in block)
            for (var repeat = 1; repeat <= repeats; repeat++)
                rows.Add(new Slot(op, part, repeat, day, mount));
        }
        WritePlan(path, VarianceHeader, rows);
    }

    private static void WritePlan(string path, string header, List<Slot> rows)
    {
        var lines = Encode(rows);
        InspectionRunRecordReports.WriteAtomically(path, writer =>
        {
            writer.WriteLine(header);
            foreach (var line in lines) writer.WriteLine(line);
        }, overwrite: false);
    }

    // Any reassignment or reordering changes the run keys for the whole acquisition schedule.
    private static string[] Encode(List<Slot> slots)
    {
        var rows = slots.Select((slot, i) => slot.Day is null
            ? FormattableString.Invariant($"{i + 1},{slot.Operator},{slot.Part},{slot.Repeat}")
            : FormattableString.Invariant($"{i + 1},{slot.Operator},{slot.Part},{slot.Day},{slot.Remount},{slot.Repeat}")).ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", rows))));
        return rows.Select((row, i) => FormattableString.Invariant($"{row},msa-{hash[..20]}-{i + 1}")).ToArray();
    }

    private static void ValidateCodes(string[] codes)
    {
        if (codes.Length < 2 || codes.Distinct(StringComparer.OrdinalIgnoreCase).Count() != codes.Length
            || codes.Any(code => !Regex.IsMatch(code, @"\A[A-Za-z가-힣0-9][A-Za-z가-힣0-9_-]{0,31}\z")))
            throw new FormatException("작업자와 부품은 각각 서로 다른 코드 2개 이상 필요");
    }

    private static void ValidateDays(string[] days)
    {
        if (days.Length < 2 || days.Where((day, i) =>
            !DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            || i > 0 && string.CompareOrdinal(day, days[i - 1]) <= 0).Any())
            throw new FormatException("측정일 2일 이상 · yyyy-MM-dd 오름차순");
    }

    private static List<Slot> Read(string path)
    {
        var lines = File.ReadLines(path).Take(MaxRows + 2).ToArray();
        if (lines.Length < 9 || lines.Length > MaxRows + 1 || lines[0] is not (Header or VarianceHeader))
            throw new FormatException("측정 순서표 형식 또는 행 수 오류");
        var variance = lines[0] == VarianceHeader;
        var slots = new List<Slot>();
        foreach (var line in lines.Skip(1))
        {
            var fields = line.Split(',');
            var mount = 0;
            if (fields.Length != (variance ? 7 : 5)
                || !int.TryParse(fields[^2], NumberStyles.None, CultureInfo.InvariantCulture, out var repeat)
                || variance && !int.TryParse(fields[4], NumberStyles.None, CultureInfo.InvariantCulture, out mount))
                throw new FormatException("측정 순서표 열 또는 반복 번호 오류");
            slots.Add(new Slot(fields[1], fields[2], repeat, variance ? fields[3] : null, mount));
        }

        var operators = slots.Select(x => x.Operator).Distinct().ToArray();
        var parts = slots.Select(x => x.Part).Distinct().ToArray();
        ValidateCodes(operators);
        ValidateCodes(parts);
        var size = operators.Length * parts.Length;
        if (slots.Distinct().Count() != slots.Count || !Encode(slots).SequenceEqual(lines.Skip(1)))
            throw new FormatException("측정 조합 누락·중복 또는 순서 변경");
        if (variance)
            ValidateVarianceLayout(slots, size);
        else if (slots.Count / size < 2 || slots.Count % size != 0 || slots.Where((s, i) => s.Repeat != i / size + 1).Any())
            throw new FormatException("측정 조합 누락·중복 또는 순서 변경");
        return slots;
    }

    private static void ValidateVarianceLayout(List<Slot> slots, int size)
    {
        var days = slots.Select(s => s.Day!).Distinct().ToArray();
        ValidateDays(days);
        var mounts = slots.Max(s => s.Remount);
        var repeats = slots.Max(s => s.Repeat);
        if (mounts < 2 || repeats < 2 || repeats > MaxRows / size / days.Length / mounts
            || slots.Count != size * days.Length * mounts * repeats)
            throw new FormatException("날짜별 장착·반복 횟수 불일치");

        for (var i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];
            var start = slots[i - i % repeats];
            var round = i / repeats / size;
            if (slot.Day != days[round / mounts] || slot.Remount != round % mounts + 1 || slot.Repeat != i % repeats + 1
                || start.Operator != slot.Operator || start.Part != slot.Part)
                throw new FormatException($"장착 또는 반복 순서 불일치 · {i + 1}행");
        }
    }

    public sealed record Reading(int Order, string Operator, string Part, string? Day, int Remount, int Repeat,
        string RunId, DateTimeOffset CapturedAt, double Thickness, string Sha256);
    public sealed record Group(string Operator, string Part, int Count, double Mean, double SampleStandardDeviation, double Range);
    public sealed record Component(string Term, int DegreesOfFreedom, double MeanSquare, double RawVariance);
    public sealed record Result(string Unit, IReadOnlyList<Reading> Readings, IReadOnlyList<Group> Groups,
        IReadOnlyList<Component> Components);

    public static Result Load(string planPath, string studyPath)
    {
        var slots = Read(planPath);
        var study = ThicknessRepeatabilityStudyLoader.LoadCrossed(studyPath);
        var validation = ThicknessRepeatabilityRule.Validate(study.Input);
        if (!validation.IsReady || validation.RunCount != slots.Count)
            throw new FormatException("측정 건수·식별자·단위·좌표계 또는 반복 조건 오류");

        var keys = Encode(slots);
        var runs = validation.Runs.OrderBy(r => r.CapturedAt).ToArray();
        var reviewedAt = DateTimeOffset.UtcNow;
        for (var i = 0; i < runs.Length; i++)
        {
            var key = keys[i][(keys[i].LastIndexOf(',') + 1)..];
            if (runs[i].RunId != key || runs[i].CapturedAt == default || runs[i].CapturedAt > reviewedAt
                || i > 0 && runs[i].CapturedAt <= runs[i - 1].CapturedAt)
                throw new FormatException($"측정 순서 또는 취득 시각 불일치 · {i + 1}행");
            if (slots[i].Day is { } day && day != runs[i].CapturedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                throw new FormatException($"측정일과 취득일 불일치 · {i + 1}행");
        }

        var hashes = study.Sources.ToDictionary(source => source.RunId, source => source.Sha256);
        var readings = Array.AsReadOnly(slots.Select((slot, i) => new Reading(i + 1, slot.Operator, slot.Part,
            slot.Day, slot.Remount, slot.Repeat, runs[i].RunId, runs[i].CapturedAt, runs[i].Thickness, hashes[runs[i].RunId])).ToArray());
        if (slots[0].Day is not null)
        {
            var inputs = readings.Select(r => new GageStudyReading(r.Part, r.Operator, r.Day!,
                r.Remount.ToString(CultureInfo.InvariantCulture), r.RunId, r.Thickness)).ToArray();
            var components = CrossedGageStudy.Analyze(inputs).Select(c =>
                new Component(c.Term, c.DegreesOfFreedom, Finite(c.MeanSquare), Finite(c.RawVariance))).ToArray();
            return new(study.Input.Unit, readings, [], Array.AsReadOnly(components));
        }

        var results = new List<Group>();
        var groups = readings.GroupBy(r => (r.Operator, r.Part))
            .OrderBy(g => g.Key.Operator, StringComparer.Ordinal).ThenBy(g => g.Key.Part, StringComparer.Ordinal);
        var tool = new RepeatabilityStatisticsTool();
        foreach (var group in groups)
        {
            var values = group.Select(x => x.Thickness).ToArray();
            var stats = tool.Execute(values, RepeatabilityNegativeVariancePolicy.ClampAnyNegative);
            if (!stats.Success || stats.Count != values.Length)
                throw new FormatException("묶음 반복 통계 산출 실패");
            results.Add(new(group.Key.Operator, group.Key.Part, stats.Count, Finite(stats.Mean),
                Finite(stats.SampleStandardDeviation), Finite(stats.Range)));
        }
        return new(study.Input.Unit, readings, results.AsReadOnly(), []);
    }

    public static void Review(string planPath, string studyPath, string output)
    {
        var result = Load(planPath, studyPath);
        var html = new StringBuilder("""
            <!doctype html><html lang="ko"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <title>두께 반복 측정</title><style>
            body{max-width:58rem;margin:2rem auto;padding:0 1rem;color:#183245;font:1rem/1.6 system-ui,sans-serif;word-break:keep-all}
            table{width:100%;border-collapse:collapse;font-variant-numeric:tabular-nums}
            th,td{text-align:right;padding:.6rem;border-bottom:1px solid #bbcbd2;overflow-wrap:anywhere}
            th{background:#e0edf1}th:first-child,td:first-child{text-align:left}h1{font-size:1.5rem}
            @media(max-width:600px){body{font-size:.85rem}th,td{padding:.4rem .2rem}table{table-layout:fixed} }
            </style><h1>두께 반복 측정</h1>
            """);
        if (result.Readings[0].Day is null)
            AppendRepeatability(html, result);
        else
            AppendVariance(html, result);
        html.Append("</tbody></table></html>");
        InspectionRunRecordReports.WriteAtomically(output, writer => writer.Write(html), overwrite: false);
    }

    private static void AppendRepeatability(StringBuilder html, Result result)
    {
        var unit = result.Unit switch
        {
            "mm" or "µm" or "μm" or "um" or "nm" or "m" or "raw-height" => result.Unit,
            _ => "원본 단위"
        };
        html.Append($$"""
            <p>순서 일치 {{result.Readings.Count}}건 · 단위 {{unit}} · 작업자 간 재현성은 평가하지 않음</p>
            <table><thead><tr><th>작업자</th><th>부품</th><th>횟수</th><th>평균</th><th>표본 표준편차</th><th>범위</th></tr></thead><tbody>
            """);
        foreach (var stats in result.Groups)
        {
            html.Append($"<tr><td>{stats.Operator}</td><td>{stats.Part}</td><td>{stats.Count}</td>"
                + $"<td>{Number(stats.Mean)}</td><td>{Number(stats.SampleStandardDeviation)}</td><td>{Number(stats.Range)}</td></tr>");
        }
    }

    private static void AppendVariance(StringBuilder html, Result result)
    {
        var slots = result.Readings;
        var unit = WebUtility.HtmlEncode(result.Unit);
        html.Append($$"""
            <p>순서 일치 {{slots.Count}}건 · 작업자 {{slots.Select(s => s.Operator).Distinct().Count()}}명 · 부품 {{slots.Select(s => s.Part).Distinct().Count()}}개 · 측정일 {{slots.Select(s => s.Day).Distinct().Count()}}일 · 장착 {{slots.Max(s => s.Remount)}}회 · 장착당 취득 {{slots.Max(s => s.Repeat)}}회</p>
            <h2>교차 분산 분석</h2>
            <p>음수 추정값 포함 · 실제 재장착과 독립 취득 여부는 현장 확인 필요</p>
            <table><thead><tr><th>요인</th><th>자유도</th><th>평균제곱 ({{unit}}²)</th><th>분산 성분 ({{unit}}²)</th></tr></thead><tbody>
            """);
        foreach (var component in result.Components)
        {
            var label = component.Term switch
            {
                "Repeat" => "반복 취득",
                "Remount" => "재장착",
                "Part" => "부품",
                "Operator" => "작업자",
                "Day" => "측정일",
                "Part:Operator" => "부품 × 작업자",
                "Part:Day" => "부품 × 측정일",
                "Operator:Day" => "작업자 × 측정일",
                "Part:Operator:Day" => "부품 × 작업자 × 측정일",
                _ => throw new FormatException("지원하지 않는 분산 성분")
            };
            html.Append($"<tr><td>{label}</td><td>{component.DegreesOfFreedom}</td>"
                + $"<td>{Number(component.MeanSquare)}</td><td>{Number(component.RawVariance)}</td></tr>");
        }
        html.Append($$"""
            </tbody></table><h2>취득 기록</h2>
            <table><thead><tr><th>순서 · 취득 시각</th><th>작업자 · 부품</th><th>장착 · 반복</th><th>두께 ({{unit}})</th></tr></thead><tbody>
            """);
        foreach (var run in slots)
        {
            html.Append($"<tr><td>{run.Order} · {run.CapturedAt.ToString("O", CultureInfo.InvariantCulture)}</td>"
                + $"<td>{run.Operator} · {run.Part}</td><td>{run.Remount} · {run.Repeat}</td><td>{Number(run.Thickness)}</td></tr>"
                + $"<tr><td colspan=\"4\"><details><summary>{run.RunId}</summary>SHA-256 · {run.Sha256}</details></td></tr>");
        }
    }

    private static double Finite(double value) => double.IsFinite(value)
        ? value : throw new FormatException("통계값 범위 초과");

    private static string Number(double value) =>
        FormattableString.Invariant($"<span title=\"{value:R}\">{value:G7}</span>");
}
