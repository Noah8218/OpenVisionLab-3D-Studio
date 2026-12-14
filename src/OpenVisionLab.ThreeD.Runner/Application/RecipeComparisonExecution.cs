using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;

internal static class RecipeComparisonExecution
{
    public const string Usage = "--compare-recipes <before> --against <after> --report <new.html>";
    private static readonly StringComparer Identity = StringComparer.OrdinalIgnoreCase;

    public static int Run(string[] args)
    {
        var values = new Dictionary<string, string>(Identity);
        if (args.Length != 6)
        {
            return WriteUsage();
        }

        for (var index = 0; index < args.Length; index += 2)
        {
            var flag = args[index];
            var value = args[index + 1];
            if (!Identity.Equals(flag, "--compare-recipes") && !Identity.Equals(flag, "--against") && !Identity.Equals(flag, "--report")
                || string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal) || !values.TryAdd(flag, value))
            {
                return WriteUsage();
            }
        }

        try
        {
            var beforePath = Path.GetFullPath(values["--compare-recipes"]);
            var afterPath = Path.GetFullPath(values["--against"]);
            var reportPath = Path.GetFullPath(values["--report"]);
            if (!Identity.Equals(Path.GetExtension(reportPath), ".html") || File.Exists(reportPath) || Directory.Exists(reportPath)
                || Path.GetFileName(reportPath).IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || Identity.Equals(reportPath, beforePath) || Identity.Equals(reportPath, afterPath))
            {
                throw new InvalidDataException("Recipe comparison requires a new .html report path.");
            }

            var before = ToolRecipeDocumentStore.Load(beforePath, out var beforeSha);
            var after = ToolRecipeDocumentStore.Load(afterPath, out var afterSha);
            var comparison = new Comparison(before, after, beforePath, afterPath);
            comparison.Build();
            WriteNew(reportPath, comparison.Render(beforeSha, afterSha));
            Console.WriteLine($"Recipe comparison written to {reportPath}");
            return 0;
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidDataException or IOException or UnauthorizedAccessException or JsonException
                or InvalidOperationException or NotSupportedException)
        {
            Console.Error.WriteLine($"Recipe comparison: {exception.Message}");
            return 4;
        }
    }

    private static int WriteUsage()
    {
        Console.Error.WriteLine($"Usage: OpenVisionLab.ThreeD.Runner {Usage}");
        return 2;
    }

    private sealed class Comparison(
        ToolRecipeDocument before, ToolRecipeDocument after, string beforePath, string afterPath)
    {
        private readonly List<Row> rows = [];
        private readonly List<ImpactCause> causes = [];
        private readonly Dictionary<string, ToolRecipeStep> oldSteps = Index(before.Steps, step => step.Id);
        private readonly Dictionary<string, ToolRecipeStep> newSteps = Index(after.Steps, step => step.Id);

        public void Build()
        {
            ValidateEntityIdentities(before);
            ValidateEntityIdentities(after);
            Text("name", "recipe", "", "레시피 이름", DisplayName(before.Name), DisplayName(after.Name), before.Name, after.Name);
            Text("info", "recipe", "", "분류", before.Category, after.Category);
            Text("info", "recipe", "", "검사 대상", before.InspectionTarget, after.InspectionTarget);
            Text("info", "recipe", "", "설명", before.Description, after.Description);
            CompareSource();
            CompareEntities(before.References, after.References, item => item.Id, item => item.Name, "기준",
                (left, right) => Text("condition", right.Id, right.Name, "기준 종류",
                    ReferenceKind(left.Kind), ReferenceKind(right.Kind), left.Kind, right.Kind));
            CompareEntities(before.Selections ?? [], after.Selections ?? [], item => item.Id, item => item.Name, "ROI",
                CompareSelection);
            CompareStepOrder();
            foreach (var id in oldSteps.Keys.Union(newSteps.Keys, Identity))
            {
                oldSteps.TryGetValue(id, out var left);
                newSteps.TryGetValue(id, out var right);
                if (left is null || right is null)
                {
                    rows.Add(new Row(left is null ? "added" : "removed", id, "", "Tool",
                        left is null ? null : StepLabel(before, left), right is null ? null : StepLabel(after, right)));
                    causes.Add(new ImpactCause(id, left?.OutputEntityId, right?.OutputEntityId, "Tool 구성"));
                    continue;
                }

                CompareStep(left, right);
            }

            foreach (var right in after.Steps.Where(step => oldSteps.ContainsKey(step.Id)))
            {
                var left = oldSteps[right.Id];
                var ownChanges = causes.Where(cause => Identity.Equals(cause.StepId, right.Id)).ToArray();
                var upstream = causes.Where(cause => !Identity.Equals(cause.StepId, right.Id)
                    && (cause.BeforeEntity is { } oldEntity && before.DependsOnEntity(left.Id, oldEntity)
                        || cause.AfterEntity is { } newEntity && after.DependsOnEntity(right.Id, newEntity))).ToArray();
                var relevant = ownChanges.Concat(upstream).ToArray();
                if (relevant.Length == 0
                    || (!relevant.Any(cause => cause.ResolvedPathChanged)
                        && string.Equals(before.CreateStepExecutionContext(left.Id),
                            after.CreateStepExecutionContext(right.Id), StringComparison.Ordinal)))
                {
                    continue;
                }

                var reasons = ownChanges.Select(_ => "직접 변경").Concat(upstream.Select(cause => cause.Description))
                    .Distinct(StringComparer.Ordinal);
                rows.Add(new Row("impact", right.Id, StepLabel(after, right), "검사 영향",
                    null, string.Join(" · ", reasons)));
            }
        }

        private void CompareSource()
        {
            var left = before.Source;
            var right = after.Source;
            var start = rows.Count;
            Text("name", right.Id, "원본", "표시 이름", DisplayName(left.Name), DisplayName(right.Name), left.Name, right.Name);
            Ident("condition", right.Id, "원본", "원본 연결", left.Id, right.Id, "원본", ignoreCase: true);
            var oldFile = ResolvePath(beforePath, left.Path);
            var newFile = ResolvePath(afterPath, right.Path);
            var resolvedPathChanged = !Identity.Equals(oldFile, newFile);
            Text("condition", right.Id, "원본", "원본 파일", FileLabel(left.Path), FileLabel(right.Path),
                resolvedPathChanged ? oldFile : newFile, newFile, includeTrace: false);
            Ident("condition", right.Id, "원본", "원본 데이터", left.ContentSha256, right.ContentSha256, "데이터", ignoreCase: true);
            Text("condition", right.Id, "원본", "파일 형식", left.Format, right.Format);
            Text("condition", right.Id, "원본", "높이 단위", left.Unit, right.Unit);
            Text("condition", right.Id, "원본", "원본 크기 (열 × 행)",
                GridSize(left.GridHeight, left.GridWidth), GridSize(right.GridHeight, right.GridWidth));
            Ident("condition", right.Id, "원본", "좌표계", left.FrameId, right.FrameId, "좌표계");
            Ident("condition", right.Id, "원본", "센서", left.SensorId, right.SensorId, "센서");
            Ident("condition", right.Id, "원본", "Calibration", left.MeasurementEvidence?.CalibrationId, right.MeasurementEvidence?.CalibrationId, "Calibration");
            Ident("condition", right.Id, "원본", "Calibration 좌표계", left.MeasurementEvidence?.CalibrationFrameId, right.MeasurementEvidence?.CalibrationFrameId, "좌표계");
            Ident("condition", right.Id, "원본", "Calibration 센서", left.MeasurementEvidence?.SensorId, right.MeasurementEvidence?.SensorId, "센서");
            Text("condition", right.Id, "원본", "높이 단위 설정", EvidenceState(left.MeasurementEvidence), EvidenceState(right.MeasurementEvidence));
            Text("condition", right.Id, "원본", "Calibration 만료 (UTC)", Date(left.MeasurementEvidence?.ExpiresAtUtc), Date(right.MeasurementEvidence?.ExpiresAtUtc));
            Text("info", right.Id, "원본", "Calibration 기록", left.MeasurementEvidence?.Evidence, right.MeasurementEvidence?.Evidence);
            Shape(right.Id, "원본", "데이터 취득 기록", left.AcquisitionProvenance, right.AcquisitionProvenance,
                AcquisitionLabel(left.AcquisitionProvenance), AcquisitionLabel(right.AcquisitionProvenance), "info");
            Text("condition", right.Id, "원본", "파일 크기", Size(left.ByteLength), Size(right.ByteLength));
            if (rows.Skip(start).Any(row => row.Category == "condition"))
            {
                causes.Add(new ImpactCause(null, left.Id, right.Id, "원본 조건", resolvedPathChanged));
            }
        }

        private void CompareStep(ToolRecipeStep left, ToolRecipeStep right)
        {
            var id = right.Id;
            var label = StepLabel(after, right);
            var start = rows.Count;
            var resolvedPathChanged = false;
            Text("name", id, label, "Tool 이름", DisplayName(left.ToolName), DisplayName(right.ToolName), left.ToolName, right.ToolName);
            Text("info", id, label, "그룹", left.Group?.Name, right.Group?.Name, left.Group?.Id, right.Group?.Id);
            Text("condition", id, label, "Tool 종류", ToolKind(left.ToolId), ToolKind(right.ToolId), left.ToolId, right.ToolId);
            Text("condition", id, label, "최소 입력 수", Count(left.MinimumInputCount), Count(right.MinimumInputCount));
            for (var index = 0; index < Math.Max(left.InputEntityIds.Count, right.InputEntityIds.Count); index++)
            {
                var oldInput = left.InputEntityIds.ElementAtOrDefault(index);
                var newInput = right.InputEntityIds.ElementAtOrDefault(index);
                if (!Identity.Equals(oldInput, newInput))
                {
                    Text("connection", id, label, InputRole(right, index),
                        EntityLabel(before, oldInput), EntityLabel(after, newInput), oldInput, newInput);
                }
            }

            CompareRoiRole("첫 번째 영역", left.DualRoiRouting?.FirstRegionSelectionId, right.DualRoiRouting?.FirstRegionSelectionId);
            CompareRoiRole("두 번째 영역", left.DualRoiRouting?.SecondRegionSelectionId, right.DualRoiRouting?.SecondRegionSelectionId);
            Ident("connection", id, label, "출력 연결", left.OutputEntityId, right.OutputEntityId, "출력", ignoreCase: true);
            Text("condition", id, label, "출력 사용", Enabled(left.OutputEnabled), Enabled(right.OutputEnabled));
            Text("condition", id, label, "판정 기준", Acceptance(left.AcceptanceLimitsConfigured), Acceptance(right.AcceptanceLimitsConfigured));

            var oldParameters = Index(left.Parameters ?? [], parameter => parameter.Name);
            var newParameters = Index(right.Parameters ?? [], parameter => parameter.Name);
            var previousUnit = StepUnit(before, left);
            var currentUnit = StepUnit(after, right);
            foreach (var name in oldParameters.Keys.Union(newParameters.Keys, Identity))
            {
                var oldValue = oldParameters.GetValueOrDefault(name)?.Value;
                var newValue = newParameters.GetValueOrDefault(name)?.Value;
                var labelInfo = ParameterLabel(name);
                if (name.EndsWith("Path", StringComparison.Ordinal))
                {
                    var oldFile = ResolvePath(beforePath, oldValue);
                    var newFile = ResolvePath(afterPath, newValue);
                    resolvedPathChanged |= !Identity.Equals(oldFile, newFile);
                    Text("condition", id, label, labelInfo.Label, FileLabel(oldValue), FileLabel(newValue),
                        Identity.Equals(oldFile, newFile) ? newFile : oldFile, newFile, includeTrace: false);
                }
                else if (labelInfo.Private)
                {
                    Ident("condition", id, label, labelInfo.Label, oldValue, newValue, labelInfo.Label);
                }
                else
                {
                    Text("condition", id, label, labelInfo.Label,
                        ParameterValue(oldValue, ParameterUnit(name, labelInfo.Unit, previousUnit), labelInfo.Measurement),
                        ParameterValue(newValue, ParameterUnit(name, labelInfo.Unit, currentUnit), labelInfo.Measurement),
                        oldValue, newValue, compareStored: true);
                }
            }

            var oldSidecar = ResolvePath(beforePath, left.SignedDeltaSidecar?.Path);
            var newSidecar = ResolvePath(afterPath, right.SignedDeltaSidecar?.Path);
            var sidecarPathChanged = !Identity.Equals(oldSidecar, newSidecar);
            resolvedPathChanged |= sidecarPathChanged;
            Text("condition", id, label, "저장 결과 파일", FileLabel(left.SignedDeltaSidecar?.Path), FileLabel(right.SignedDeltaSidecar?.Path),
                sidecarPathChanged ? oldSidecar : newSidecar, newSidecar, includeTrace: false);
            CompareSidecar(left.SignedDeltaSidecar, right.SignedDeltaSidecar, id, label);
            if (rows.Skip(start).Any(row => row.Category is "condition" or "connection"))
            {
                causes.Add(new ImpactCause(id, left.OutputEntityId, right.OutputEntityId, label, resolvedPathChanged));
            }

            void CompareRoiRole(string role, string? oldId, string? newId)
            {
                if (!Identity.Equals(oldId, newId))
                {
                    Text("connection", id, label, role, EntityLabel(before, oldId), EntityLabel(after, newId), oldId, newId);
                }
            }
        }

        private void CompareSidecar(
            ToolRecipeSignedDeltaSidecarReference? left, ToolRecipeSignedDeltaSidecarReference? right, string id, string name)
        {
            Ident("condition", id, name, "저장 결과 데이터", left?.ContentSha256, right?.ContentSha256, "데이터", ignoreCase: true);
            Ident("condition", id, name, "저장 결과 값", left?.OutputContentSha256, right?.OutputContentSha256, "데이터", ignoreCase: true);
            Ident("condition", id, name, "저장 결과 원본", left?.CurrentSourceContentSha256, right?.CurrentSourceContentSha256, "원본", ignoreCase: true);
            Ident("condition", id, name, "저장 결과 배경", left?.BackgroundContentSha256, right?.BackgroundContentSha256, "배경", ignoreCase: true);
            Text("condition", id, name, "저장 결과 크기·원점", SidecarGrid(left), SidecarGrid(right));
            Text("condition", id, name, "저장 결과 단위", left?.Unit, right?.Unit);
            Ident("condition", id, name, "저장 결과 좌표계", left?.FrameId, right?.FrameId, "좌표계");
            Shape(id, name, "저장 결과 연결", left, right, left is null ? null : "이전 연결", right is null ? null : "다른 연결",
                "condition", onlyWhenNoOtherChange: true);
        }

        private void CompareSelection(ToolRecipeSelection left, ToolRecipeSelection right)
        {
            var id = right.Id;
            var label = DisplayName(right.Name);
            Text("condition", id, label, "ROI 종류", RoiKind(left.Kind), RoiKind(right.Kind), left.Kind, right.Kind);
            Text("condition", id, label, "사각 영역", Rectangle(left.GridRectangle), Rectangle(right.GridRectangle));
            Text("condition", id, label, "원형 영역", Circle(left.GridCircle), Circle(right.GridCircle));
            Shape(id, label, "다각형", left.GridPolygon, right.GridPolygon, Polygon(left.GridPolygon), Polygon(right.GridPolygon));
            Shape(id, label, "3D 영역", left.OrientedBox3D, right.OrientedBox3D, Box(left.OrientedBox3D), Box(right.OrientedBox3D));
            Shape(id, label, "선택점", left.Points, right.Points, Points(left.Points), Points(right.Points));
            Shape(id, label, "대응점", left.Rows, right.Rows, Matches(left.Rows), Matches(right.Rows));
            Shape(id, label, "대응 기준", left.CorrespondenceDescriptor, right.CorrespondenceDescriptor,
                Correspondence(left.CorrespondenceDescriptor), Correspondence(right.CorrespondenceDescriptor));
            Ident("connection", id, label, "원본 연결", left.RootSourceId, right.RootSourceId, "원본", ignoreCase: true);
            if (!Identity.Equals(left.SourceBinding.OwnerEntityId, right.SourceBinding.OwnerEntityId))
            {
                Text("connection", id, label, "연결 대상", EntityLabel(before, left.SourceBinding.OwnerEntityId),
                    EntityLabel(after, right.SourceBinding.OwnerEntityId), left.SourceBinding.OwnerEntityId, right.SourceBinding.OwnerEntityId);
            }

            Ident("condition", id, label, "좌표계", left.FrameId, right.FrameId, "좌표계");
            Ident("condition", id, label, "연결 좌표계", left.SourceBinding.FrameId, right.SourceBinding.FrameId, "좌표계");
            Ident("condition", id, label, "연결 데이터", left.SourceBinding.ContentSha256, right.SourceBinding.ContentSha256, "데이터", ignoreCase: true);
            Ident("condition", id, label, "연결 원본 데이터", left.SourceBinding.RootSourceContentSha256, right.SourceBinding.RootSourceContentSha256, "데이터", ignoreCase: true);
            Text("condition", id, label, "연결 형식", left.SourceBinding.Format, right.SourceBinding.Format);
            Text("condition", id, label, "연결 단위", left.SourceBinding.Unit, right.SourceBinding.Unit);
            Text("condition", id, label, "연결된 입력 크기 (열 × 행)", GridSize(left.SourceBinding.GridHeight, left.SourceBinding.GridWidth),
                GridSize(right.SourceBinding.GridHeight, right.SourceBinding.GridWidth));
        }

        private void CompareEntities<T>(
            IReadOnlyList<T> left, IReadOnlyList<T> right, Func<T, string> key, Func<T, string> name,
            string category, Action<T, T> compare) where T : class
        {
            var oldItems = Index(left, key);
            var newItems = Index(right, key);
            foreach (var id in oldItems.Keys.Union(newItems.Keys, Identity))
            {
                oldItems.TryGetValue(id, out var oldItem);
                newItems.TryGetValue(id, out var newItem);
                if (oldItem is null || newItem is null)
                {
                    rows.Add(new Row(oldItem is null ? "added" : "removed", id, "", category,
                        oldItem is null ? null : DisplayName(name(oldItem)), newItem is null ? null : DisplayName(name(newItem))));
                    causes.Add(new ImpactCause(null, oldItem is null ? null : id, newItem is null ? null : id, category));
                    continue;
                }

                Text("name", id, DisplayName(name(newItem)), $"{category} 이름",
                    DisplayName(name(oldItem)), DisplayName(name(newItem)), name(oldItem), name(newItem));
                var start = rows.Count;
                compare(oldItem, newItem);
                if (rows.Count > start)
                {
                    causes.Add(new ImpactCause(null, key(oldItem), key(newItem), $"{category} · {DisplayName(name(newItem))}"));
                }
            }
        }

        private void CompareStepOrder()
        {
            var oldOrder = before.Steps.Where(step => newSteps.ContainsKey(step.Id)).Select(step => step.Id).ToArray();
            var newOrder = after.Steps.Where(step => oldSteps.ContainsKey(step.Id)).Select(step => step.Id).ToArray();
            if (oldOrder.SequenceEqual(newOrder, Identity))
            {
                return;
            }

            var oldRanks = oldOrder.Select((id, index) => (id, index)).ToDictionary(pair => pair.id, pair => pair.index, Identity);
            for (var index = 0; index < newOrder.Length; index++)
            {
                var id = newOrder[index];
                if (oldRanks[id] != index)
                {
                    rows.Add(new Row("order", id, DisplayName(newSteps[id].ToolName), "단계 순서",
                        StepLabel(before, oldSteps[id]), StepLabel(after, newSteps[id])));
                }
            }
        }

        private void Text(string category, string id, string subject, string field,
            string? oldText, string? newText, string? oldTrace = null, string? newTrace = null,
            bool compareStored = false, bool includeTrace = true)
        {
            if (compareStored ? oldTrace == newTrace : oldText == newText && oldTrace == newTrace)
            {
                return;
            }

            if (oldText is not null && oldText == newText)
            {
                oldText = $"{oldText} · 이전";
                newText = $"{newText} · 변경";
            }

            rows.Add(new Row(category, id, subject, field, oldText, newText,
                includeTrace ? oldTrace : null, includeTrace ? newTrace : null));
        }

        private void Ident(string category, string id, string subject, string field,
            string? oldId, string? newId, string label, bool ignoreCase = false)
        {
            if (string.Equals(oldId, newId, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                return;
            }

            Text(category, id, subject, field, oldId is null ? null : $"이전 {label}", newId is null ? null : $"다른 {label}", oldId, newId);
        }

        private void Shape<T>(string id, string subject, string field, T? oldShape, T? newShape,
            string? oldText, string? newText, string category = "condition", bool onlyWhenNoOtherChange = false) where T : class
        {
            var oldValue = JsonSerializer.Serialize(oldShape);
            var newValue = JsonSerializer.Serialize(newShape);
            if (oldValue != newValue && (!onlyWhenNoOtherChange || !rows.Any(row => row.EntityId == id
                    && row.Field.StartsWith("저장 결과", StringComparison.Ordinal))))
            {
                if (oldText == newText)
                {
                    oldText = oldText is null ? null : $"{oldText} · 이전";
                    newText = newText is null ? "변경" : $"{newText} · 변경";
                }
                Text(category, id, subject, field, oldText, newText);
            }
        }

        public string Render(string beforeSha, string afterSha)
        {
            var html = new StringBuilder("""
                <!doctype html>
                <html lang="ko"><meta charset="utf-8">
                <meta name="viewport" content="width=device-width,initial-scale=1">
                <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'">
                <title>레시피 비교</title>
                <style>
                :root{color-scheme:light dark}body{font:16px/1.6 system-ui,sans-serif;max-width:1000px;margin:auto;padding:28px;color:#14252a;background:#f6f8f8}
                h1,h2{line-height:1.25}header p{margin:.3em 0}.report{overflow:auto}table{width:100%;border-collapse:collapse;table-layout:fixed}
                th,td{padding:.55em .65em;text-align:left;vertical-align:top;border-bottom:1px solid #c8d4d9;overflow-wrap:anywhere}
                th:first-child{width:40%}li{margin:.2em 0}details{margin:1em 0}summary{font-weight:600;cursor:pointer}
                @media(prefers-color-scheme:dark){body{color:#e7f1f4;background:#172329}th,td{border-color:#415258}}
                </style>
                """);
            html.Append($"<body><main data-before-sha=\"{E(beforeSha)}\" data-after-sha=\"{E(afterSha)}\""
                + $" data-before-source=\"{E(before.Source.Id)}\" data-after-source=\"{E(after.Source.Id)}\">");
            html.Append($"<header><h1>레시피 비교</h1><p>이전 · {E(DisplayName(before.Name))}</p><p>이후 · {E(DisplayName(after.Name))}</p></header>");
            var impact = rows.Where(row => row.Category == "impact").ToArray();
            html.Append("<section><h2>영향받는 Tool</h2>");
            if (impact.Length == 0) html.Append("<p>계산 조건이 달라진 기존 Tool이 없습니다.</p>");
            else
            {
                html.Append("<ul>");
                foreach (var row in impact)
                    html.Append($"<li data-kind=\"impact\" data-entity=\"{E(row.EntityId)}\"><strong>{E(row.Subject)}</strong> · {E(row.After)}</li>");
                html.Append("</ul>");
            }
            html.Append("</section><section><h2>변경 내용</h2>");
            WriteRows("추가 · 삭제", row => row.Category is "added" or "removed", true);
            WriteRows("조건 · 연결", row => row.Category is "condition" or "connection", true);
            WriteRows("순서", row => row.Category == "order", true);
            WriteRows("이름 · 표시 정보", row => row.Category is "name" or "info", false);
            if (rows.Count == 0) html.Append("<p>변경 사항이 없습니다.</p>");
            html.Append("</section><details><summary>계산 조건이 같은 Tool</summary><ul>");
            var impacted = impact.Select(row => row.EntityId).ToHashSet(Identity);
            foreach (var step in after.Steps.Where(step => oldSteps.ContainsKey(step.Id) && !impacted.Contains(step.Id)))
                html.Append($"<li data-kind=\"common\" data-entity=\"{E(step.Id)}\">{E(StepLabel(after, step))}</li>");
            html.Append("</ul></details></main></body></html>");
            return html.ToString();

            void WriteRows(string title, Func<Row, bool> predicate, bool open)
            {
                var group = rows.Where(predicate).ToArray();
                if (group.Length == 0) return;
                html.Append(open ? "<details open>" : "<details>");
                html.Append($"<summary>{E(title)} · {group.Length}</summary><div class=\"report\"><table>");
                html.Append("<thead><tr><th scope=\"col\">항목</th><th scope=\"col\">이전</th><th scope=\"col\">이후</th></tr></thead><tbody>");
                foreach (var row in group)
                {
                    var status = row.Category switch { "added" => " · 추가", "removed" => " · 삭제", _ => "" };
                    html.Append($"<tr data-kind=\"{E(row.Category)}\" data-entity=\"{E(row.EntityId)}\"");
                    if (row.BeforeTrace is not null) html.Append($" data-before=\"{E(row.BeforeTrace)}\"");
                    if (row.AfterTrace is not null) html.Append($" data-after=\"{E(row.AfterTrace)}\"");
                    html.Append($"><th scope=\"row\">{E(string.IsNullOrEmpty(row.Subject) ? row.Field + status : row.Subject + " · " + row.Field)}</th>");
                    html.Append($"<td>{E(row.Before ?? "—")}</td><td>{E(row.After ?? "—")}</td></tr>");
                }
                html.Append("</tbody></table></div></details>");
            }
        }
    }

    private static Dictionary<string, T> Index<T>(IEnumerable<T> items, Func<T, string> key)
    {
        var result = new Dictionary<string, T>(Identity);
        foreach (var item in items)
        {
            var id = key(item);
            if (string.IsNullOrWhiteSpace(id) || id != id.Trim() || !result.TryAdd(id, item))
                throw new InvalidDataException("Recipe comparison requires unambiguous IDs and parameter names.");
        }

        return result;
    }

    private static void ValidateEntityIdentities(ToolRecipeDocument document)
    {
        _ = Index(document.References.Select(item => item.Id).Concat((document.Selections ?? []).Select(item => item.Id))
            .Concat(document.Steps.Select(step => step.OutputEntityId)).Append(document.Source.Id), id => id);
        foreach (var step in document.Steps)
        {
            _ = Index(step.Parameters ?? [], parameter => parameter.Name);
        }
    }

    private static string InputRole(ToolRecipeStep step, int index) =>
        ToolRecipeSelectionContract.TryGetRequirement(step.ToolId, index, out var route)
            ? route.Role switch
            {
                ToolRecipeSelectionRoles.ReferenceRegion => "기준 영역",
                ToolRecipeSelectionRoles.MeasurementRegion => "측정 영역",
                ToolRecipeSelectionRoles.InspectionRegion => "검사 영역",
                ToolRecipeSelectionRoles.FirstRegion => "첫 번째 영역",
                ToolRecipeSelectionRoles.SecondRegion => "두 번째 영역",
                ToolRecipeSelectionRoles.SearchRegion => "검색 영역",
                ToolRecipeSelectionRoles.LinePoints => "선 기준점",
                ToolRecipeSelectionRoles.PlanePoints => "평면 기준점",
                ToolRecipeSelectionRoles.MeasurementPoints => "측정점",
                ToolRecipeSelectionRoles.Correspondences => "대응점",
                _ => "ROI"
            }
            : index == 0 ? "주 입력" : $"입력 {index + 1}";

    private static string? EntityLabel(ToolRecipeDocument document, string? id)
    {
        if (id is null) return null;
        if (Identity.Equals(id, document.Source.Id)) return $"원본 · {DisplayName(document.Source.Name)}";
        var selection = (document.Selections ?? []).FirstOrDefault(item => Identity.Equals(item.Id, id));
        if (selection is not null) return $"ROI · {DisplayName(selection.Name)}";
        var reference = document.References.FirstOrDefault(item => Identity.Equals(item.Id, id));
        if (reference is not null) return $"기준 · {DisplayName(reference.Name)}";
        var producer = document.Steps.FirstOrDefault(step => Identity.Equals(step.OutputEntityId, id));
        return producer is not null ? $"{StepLabel(document, producer)} 출력" : "미연결";
    }

    private static string StepLabel(ToolRecipeDocument document, ToolRecipeStep step)
    {
        var order = document.Steps.TakeWhile(item => !Identity.Equals(item.Id, step.Id)).Count() + 1;
        return $"{order}. {DisplayName(step.ToolName)}";
    }

    private static string DisplayName(string text)
    {
        if (text.EndsWith(".ov3d-recipe.json", StringComparison.OrdinalIgnoreCase))
            return FileLabel(text)!;
        if (text.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            return FileLabel(text)![..^5];
        if (Path.IsPathFullyQualified(text)) return FileLabel(text) ?? text;
        return text;
    }

    private static string? FileLabel(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var file = path[(path.LastIndexOfAny(['/', '\\']) + 1)..];
        const string recipeSuffix = ".ov3d-recipe.json";
        return file.EndsWith(recipeSuffix, StringComparison.OrdinalIgnoreCase) ? file[..^recipeSuffix.Length] : file;
    }

    private static string? ResolvePath(string recipePath, string? path) =>
        string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path, Path.GetDirectoryName(recipePath)!);

    private static string? ParameterValue(string? value, string? unit, bool measurement)
    {
        if (value is null) return null;
        if (value.StartsWith('{') || value.StartsWith('[')
            || value.Length == 64 && value.All(Uri.IsHexDigit))
        {
            return "설정 있음";
        }

        if (value.Contains('/') || value.Contains('\\')) return FileLabel(value);
        return measurement && !string.IsNullOrWhiteSpace(unit) ? $"{value} {unit}" : value;
    }

    private static string StepUnit(ToolRecipeDocument document, ToolRecipeStep step) =>
        (document.Selections ?? []).FirstOrDefault(selection =>
            selection.SourceBinding.OwnerEntityId is { } owner
            && Identity.Equals(owner, step.InputEntityIds.FirstOrDefault())
            && step.InputEntityIds.Contains(selection.Id, Identity))?.SourceBinding.Unit ?? document.Source.Unit;

    private static string ParameterUnit(string name, string? explicitUnit, string sourceUnit) =>
        explicitUnit ?? (name is "ExpectedNetVolume" or "VolumeTolerance" ? $"{sourceUnit}^3" : sourceUnit);

    private static (string Label, string? Unit, bool Measurement, bool Private) ParameterLabel(string name) => name switch
    {
        "MinimumThickness" => ("두께 하한", null, true, false),
        "MaximumThickness" => ("두께 상한", null, true, false),
        "MaximumReferenceFitRms" => ("기준면 피팅 RMS 상한", null, true, false),
        "MaximumPeakToValley" => ("PV 상한", null, true, false),
        "MaximumRms" => ("RMS 상한", null, true, false),
        "MaximumFlatness" => ("평탄도 상한", null, true, false),
        "MinimumValidSampleCount" => ("최소 샘플 수", "개", true, false),
        "MinimumReferenceSampleCount" => ("기준 영역 최소 샘플 수", "개", true, false),
        "MinimumMeasurementSampleCount" => ("측정 영역 최소 샘플 수", "개", true, false),
        "ExpectedDistance" => ("기준 거리", null, true, false),
        "DistanceTolerance" => ("거리 공차", null, true, false),
        "ExpectedPlanarWidth" => ("기준 평면 폭", null, true, false),
        "PlanarWidthTolerance" => ("평면 폭 공차", null, true, false),
        "ExpectedElevationAngleDegrees" => ("기준 기울기", "°", true, false),
        "ElevationAngleToleranceDegrees" => ("기울기 공차", "°", true, false),
        "ExpectedGap" => ("기준 갭", null, true, false),
        "GapTolerance" => ("갭 공차", null, true, false),
        "ExpectedFlush" => ("기준 단차", null, true, false),
        "FlushTolerance" => ("단차 공차", null, true, false),
        "ExpectedNetVolume" => ("기준 부피", null, true, false),
        "VolumeTolerance" => ("부피 공차", null, true, false),
        "ExpectedWidth" => ("기준 폭", null, true, false),
        "WidthTolerance" => ("폭 공차", null, true, false),
        "ExpectedHeightRange" => ("기준 높이 범위", null, true, false),
        "HeightTolerance" => ("높이 공차", null, true, false),
        "KernelSize" => ("커널 크기", "셀", true, false),
        "Method" => ("방식", null, false, false),
        "MissingValuePolicy" => ("값이 없는 셀 처리", null, false, false),
        "BoundaryPolicy" => ("경계 처리", null, false, false),
        "BackgroundPath" => ("기준 파일", null, false, false),
        "BackgroundEntityId" => ("기준 파일 연결", null, false, true),
        "BackgroundContentSha256" => ("기준 파일 데이터", null, false, true),
        "BackgroundFrameId" => ("기준 파일 좌표계", null, false, true),
        "BackgroundByteLength" => ("기준 파일 크기", "B", true, false),
        "BackgroundWidth" => ("기준 파일 열 수", "셀", true, false),
        "BackgroundHeight" => ("기준 파일 행 수", "셀", true, false),
        "BackgroundUnit" => ("기준 파일 높이 단위", null, false, false),
        "Threshold" => ("높이 임계값", "raw-height", true, false),
        "WindowSize" => ("커널 크기", "셀", true, false),
        "MaximumAbsoluteDeviation" => ("편차 임계값", "raw-height", true, false),
        "MinimumValidNeighbors" => ("최소 주변 샘플 수", "개", true, false),
        _ when name.EndsWith("Sha256", StringComparison.OrdinalIgnoreCase) => ("연결 데이터", null, false, true),
        _ when name.EndsWith("Id", StringComparison.Ordinal) => ("연결 대상", null, false, true),
        _ => (SeparateWords(name), null, false, false)
    };

    private static string SeparateWords(string name) =>
        System.Text.RegularExpressions.Regex.Replace(name, @"(?<=[a-z0-9])(?=[A-Z])", " ");

    private static string ToolKind(string value) => string.Join(" ", value.Split('-', StringSplitOptions.RemoveEmptyEntries)
        .Select(word => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(word)));

    private static string ReferenceKind(string kind) => kind switch
    {
        "reference-plane" => "기준면",
        "datum-plane" => "데이텀 평면",
        "grid-rectangle" => "사각 영역",
        "point-set" => "선택점",
        _ => ToolKind(kind)
    };

    private static string RoiKind(string kind) => kind switch
    {
        ToolRecipeSelectionKinds.GridRectangle => "사각 영역",
        ToolRecipeSelectionKinds.GridCircle => "원형 영역",
        ToolRecipeSelectionKinds.GridPolygon => "다각형",
        ToolRecipeSelectionKinds.OrientedBox3D => "3D 영역",
        ToolRecipeSelectionKinds.PointSet => "선택점",
        _ => "대응점"
    };

    private static string? EvidenceState(HeightMeasurementEvidence? evidence) => evidence?.State switch
    {
        HeightMeasurementEvidenceState.RawHeight => "raw-height",
        HeightMeasurementEvidenceState.DeclaredUnit => "단위만 지정",
        HeightMeasurementEvidenceState.CalibratedPhysical => "Calibration 적용",
        HeightMeasurementEvidenceState.Unavailable => "없음",
        _ => null
    };

    private static string? AcquisitionLabel(ToolRecipeAcquisitionProvenance? evidence) =>
        evidence is null ? null : evidence.State == ToolRecipeAcquisitionProvenanceState.Available ? "데이터 취득 기록 있음" : "데이터 취득 기록 없음";

    private static string Enabled(bool value) => value ? "사용" : "사용 안 함";
    private static string Acceptance(bool? value) => value == false ? "미설정" : "설정";
    private static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);
    private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);
    private static string? Size(long? value) => value is null ? null : FormattableString.Invariant($"{value} B");
    private static string? Date(DateTimeOffset? value) => value?.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    private static string? GridSize(int? rows, int? columns) => rows is null && columns is null
        ? null : FormattableString.Invariant($"{columns?.ToString(CultureInfo.InvariantCulture) ?? "—"} 열 × {rows?.ToString(CultureInfo.InvariantCulture) ?? "—"} 행");
    private static string? SidecarGrid(ToolRecipeSignedDeltaSidecarReference? sidecar) => sidecar is null ? null
        : FormattableString.Invariant($"{sidecar.Width} 열 × {sidecar.Height} 행 · 원점 X {sidecar.GridOriginColumn}, Y {sidecar.GridOriginRow}");
    private static string? Rectangle(ToolRecipeGridRectangle? roi) => roi is null ? null
        : FormattableString.Invariant($"X 열 {roi.Column} · Y 행 {roi.Row} · 너비 {roi.ColumnCount}셀 × 높이 {roi.RowCount}셀");
    private static string? Circle(ToolRecipeGridCircle? roi) => roi is null ? null
        : FormattableString.Invariant($"중심 X 열 {roi.CenterColumn} · Y 행 {roi.CenterRow} · 반지름 {Number(roi.Radius)}셀");
    private static string? Polygon(ToolRecipeGridPolygon? roi) => roi is null ? null
        : string.Join(" · ", roi.Vertices.Select(vertex => $"X 열 {Number(vertex.Column)}, Y 행 {Number(vertex.Row)}"));
    private static string? Box(ToolRecipeOrientedBox3D? roi) => roi is null ? null
        : $"중심 {Xyz(roi.Center)} · 축별 크기의 절반 {Xyz(roi.HalfExtents)} · X축 {Xyz(roi.AxisX)} · Y축 {Xyz(roi.AxisY)} · Z축 {Xyz(roi.AxisZ)}";
    private static string? Points(IReadOnlyList<ToolRecipeSelectionPoint>? points) => points is null ? null
        : string.Join(" · ", points.Select(point => FormattableString.Invariant(
            $"X 열 {point.Locator.Column}, Y 행 {point.Locator.Row}, Z 높이 {Number(point.RawHeight)}")));
    private static string? Matches(IReadOnlyList<ToolRecipeLandmarkCorrespondence>? rows) => rows is null ? null
        : string.Join(" · ", rows.Select(row => Xyz(row.ReferencePosition)));
    private static string? Correspondence(ToolRecipeLandmarkCorrespondenceDescriptor? item) =>
        item is null ? null : $"기준점 단위 {item.ReferenceUnit}";
    private static string Xyz(ToolRecipeXyz item) => $"({Number(item.X)}, {Number(item.Y)}, {Number(item.Z)})";
    private static string E(string? value) => WebUtility.HtmlEncode(value ?? "");

    private static void WriteNew(string path, string text)
    {
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $".recipe-comparison-{Guid.NewGuid():N}.tmp");
        var ownsTemporary = false;
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemporary = true;
                using var writer = new StreamWriter(stream, new UTF8Encoding(false));
                writer.Write(text);
            }
            File.Move(temporaryPath, path, overwrite: false);
            ownsTemporary = false;
        }
        finally
        {
            if (ownsTemporary) File.Delete(temporaryPath);
        }
    }

    private sealed record Row(string Category, string EntityId, string Subject, string Field,
        string? Before, string? After, string? BeforeTrace = null, string? AfterTrace = null);

    private sealed record ImpactCause(
        string? StepId, string? BeforeEntity, string? AfterEntity, string Description, bool ResolvedPathChanged = false);
}
