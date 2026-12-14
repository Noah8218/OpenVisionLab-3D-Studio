using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Threading;
using OpenVisionLab;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using OpenVisionLab.ThreeD.Shell;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;
using OpenVisionLab.ThreeD.Tools;

namespace OpenVisionLab.ThreeD.Verification.Shell.Workbench;

internal static class RunRecordWorkflowKindVerification
{
    public static bool Verify(string reportPath, out string summary)
    {
        var checks = new List<(string Name, bool Passed)>();
        var thread = new Thread(() =>
        {
            var previousLanguage = OpenVisionLanguageService.CurrentLanguage;
            var previousContext = SynchronizationContext.Current;
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            void Await(Task task)
            {
                var frame = new DispatcherFrame();
                _ = task.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)), TaskScheduler.Default);
                Dispatcher.PushFrame(frame);
                task.GetAwaiter().GetResult();
            }
            void Check(string name, bool pass) => checks.Add((name, pass));
            try
            {
                var root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath))!, $"workflow-kind-fixture-{Guid.NewGuid():N}");
                Directory.CreateDirectory(root);
                var sourcePath = Path.Combine(root, "input.C3D");
                C3DHeightFieldSnapshot.CreateForVerification("source.kind", 4, 4,
                    [10, 11, 12, 13, 11, 12, 13, 14, 12, 13, 14, 15, 13, 14, 15, 16]).SaveC3D(sourcePath);
                var binding = ToolRecipeSelectionSourceBindingVerifier.ReadIdentity(sourcePath);
                var source = new ToolRecipeSource("source.kind", "Kind fixture", "C3D", "model", "frame.c3d-grid-index",
                    sourcePath, new FileInfo(sourcePath).Length, binding.ContentSha256, binding.GridWidth, binding.GridHeight);
                var first = new ToolRecipeSelection("reference", "Reference", ToolRecipeSelectionKinds.GridRectangle, source.Id, source.FrameId, binding, new(0, 0, 2, 4), null, null);
                var second = new ToolRecipeSelection("measurement", "Measurement", ToolRecipeSelectionKinds.GridRectangle, source.Id, source.FrameId, binding, new(2, 0, 2, 4), null, null);
                var step = new ToolRecipeStep("step.thickness", "thickness", "Thickness", 3, [source.Id, first.Id, second.Id], "result.thickness",
                    [new("MinimumThickness", "0"), new("MaximumThickness", "10"), new("MinimumValidSampleCount", "1")]);
                var document = new ToolRecipeDocument(ToolRecipeDocument.CurrentSchemaVersion, "Kind fixture", source, [], [step], [first, second]);
                var recipePath = Path.Combine(root, "input.ov3d-recipe.json");
                ToolRecipeDocumentStore.SaveNew(recipePath, document);
                var originalRecipe = File.ReadAllBytes(recipePath);
                var originalSource = File.ReadAllBytes(sourcePath);
                var execution = ToolRecipeOrderedGraphExecution.Execute(document, sourcePath);
                var runsRoot = Path.Combine(root, "runs");
                var inspected = ShellOrderedRunRecordWriter.Write(recipePath, document, sourcePath, execution, runsRoot);
                Check("new inspection kind and schema", inspected.Record.WorkflowKind == RunRecordWorkflowKind.Inspection
                    && InspectionRunRecordJson.Read(inspected.JsonPath).WorkflowKind == RunRecordWorkflowKind.Inspection && inspected.Record.SchemaVersion == "1.11");
                Check("ordinary inspection has no validation sample snapshot",
                    !File.Exists(Path.Combine(Path.GetDirectoryName(inspected.JsonPath)!, ValidationSampleRunSnapshotStore.FileName)));
                var legacyPaths = new List<string>();
                var legacyBytes = new Dictionary<string, byte[]>();
                for (var minor = 0; minor <= 10; minor++)
                {
                    var json = JsonNode.Parse(File.ReadAllText(inspected.JsonPath))!;
                    json.AsObject().Remove("WorkflowKind");
                    json["SchemaVersion"] = $"1.{minor}";
                    var path = Path.Combine(root, $"legacy-{minor}.json");
                    File.WriteAllText(path, json.ToJsonString());
                    legacyPaths.Add(path);
                    legacyBytes[path] = File.ReadAllBytes(path);
                    Check($"legacy1.{minor} missing kind stays Unknown", InspectionRunRecordJson.Read(path).WorkflowKind == RunRecordWorkflowKind.Unknown);
                }
                var bad = JsonNode.Parse(File.ReadAllText(inspected.JsonPath))!;
                bad["WorkflowKind"] = 99;
                var invalid = Path.Combine(root, "invalid-kind.json");
                File.WriteAllText(invalid, bad.ToJsonString());
                try { InspectionRunRecordJson.Read(invalid); Check("invalid kind rejected", false); }
                catch (InvalidDataException) { Check("invalid kind rejected", true); }
                var lineage = new ToolRecipeValidationSampleLineage("specimen-v05", "lot-v05", new string('A', 64));
                var sample = ToolRecipeValidationSetExecution.Execute(document,
                    [new ToolRecipeValidationSampleInput(sourcePath, ToolRecipeValidationSampleRole.Good)
                    {
                        Expectation = ToolRecipeValidationExpectation.Unset,
                        Usage = ToolRecipeValidationUsage.HeldOut,
                        ExpectedSourceSha256 = binding.ContentSha256,
                        Lineage = lineage
                    }]).Samples.Single();
                var validated = ShellOrderedRunRecordWriter.WriteValidationSample(sample, runsRoot);
                Check("new validation kind roundtrip", InspectionRunRecordJson.Read(validated.JsonPath).WorkflowKind == RunRecordWorkflowKind.Validation);
                Check("snapshot records executed source and unchanged decision", ToolRecipeDocumentStore.Load(validated.Record.Recipe.Path).Source.ContentSha256 == sample.SourceContentSha256
                    && validated.Record.Status == sample.Status && validated.Record.Message.Contains("Expected: Unset"));
                Check("snapshot recipe hash matches recorded evidence", Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(validated.Record.Recipe.Path))) == validated.Record.Recipe.Sha256);
                var sampleSnapshotPath = Path.Combine(Path.GetDirectoryName(validated.JsonPath)!, ValidationSampleRunSnapshotStore.FileName);
                var validationRecord = InspectionRunRecordJson.Read(validated.JsonPath);
                var snapshot = ValidationSampleRunSnapshotStore.Read(sampleSnapshotPath, validationRecord, validated.Record.Recipe.Path);
                var evidenceJson = JsonNode.Parse(File.ReadAllText(sampleSnapshotPath))!;
                Check($"executed Test snapshot captures typed identities, provenance and verdict | {sampleSnapshotPath}",
                    snapshot.SchemaVersion == "1.0" && snapshot.RunId == validationRecord.RunId
                    && snapshot.SourceSha256 == binding.ContentSha256 && snapshot.RecipeSha256 == validationRecord.Recipe.Sha256
                    && snapshot.RecordedAtUtc == validationRecord.RecordedAtUtc && snapshot.RecordedAtUtc.Offset == TimeSpan.Zero
                    && snapshot.SampleOrder == sample.Order && snapshot.SampleOrder == 1
                    && snapshot.Role == ToolRecipeValidationSampleRole.HeldOut
                    && snapshot.Expectation == ToolRecipeValidationExpectation.Unset && snapshot.Usage == ToolRecipeValidationUsage.HeldOut
                    && snapshot.ExpectedSourceSha256 == binding.ContentSha256 && snapshot.Lineage == lineage
                    && snapshot.Status == validationRecord.Status && snapshot.Status == sample.Status
                    && snapshot.ActualVerdict == StoredVerdict(sample.Status)
                    && evidenceJson.AsObject().ContainsKey("changeReason") && evidenceJson["changeReason"] is null);
                VerifySampleEvidenceRejections(root, sampleSnapshotPath, validationRecord, inspected.Record, Check);
                Check("history query carries explicit kind", RunRecordHistoryQuery.Read(runsRoot).Records.Select(row => row.WorkflowKind).Order().SequenceEqual(new[] { RunRecordWorkflowKind.Inspection, RunRecordWorkflowKind.Validation }));
                var recentPath = Path.Combine(root, "recent.json");
                RecipeRecentFileStore.Save(recentPath, legacyPaths.Take(1).Append(inspected.JsonPath).Append(validated.JsonPath));
                ShellMainWindowViewModel CreateShell(string name, string? output = null)
                {
                    var expected = RecipeRecentFileStore.Load(recentPath).Count;
                    var instance = new ShellMainWindowViewModel(recentRunRecordsPath: recentPath,
                        recentRecipesPath: Path.Combine(root, name + "-recipes.json"), orderedRunRecordRoot: output ?? runsRoot,
                        integrationSettingsPath: Path.Combine(root, name + "-integration.json"));
                    // This STA receives recent records on the Dispatcher after construction.
                    var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    void OnLoaded(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
                    {
                        if (instance.RecentRunRecords.Count == expected) loaded.TrySetResult();
                    }
                    instance.RecentRunRecords.CollectionChanged += OnLoaded;
                    try
                    {
                        if (instance.RecentRunRecords.Count != expected) Await(loaded.Task.WaitAsync(TimeSpan.FromSeconds(5)));
                        return instance;
                    }
                    catch
                    {
                        instance.Dispose();
                        throw;
                    }
                    finally { instance.RecentRunRecords.CollectionChanged -= OnLoaded; }
                }
                using var shell = CreateShell("filter");
                var count = new TextBlock { DataContext = shell };
                count.SetBinding(TextBlock.TextProperty, new Binding("RunRecordHistory.Count"));
                var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                if (!app.Resources.Contains("ThreeD.CalibrationDataGridHeaderStyle"))
                {
                    app.Resources.MergedDictionaries.Add(new global::Wpf.Ui.Markup.ThemesDictionary
                    {
                        Theme = global::Wpf.Ui.Appearance.ApplicationTheme.Dark
                    });
                    app.Resources.MergedDictionaries.Add(new global::Wpf.Ui.Markup.ControlsDictionary());
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/OpenVisionLab.ThreeD.Shell;component/Themes/OpenVisionThreeDTheme.xaml")
                    });
                }
                var historyView = new OpenVisionLab.ThreeD.Shell.Views.Workbench.ResultsHistoryView { DataContext = shell };
                var list = (ListBox)historyView.FindName("StoredHistoryList");
                historyView.Measure(new Size(1280, 760));
                historyView.Arrange(new Rect(0, 0, 1280, 760));
                historyView.UpdateLayout();
                Check("compiled history view owns selection explicitly", list.IsSynchronizedWithCurrentItem == false);
                void Drain() => dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                Drain();
                Check("All includes legacy Unknown", list.Items.Count == 3 && shell.IsAllRunRecordsSelected);
                var selected = shell.RecentRunRecords.Single(row => row.WorkflowKind == RunRecordWorkflowKind.Inspection);
                list.SelectedItem = selected;
                Drain();
                shell.SelectRunRecordKindCommand.Execute("Inspection");
                Drain();
                Check("Inspection filter and matching selection", list.Items.Count == 1 && ReferenceEquals(list.SelectedItem, selected) && ReferenceEquals(shell.SelectedRecentRunRecord, selected));
                Check("count and trend use the selected kind", count.Text == "1" && shell.ResultsWorkspace.TrendPoints.Count > 0
                    && shell.ResultsWorkspace.TrendPoints.All(point => point.Record.WorkflowKind == RunRecordWorkflowKind.Inspection));
                shell.SelectRunRecordKindCommand.Execute("Inspection");
                Check("repeat selection remains checked", shell.IsInspectionRunRecordsSelected);
                shell.SelectRunRecordKindCommand.Execute("Validation");
                Drain();
                Check("Validation filter clears hidden selection", list.Items.Count == 1 && shell.SelectedRecentRunRecord is null && list.SelectedItem is null
                    && shell.RunRecordHistory.Cast<RunRecordRecentItem>().Single().WorkflowKind == RunRecordWorkflowKind.Validation);
                shell.RunRecordHistory.MoveCurrentToFirst();
                Drain();
                Check("collection cursor cannot select another kind", shell.SelectedRecentRunRecord is null && list.SelectedItem is null);
                foreach (var language in new[] { OpenVisionLanguage.Korean, OpenVisionLanguage.English })
                {
                    OpenVisionLanguageService.SetLanguage(language, save: false);
                    Drain();
                    Check($"language preserves filter {language}", shell.IsValidationRunRecordsSelected && list.Items.Count == 1 && !shell.Workbench.HasOrderedRunResult);
                }
                shell.SelectRunRecordKindCommand.Execute("All");
                Drain();
                Check("All restore and no implicit execution", list.Items.Count == 3 && !shell.Workbench.HasOrderedRunResult);
                Check("All restores visible record count", count.Text == "3");
                Check("recipe opens for explicit validation", shell.Workbench.TryOpenTeachingRecipe(recipePath, out _));
                shell.Workbench.SetValidationSetSources([sourcePath]);
                Await(shell.Workbench.RunValidationSetAsync());
                Check("actual validation completion persists and retains result", shell.RecentRunRecords.Count(row => row.WorkflowKind == RunRecordWorkflowKind.Validation) == 2
                    && shell.Workbench.ValidationSetSamples.Single().Status is "Pass" or "Warning" && !shell.Workbench.HasOrderedRunResult);
                var originalRow = shell.RecentRunRecords.Single(row => row.WorkflowKind == RunRecordWorkflowKind.Validation
                    && !string.Equals(row.Path, validated.JsonPath, StringComparison.OrdinalIgnoreCase));
                var originalRecord = InspectionRunRecordJson.Read(originalRow.Path);
                var originalHistoryPath = Path.Combine(Path.GetDirectoryName(originalRow.Path)!, ValidationSampleRunSnapshotStore.FileName);
                var originalHistoryBytes = File.ReadAllBytes(originalHistoryPath);
                var originalHistory = ValidationSampleRunSnapshotStore.Read(originalHistoryPath, originalRecord, originalRecord.Recipe.Path);
                Check("unassigned Tuning keeps absent optional metadata as explicit null",
                    originalHistory.Role == ToolRecipeValidationSampleRole.HeldOut
                    && originalHistory.Expectation == ToolRecipeValidationExpectation.Unset
                    && originalHistory.Usage == ToolRecipeValidationUsage.Adjustment
                    && originalHistory.ExpectedSourceSha256 is null && originalHistory.Lineage is null
                    && originalHistory.ChangeReason is null);
                var countAfterRun = Directory.GetFiles(runsRoot, "run-record.json", SearchOption.AllDirectories).Length;
                using (var canceled = new CancellationTokenSource())
                {
                    canceled.Cancel();
                    try { ToolRecipeValidationSetExecution.Execute(document, [sourcePath], canceled.Token); Check("cancel keeps records unchanged", false); }
                    catch (OperationCanceledException) { Check("cancel keeps records unchanged", Directory.GetFiles(runsRoot, "run-record.json", SearchOption.AllDirectories).Length == countAfterRun
                        && Directory.GetFiles(runsRoot, ValidationSampleRunSnapshotStore.FileName, SearchOption.AllDirectories).Length == 2); }
                }
                var deniedRoot = Path.Combine(root, "file-as-output-root");
                File.WriteAllText(deniedRoot, "owned failure fixture");
                using (var failing = CreateShell("failure", deniedRoot))
                {
                    Check("failure fixture recipe opens", failing.Workbench.TryOpenTeachingRecipe(recipePath, out _));
                    failing.Workbench.SetValidationSetSources([sourcePath]);
                    Await(failing.Workbench.RunValidationSetAsync());
                    Check("save failure retains results with visible notice", failing.Workbench.ValidationSetSamples.Single().Status is "Pass" or "Warning"
                        && !string.IsNullOrWhiteSpace(failing.Workbench.ValidationSetRunNoticeText) && failing.StatusText.Contains("0/1"));
                    File.Delete(deniedRoot);
                    Await(failing.Workbench.RunValidationSetAsync());
                    Check("valid retry recovers persistence and notice", failing.Workbench.ValidationSetRunNoticeText.Length == 0
                        && Directory.GetFiles(deniedRoot, "run-record.json", SearchOption.AllDirectories).Length == 1
                        && Directory.GetFiles(deniedRoot, ValidationSampleRunSnapshotStore.FileName, SearchOption.AllDirectories).Length == 1);
                }
                Check("legacy bytes preserved", legacyBytes.All(pair => File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value)));
                using (var reopened = CreateShell("reopen"))
                    Check("reopen restores explicit kinds without execution", reopened.RecentRunRecords.Any(row => row.WorkflowKind == RunRecordWorkflowKind.Unknown)
                        && reopened.RecentRunRecords.Any(row => row.WorkflowKind == RunRecordWorkflowKind.Inspection)
                        && reopened.RecentRunRecords.Any(row => row.WorkflowKind == RunRecordWorkflowKind.Validation) && !reopened.Workbench.HasOrderedRunResult);
                var partialRoot = Path.Combine(root, "partial-runs");
                using (var partial = CreateShell("partial", partialRoot))
                {
                    partial.Workbench.TryOpenTeachingRecipe(recipePath, out _);
                    partial.Workbench.SetValidationSetSources([sourcePath, Path.Combine(root, "missing.C3D")]);
                    Await(partial.Workbench.RunValidationSetAsync());
                    Check("partial failure keeps all sample outcomes and reports unsaved evidence", partial.Workbench.ValidationSetSamples.Count == 2
                        && partial.Workbench.ValidationSetSamples.Any(row => row.Status == "Error") && partial.StatusText.Contains("1/2")
                        && !string.IsNullOrWhiteSpace(partial.Workbench.ValidationSetRunNoticeText)
                        && Directory.GetFiles(partialRoot, "run-record.json", SearchOption.AllDirectories).Length == 1
                        && Directory.GetFiles(partialRoot, ValidationSampleRunSnapshotStore.FileName, SearchOption.AllDirectories).Length == 1);
                }
                shell.Workbench.SelectedValidationSetSample = shell.Workbench.ValidationSetSamples.Single();
                shell.Workbench.SetValidationSampleRoleCommand.Execute("Bad");
                Check("expectation and role edits alone do not rewrite or add saved history",
                    shell.Workbench.ValidationSetSamples.Single().EffectiveExpectation == ToolRecipeValidationExpectation.Ng
                    && shell.Workbench.ValidationSetSamples.Single().Role == ToolRecipeValidationSampleRole.Bad
                    && Directory.GetFiles(runsRoot, "run-record.json", SearchOption.AllDirectories).Length == countAfterRun
                    && File.ReadAllBytes(originalHistoryPath).SequenceEqual(originalHistoryBytes));
                var knownRuns = Directory.GetFiles(runsRoot, "run-record.json", SearchOption.AllDirectories).ToHashSet();
                Await(shell.Workbench.RunValidationSetAsync());
                var newRecordPath = Directory.GetFiles(runsRoot, "run-record.json", SearchOption.AllDirectories).Single(path => !knownRuns.Contains(path));
                var newRecord = InspectionRunRecordJson.Read(newRecordPath);
                var newHistoryPath = Path.Combine(Path.GetDirectoryName(newRecordPath)!, ValidationSampleRunSnapshotStore.FileName);
                var newHistory = ValidationSampleRunSnapshotStore.Read(newHistoryPath, newRecord, newRecord.Recipe.Path);
                Check("explicit rerun saves edited labels while the prior archived verdict stays unchanged",
                    newHistory.RunId != originalHistory.RunId && newHistory.RecordedAtUtc >= originalHistory.RecordedAtUtc
                    && newHistory.SourceSha256 == originalHistory.SourceSha256 && newHistory.RecipeSha256 == originalHistory.RecipeSha256
                    && newHistory.Expectation == ToolRecipeValidationExpectation.Ng && newHistory.Role == ToolRecipeValidationSampleRole.Bad
                    && newHistory.Usage == originalHistory.Usage && newHistory.Status == originalHistory.Status
                    && newHistory.ActualVerdict == originalHistory.ActualVerdict
                    && File.ReadAllBytes(originalHistoryPath).SequenceEqual(originalHistoryBytes));
                VerifyChangeNote(root, originalRow.Path, originalHistoryPath, newRecordPath, newHistoryPath, Check);
                Check("authored recipe and source bytes preserved", File.ReadAllBytes(recipePath).SequenceEqual(originalRecipe) && File.ReadAllBytes(sourcePath).SequenceEqual(originalSource));
                Check("no temporary recipe snapshots left", !Directory.EnumerateFiles(runsRoot).Any(path => Path.GetFileName(path).Contains(".tmp.")));
                Check("staging folders are not left after grouped publication",
                    !Directory.EnumerateDirectories(runsRoot, "*.staging.*", SearchOption.TopDirectoryOnly).Any()
                    && !Directory.EnumerateDirectories(partialRoot, "*.staging.*", SearchOption.TopDirectoryOnly).Any());
                BindingOperations.ClearAllBindings(list);
                BindingOperations.ClearAllBindings(count);
                Check("no desktop Window created", (Application.Current?.Windows.Count ?? 0) == 0);
            }
            catch (Exception exception)
            {
                checks.Add(("Unexpected: " + exception, false));
            }
            finally
            {
                OpenVisionLanguageService.SetLanguage(previousLanguage, save: false);
                SynchronizationContext.SetSynchronizationContext(previousContext);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        summary = $"Run Record workflow kind: {(checks.All(item => item.Passed) ? "PASS" : "FAIL")} ({checks.Count(item => item.Passed)}/{checks.Count})";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
        File.WriteAllLines(reportPath, checks.Select(item => $"{(item.Passed ? "PASS" : "FAIL")} | {item.Name}").Prepend(summary));
        return checks.All(item => item.Passed);
    }

    private static void VerifyChangeNote(
        string root, string beforeRecordPath, string beforeSnapshotPath, string afterRecordPath, string afterSnapshotPath,
        Action<string, bool> check)
    {
        var before = ReadAnchor(beforeRecordPath, beforeSnapshotPath);
        var after = ReadAnchor(afterRecordPath, afterSnapshotPath);
        var report = Path.Combine(root, "validation-change-note.json");
        const string reason = "  현장 검토에서 정답 수정\n작업자 입력 원문  ";
        ValidationSampleRunSnapshotStore.WriteChangeNote(report, reason, before, after);
        var reportBytes = File.ReadAllBytes(report);
        var note = JsonNode.Parse(reportBytes)!;
        check($"change note preserves exact reason and links both archived records | {report}",
            note["reason"]!.GetValue<string>() == reason
            && note["before"]!["snapshotSha256"]!.GetValue<string>() == before.SnapshotSha256
            && note["after"]!["snapshotSha256"]!.GetValue<string>() == after.SnapshotSha256
            && note["before"]!["runRecordSha256"]!.GetValue<string>() == before.RunRecordSha256
            && note["after"]!["runRecordSha256"]!.GetValue<string>() == after.RunRecordSha256
            && note["before"]!["snapshot"]!["runId"]!.GetValue<string>() == before.Snapshot.RunId
            && note["after"]!["snapshot"]!["runId"]!.GetValue<string>() == after.Snapshot.RunId
            && note["before"]!["snapshot"]!["expectation"]!.GetValue<string>() == "Unset"
            && note["after"]!["snapshot"]!["expectation"]!.GetValue<string>() == "Ng"
            && note["after"]!["snapshot"]!["status"]!.GetValue<string>() == after.Snapshot.Status.ToString());
        var rejectedPath = Path.Combine(root, "validation-change-note-rejected.json");
        check("change note rejects blank reason, reverse or repeated runs and preserves existing outputs",
            Rejected(() => ValidationSampleRunSnapshotStore.WriteChangeNote(rejectedPath, " \n ", before, after))
            && Rejected(() => ValidationSampleRunSnapshotStore.WriteChangeNote(rejectedPath, reason, after, before))
            && Rejected(() => ValidationSampleRunSnapshotStore.WriteChangeNote(rejectedPath, reason, before, before))
            && Rejected(() => ValidationSampleRunSnapshotStore.WriteChangeNote(report, "another reason", before, after))
            && !File.Exists(rejectedPath) && File.ReadAllBytes(report).SequenceEqual(reportBytes)
            && ReadAnchor(beforeRecordPath, beforeSnapshotPath) == before && ReadAnchor(afterRecordPath, afterSnapshotPath) == after);

        static ValidationSampleRunAnchor ReadAnchor(string recordPath, string snapshotPath)
        {
            var record = InspectionRunRecordJson.Read(recordPath);
            var snapshot = ValidationSampleRunSnapshotStore.Read(snapshotPath, record, record.Recipe.Path, out var snapshotSha);
            var recordSha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(recordPath)));
            return new ValidationSampleRunAnchor(snapshot, snapshotSha, recordSha);
        }

        static bool Rejected(Action action)
        {
            try { action(); return false; }
            catch (Exception exception) when (exception is InvalidDataException or IOException or ArgumentException) { return true; }
        }
    }

    private static ValidationSampleRunVerdict? StoredVerdict(ResultStatus status) => status switch
    {
        ResultStatus.Pass => ValidationSampleRunVerdict.Ok,
        ResultStatus.Fail => ValidationSampleRunVerdict.Ng,
        _ => null
    };

    private static void VerifySampleEvidenceRejections(
        string root, string path, InspectionRunRecord validation, InspectionRunRecord inspection, Action<string, bool> check)
    {
        var invalid = Path.Combine(root, "modified-validation-sample.json");
        var malformed = JsonNode.Parse(File.ReadAllText(path))!;
        malformed.AsObject().Remove("changeReason");
        File.WriteAllText(invalid, malformed.ToJsonString());
        check("validation evidence rejects missing required field", Rejected(invalid, validation, validation.Recipe.Path));

        malformed = JsonNode.Parse(File.ReadAllText(path))!;
        malformed["sourceSha256"] = new string('F', 64);
        File.WriteAllText(invalid, malformed.ToJsonString());
        check("validation evidence rejects another source or inspection grouping",
            Rejected(invalid, validation, validation.Recipe.Path) && Rejected(path, inspection, inspection.Recipe.Path));

        malformed = JsonNode.Parse(File.ReadAllText(path))!;
        malformed["status"] = validation.Status == ResultStatus.Pass ? "Fail" : "Pass";
        File.WriteAllText(invalid, malformed.ToJsonString());
        var replacedRecipe = Path.Combine(root, "modified-snapshot.ov3d-recipe.json");
        File.Copy(validation.Recipe.Path, replacedRecipe);
        File.AppendAllText(replacedRecipe, Environment.NewLine);
        check("validation evidence rejects a changed verdict or changed snapshot bytes",
            Rejected(invalid, validation, validation.Recipe.Path) && Rejected(path, validation, replacedRecipe));

        static bool Rejected(string candidate, InspectionRunRecord record, string recipe)
        {
            try { _ = ValidationSampleRunSnapshotStore.Read(candidate, record, recipe); return false; }
            catch (Exception exception) when (exception is InvalidDataException or JsonException) { return true; }
        }
    }

    public static bool VerifyTrendSelection(string recentRecordsPath, string reportPath, out string summary)
    {
        var checks = new List<(string Name, bool Passed)>();
        var thread = new Thread(() =>
        {
            try
            {
                var points = RecipeRecentFileStore.Load(recentRecordsPath).Select(path =>
                {
                    var record = InspectionRunRecordJson.Read(path);
                    var snapshot = ResultsRunSnapshot.FromRecord(record)!;
                    var item = new RunRecordRecentItem(path, record.RunId, snapshot.RecordedAtText, record.Status.ToString(), snapshot.StepCount, true) { Snapshot = snapshot, WorkflowKind = record.WorkflowKind };
                    return new ResultsTrendPoint(item, snapshot, snapshot.Metrics.First(metric => metric.IsFinite));
                }).ToArray();
                if (points.Length < 2) throw new InvalidDataException("Two real stored records are required.");
                var plot = new OpenVisionLab.ThreeD.Shell.Views.Workbench.ResultsTrendPlot { Points = points };
                var field = plot.GetType().GetField("selectedIndex", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                field.SetValue(plot, points.Length - 1);
                var selectedPath = points[^1].Record.Path;
                plot.Points = points.Select(point => point with { Record = point.Record with { } }).ToArray();
                checks.Add(("rebuilt point objects preserve the selected record", plot.Points[(int)field.GetValue(plot)!].Record.Path == selectedPath));
                plot.Points = plot.Points.Reverse().ToArray();
                checks.Add(("reordering preserves record and metric identity", (int)field.GetValue(plot)! == 0 && plot.Points[0].Record.Path == selectedPath));
                plot.Points = plot.Points.Skip(1).ToArray();
                checks.Add(("removed selection falls back to a visible point", (int)field.GetValue(plot)! == 0 && plot.Points[0].Record.Path != selectedPath));
                plot.Points = [];
                checks.Add(("empty history clears selection safely", (int)field.GetValue(plot)! == 0));
                checks.Add(("no desktop Window created", (Application.Current?.Windows.Count ?? 0) == 0));
            }
            catch (Exception exception) { checks.Add(("Unexpected: " + exception, false)); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        summary = $"Stored trend selection: {(checks.All(item => item.Passed) ? "PASS" : "FAIL")} ({checks.Count(item => item.Passed)}/{checks.Count})";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
        File.WriteAllLines(reportPath, checks.Select(item => $"{(item.Passed ? "PASS" : "FAIL")} | {item.Name}").Prepend(summary));
        return checks.All(item => item.Passed);
    }
}
