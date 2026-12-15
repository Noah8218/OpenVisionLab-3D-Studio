using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using OpenVisionLab.ThreeD.Tools;
using Xunit;

namespace OpenVisionLab.ThreeD.Reporting.Tests;

public sealed class ObjectValidationReportTests : IDisposable
{
    private readonly string _root = ReportingTestRoot.Create(nameof(ObjectValidationReportTests));
    private string Recipe => Path.Combine(_root, "private-recipe.json");
    private string Labels => Path.Combine(_root, "labels.json");
    private string Report => Path.Combine(_root, "report.html");
    private string[] Records => Enumerable.Range(0, 3).Select(i => Path.Combine(_root, $"record-{i}.json")).ToArray();

    public void Dispose() => ReportingTestRoot.DeleteBestEffort(_root);

    [Fact]
    public void ExplicitIndependentLabelsRecoverTheObjectMatrixAndExcludeUnmeasuredResults()
    {
        var labels = Fixture();
        Assert.Throws<IOException>(() => ObjectValidationReport.WriteTemplate("pads", Recipe, Records, Labels));
        Assert.Throws<InvalidDataException>(() => ObjectValidationReport.Write(Labels, Recipe, Records, Report));
        Assert.False(File.Exists(Report));
        var html = Export(labels);
        Assert.DoesNotContain("Wilson", html);
        Assert.DoesNotContain("private", html);
        Assert.DoesNotContain("json", html);
        Assert.Contains("예제 라벨", html);
        Assert.Contains("과검 2/8 <b title=\"0.25\">25%</b> · 미검 1/4 <b title=\"0.25\">25%</b>", html);
        Assert.Contains("<tr><td>OK</td><td>6</td><td>2</td><td>8</td></tr>", html);
        Assert.Contains("<tr><td>NG</td><td>1</td><td>3</td><td>4</td></tr>", html);
        Assert.Contains("정답 미지정 1 · 오류 1 · 미측정 2 · 미검사 0", html);
        Assert.DoesNotContain("가장 높은 로트", html);
        Assert.Contains("<td data-label=\"개체\">P1</td><td data-label=\"단계\">1</td><td data-label=\"정답\">NG</td><td data-label=\"판정\">OK</td><td data-label=\"분류\">미검", html);
        Assert.Contains("href=\"#reading-17\">S2 · P1 · 미검</a>", html);
        Assert.Contains("id=\"reading-17\" tabindex=\"-1\" class=\"issue\"", html);
        Assert.Contains("href=\"#issues-Test\">목록</a>", html);
        Assert.Contains("측정 ROI · X 0, Y 8 · 8 × 8", html);
        Assert.Contains("허용 범위 <span title=\"7\">7</span>", html);
        Assert.DoesNotContain("%", html.Split("<h2>Tuning")[1]);
        Assert.Throws<IOException>(() => ObjectValidationReport.Write(Labels, Recipe, Records, Report));
        Assert.Equal(html, File.ReadAllText(Report));
    }

    [Fact]
    public void IssueListLinksEachDistinctReadingAndKeepsLabelsOutOfTheScript()
    {
        var labels = Fixture();
        var records = labels["records"]!;
        records[1]!["lot"] = "Lot_One";
        records[2]!["lot"] = "Lot_Two";
        records[2]!["labels"]![0]!["defect"] = "Scratch_17";
        // Reading 24 has no recorded measurement and no label. It still needs exactly one destination.
        records[2]!["labels"]![7]!["expected"] = "Unset";
        var html = Export(labels);
        Assert.Contains("href=\"#issues-Test\">문제 목록 7건</a>", html);
        Assert.DoesNotContain("href=\"#issues-Tuning\"", html);
        var nav = html.Split("<nav id=\"issues-Test\"")[1].Split("</nav>")[0];
        foreach (var kind in new[] { "all", "reject", "escape", "excluded" })
            Assert.Contains($"data-filter=\"{kind}\"", nav);
        var list = nav.Split("<ul class=\"issue-list\">")[1].Split("</ul>")[0];
        var items = list.Split("</li>", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(7, items.Length);
        Assert.DoesNotContain("href=\"#reading-14\"", list);
        Assert.DoesNotContain("href=\"#reading-18\"", list);
        Check(15, "reject", "Lot_One", "S1 · P7 · 과검");
        Check(16, "reject", "Lot_One", "S1 · P8 · 과검");
        Check(17, "escape", "Lot_Two", "S2 · P1 · 미검", "Scratch_17");
        Check(21, "excluded", "Lot_Two", "정답 미지정");
        Check(22, "excluded", "Lot_Two", "오류");
        Check(23, "excluded", "Lot_Two", "미측정");
        Check(24, "excluded", "Lot_Two", "S2 · P8");
        Assert.DoesNotContain(_root, html);
        Assert.DoesNotContain("private-", html);
        Assert.DoesNotContain(records[2]!["sourceSha256"]!.GetValue<string>(), html);
        Assert.DoesNotContain(records[2]!["recordSha256"]!.GetValue<string>(), html);

        var scripts = html.Split("<script").Skip(1).Select(part => part.Split("</script>")[0]).ToArray();
        Assert.NotEmpty(scripts);
        foreach (var script in scripts)
            foreach (var label in new[] { "Lot_One", "Lot_Two", "Scratch_17", "S2 · P1" })
                Assert.DoesNotContain(label, script);

        void Check(int ordinal, string kind, params string[] details)
        {
            var item = Assert.Single(items, value => value.Contains($"href=\"#reading-{ordinal}\"", StringComparison.Ordinal));
            Assert.Contains($"<li data-kind=\"{kind}\"", item);
            foreach (var text in details) Assert.Contains(text, item);
            var section = Assert.Single(html.Split($"id=\"reading-{ordinal}\"").Skip(1));
            Assert.Contains("href=\"#issues-Test\">목록</a>", section.Split("</tr>")[0]);
        }
    }

    [Fact]
    public void SkippedAndWarningReadingsReturnToTheirOwnTuningList()
    {
        var labels = Fixture();
        var record = InspectionRunRecordJson.ReadEvidence(Records[0]);
        var steps = record.Steps!.ToArray();
        steps[0] = steps[0] with { Status = ResultStatus.NotRun, Metrics = [] };
        steps[1] = steps[1] with { Status = ResultStatus.Warning, Metrics = [] };
        InspectionRunRecordJson.Write(Records[0], record with { Steps = steps });
        labels["records"]![0]!["recordSha256"] =
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Records[0])));
        var html = Export(labels);
        Assert.Contains("href=\"#issues-Test\">문제 목록 7건</a>", html);
        Assert.Contains("href=\"#issues-Tuning\">문제 목록 2건</a>", html);
        var tuning = html.Split("<nav id=\"issues-Tuning\"")[1].Split("</nav>")[0];
        Assert.DoesNotContain("href=\"#reading-17\"", tuning);
        foreach (var (ordinal, reason) in new[] { (1, "미검사"), (2, "경고") })
        {
            var item = Assert.Single(tuning.Split("</li>"), text => text.Contains($"href=\"#reading-{ordinal}\"", StringComparison.Ordinal));
            Assert.Contains("data-kind=\"excluded\"", item);
            Assert.Contains(reason, item);
            var row = html.Split($"id=\"reading-{ordinal}\"")[1].Split("</tr>")[0];
            Assert.Contains("href=\"#issues-Tuning\">목록</a>", row);
            Assert.DoesNotContain("href=\"#issues-Test\"", row);
        }
    }

    [Fact]
    public void FullyMatchedSplitsOmitIssueLinksFilterAndScriptWhileKeepingReadings()
    {
        var labels = Fixture();
        var samples = labels["records"]!.AsArray();
        samples.RemoveAt(2);
        samples[1]!["labels"]![6]!["expected"] = "NG";
        samples[1]!["labels"]![7]!["expected"] = "NG";
        File.WriteAllText(Labels, labels.ToJsonString());
        ObjectValidationReport.Write(Labels, Recipe, [Records[1], Records[0]], Report);
        var html = File.ReadAllText(Report);
        Assert.Contains("id=\"reading-1\"", html);
        Assert.Contains("id=\"reading-16\"", html);
        Assert.DoesNotContain("href=\"#issues-", html);
        Assert.DoesNotContain("href=\"#reading-", html);
        Assert.DoesNotContain("<nav id=\"issues-", html);
        Assert.DoesNotContain("<ul class=\"issue-list\">", html);
        Assert.DoesNotContain("data-filter=\"", html);
        Assert.DoesNotContain("<script", html);
    }

    [Fact]
    public void IntervalsRequireIndependentTrialsAndKeepSameSpecimenPadsOutOfLotIntervals()
    {
        var labels = Fixture();
        var baseline = Export(labels);
        var path = Path.Combine(_root, "intervals.html");
        ObjectValidationReport.Write(Labels, Recipe, Records, path, null, independentTrials: true);
        var html = File.ReadAllText(path);
        Assert.Contains("사용자 확인", html);
        Assert.Contains("시편이 서로 독립", html);
        Assert.Contains("과검 2/8 <b title=\"0.25\">25%</b> · 미검 1/4 <b title=\"0.25\">25%</b>", html);
        Assert.Contains("정답 미지정 1 · 오류 1 · 미측정 2 · 미검사 0", html);
        Assert.DoesNotContain("Wilson", html.Split("<h2>Tuning")[1]);
        var start = html.IndexOf("<h3>과검률·미검률 · Wilson 95% 신뢰구간", StringComparison.Ordinal);
        var end = html.IndexOf("<nav id=\"issues-Test\"", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        Assert.Equal(baseline, html.Remove(start, end - start));
        var intervals = html[start..end];
        Assert.Contains("<h3>로트 L1</h3>", intervals);
        Assert.Contains("<h3>로트 L2</h3>", intervals);
        Assert.Contains("2/8<br><span class=\"note\">동일 시편 포함</span></td><td>—", intervals);
        Assert.Contains("<td>—</td><td>1/4<br><span class=\"note\">동일 시편 포함</span>", intervals);
        Assert.Contains("0% ~ 79.35%", intervals);
        Assert.Contains("20.65% ~ 100%", intervals);
        Assert.DoesNotContain("0/0", intervals);
    }

    [Fact]
    public void LotIntervalsUseEachSpecimenOncePerClassAndHandleEitherOutcome()
    {
        var labels = Fixture();
        var a = labels["records"]![1]!;
        var b = labels["records"]![2]!;
        b["lot"] = "l1";
        foreach (var sample in new[] { a, b })
            foreach (var label in sample["labels"]!.AsArray()) label!["expected"] = "Unset";
        a["labels"]![0]!["expected"] = "OK";
        a["labels"]![6]!["expected"] = "NG";
        b["labels"]![1]!["expected"] = "OK";
        b["labels"]![0]!["expected"] = "NG";
        File.WriteAllText(Labels, labels.ToJsonString());
        ObjectValidationReport.Write(Labels, Recipe, Records, Report, null, independentTrials: true);
        var html = File.ReadAllText(Report);
        Assert.Contains("과검 1/2 <b title=\"0.5\">50%</b> · 미검 1/2 <b title=\"0.5\">50%</b>", html);
        Assert.Contains("<h3>로트 L1</h3>", html);
        Assert.DoesNotContain("<h3>로트 l1</h3>", html);
        Assert.DoesNotContain("동일 시편 포함", html);
        var lot = html.Split("<td>로트 전체</td>")[1].Split("</tr>")[0];
        Assert.Equal(2, lot.Split("1/2<br>").Length - 1);
        Assert.Equal(2, lot.Split("9.45% ~ 90.55%").Length - 1);
    }

    [Fact]
    public void PendingOnlyQueueKeepsLegacyUnknownSeparateAndProducesNoVerdicts()
    {
        Fixture();
        ToolRecipeDocumentStore.Load(Recipe, out var hash);
        var checkpoint = Path.Combine(_root, "pending.json");
        var output = Path.Combine(_root, "outcomes.json");
        var queue = new InspectionQueueCheckpoint(Recipe, hash,
        [
            new(Path.Combine(_root, "old-cancelled.c3d"), null, true, null, true),
            new(Path.Combine(_root, "old-unknown.c3d"), null, true, null),
            new(Path.Combine(_root, "review.c3d"), null, false, null, RequiresReview: true),
            new(Path.Combine(_root, "error.c3d"), null, true, null, PendingState: InspectionQueuePendingState.Error),
            new(Path.Combine(_root, "waiting.c3d"), new string('C', 64), true, null, PendingState: InspectionQueuePendingState.Untested),
            new(Path.Combine(_root, "cancelled.c3d"), null, true, null, true, false, InspectionQueuePendingState.Cancelled)
        ]);
        var json = JsonSerializer.SerializeToNode(queue)!;
        foreach (var file in json["Files"]!.AsArray().Take(2)) file!.AsObject().Remove("PendingState");
        File.WriteAllText(checkpoint, json.ToJsonString());
        var before = File.ReadAllBytes(checkpoint);

        InspectionQueueOutcomes.Write(checkpoint, Recipe, [], output);
        var bytes = File.ReadAllBytes(output);
        using var document = JsonDocument.Parse(bytes);
        var report = document.RootElement;
        Assert.Equal(6, report.GetProperty("total").GetInt32());
        foreach (var name in new[] { "judged", "ok", "ng" }) Assert.Equal(0, report.GetProperty(name).GetInt32());
        var files = report.GetProperty("files");
        string[] expected = ["Cancelled", "Unknown", "Review", "Error", "Untested", "Cancelled"];
        Assert.Equal(expected.Length, files.GetArrayLength());
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(i + 1, files[i].GetProperty("index").GetInt32());
            Assert.Equal(expected[i], files[i].GetProperty("execution").GetString());
            Assert.Equal(JsonValueKind.Null, files[i].GetProperty("runId").ValueKind);
            Assert.Equal(JsonValueKind.Null, files[i].GetProperty("verdict").ValueKind);
        }
        Assert.Throws<IOException>(() => InspectionQueueOutcomes.Write(checkpoint, Recipe, [], output));
        Assert.Equal(bytes, File.ReadAllBytes(output));
        Assert.Equal(before, File.ReadAllBytes(checkpoint));
    }

    [Fact]
    public void QueueOutcomesRequireAnExactRunSetAndMatchingSourceBeforePublishing()
    {
        Fixture();
        var checkpoint = Path.Combine(_root, "complete.json");
        var output = Path.Combine(_root, "outcomes.json");
        var records = Records.Select(path => InspectionRunRecordJson.ReadEvidence(path)).ToArray();
        var files = records.Select(run => new InspectionQueueEntry(run.Source.Path, run.Source.Sha256, true, run.RunId)).ToArray();
        var queue = new InspectionQueueCheckpoint(Recipe, records[0].Recipe.Sha256, files);
        void Reject(InspectionQueueCheckpoint invalid, string[] paths)
        {
            File.WriteAllText(checkpoint, JsonSerializer.Serialize(invalid));
            Assert.Throws<InvalidDataException>(() => InspectionQueueOutcomes.Write(checkpoint, Recipe, paths, output));
            Assert.False(File.Exists(output));
        }
        Reject(queue, Records[1..]);
        Reject(queue with { Files = files[1..] }, Records);
        Reject(queue with { Files = [files[0] with { Sha256 = new string('D', 64) }, .. files[1..]] }, Records);
        Reject(queue with { Files = [files[0] with { SourcePath = Path.Combine(_root, "other.c3d") }, .. files[1..]] }, Records);
        Reject(queue with { RecipeSha256 = new string('F', 64) }, Records);

        File.WriteAllText(checkpoint, JsonSerializer.Serialize(queue));
        var selected = Path.Combine(_root, "selected.json");
        Assert.Throws<InvalidDataException>(() => InspectionQueueOutcomes.Write(null, Recipe, [], selected));
        Assert.Throws<InvalidDataException>(() => InspectionQueueOutcomes.Write(null, Recipe, [Records[0], Records[0]], selected));
        InspectionQueueOutcomes.Write(null, Recipe, Records[1..], selected);
        using var subset = JsonDocument.Parse(File.ReadAllBytes(selected));
        Assert.Equal("SelectedRecords", subset.RootElement.GetProperty("scope").GetString());
        Assert.Equal(2, subset.RootElement.GetProperty("total").GetInt32());
        Assert.All(subset.RootElement.GetProperty("files").EnumerateArray(),
            row => Assert.Equal(JsonValueKind.Null, row.GetProperty("target").ValueKind));

        InspectionQueueOutcomes.Write(checkpoint, Recipe, Records.Reverse().ToArray(), output);
        using var document = JsonDocument.Parse(File.ReadAllBytes(output));
        var report = document.RootElement;
        Assert.Equal(3, report.GetProperty("total").GetInt32());
        Assert.Equal(2, report.GetProperty("judged").GetInt32());
        Assert.Equal(0, report.GetProperty("ok").GetInt32());
        Assert.Equal(2, report.GetProperty("ng").GetInt32());
        var rows = report.GetProperty("files").EnumerateArray().ToArray();
        Assert.Equal(records.Select(r => r.RunId), rows.Select(row => row.GetProperty("runId").GetString()));
        Assert.All(rows.Take(2), row =>
        {
            Assert.Equal("Completed", row.GetProperty("execution").GetString());
            Assert.Equal("NG", row.GetProperty("verdict").GetString());
        });
        Assert.Equal("Error", rows[2].GetProperty("execution").GetString());
        Assert.Equal(JsonValueKind.Null, rows[2].GetProperty("verdict").ValueKind);
    }

    [Fact]
    public void SavedQueueCountsFilesSeparatelyAndReplacesCancellationWithTheResumedRecord()
    {
        var labels = Fixture();
        var queuePath = Path.Combine(_root, "queue.json");
        var saved = Records.Select(path => InspectionRunRecordJson.ReadEvidence(path)).ToArray();
        var source = Path.Combine(_root, "private-resume.c3d");
        HeightMap([8, 8, 8, 8, 8, 8, 8, 9]).SaveC3D(source);
        var identity = OrderedRunRecordIdentity.Create(Recipe, source, DateTimeOffset.UnixEpoch.AddSeconds(3));
        var queue = new InspectionQueueCheckpoint(Recipe, identity.RecipeSha256,
        [
            .. saved.Select(run => new InspectionQueueEntry(run.Source.Path, run.Source.Sha256, true, run.RunId, false, false)),
            new(source, identity.SourceSha256, true, null, true, false, InspectionQueuePendingState.Cancelled),
            new(Path.Combine(_root, "private-next.c3d"), new string('C', 64), true, null, false, false, InspectionQueuePendingState.Untested),
            new(Path.Combine(_root, "private-error.c3d"), null, true, null, false, false, InspectionQueuePendingState.Error),
            new(Path.Combine(_root, "private-old.c3d"), new string('D', 64), true, null, false, false),
            new(Path.Combine(_root, "private-review.c3d"), null, false, null, false, true)
        ]);
        const string rates = "과검 2/8 <b title=\"0.25\">25%</b> · 미검 1/4 <b title=\"0.25\">25%</b>";
        File.WriteAllText(Labels, labels.ToJsonString());
        File.WriteAllText(queuePath, JsonSerializer.Serialize(queue));
        ObjectValidationReport.Write(Labels, Recipe, Records.Reverse().ToArray(), Report, queuePath);
        var before = File.ReadAllText(Report);
        Assert.Contains("검사 목록 · 파일 8개", before);
        Assert.Contains("검사 기록 3개 · 이 중 오류 1개", before);
        Assert.Contains("기록 없음 5개", before);
        Assert.Contains("취소 1 · 검사 전 1 · 오류 1 · 상태 미확인 1 · 재확인 필요 1", before);
        Assert.Contains("정답 미지정 1 · 오류 1 · 미측정 2", before);
        Assert.Contains(rates, before);
        Assert.DoesNotContain("private", before);
        Assert.DoesNotContain(identity.SourceSha256, before);

        var resumed = Path.Combine(_root, "resumed.json");
        var report = Path.Combine(_root, "resumed.html");
        var sample = labels["records"]![2]!.DeepClone();
        sample["specimen"] = "S3";
        sample["sourceSha256"] = identity.SourceSha256;
        foreach (var label in sample["labels"]!.AsArray()) label!["expected"] = "Unset";
        var recipe = ToolRecipeDocumentStore.Load(Recipe, out _);
        var execution = ToolRecipeOrderedGraphExecution.Execute(recipe, source, cancellationToken: TestContext.Current.CancellationToken);
        var run = OrderedRunRecordFactory.Create(identity, recipe, execution, "NotCompared", new("private", null, null, null, null, null));
        InspectionRunRecordJson.Write(resumed, run);
        sample["recordSha256"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(resumed)));
        labels["records"]!.AsArray().Add(sample);
        File.WriteAllText(Labels, labels.ToJsonString());
        string[] paths = [.. Records, resumed];
        Assert.Throws<InvalidDataException>(() => ObjectValidationReport.Write(Labels, Recipe, paths, report, queuePath));
        Assert.False(File.Exists(report));
        queue.Files[3] = queue.Files[3] with { RunId = run.RunId, Cancelled = false, PendingState = null };
        File.WriteAllText(queuePath, JsonSerializer.Serialize(queue));
        ObjectValidationReport.Write(Labels, Recipe, paths, report, queuePath);
        var after = File.ReadAllText(report);
        Assert.Contains("검사 기록 4개 · 이 중 오류 1개", after);
        Assert.Contains("기록 없음 4개", after);
        Assert.Contains("취소 0 · 검사 전 1 · 오류 1 · 상태 미확인 1 · 재확인 필요 1", after);
        Assert.Contains("정답 미지정 9 · 오류 1 · 미측정 2", after);
        Assert.Contains(rates, after);
        Assert.Equal(before, File.ReadAllText(Report));
    }

    [Fact]
    public void QueueRequiresAnExactSetOfRunsAndRecognizesOnlyExplicitLegacyCancellations()
    {
        File.WriteAllText(Labels, Fixture().ToJsonString());
        var queuePath = Path.Combine(_root, "legacy.json");
        var records = Records.Select(path => InspectionRunRecordJson.ReadEvidence(path)).ToArray();
        var entries = records.Select(run => new InspectionQueueEntry(run.Source.Path, run.Source.Sha256, true, run.RunId, false, false)).ToArray();
        var queue = new InspectionQueueCheckpoint(Recipe, records[0].Recipe.Sha256, entries);
        void Reject(InspectionQueueCheckpoint invalid)
        {
            File.WriteAllText(queuePath, JsonSerializer.Serialize(invalid));
            Assert.Throws<InvalidDataException>(() => ObjectValidationReport.Write(Labels, Recipe, Records, Report, queuePath));
            Assert.False(File.Exists(Report));
        }
        Reject(queue with { RecipePath = Recipe + ".copy" });
        Reject(queue with { RecipeSha256 = new string('A', 64) });
        Reject(queue with { Files = entries[1..] });
        Reject(queue with { Files = [.. entries, entries[0]] });
        Reject(queue with { Files = [entries[0] with { RunId = "run-foreign" }, .. entries[1..]] });
        Reject(queue with { Files = [entries[0] with { SourcePath = Path.Combine(_root, "foreign.c3d") }, .. entries[1..]] });
        Reject(queue with { Files = [entries[0] with { Sha256 = new string('B', 64) }, .. entries[1..]] });
        var legacy = queue with
        {
            Files = [.. entries, new(Path.Combine(_root, "old.c3d"), null, true, null, true, false),
                new(Path.Combine(_root, "unknown.c3d"), null, true, null, false, false)]
        };
        var json = JsonSerializer.SerializeToNode(legacy)!;
        foreach (var file in json["Files"]!.AsArray()) file!.AsObject().Remove("PendingState");
        File.WriteAllText(queuePath, json.ToJsonString());
        ObjectValidationReport.Write(Labels, Recipe, Records, Report, queuePath);
        Assert.Contains("취소 1 · 검사 전 0 · 오류 0 · 상태 미확인 1", File.ReadAllText(Report));
    }

    [Fact]
    public void RejectsRepeatedOrForeignInputsAndDoesNotAcceptDefaultOrCopiedDecisions()
    {
        var valid = Fixture();
        var output = Path.Combine(_root, "invalid.json");
        Assert.Throws<InvalidDataException>(() => ObjectValidationReport.WriteTemplate("pads", Recipe, [Records[0], Records[0]], output));
        Assert.Throws<InvalidDataException>(() => ObjectValidationReport.WriteTemplate("another", Recipe, Records, output));
        Assert.False(File.Exists(output));
        void Reject(Action<JsonNode> edit)
        {
            var changed = valid.DeepClone();
            edit(changed);
            Assert.Throws<InvalidDataException>(() => Export(changed));
            Assert.False(File.Exists(Report));
        }
        Reject(n => n["schemaVersion"] = 0);
        Reject(n => n["labelOrigin"] = "predicted");
        Reject(n => n["recipeSha256"] = new string('A', 64));
        Reject(n => n["records"]![1]!["sourceSha256"] = new string('B', 64));
        Reject(n => n["records"]![1]!["recordSha256"] = new string('C', 64));
        Reject(n => n["records"]![1]!["labels"]![0]!["expected"] = "Pass");
        Reject(n => n["records"]![1]!["labels"]![0]!["stepId"] = "unknown");
        Reject(n => n["records"]![1]!["labels"]!.AsArray().RemoveAt(0));
        Reject(n => n["records"]![1]!["lot"] = "<script>");
        Reject(n => n["records"]![1]!["specimen"] = "S0");
        Reject(n => n["objects"]![1]!["name"] = "P1");
        Reject(n => n["objects"]![0]!["name"] = @"C:\private\file");
        var extra = valid.DeepClone();
        extra["result"] = "OK";
        Assert.ThrowsAny<JsonException>(() => Export(extra));
        Assert.Contains("25%", Export(valid));
    }

    [Fact]
    public void NotRunAndWarningNeverBecomeMissingRecordsOrMeasurements()
    {
        var labels = Fixture();
        var record = InspectionRunRecordJson.ReadEvidence(Records[1]);
        var steps = record.Steps!.ToArray();
        steps[0] = steps[0] with { Status = ResultStatus.NotRun, Metrics = [] };
        steps[1] = steps[1] with { Status = ResultStatus.Warning, Metrics = [] };
        InspectionRunRecordJson.Write(Records[1], record with { Steps = steps });
        Assert.Throws<InvalidDataException>(() => Export(labels));
        labels["records"]![1]!["recordSha256"] =
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Records[1])));
        var html = Export(labels);
        Assert.Contains("과검 2/6 ", html);
        Assert.Contains("오류 1 · 미측정 2 · 미검사 1 · 경고 1", html);
    }

    [Theory]
    [InlineData("lot", "로트 중복")]
    [InlineData("root", "원본 시편 중복")]
    [InlineData("split", "Tuning 시편 미등록")]
    public void OverlapOrMissingTuningWithholdsTestPercentages(string kind, string reason)
    {
        var labels = Fixture();
        var records = labels["records"]!.AsArray();
        if (kind == "lot") records[1]!["lot"] = "l0";
        if (kind == "root") records[0]!["rootSourceSha256"] = records[2]!["sourceSha256"]!.DeepClone();
        if (kind == "split") records[0]!["usage"] = "Test";
        var html = Export(labels);
        Assert.Contains(reason, html);
        Assert.DoesNotContain("%", html.Split("<body>")[1]);
        var path = Path.Combine(_root, "suppressed.html");
        ObjectValidationReport.Write(Labels, Recipe, Records, path, null, independentTrials: true);
        Assert.Equal(html, File.ReadAllText(path));
    }

    private string Export(JsonNode labels)
    {
        File.WriteAllText(Labels, labels.ToJsonString());
        ObjectValidationReport.Write(Labels, Recipe, Records.Reverse().ToArray(), Report);
        return File.ReadAllText(Report);
    }

    [Fact]
    public void WorstLotRequiresComparableDenominatorsForEachRate()
    {
        var plan = Fixture();
        var samples = plan["records"]!.AsArray();
        samples[1]!["labels"]![0]!["expected"] = "NG";
        samples[2]!["labels"]![4]!["expected"] = "OK";
        var html = Export(plan);
        Assert.Contains("과검률이 가장 높은 로트 · L1", html);
        Assert.Contains("미검률이 가장 높은 로트 · L1", html);
    }

    [Fact]
    public void ErrorsAndMissingStepsTakePrecedenceOverUnsetLabelsInBothSummaries()
    {
        var plan = Fixture();
        var samples = plan["records"]!.AsArray();
        samples[0]!["fileExpected"] = "Unset";
        samples[1]!["fileExpected"] = "OK";
        samples[2]!["fileExpected"] = "Unset";
        var labels = samples[2]!["labels"]!;
        labels[5]!["expected"] = "Unset"; // Error
        labels[6]!["expected"] = "Unset"; // Missing step
        var test = Export(plan).Split("<h2>Tuning")[0];
        Assert.Contains("판정 12 · 제외 4", test);
        Assert.Contains("정답 미지정 1 · 오류 1 · 미측정 2 · 미검사 0 · 경고 0", test);
        Assert.Contains("과검 2/8 ", test);
        Assert.Contains("미검 1/4 ", test);
        var files = test.Split("<h3>파일 판정")[1];
        Assert.Contains("판정 1 · 제외 1", files);
        Assert.Contains("정답 미지정 0 · 오류 1", files);
        Assert.Contains("<th>로트</th>", files);
        Assert.Contains("<td>L2</td><td>1</td><td>0</td><td>1</td><td>—</td><td>—</td>", files);
    }

    [Fact]
    public void DefectSummaryDistinguishesFailedMeasurementFromMissingStepAndEscape()
    {
        var plan = Fixture();
        var labels = plan["records"]![2]!["labels"]!;
        foreach (var i in new[] { 0, 1, 5, 7 })
        {
            labels[i]!["expected"] = "NG";
            labels[i]!["defect"] = "Scratch";
        }
        var html = Export(plan);
        Assert.Contains("<th>결함</th><th>대상</th><th>검출</th><th>미검 / 정답 NG</th>", html);
        Assert.Contains("<td>Scratch</td><td>4</td><td>1</td><td>1/2 ", html);
        Assert.Contains("오류 1 · 미측정 1</td>", html);
    }

    [Fact]
    public void FileVerdictsAreIndependentOfPadCountsAndDefectsKeepUnmeasuredObjects()
    {
        var labels = Fixture();
        var samples = labels["records"]!.AsArray();
        samples[0]!["fileExpected"] = "Unset";
        samples[1]!["fileExpected"] = "OK";
        samples[2]!["fileExpected"] = "NG";
        foreach (var label in samples[2]!["labels"]!.AsArray())
            if (label!["expected"]!.GetValue<string>() == "NG") label["defect"] = "Scratch";
        var html = Export(labels);
        Assert.Contains("파일 판정 · 2개", html);
        Assert.Contains("과검 1/1 <b title=\"1\">100%</b> · 미검 —", html);
        Assert.Contains("<tr><td>OK</td><td>0</td><td>1</td><td>1</td></tr>", html);
        Assert.Contains("<tr><td>Scratch</td><td>5</td><td>3</td><td>1/4", html);
        Assert.Contains("과검 2/8", html);
        Assert.DoesNotContain("%", html.Split("<h2>Tuning")[1]);
    }

    [Theory]
    [InlineData("partial")]
    [InlineData("unknown")]
    [InlineData("good")]
    [InlineData("unsafe")]
    public void IncompleteFileLabelsAndUnconfirmedClassesCannotProduceAReport(string kind)
    {
        var plan = Fixture();
        var samples = plan["records"]!.AsArray();
        if (kind == "partial") samples[0]!["fileExpected"] = "OK";
        if (kind == "unknown") foreach (var sample in samples) sample!["fileExpected"] = "Bad";
        if (kind == "good") samples[1]!["labels"]![0]!["defect"] = "Scratch";
        if (kind == "unsafe") samples[2]!["labels"]![0]!["defect"] = "<tag>";
        Assert.Throws<InvalidDataException>(() => Export(plan));
        Assert.False(File.Exists(Report));
    }

    [Fact]
    public void ReviewSeparatesFileAndPadDenominatorsAndHidesUnmeasuredGeometry()
    {
        var plan = Fixture();
        var samples = plan["records"]!.AsArray();
        samples[0]!["fileExpected"] = "Unset";
        samples[1]!["fileExpected"] = "OK";
        samples[2]!["fileExpected"] = "NG";
        samples[2]!["labels"]![0]!["defect"] = "Scratch";
        File.WriteAllText(Labels, plan.ToJsonString());
        var review = ObjectValidationReport.Review(Labels, Recipe, Records.Reverse().ToArray());
        Assert.False(File.Exists(Report));
        Assert.Equal("synthetic", review.Origin);
        Assert.Null(review.Withheld);
        Assert.Equal((64, 16, "raw-height"), (review.Width, review.Height, review.Unit));
        Assert.Equal(new ObjectValidationReport.PadCounts(16, 12, 2, 8, 1, 4), review.Pads);
        Assert.Equal(new ObjectValidationReport.PadCounts(2, 1, 1, 1, 0, 0), review.Files);
        Assert.Equal(8, review.Rows.Count(r => r.Usage == "Tuning"));
        var miss = Assert.Single(review.Rows, r => r.Actual == "OK" && r.Expected == "NG" && r.Usage == "Test");
        Assert.Equal(("S2", "L2", "P1", "Scratch"), (miss.Specimen, miss.Lot, miss.Name, miss.Defect));
        for (var i = 0; i < Records.Length; i++)
        {
            var source = InspectionRunRecordJson.ReadEvidence(Records[i]).Source;
            var expected = new ObjectValidationReport.PadSource(source.Path, source.Sha256, source.EntityId, source.FrameId!, 64, 16);
            var measured = review.Rows.Where(r => r.Specimen == $"S{i}" && r.X.HasValue).ToArray();
            Assert.NotEmpty(measured);
            Assert.All(measured, row => Assert.Equal(expected, row.Source));
        }
        Assert.True(miss.Recorded);
        Assert.Equal(8d, miss.Mean!.Value, 7);
        Assert.Equal(7d, miss.Lower);
        Assert.Equal(9d, miss.Upper);
        Assert.True(miss is { X: 0, Y: 8, Width: 8, Height: 8 });
        Assert.Single(review.Rows, r => r.Actual == "Error");
        Assert.Equal(2, review.Rows.Count(r => r.Actual == "NotRun"));
        Assert.All(review.Rows.Where(r => r.Actual is "NotRun" or "Error"), r =>
            Assert.True(r is { Mean: null, Lower: null, Upper: null, X: null, Y: null, Width: null, Height: null, Recorded: false, Source: null }));
    }

    [Fact]
    public void ReviewMarksLegacyFixedRoiAndStillRequiresItsFingerprint()
    {
        var plan = Fixture();
        plan["records"]![1]!["lot"] = "L0";
        var run = InspectionRunRecordJson.ReadEvidence(Records[1]);
        var steps = run.Steps!.ToArray();
        steps[0] = steps[0] with { AppliedMeasurementRoi = null };
        ObjectValidationReport.PadReview Read()
        {
            InspectionRunRecordJson.Write(Records[1], run with { Steps = steps });
            plan["records"]![1]!["recordSha256"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Records[1])));
            File.WriteAllText(Labels, plan.ToJsonString());
            return ObjectValidationReport.Review(Labels, Recipe, Records);
        }

        var review = Read();
        Assert.NotNull(review.Withheld);
        Assert.Null(review.Files);
        var row = Assert.Single(review.Rows, r => r.Specimen == "S1" && r.Name == "P1");
        Assert.True(row is { Recorded: false, X: 0, Y: 8, Width: 8, Height: 8 });
        steps[0] = steps[0] with { SemanticFingerprint = new string('A', 64) };
        Assert.Throws<InvalidDataException>(() => Read());
        Assert.False(File.Exists(Report));
    }

    private JsonNode Fixture()
    {
        // Labels are fixed before creating or running the synthetic controls.
        string[][] truth =
        [
            ["OK", "OK", "OK", "OK", "OK", "OK", "NG", "NG"],
            ["OK", "OK", "OK", "OK", "OK", "OK", "OK", "OK"],
            ["NG", "NG", "NG", "NG", "Unset", "OK", "OK", "NG"]
        ];
        int[][] pads = [[8, 8, 8, 8, 8, 8, 12, 12], [8, 8, 8, 8, 8, 8, 6, 12], [8, 6, 12, 12, 8, 0, 8, 8]];
        var teacher = HeightMap([8, 8, 8, 8, 8, 8, 8, 8]);
        var taught = Path.Combine(_root, "private.c3d");
        teacher.SaveC3D(taught);
        var binding = new ToolRecipeSelectionSourceBinding("C3D", teacher.ContentSha256, teacher.Width, teacher.Height);
        var rois = Enumerable.Range(0, 16).Select(i => new ToolRecipeSelection($"private-roi-{i}", "private",
            ToolRecipeSelectionKinds.GridRectangle, teacher.EntityId, teacher.FrameId, binding,
            new(i / 8 * 8, i % 8 * 8, 8, 8), null, null)).ToArray();
        var steps = Enumerable.Range(0, 8).Select(i => new ToolRecipeStep($"private-step-{i}", "thickness", "private", 3,
            [teacher.EntityId, rois[i].Id, rois[i + 8].Id], $"private-output-{i}",
            [new("MinimumThickness", "7"), new("MaximumThickness", "9"), new("MinimumValidSampleCount", "10")],
            new(rois[i].Id, rois[i + 8].Id), Group: new("pads", "private"))).ToArray();
        var recipe = new ToolRecipeDocument(ToolRecipeDocument.CurrentSchemaVersion, "private",
            new(teacher.EntityId, "private", "C3D", teacher.Unit, teacher.FrameId, taught, teacher.ByteLength, teacher.ContentSha256, 64, 16),
            [], steps, rois);
        ToolRecipeDocumentStore.Save(Recipe, recipe);
        for (var i = 0; i < pads.Length; i++)
        {
            var source = Path.Combine(_root, $"private-{i}.C3D");
            HeightMap(pads[i]).SaveC3D(source);
            var identity = OrderedRunRecordIdentity.Create(Recipe, source, DateTimeOffset.UnixEpoch.AddSeconds(i));
            var execution = ToolRecipeOrderedGraphExecution.Execute(recipe, source);
            var run = OrderedRunRecordFactory.Create(identity, recipe, execution, "NotCompared", new("private", null, null, null, null, null));
            InspectionRunRecordJson.Write(Records[i], run);
            File.Delete(source);
        }
        ObjectValidationReport.WriteTemplate("pads", Recipe, Records, Labels);
        var labels = JsonNode.Parse(File.ReadAllText(Labels))!;
        labels["labelOrigin"] = "synthetic";
        for (var i = 0; i < steps.Length; i++) labels["objects"]![i]!["name"] = $"P{i + 1}";
        for (var i = 0; i < pads.Length; i++)
        {
            var sample = labels["records"]![i]!;
            sample["lot"] = $"L{i}";
            sample["specimen"] = $"S{i}";
            sample["usage"] = i == 0 ? "Tuning" : "Test";
            for (var j = 0; j < steps.Length; j++)
            {
                Assert.Equal("", sample["labels"]![j]!["expected"]!.GetValue<string>());
                sample["labels"]![j]!["expected"] = truth[i][j];
            }
        }
        return labels;
    }

    private static C3DHeightFieldSnapshot HeightMap(int[] values)
    {
        var heights = Enumerable.Repeat(10d, 64 * 16).ToArray();
        for (var i = 64 * 8; i < heights.Length; i++)
        {
            var value = values[i % 64 / 8];
            heights[i] = value == 0 ? double.NaN : 10 + value;
        }
        return C3DHeightFieldSnapshot.CreateForVerification("private-source", 64, 16, heights);
    }
}
