using System.IO;
using System.Windows;
using Microsoft.Win32;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

namespace OpenVisionLab.ThreeD.Shell.Dialogs;

/// <summary>
/// Owns only Shell source-file selection dialogs. Calibration, validation-set
/// state, source loading, and workflow policy remain with their existing owners.
/// </summary>
internal sealed class ShellSourceFileDialogService
{
    private readonly Func<Window> getOwner;

    public ShellSourceFileDialogService(Func<Window> getOwner)
    {
        this.getOwner = getOwner ?? throw new ArgumentNullException(nameof(getOwner));
    }

    public string? SelectC3DTextureImage()
    {
        var dialog = new OpenFileDialog
        {
            Title = DialogText("ThreeD.Texture.Select", "높이맵에 입힐 텍스처 영상 선택", "Select Texture Image for Height Map"),
            Filter = DialogText("ThreeD.Texture.Filter", "영상 파일|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff", "Image files|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff"),
            CheckFileExists = true,
            Multiselect = false
        };
        return TrySelectPath(dialog, out var path) ? path : null;
    }

    public bool TrySelectC3DSourcePath(out string path)
    {
        var dialog = new OpenFileDialog
        {
            Title = DialogText(
                "ThreeD.FileDialog.LoadC3D.Title",
                "레시피 티칭용 C3D 입력 불러오기",
                "Load C3D Input for Recipe Teaching"),
            Filter = DialogText(
                "ThreeD.FileDialog.LoadC3D.Filter",
                "C3D 높이 맵 (*.C3D)|*.C3D|모든 파일 (*.*)|*.*",
                "C3D height map (*.C3D)|*.C3D|All files (*.*)|*.*"),
            CheckFileExists = true,
            Multiselect = false
        };
        return TrySelectPath(dialog, out path);
    }

    public bool TrySelect3DDataPath(out string path)
    {
        var dialog = new OpenFileDialog
        {
            Title = DialogText(
                "ThreeD.FileDialog.Import3D.Title",
                "3D 데이터 가져오기",
                "Import 3D Data"),
            Filter = DialogText(
                "ThreeD.FileDialog.Import3D.Filter",
                "3D: C3D/GLB/STL/LAS/LAZ|*.C3D;*.GLB;*.STL;*.LAS;*.LAZ|C3D 높이 맵|*.C3D|GLB 메시|*.GLB|STL 메시|*.STL|LAS/LAZ 포인트 점군|*.LAS;*.LAZ",
                "3D: C3D/GLB/STL/LAS/LAZ|*.C3D;*.GLB;*.STL;*.LAS;*.LAZ|C3D height map|*.C3D|GLB mesh|*.GLB|STL mesh|*.STL|LAS/LAZ point cloud|*.LAS;*.LAZ"),
            CheckFileExists = true,
            Multiselect = false
        };
        return TrySelectPath(dialog, out path);
    }

    public bool TrySelectFirstRecipeSourcePath(
        string currentSourcePath,
        string currentFolderPath,
        out string path)
    {
        var source = currentSourcePath.Trim();
        var folder = currentFolderPath.Trim();
        var dialog = new OpenFileDialog
        {
            Title = DialogText(
                "ThreeD.FileDialog.FirstRecipeSource.Title",
                "새 레시피의 C3D 입력 선택",
                "Select C3D Input for New Recipe"),
            Filter = DialogText(
                "ThreeD.FileDialog.LoadC3D.Filter",
                "C3D 높이 맵 (*.C3D)|*.C3D|모든 파일 (*.*)|*.*",
                "C3D height map (*.C3D)|*.C3D|All files (*.*)|*.*"),
            CheckFileExists = true,
            Multiselect = false,
            InitialDirectory = File.Exists(source)
                ? Path.GetDirectoryName(source)
                : Directory.Exists(folder)
                    ? folder
                    : null
        };
        return TrySelectPath(dialog, out path);
    }

    public bool TrySelectRepeatabilityStudyPath(out string path)
    {
        var dialog = new OpenFileDialog
        {
            Title = DialogText("ThreeD.FileDialog.LoadRepeatability.Title", "두께 반복성 데이터 열기", "Open thickness repeatability data"),
            Filter = DialogText("ThreeD.FileDialog.LoadRepeatability.Filter", "두께 반복성 데이터|*.json|모든 파일|*.*", "Thickness repeatability data|*.json|All files|*.*"),
            CheckFileExists = true,
            Multiselect = false
        };
        return TrySelectPath(dialog, out path);
    }

    public bool TrySelectValidationSetSources(out IReadOnlyList<string> paths)
    {
        var dialog = new OpenFileDialog
        {
            Title = DialogText(
                "ThreeD.FileDialog.AddValidationSamples.Title",
                "반복 검증 C3D 샘플 추가",
                "Add Validation C3D Samples"),
            Filter = DialogText(
                "ThreeD.FileDialog.AddValidationSamples.Filter",
                "C3D 높이 맵 (*.c3d)|*.c3d|모든 파일 (*.*)|*.*",
                "C3D height maps (*.c3d)|*.c3d|All files (*.*)|*.*"),
            Multiselect = true,
            CheckFileExists = true
        };
        if (dialog.ShowDialog(getOwner()) != true)
        {
            paths = Array.Empty<string>();
            return false;
        }

        paths = dialog.FileNames;
        return true;
    }

    public bool TrySelectInspectionInputFiles(out IReadOnlyList<string> paths)
    {
        var english = OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English;
        var dialog = new OpenFileDialog
        {
            Title = english ? "Add Inspection C3D Inputs" : "검사할 C3D 입력 파일 추가",
            Filter = english
                ? "C3D height maps (*.c3d)|*.c3d|All files (*.*)|*.*"
                : "C3D 높이 맵 (*.c3d)|*.c3d|모든 파일 (*.*)|*.*",
            Multiselect = true,
            CheckFileExists = true
        };
        if (dialog.ShowDialog(getOwner()) != true)
        {
            paths = Array.Empty<string>();
            return false;
        }

        paths = dialog.FileNames;
        return true;
    }

    public bool TrySelectInspectionInputFolder(out IReadOnlyList<string> paths, out string error)
    {
        var english = OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English;
        var dialog = new OpenFolderDialog
        {
            Title = english ? "Add C3D Inputs from Folder" : "폴더에서 C3D 입력 추가",
            Multiselect = false
        };
        if (dialog.ShowDialog(getOwner()) != true)
        {
            paths = Array.Empty<string>();
            error = string.Empty;
            return false;
        }

        try
        {
            paths = Directory.EnumerateFiles(dialog.FolderName, "*", SearchOption.TopDirectoryOnly)
                .Where(path => string.Equals(Path.GetExtension(path), ".c3d", StringComparison.OrdinalIgnoreCase))
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            error = paths.Count == 0
                ? (english ? "The selected folder has no C3D files at its top level." : "선택한 폴더의 최상위에 C3D 파일이 없습니다.")
                : string.Empty;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            paths = Array.Empty<string>();
            error = exception.Message;
            return true;
        }
    }

    public void SelectInspectionReportPath(InspectionReportPathEventArgs request)
    {
        var dialog = CreateInspectionReportDialog(request);
        if (dialog.ShowDialog(getOwner()) == true) request.Path = dialog.FileName;
    }

    internal static SaveFileDialog CreateInspectionReportDialog(InspectionReportPathEventArgs request)
    {
        var title = request.Grouped
            ? DialogText("ThreeD.Inspection.ExportGroup", "묶음 최소·최대 내보내기", "Export group min/max")
            : DialogText("ThreeD.Inspection.ExportHistory", "측정 이력 내보내기", "Export measurement history");
        var scope = DialogText("ThreeD.Inspection.ReportScope", "목록 전체 저장 기록 {0}건", "All saved queue records ({0})");
        return new SaveFileDialog
        {
            Title = $"{title} · #{request.StepNumber} {request.Metric} · {string.Format(scope, request.Count)}",
            Filter = "HTML (*.html)|*.html",
            DefaultExt = ".html",
            FileName = request.Grouped ? "group-results.html" : "measurement-history.html",
            AddExtension = true,
            OverwritePrompt = false
        };
    }

    public bool TrySelectInspectionQueueCsvPath(out string path)
    {
        var english = OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English;
        var dialog = new SaveFileDialog
        {
            Title = english ? "Export Inspection Queue CSV" : "검사 목록 CSV 내보내기",
            Filter = english ? "CSV file (*.csv)|*.csv|All files (*.*)|*.*" : "CSV 파일 (*.csv)|*.csv|모든 파일 (*.*)|*.*",
            FileName = "inspection-results.csv",
            DefaultExt = ".csv",
            AddExtension = true,
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(getOwner()) != true)
        {
            path = string.Empty;
            return false;
        }

        path = dialog.FileName;
        return true;
    }

    private bool TrySelectPath(OpenFileDialog dialog, out string path)
    {
        if (dialog.ShowDialog(getOwner()) != true)
        {
            path = string.Empty;
            return false;
        }

        path = dialog.FileName;
        return true;
    }

    private static string DialogText(string key, string korean, string english) =>
        ThreeDLocalization.Shared.Resolve(key, korean, english);
}
