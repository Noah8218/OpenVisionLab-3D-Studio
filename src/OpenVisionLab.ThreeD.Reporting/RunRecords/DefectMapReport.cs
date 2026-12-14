using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

/// <summary>Maps recorded native-grid decisions to operator-assigned die, pad and radial bands.</summary>
public static class DefectMapReport
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };

    private sealed record Layout(
        int SchemaVersion, string RecordSha256, string SourceSha256, string RecipeSha256, int RecipeIndex,
        string Notch, bool FlipHorizontal, string OriginCellId, Site[] Cells);

    private sealed record Site(string CellId, string Die, string Pad, string Band, bool Excluded, bool PartialDie);

    private sealed record Entry(Site Site, C3DCompletenessCellMetric Cell)
    {
        public bool Measured => !Site.Excluded && Cell.FiniteCellCount > 0;
        public bool Partial => Measured && (Site.PartialDie || Cell.MissingCellCount > 0);
        public string Status => Site.Excluded ? "제외" : !Measured ? "값 없음"
            : (Partial ? "부분 " : "") + (Cell.Decision == ResultStatus.Fail ? "NG" : "OK");
    }

    public static void WriteTemplate(string stepId, string recordPath, string recipePath, string outputPath)
    {
        if (!Path.GetExtension(outputPath).Equals(".json", StringComparison.OrdinalIgnoreCase)
            || File.Exists(outputPath) || Directory.Exists(outputPath))
        {
            throw new IOException("A new JSON file is required.");
        }

        var (record, recordHash, index, grid) = ReadGrid(recordPath, recipePath, step => step.Id == stepId);
        // A draft cannot pass the strict report reader until the operator supplies every mapping choice.
        var draft = new
        {
            schemaVersion = 1,
            recordSha256 = recordHash,
            sourceSha256 = record.Source.Sha256,
            recipeSha256 = record.Recipe.Sha256,
            recipeIndex = index,
            notch = "",
            flipHorizontal = (bool?)null,
            originCellId = "",
            cells = grid.Cells.Select(cell => new
            {
                cell.CellId, die = "", pad = "", band = "", excluded = (bool?)null, partialDie = (bool?)null
            })
        };
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        InspectionRunRecordReports.WriteAtomically(outputPath, writer => writer.Write(JsonSerializer.Serialize(draft, Options)), overwrite: false);
    }

    private static (InspectionRunRecord Record, string Hash, int Index, C3DCompletenessGridMetricOutput Grid)
        ReadGrid(string recordPath, string recipePath, Func<InspectionRunStepResult, bool> matches)
    {
        var record = InspectionRunRecordJson.ReadEvidence(recordPath, out var recordHash);
        var recipe = ToolRecipeDocumentStore.Load(recipePath, out var recipeHash);
        var steps = InspectionRunRecordReports.ValidateInspectionEvidence(record, recipe, recipeHash);
        if (record.WorkflowKind != RunRecordWorkflowKind.Inspection
            || !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(record.Source.Sha256)
            || steps.SingleOrDefault(matches) is not { CompletenessGrid: { } grid } step)
        {
            throw new InvalidDataException("Expected a recorded inspection grid.");
        }

        ValidateGrid(record, recipe, step, grid);
        return (record, recordHash, step.RecipeIndex, grid);
    }

    public static void Write(string layoutPath, string recordPath, string recipePath, string reportPath)
    {
        if (!Path.GetExtension(reportPath).Equals(".html", StringComparison.OrdinalIgnoreCase)
            || File.Exists(reportPath) || Directory.Exists(reportPath))
        {
            throw new IOException("A new HTML file is required.");
        }

        var layout = JsonSerializer.Deserialize<Layout>(File.ReadAllText(layoutPath), Options)
            ?? throw new InvalidDataException("A layout is required.");
        var (record, recordHash, _, grid) = ReadGrid(recordPath, recipePath, step => step.RecipeIndex == layout.RecipeIndex);
        if (layout.SchemaVersion != 1 || layout.Notch is not ("top" or "right" or "bottom" or "left" or "none")
            || !layout.RecordSha256.Equals(recordHash, StringComparison.OrdinalIgnoreCase)
            || !layout.RecipeSha256.Equals(record.Recipe.Sha256, StringComparison.OrdinalIgnoreCase)
            || !layout.SourceSha256.Equals(record.Source.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Expected a layout bound to a recorded completeness grid.");
        }

        var sites = new Dictionary<string, Site>();
        var pads = new HashSet<(string, string)>();
        foreach (var site in layout.Cells)
        {
            if (site is null || !ValidLabel(site.Die) || !ValidLabel(site.Pad) || !ValidLabel(site.Band)
                || !sites.TryAdd(site.CellId, site) || !pads.Add((site.Die, site.Pad)))
            {
                throw new InvalidDataException("Each cell and die-pad address must occur once.");
            }
        }

        if (sites.Count != grid.Cells.Count || !sites.ContainsKey(layout.OriginCellId)
            || layout.Cells.GroupBy(s => s.Die).Any(group => group.Any(s => s.PartialDie != group.First().PartialDie)))
        {
            throw new InvalidDataException("Incomplete layout or inconsistent die assignment.");
        }

        var entries = grid.Cells.Select(cell => new Entry(sites.TryGetValue(cell.CellId, out var site)
            ? site : throw new InvalidDataException("Unknown cell address."), cell)).ToArray();
        var html = Render(layout, entries, record.RecordedAtUtc);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
        InspectionRunRecordReports.WriteAtomically(reportPath, writer => writer.Write(html), overwrite: false);
    }

    private static bool ValidLabel(string value) =>
        value.Length is > 0 and <= 64 && value.Trim() == value && !value.Any(char.IsControl) && value.IndexOfAny(['\\', '/', ':']) < 0;

    private static void ValidateGrid(
        InspectionRunRecord record, ToolRecipeDocument recipe, InspectionRunStepResult step, C3DCompletenessGridMetricOutput grid)
    {
        var source = recipe.Source;
        var definition = recipe.Steps[step.RecipeIndex];
        var profile = grid.Profile;
        var region = grid.InspectionGridRegion;
        bool Matches(string id, ToolRecipeGridRectangle roi) =>
            recipe.Selections?.SingleOrDefault(s => s.Id == id) is { Kind: ToolRecipeSelectionKinds.GridRectangle } selection
            && selection.RootSourceId == source.Id && selection.FrameId == source.FrameId && selection.GridRectangle == roi
            && selection.SourceBinding is { } binding && binding.GridWidth == source.GridWidth && binding.GridHeight == source.GridHeight
            && binding.Format == source.Format && binding.ContentSha256.Equals(source.ContentSha256, StringComparison.OrdinalIgnoreCase)
            && (binding.OwnerEntityId is null || binding.OwnerEntityId == source.Id)
            && (binding.FrameId is null || binding.FrameId == source.FrameId) && (binding.Unit is null || binding.Unit == source.Unit)
            && (binding.RootSourceContentSha256 is null || binding.RootSourceContentSha256.Equals(source.ContentSha256, StringComparison.OrdinalIgnoreCase))
            && roi is { Row: >= 0, Column: >= 0, RowCount: > 0, ColumnCount: > 0 }
            && (long)roi.Column + roi.ColumnCount <= binding.GridWidth && (long)roi.Row + roi.RowCount <= binding.GridHeight;

        if (step.ToolId != "completeness-grid" || !definition.OutputEnabled || definition.AcceptanceLimitsConfigured == false
            || !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(source.ContentSha256)
            || record.SourceQualityEvidence?.Report?.Grid is { } size && (size.Width != source.GridWidth || size.Height != source.GridHeight)
            || definition.DualRoiRouting is { } routing && (routing.FirstRegionSelectionId != grid.ReferenceSelectionId
                || routing.SecondRegionSelectionId != grid.InspectionGridSelectionId)
            || step.Status is not (ResultStatus.Pass or ResultStatus.Fail) || grid.AggregateStatus != step.Status
            || !step.InputEntityIds.SequenceEqual([source.Id, grid.ReferenceSelectionId, grid.InspectionGridSelectionId])
            || grid.InspectionRegionArtifactId is not null || grid.InspectionRegionArtifactContentSha256 is not null
            || grid.InputEntityId != source.Id || grid.RootSourceEntityId != source.Id || grid.OutputEntityId != step.OutputEntityId
            || grid.Unit != source.Unit || grid.FrameId != source.FrameId || source.Format != "C3D"
            || !grid.InputContentSha256.Equals(record.Source.Sha256, StringComparison.OrdinalIgnoreCase)
            || !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(grid.ContentSha256)
            || !grid.ContentSha256.Equals(step.OutputContentSha256, StringComparison.OrdinalIgnoreCase)
            || !Matches(grid.ReferenceSelectionId, grid.ReferenceRegion) || !Matches(grid.InspectionGridSelectionId, region)
            || profile != C3DCompletenessGridProfile.FromRecipeParameters(definition.Parameters)
            || grid.PresencePolicy is null || grid.PresencePolicy != C3DCompletenessPresencePolicy.FromOptionalRecipeParameters(definition.Parameters)
            || grid.Cells.Count != (long)profile.Rows * profile.Columns || grid.CellOverlays?.Count != grid.Cells.Count)
        {
            throw new InvalidDataException("Expected an unmasked, source-bound grid with recorded decisions.");
        }

        var passed = 0;
        var ids = new HashSet<string>();
        for (var index = 0; index < grid.Cells.Count; index++)
        {
            var cell = grid.Cells[index];
            var overlay = grid.CellOverlays[index];
            if (cell is null || overlay is null || !ids.Add(cell.CellId)
                || cell.GridRow < 0 || cell.GridRow >= profile.Rows || cell.GridColumn < 0 || cell.GridColumn >= profile.Columns
                || cell.CellId != $"r{cell.GridRow + 1:D3}.c{cell.GridColumn + 1:D3}"
                || cell.Region is not { } roi || roi.RowCount != profile.CellHeightRows || roi.ColumnCount != profile.CellWidthColumns
                || roi.Row != region.Row + (long)cell.GridRow * profile.ZPitchRows
                || roi.Column != region.Column + (long)cell.GridColumn * profile.XPitchColumns
                || (long)roi.Row + roi.RowCount > (long)region.Row + region.RowCount
                || (long)roi.Column + roi.ColumnCount > (long)region.Column + region.ColumnCount
                || overlay.CellId != cell.CellId || overlay.Region != roi || overlay.Status != cell.Decision
                || cell.Decision is not (ResultStatus.Pass or ResultStatus.Fail)
                || cell.TotalCellCount != (long)roi.RowCount * roi.ColumnCount
                || cell.FiniteCellCount < 0 || cell.MissingCellCount < 0
                || (long)cell.FiniteCellCount + cell.MissingCellCount != cell.TotalCellCount
                || cell.FiniteCellCount == 0 && cell.Decision == ResultStatus.Pass)
            {
                throw new InvalidDataException("Invalid cell position, decision or coverage.");
            }
            if (cell.Decision == ResultStatus.Pass)
                passed++;
        }

        if (grid.PassedCellCount != passed || grid.FailedCellCount != grid.Cells.Count - passed
            || (grid.FailedCellCount == 0) != (step.Status == ResultStatus.Pass))
        {
            throw new InvalidDataException("Inconsistent grid counts.");
        }
    }

    private static string Render(Layout layout, Entry[] entries, DateTimeOffset recordedAt)
    {
        // Display order only. The native ROI and cell identity stay with the stored observation.
        var map = entries.GroupBy(e => layout.Notch switch
        {
            "right" => -e.Cell.GridColumn,
            "bottom" => -e.Cell.GridRow,
            "left" => e.Cell.GridColumn,
            _ => e.Cell.GridRow
        }).OrderBy(group => group.Key);

        var notch = layout.Notch switch
        {
            "right" => "오른쪽",
            "bottom" => "아래",
            "left" => "왼쪽",
            "top" => "위",
            _ => "없음"
        };
        var html = new StringBuilder($$"""
            <!doctype html><html lang="ko"><head><meta charset="utf-8">
            <meta name="viewport" content="width=device-width,initial-scale=1">
            <title>웨이퍼·패널 불량 맵</title><style>
            body{max-width:68rem;margin:auto;padding:1rem;font:1rem/1.5 system-ui;color:#173345}
            h1{font-size:1.6rem}h2{font-size:1.2rem}div{overflow:auto;padding:.3rem}
            table{border-collapse:collapse;font-variant-numeric:tabular-nums;width:100%}
            td,th{padding:.5rem;border:1px solid #c3d2db;text-align:left;overflow-wrap:anywhere;min-width:3rem}
            th,.off{background:#edf1f4}a{color:#08496f;text-underline-offset:.18em}
            .map td{min-width:7rem;padding:0}.map a{display:block;padding:.6rem;text-align:center}
            .ok{background:#d8f2eb}.ng{background:#ffddd0}.partial{border-bottom:4px dashed #936009}
            :target,:focus-visible{outline:3px solid #156ec1;outline-offset:-3px}
            </style></head><body><h1>웨이퍼·패널 불량 맵</h1>
            <p>{{recordedAt.UtcDateTime:yyyy-MM-dd HH:mm:ss}} UTC · 단계 {{layout.RecipeIndex + 1}} · 원본 노치 {{notch}}
            · {{(layout.Notch == "none" ? "패널" : "노치 방향 위쪽으로 표시")}} · 좌우 반전 {{(layout.FlipHorizontal ? "켜짐" : "꺼짐")}}</p>
            <div><table class="map"><caption>다이 / 패드 · 판정</caption><tbody>
            """);
        foreach (var row in map)
        {
            html.Append("<tr>");
            var ordered = row.OrderBy(e => layout.Notch switch
            {
                "right" => e.Cell.GridRow,
                "bottom" => -e.Cell.GridColumn,
                "left" => -e.Cell.GridRow,
                _ => e.Cell.GridColumn
            });
            foreach (var entry in layout.FlipHorizontal ? ordered.Reverse() : ordered)
            {
                var cell = entry.Cell;
                var tone = !entry.Measured ? "off" : cell.Decision == ResultStatus.Fail ? "ng" : "ok";
                var origin = cell.CellId == layout.OriginCellId ? "원점 · " : "";
                html.Append($"<td class=\"{tone}{(entry.Partial ? " partial" : "")}\"><a id=\"map-{cell.CellId}\" href=\"#roi-{cell.CellId}\">"
                    + $"{Address(entry)}<br>{origin}{entry.Status}</a></td>");
            }
            html.Append("</tr>");
        }

        html.Append("</tbody></table></div><h2>패드 집계</h2><p>측정·NG 건수에는 부분 다이와 일부 값이 없는 패드도 포함합니다. 값이 전혀 없거나 제외한 패드는 세지 않습니다.</p>"
            + "<div><table><thead><tr><th>구분</th><th>이름</th><th>측정</th><th>NG</th><th>부분</th><th>값 없음</th><th>제외</th></tr></thead><tbody>");
        Summary("전체", "—", entries);
        foreach (var group in entries.GroupBy(e => e.Site.Die))
            Summary("다이", group.Key, group);
        foreach (var group in entries.GroupBy(e => e.Site.Pad))
            Summary("패드", group.Key, group);
        foreach (var group in entries.GroupBy(e => e.Site.Band))
            Summary("반경 구간", group.Key, group);

        html.Append("</tbody></table></div><h2>원본 위치</h2><p>X 열, Y 행 (0부터 시작)</p><div><table><thead>"
            + "<tr><th>다이 / 패드</th><th>반경 구간</th><th>ROI</th><th>사용 샘플 / 전체</th><th>셀 판정</th><th>맵 표시</th></tr></thead><tbody>");
        foreach (var entry in entries.OrderBy(e => e.Cell.GridRow).ThenBy(e => e.Cell.GridColumn))
        {
            var cell = entry.Cell;
            var roi = cell.Region;
            html.Append($"<tr id=\"roi-{cell.CellId}\"><td><a href=\"#map-{cell.CellId}\">{Address(entry)}</a></td>"
                + $"<td>{WebUtility.HtmlEncode(entry.Site.Band)}</td><td>X {roi.Column}, Y {roi.Row} · {roi.ColumnCount} × {roi.RowCount}</td>"
                + $"<td>{cell.FiniteCellCount} / {cell.TotalCellCount}</td><td>{(cell.Decision == ResultStatus.Fail ? "NG" : "OK")}</td>"
                + $"<td>{entry.Status}{(entry.Site.PartialDie ? " · 부분 다이" : "")}</td></tr>");
        }
        return html.Append("</tbody></table></div></body></html>").ToString();

        static string Address(Entry e) => $"{WebUtility.HtmlEncode(e.Site.Die)} / {WebUtility.HtmlEncode(e.Site.Pad)}";

        void Summary(string kind, string label, IEnumerable<Entry> group) =>
            html.Append($"<tr><th>{kind}</th><td>{WebUtility.HtmlEncode(label)}</td><td>{group.Count(e => e.Measured)}</td>"
                + $"<td>{group.Count(e => e.Measured && e.Cell.Decision == ResultStatus.Fail)}</td><td>{group.Count(e => e.Partial)}</td>"
                + $"<td>{group.Count(e => !e.Site.Excluded && !e.Measured)}</td><td>{group.Count(e => e.Site.Excluded)}</td></tr>");
    }
}
