using OpenVisionLab.ThreeD.Reporting.RunRecords;
using static OpenVisionLab.ThreeD.Shell.ViewModels.Workbench.MeasurementReviewViewModel;

namespace OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

internal static class MeasurementReviewPages
{
    public static Report Read(int mode, Dictionary<string, string[]> inputs, string digest)
    {
        string File(string key) => inputs[key].Single();
        string? Optional(string key) => inputs.GetValueOrDefault(key)?.Single();
        if (mode == 2) return Gage(CrossedThicknessStudy.Load(File("order"), File("study")));
        if (mode == 3) return Process(ProcessReview.LoadStudy(File("baseline"), File("before"), File("after"),
            File("recipe"), File("study"), digest));

        var files = new CalibrationReviewFiles(File("recipe"), inputs["records"], Optional("certificate"), Optional("reference"), Optional("budget"));
        return Calibration(mode == 0 ? CalibrationReview.Load(File("manifest"), files)
            : CalibrationReview.LoadPlan(File("lock"), digest, File("plan"), files));
    }

    private static string N(double? value) => value?.ToString("G7") ?? "—";
    private static string Stamp(DateTimeOffset? date) => date?.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss") ?? "—";
    private static string Range(double? low, double? high) => low is null && high is null ? "—" : $"{N(low)} ~ {N(high)}";
    private static string Unit(string unit) => unit == "raw-height" ? L("원본값", "raw") : unit;
    private static string Verdict(string status) => status switch
    {
        "Pass" => "OK", "Fail" => "NG", "Error" => L("오류", "Error"), "Warning" => L("경고", "Warning"), _ => "—"
    };

    private static Report Calibration(CalibrationReview.Result study)
    {
        var pages = new List<Page>();
        var certificate = study.Certificate;
        var unit = Unit(study.Unit);
        var sensor = study.SensorId ?? study.Evidence.SensorId ?? "—";
        var calibration = study.Evidence.CalibrationId ?? "—";
        var title = $"{L("센서", "Sensor")}  {sensor}    ·    Calibration  {calibration}    ·    {unit}";
        var summary = $"{L("측정 수", "Readings")} {study.Rows.Count}    ·    {L("조회", "Reviewed")} {Stamp(study.ReviewedAtUtc)} UTC";
        var expired = study.Periods.Where(p => p.AtReview == false).Select(p => Kind(p.Kind)).ToArray();
        var notice = expired.Length > 0 ? L("만료", "Expired") + "  ·  " + string.Join(", ", expired)
            : certificate is null ? L("성적서 없음", "No certificate")
            : study.Periods.Any(p => p.AtInspection is null) ? L("만료일 미기록", "Expiry not recorded") : "";
        if (certificate?.Origin == "synthetic") summary = L("합성 자료", "Synthetic") + "  ·  " + summary;

        static string Period(bool? covered) => covered switch
        {
            true => L("기간 내", "In period"), false => L("만료", "Expired"), _ => "—"
        };
        var periods = new Page(L("적용 기간", "Periods"),
            [L("자료", "Evidence"), L("검사 당시", "At inspection"), L("조회 시점", "At review"), L("시작 (UTC)", "From (UTC)"), L("만료 (UTC)", "Until (UTC)")],
            study.Periods.Select(p => new[] { Kind(p.Kind), Period(p.AtInspection), Period(p.AtReview), Stamp(p.FromUtc), Stamp(p.ExpiresAtUtc) }).ToArray());
        var points = new Page(L("기준 시편", "Reference"),
            [L("위치", "Position"), L("기준값", "Nominal"), L("측정 수", "Readings"), L("평균 편향", "Mean bias"), L("편향 구간", "Bias interval"), L("제외 사유", "Exclusion")],
            study.Points.Select(p => new[] { Identity(p.Level, p.Position), N(p.Thickness), $"{p.Recorded}/{p.Expected}",
                N(p.MeanBias), Range(p.LowerBound, p.UpperBound), Hold(p.Hold) }).ToArray());
        var planned = study.FrozenAtUtc is not null;
        var records = new Page(L("검사 기록", "Records"),
            [L("검사 시각 (UTC)", "Run (UTC)"), L("위치", "Position"), L("평균", "Mean"), L("허용 범위", "Limits"),
                L("파일 판정", "File"), L("단계 판정", "Step")],
            study.Rows.Select(r => new[] { Stamp(r.RecordedAtUtc), Identity(r.Level, r.Position), N(r.Mean), Range(r.Lower, r.Upper),
                Verdict(r.Overall.ToString()), Verdict(r.Step.ToString()) }).ToArray());
        if (planned) pages.Add(points);
        else if (periods.Rows.Count != 0) pages.Add(periods);
        pages.Add(records);
        if (planned) pages.Add(periods);
        else if (points.Rows.Count > 0) pages.Add(points);

        List<string[]> settings =
        [
            [L("센서", "Sensor"), sensor], ["Calibration", calibration],
            [L("좌표계", "Frame"), study.FrameId], [L("단위", "Unit"), unit],
            [L("검사 단계", "Step"), study.StepNumber.ToString()]
        ];
        if (planned) settings.Add([L("계획 확정 (UTC)", "Frozen (UTC)"), Stamp(study.FrozenAtUtc)]);
        if (certificate is { } c)
        {
            settings.Add(["Pitch X / Y", $"{N(c.PitchX)} / {N(c.PitchY)}"]);
            settings.Add(["Scale Z", N(c.ScaleZ)]);
            settings.Add([L("축 방향 X / Y / Z", "Axis signs X / Y / Z"), $"{c.SignX:+0;-0;0} / {c.SignY:+0;-0;0} / {c.SignZ:+0;-0;0}"]);
            settings.Add([L("원점 X / Y / Z", "Origin X / Y / Z"), $"{N(c.OriginX)} / {N(c.OriginY)} / {N(c.OriginZ)}"]);
            settings.Add([L("성적서 범위", "Certificate range"), Range(c.MinimumThickness, c.MaximumThickness)]);
            if (study.Rows.Any(r => r.CertificateInRange == false))
                notice = string.Join("  ·  ", new[] { notice, L("성적서 범위 초과", "Outside certificate range") }.Where(s => s.Length > 0));
        }
        pages.Add(new(L("센서", "Sensor"), [L("항목", "Item"), L("값", "Value")], settings));
        if (study.Points.Count > 0)
            pages.Add(new(L("불확도", "Uncertainty"),
                [L("위치", "Position"), L("표준불확도", "Std. uncertainty"), L("표준편차", "Std. deviation"),
                    L("표준오차", "Std. error"), L("최대 절대오차", "Max. abs. error")],
                study.Points.Select(p => new[] { Identity(p.Level, p.Position), N(p.StandardUncertainty), N(p.StandardDeviation),
                    N(p.StandardError), N(p.MaximumAbsoluteError) }).ToArray()));
        if (study.Rows.Any(r => r.Interval is not null || r.InRange is not null))
            pages.Add(new(L("측정 범위", "Intervals"),
                [L("위치", "Position"), L("평균", "Mean"), L("계획 범위", "Plan limits"), L("확장불확도", "Expanded uncertainty"), L("측정 구간", "Interval")],
                study.Rows.Select(r => new[] { Identity(r.Level, r.Position), N(r.Mean),
                    r.InRange switch { true => L("범위 내", "Within"), false => L("범위 밖", "Outside"), _ => "—" },
                    N(r.Interval?.ExpandedUncertainty), Range(r.Interval?.LowerBound, r.Interval?.UpperBound) }).ToArray()));
        return new(title, summary, notice, pages);
    }

    private static string Identity(string? level, string? position) => level is null ? position ?? "—" : $"{level} · {position}";
    private static string Kind(string kind) => kind switch
    {
        "Certificate" => L("성적서", "Certificate"), "Reference" => L("기준 시편", "Reference"),
        "Budget" => L("불확도", "Budget"), "Plan" => L("측정 계획", "Plan"), _ => "Calibration"
    };
    private static string Hold(string? code) => code switch
    {
        null => "—", "MissingUncertainty" => L("불확도 없음", "No uncertainty"),
        "UncertaintyExceeded" => L("불확도 초과", "Uncertainty too high"),
        "Incomplete" => L("측정 부족", "Incomplete"),
        "OutsideCertificate" => L("범위 초과", "Outside range"),
        _ => L("계산 오류", "Calculation failed")
    };

    private static Report Gage(CrossedThicknessStudy.Result study)
    {
        var crossed = study.Components.Count > 0;
        var unit = Unit(study.Unit);
        var pages = new List<Page>();
        if (crossed)
            pages.Add(new(L("분산 성분", "Components"),
                [L("요인", "Factor"), L("자유도", "DF"), L("평균제곱", "Mean square"), L("분산 추정값", "Variance")],
                study.Components.Select(c => new[] { string.Join(" × ", c.Term.Split(':').Select(Factor)),
                    c.DegreesOfFreedom.ToString(), N(c.MeanSquare), N(c.RawVariance) }).ToArray()));
        else
            pages.Add(new(L("반복성", "Repeatability"),
                [L("작업자", "Operator"), L("부품", "Part"), L("측정 수", "Count"), L("평균", "Mean"), L("표준편차", "Std. deviation"), L("범위", "Range")],
                study.Groups.Select(g => new[] { g.Operator, g.Part, g.Count.ToString(), N(g.Mean), N(g.SampleStandardDeviation), N(g.Range) }).ToArray()));
        pages.Add(new(L("측정 기록", "Readings"),
            [L("순서", "Order"), L("작업자", "Operator"), L("부품", "Part"), L("측정일", "Day"), L("재장착", "Remount"), L("반복", "Repeat"), L("두께", "Thickness")],
            study.Readings.Select(r => new[] { r.Order.ToString(), r.Operator, r.Part, r.Day ?? "—",
                r.Day is null ? "—" : r.Remount.ToString(), r.Repeat.ToString(), N(r.Thickness) }).ToArray()));
        pages.Add(new(L("취득 시각", "Acquisitions"), [L("순서", "Order"), "Run ID", "UTC"],
            study.Readings.Select(r => new[] { r.Order.ToString(), r.RunId, Stamp(r.CapturedAt) }).ToArray()));
        return new(crossed ? $"GR&R  ·  {unit}²" : L("반복성", "Repeatability"),
            $"{L("측정 수", "Readings")} {study.Readings.Count}    ·    {L("두께", "Thickness")} ({unit})",
            crossed ? "" : L("작업자 간 재현성 미평가", "Operator reproducibility not evaluated"), pages);
    }

    private static string Factor(string value) => value switch
    {
        "Repeat" => L("반복", "Repeat"), "Remount" => L("재장착", "Remount"),
        "Part" => L("부품", "Part"), "Operator" => L("작업자", "Operator"), "Day" => L("측정일", "Day"), _ => "—"
    };

    private static Report Process(ProcessReview.StudyResult study)
    {
        var indexes = new List<string[]>();
        var allowed = study.Holds.Count == 0 && study.CapabilityStatus == "Calculated";
        void Add(string key, double? value)
        {
            if (allowed && value is { } number && double.IsFinite(number)) indexes.Add([key, N(number)]);
        }
        Add("Cp", study.Cp);
        Add("Cpk", study.Cpk);
        Add("Cpu", study.Cpu);
        Add("Cpl", study.Cpl);
        var calculated = indexes.Count > 0;
        if (!calculated)
            foreach (var reason in study.Holds.Count > 0 ? study.Holds : new[] { study.CapabilityStatus })
                indexes.Add([L("산출 제외", "Withheld"), ProcessReason(reason)]);
        var pages = new List<Page>
        {
            new(L("공정능력", "Capability"), [L("항목", "Item"), L("결과", "Result")], indexes),
            new(L("측정 이력", "Timeline"),
                [L("구간", "Phase"), L("시각 (UTC)", "Time (UTC)"), L("측정값", "Value"), "MR", L("파일 판정", "File"), L("상태", "State")],
                study.Observations.Select(o => new[] { o.Phase == "Baseline" ? L("기준", "Base") : L("비교", "Later"),
                    Stamp(o.RecordedAtUtc), N(o.Value), N(o.MovingRange), Verdict(o.RecordedStatus),
                    o.Exclusion is not null ? L("제외", "Excluded") : o.GapBefore ? L("시간 간격 초과", "Time gap")
                        : o.BeyondIndividualLimit == true || o.BeyondRangeLimit == true || o.SideSignal == true || o.TrendSignal == true
                            ? L("관리 이탈", "Signal") : "—" }).ToArray()),
            new(L("분석 조건", "Study"), [L("항목", "Item"), L("값", "Value")],
                [[L("검사 단계", "Step"), study.StepId], [L("측정 항목", "Metric"), study.Metric],
                 ["LSL / USL", Range(study.Lower, study.Upper)], [L("평균", "Mean"), N(study.Mean)], ["σ", N(study.Sigma)],
                 [L("승인 ID", "Approval ID"), study.Study.ApprovalId], [L("승인 (UTC)", "Approved (UTC)"), Stamp(study.Study.ApprovedAtUtc)],
                 [L("만료 (UTC)", "Expiry (UTC)"), Stamp(study.Study.ExpiresAtUtc)]])
        };
        string[] Evidence(string name, ProcessReview.Evidence? evidence) =>
            [name, evidence is { Confirmed: true, EvidenceId: { Length: > 0 } } ? L("등록", "Declared") : L("미확인", "Unconfirmed"),
                evidence?.EvidenceId ?? "—"];
        pages.Add(new(L("산출 근거", "Evidence"), [L("조건", "Condition"), L("상태", "State"), "ID"],
            [Evidence(L("동일 공정", "Same process"), study.Study.SameProcess),
             Evidence(L("독립성", "Independence"), study.Study.Independence),
             Evidence(L("안정성", "Stability"), study.Study.Stability),
             Evidence(L("정규성", "Normality"), study.Study.Normality),
             Evidence(L("표본 적합성", "Sample suitability"), study.Study.SampleSuitability)]));
        var details = $"{L("기준", "Baseline")} {study.BaselineCount}    ·    {L("비교", "Follow-up")} {study.FollowUpCount}";
        if (study.Study.Origin == "synthetic") details += "    ·    " + L("합성 자료", "Synthetic");
        return new($"{study.Study.ProcessId}   ·   {Unit(study.Unit)}", details,
            calculated ? "" : L("공정능력 지수 미산출", "Capability withheld"), pages);
    }

    private static string ProcessReason(string key) => key switch
    {
        "SameProcessNotEstablished" => L("공정 일치 미확인", "Process identity not established"),
        "IndependenceNotEstablished" => L("독립성 미확인", "Independence not established"),
        "StabilityNotEstablished" => L("안정성 미확인", "Stability not established"),
        "NormalityNotEstablished" => L("정규성 미확인", "Normality not established"),
        "SampleSuitabilityNotEstablished" => L("표본 적합성 미확인", "Sample suitability not established"),
        "MissingGapPolicy" or "BaselineGap" => L("기준 구간 시간 간격 확인", "Check baseline sampling interval"),
        "ExcludedBaselineObservation" => L("기준 구간에 제외 기록 포함", "Excluded baseline observation"),
        _ => L("산출 조건 미충족", "Requirements not met")
    };
}
