using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenVisionLab;
using OpenVisionLab.Logging.Controls.Infrastructure;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Tools;

namespace OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

internal sealed class TrackingReviewViewModel : BindableObject
{
    private bool busy;
    private bool showReference;
    private string status = "";
    private BitmapSource? referenceImage;
    private BitmapSource? movingImage;

    public string Spec { get; private set; } = "";
    public string Record { get; private set; } = "";
    public string Report { get; private set; } = "";
    public string SpecName => Path.GetFileNameWithoutExtension(Spec);
    public string RecordName => Path.GetFileNameWithoutExtension(Record);
    public string ReportName => Path.GetFileNameWithoutExtension(Report);
    public TrackingPreviewResult? Result { get; private set; }
    public bool Busy { get => busy; private set { SetProperty(ref busy, value); Notify(nameof(Idle), nameof(CanPreview), nameof(CanOpen)); } }
    public bool Idle => !Busy;
    public bool CanPreview => Idle && Spec.Length > 0;
    public bool CanOpen => CanPreview && Record.Length > 0 && Report.Length > 0;
    public bool Accepted => Result?.Accepted == true;
    public bool FromRecord => Result?.FromRecord == true;
    public bool HasImage => Image is not null;
    public bool ShowReference
    {
        get => showReference;
        set
        {
            if (SetProperty(ref showReference, value)) Notify(nameof(Image), nameof(SourceName), nameof(ShowMoving));
        }
    }
    public bool ShowMoving => !ShowReference;
    public BitmapSource? Image => ShowReference ? referenceImage : movingImage;
    public string SourceName => Path.GetFileName((ShowReference ? Result?.Reference : Result?.Moving)?.SourcePath) ?? "";
    public string Status { get => status; private set => SetProperty(ref status, value); }
    public string RegionName => Result?.RoiId ?? "";
    public string Motion => Result?.Primary?.Pose is { } p
        ? $"ΔX  {p.TranslationX:+0.##;-0.##;0} px    ΔY  {p.TranslationY:+0.##;-0.##;0} px    θ  {p.RotationDegrees:0.##}°" : "—";
    public string PrimaryScore => Score(Result?.Primary);
    public string SecondaryScore => Score(Result?.Secondary);
    public string PrimaryPosition => Position(Result?.Primary);
    public string SecondaryPosition => Position(Result?.Secondary);
    public string Agreement => Result?.Agreement is { } a
        ? $"IoU  {a.RegionIntersectionOverUnion:P1}    Δθ  {a.AngleDifferenceDegrees:0.##}°" : "—";
    public string Residuals => Result?.Agreement is { } a
        ? $"A  {a.FirstResidualPixels:0.###} px    B  {a.SecondResidualPixels:0.###} px" : "—";
    public string PrimaryLimit => Result?.Failure == "기준 마크 이동 범위 초과" ? LimitText : "";
    public string SecondaryLimit => Result?.Failure == "확인 마크 이동 범위 초과" ? LimitText : "";
    private string LimitText
    {
        get
        {
            var limits = Result?.Failure switch
            {
                "기준 마크 이동 범위 초과" => Result.Primary?.Limits,
                "확인 마크 이동 범위 초과" => Result.Secondary?.Limits,
                _ => null
            };
            return limits is { } d ? $"{L("허용 범위", "Limits")} (px)  X {d.MinX:G5} ~ {d.MaxX:G5}   Y {d.MinY:G5} ~ {d.MaxY:G5}" : "";
        }
    }

    public string? ExactMean => HasMean ? Result?.RecordedMean?.ToString("R") : null;
    public string SavedMean => FromRecord && Accepted && Result?.RecordedMean is { } mean
        ? $"{mean:0.##} {(Result.Moving?.Unit == "raw-height" ? L("(원본값)", "(raw)") : Result.Moving?.Unit)}" : "—";
    public bool HasMean => Accepted && FromRecord && Result?.RecordedMean is not null;

    public void Choose(string field, string path)
    {
        if (Busy) return;
        switch (field)
        {
            case "Spec":
                Spec = path;
                Record = Report = "";
                break;
            case "Record": Record = path; break;
            case "Report": Report = path; break;
            default: throw new ArgumentException(nameof(field));
        }
        Clear();
        Notify(nameof(Spec), nameof(Record), nameof(Report), nameof(SpecName), nameof(RecordName), nameof(ReportName),
            nameof(CanPreview), nameof(CanOpen));
    }

    public async Task LoadAsync(bool history)
    {
        if (history ? !CanOpen : !CanPreview) return;
        Busy = true;
        Clear();
        Status = history ? L("기록 확인 중", "Checking record") : L("정렬 중", "Aligning");
        try
        {
            var data = await Task.Run(() =>
            {
                var result = history ? TrackingPreview.Load(Spec, Record, ReadDigest(Report)) : TrackingPreview.Load(Spec);
                if (result.Reference is null || result.Moving is null) return (result, reference: (BitmapSource?)null, moving: (BitmapSource?)null);
                return (result, reference: Render(result.Reference), moving: Render(result.Moving));
            });
            Result = data.result;
            referenceImage = data.reference;
            movingImage = data.moving;
            Refresh();
            Status = Accepted ? history ? L("저장 기록", "Saved record") : L("정렬 일치", "Aligned")
                : L("정렬 중지 · ", "Stopped · ") + Reason(Result.Failure);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or JsonException or InvalidOperationException or NotSupportedException or OverflowException or FormatException)
        {
            Clear();
            Status = history ? L("기록·보고서·원본 확인 실패", "Cannot verify record, report or source")
                : L("정렬 설정·원본 확인 실패", "Cannot verify alignment setup or sources");
        }
        finally { Busy = false; }
    }

    private void Clear()
    {
        Result = null;
        referenceImage = movingImage = null;
        ShowReference = false;
        Status = "";
        Refresh();
    }

    private void Refresh() => Notify(nameof(Result), nameof(Accepted), nameof(FromRecord), nameof(Image), nameof(HasImage),
        nameof(SourceName), nameof(RegionName), nameof(Motion), nameof(PrimaryScore), nameof(SecondaryScore),
        nameof(PrimaryPosition), nameof(SecondaryPosition), nameof(Agreement), nameof(Residuals), nameof(SavedMean), nameof(ExactMean), nameof(PrimaryLimit), nameof(SecondaryLimit), nameof(HasMean));

    private void Notify(params string[] names)
    {
        foreach (var name in names) OnPropertyChanged(name);
    }

    private static BitmapSource Render(C3DHeightFieldSnapshot source)
    {
        var frame = C3DHeightImageFrame.Create(source);
        var image = BitmapSource.Create(source.Width, source.Height, 96, 96, PixelFormats.Bgra32,
            null, frame.Bgra32Pixels.ToArray(), checked(source.Width * 4));
        image.Freeze();
        return image;
    }

    private static string ReadDigest(string path)
    {
        const string prefix = "TrackingRecord|sha256=";
        if (new FileInfo(path).Length > 4 * 1024 * 1024) throw new InvalidDataException();
        var lines = File.ReadLines(path).Where(line => line.StartsWith(prefix, StringComparison.Ordinal)).Take(2).ToArray();
        if (lines is not [var value] || value.Length != prefix.Length + 64 || !value[prefix.Length..].All(char.IsAsciiHexDigit))
            throw new InvalidDataException();
        return value[prefix.Length..];
    }

    private static string Position(TrackingMark? mark) => mark?.Pose is { } p
        ? $"({mark.X:0.##}, {mark.Y:0.##})  →  ({p.CenterX:0.##}, {p.CenterY:0.##})" : "—";

    private static string Score(TrackingMark? mark)
    {
        if (mark?.Diagnostics is not { } d) return "—";
        var best = $"{L("후보", "Candidates")} {d.CandidateCount}    {d.BestScorePercent:0.##}%  /  {L("최소", "Min")} {d.AcceptanceScoreMinimumPercent:0.##}%";
        return d.CandidateCount < 2 ? best
            : best + $"\n{L("2위", "2nd")} {d.SecondScorePercent:0.##}%    {L("차이", "Gap")} {d.ScoreMarginPercent:0.##} %p";
    }

    private static string Reason(string failure) => failure switch
    {
        "기준 마크 이동 범위 초과" => L("A 이동 범위 초과", "A outside limits"),
        "확인 마크 이동 범위 초과" => L("B 이동 범위 초과", "B outside limits"),
        "기준 마크 검출 실패" => L("A 검출 실패", "A not found"),
        "확인 마크 검출 실패" => L("B 검출 실패", "B not found"),
        "마크 간 거리 부족" => L("마크 간 거리 부족", "Marks too close"),
        "마크 회전 차이 초과" => L("회전 차이 초과", "Rotation mismatch"),
        "마크 정렬 오차 초과" => L("마크 오차 초과", "Mark residual above limit"),
        "기준 셀 ROI 이탈" => L("기준 셀 ROI 이탈", "Target cell outside ROI"),
        "ROI 겹침 부족" => L("ROI 겹침 부족", "Low ROI overlap"),
        "ROI Coverage 부족" => L("ROI 높이값 부족", "Low ROI coverage"),
        "마크 검출 영역 중복" => L("마크 중복", "Overlapping marks"),
        "정렬 기록 불일치" => L("추종 기록 불일치", "Record mismatch"),
        "기준 파일 확인 실패" => L("기준 파일 오류", "Reference file error"),
        "비교 파일 확인 실패" => L("비교 파일 오류", "Moving file error"),
        _ => L("정렬 조건 불일치", "Alignment mismatch")
    };

    private static string L(string ko, string en) => OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English ? en : ko;
}
