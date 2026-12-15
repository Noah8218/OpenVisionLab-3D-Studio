using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;
using OpenVisionLab.ThreeD.Shell.Views.Workbench;
using OpenVisionLab.ThreeD.Verification.Viewer;
using OpenVisionLab.ThreeD.Viewer.Rendering;

namespace OpenVisionLab.ThreeD.Verification.Shell.Workbench;

/// <summary>Author labels without exposing recorded measurements, then read the completed file separately.</summary>
internal static class PadLabelEditorVerification
{
    public static bool Verify(string fixture, string output, out string summary)
    {
        var root = Directory.CreateDirectory(Path.GetFullPath(output)).FullName;
        if (Directory.EnumerateFileSystemEntries(root).Any())
            throw new IOException("Choose a new verification output directory.");
        var log = new List<string>();
        void Check(string name, bool pass) => log.Add($"{(pass ? "PASS" : "FAIL")} | {name}");
        try
        {
            var source = Path.GetFullPath(fixture);
            var inputs = new[] { "recipe.json", "labels.json", "teach.C3D", "records/A.json", "records/B.json", "records/Tuning.json" }
                .Select(file => Path.Combine(source, file)).ToDictionary(path => path, Hash);
            var lifetime = VerificationStaOperation.Run(CreateApp, async (_, token) =>
            {
                var previous = OpenVisionLanguageService.CurrentLanguage;
                try
                {
                    foreach (var language in new[] { OpenVisionLanguage.Korean, OpenVisionLanguage.English })
                    {
                        OpenVisionLanguageService.SetLanguage(language, save: false);
                        var lang = language == OpenVisionLanguage.Korean ? "ko" : "en";
                        var folder = Directory.CreateDirectory(Path.Combine(root, lang)).FullName;
                        foreach (var path in inputs.Keys)
                            File.Copy(path, Path.Combine(folder, Path.GetFileName(path)));
                        await Exercise(folder, (name, pass) => Check($"{lang} {name}", pass), token);
                    }
                }
                finally { OpenVisionLanguageService.SetLanguage(previous, save: false); }
            }, app => app.Shutdown(), CancellationToken.None, TimeSpan.FromSeconds(90), TimeSpan.FromSeconds(10));
            Check("STA cleanup", lifetime.ThreadExited && lifetime.CleanupCompleted && lifetime.PendingBodyTasks == 0);
            Check("original files unchanged", inputs.All(pair => Hash(pair.Key) == pair.Value));
        }
        catch (Exception ex) { log.Add($"FAIL | {ex}"); }
        var passed = log.Count(line => line.StartsWith("PASS", StringComparison.Ordinal));
        summary = $"PadLabelEditor | {passed}/{log.Count} passed";
        File.WriteAllLines(Path.Combine(root, "report.txt"), log.Append(summary).Append(
            "Graphite WPF 96 DPI. Unshown surfaces and substituted picker responses. No native input or independent human labeling claim."));
        return passed > 1 && passed == log.Count;
    }

    private static Application CreateApp()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new global::Wpf.Ui.Markup.ThemesDictionary { Theme = global::Wpf.Ui.Appearance.ApplicationTheme.Dark });
        app.Resources.MergedDictionaries.Add(new global::Wpf.Ui.Markup.ControlsDictionary());
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/OpenVisionLab.ThreeD.Shell;component/Themes/OpenVisionThreeDTheme.xaml")
        });
        app.Resources["BoolToVisibilityConverter"] = new BooleanToVisibilityConverter();
        return app;
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static async Task Exercise(string folder, Action<string, bool> check, CancellationToken token)
    {
        string Local(string file) => Path.Combine(folder, file);
        var recipe = Local("recipe.json");
        string[] records = [Local("A.json"), Local("B.json"), Local("Tuning.json")];
        var inputs = records.Append(recipe).ToDictionary(path => path, Hash);
        var draft = Local("partial.pad-draft.json");
        var final = Local("completed.json");
        var rejected = Local("invalid.json");
        var selectedHash = Hash(records[1]);
        string savedStep = "";
        string savedDraftHash = "";
        foreach (var resume in new[] { false, true })
        {
            string? pick = null;
            FileDialog? picker = null;
            var window = new PadLabelEditorWindow(dialog => { picker = dialog; return pick; });
            try
            {
                var vm = (PadLabelEditorViewModel)window.DataContext;
                var content = (FrameworkElement)window.Content;
                window.Content = null;
                var panel = new Border
                {
                    Child = content, DataContext = vm, Background = window.Background,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                };
                var surface = new Grid { Background = (Brush)Application.Current.Resources["ThreeD.AppBackgroundBrush"] };
                surface.Children.Add(panel);
                window.Content = surface;
                T Find<T>(string name) where T : FrameworkElement =>
                    window.FindName(name) as T ?? throw new InvalidOperationException($"Missing {name}.");
                var samples = Find<ListBox>("SampleList");
                var sites = Find<ListBox>("SiteList");
                async Task Settle()
                {
                    do
                    {
                        token.ThrowIfCancellationRequested();
                        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                        surface.UpdateLayout();
                        if (!vm.IsBusy) return;
                        await Task.Delay(10, token);
                    } while (true);
                }
                async Task Click(string name, string? path)
                {
                    pick = path;
                    picker = null;
                    var button = Find<ButtonBase>(name);
                    if (!button.IsEnabled) throw new InvalidOperationException($"{name} disabled: {vm.Status}");
                    button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
                    await Settle();
                    check(name + " picker", name == "OpenDraft" ? picker is OpenFileDialog : picker is SaveFileDialog);
                }
                async Task Capture(string state)
                {
                    foreach (var (width, height) in new[] { (1920, 1040), (1280, 760) })
                    {
                        panel.Width = width == 1920 ? window.Width : window.MinWidth;
                        panel.Height = width == 1920 ? window.Height : window.MinHeight;
                        surface.Measure(new Size(width, height));
                        surface.Arrange(new Rect(0, 0, width, height));
                        await Settle();
                        var shot = WpfScreenshotCapture.Capture(surface);
                        var name = $"{state}-{width}x{height}";
                        WpfScreenshotCapture.Save(shot.Bitmap, Local(name + ".png"));
                        var origin = panel.TranslatePoint(new Point(), surface);
                        var area = new Int32Rect((int)Math.Round(origin.X), (int)Math.Round(origin.Y),
                            (int)panel.ActualWidth, (int)panel.ActualHeight);
                        WpfScreenshotCapture.Save(new CroppedBitmap(shot.Bitmap, area), Local(name + "-dialog.png"));
                        bool Inside(FrameworkElement e) => e.ActualWidth > 0 && e.ActualHeight > 0
                            && new Rect(panel.RenderSize).Contains(new Rect(e.TranslatePoint(new Point(), panel), e.RenderSize));
                        var controls = new FrameworkElement[] { samples, sites, Find<ButtonBase>("OpenDraft"),
                            Find<ButtonBase>("SaveDraft"), Find<ButtonBase>("SaveLabels") };
                        check($"{name} {area}", !window.IsVisible && shot.Quality.IsAcceptable && controls.All(Inside));
                        var row = sites.ItemContainerGenerator.ContainerFromIndex(0);
                        var editors = Descendants(row).OfType<Control>().Where(c => c is TextBox or ComboBox)
                            .Where(c => c.Name is "PadNameField" or "PadLabelField" or "DefectField").ToArray();
                        var headings = new[] { "NameHeading", "LabelHeading", "DefectHeading" }.Select(Find<TextBlock>).ToArray();
                        check(name + " header alignment", editors.Length == 3 && headings.Zip(editors).All(pair =>
                            Math.Abs(pair.First.TranslatePoint(new Point(), panel).X - pair.Second.TranslatePoint(new Point(), panel).X) < 2));
                        check(name + " visible and level", editors.Length == 3 && editors.All(Inside)
                            && editors.Max(c => c.ActualHeight) - editors.Min(c => c.ActualHeight) < 2);
                        var visible = string.Join(" ", Descendants(panel).OfType<TextBlock>()
                            .Where(t => t.ActualHeight > 0 && t.Visibility == Visibility.Visible).Select(t => t.Text));
                        string[] leaks = ["raw-height", "LowerLimit", "UpperLimit", "Mean ", "과검", "미검", "False reject",
                            "False accept", "BelowLowerLimitCount", "AboveUpperLimitCount", "Ordered Tool Recipe Replay"];
                        check($"{name} no measured values or totals", leaks.All(s => !visible.Contains(s, StringComparison.OrdinalIgnoreCase)));
                    }
                }

                panel.Width = window.Width;
                panel.Height = window.Height;
                surface.Measure(new Size(1920, 1040));
                surface.Arrange(new Rect(0, 0, 1920, 1040));
                await Settle();
                bool EditorsEnabled(bool enabled) => new[] { "OriginChoice", "IncludeFile", "SpecimenValue", "LotValue", "UsageChoice" }
                    .All(name => Find<FrameworkElement>(name).IsEnabled == enabled);
                vm.IncludeFileLabels = true;
                vm.Origin = "reference";
                check("no edits before group selection", EditorsEnabled(false) && !vm.IsDirty && !vm.IncludeFileLabels
                    && vm.Origin.Length == 0 && Find<ButtonBase>("OpenDraft").IsEnabled);
                await vm.InitializeAsync(recipe, resume ? records.Reverse().ToArray() : records);
                await Settle();
                check("passive start", EditorsEnabled(true) && vm.Samples.Count == 3 && vm.SelectedGroup?.Id == "pads" && vm.Rows.Count == 8
                    && !vm.CanSave && vm.Rows.All(r => string.IsNullOrEmpty(r.Expected)));
                if (!resume)
                {
                    await Capture("blank");
                    samples.SetCurrentValue(Selector.SelectedItemProperty, vm.Samples.Single(s => s.RecordSha256 == selectedHash));
                    await Settle();
                    check("sample switch highlights the first pad", sites.SelectedItem == vm.SelectedRow
                        && sites.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem { IsSelected: true });
                    Find<ComboBox>("OriginChoice").SetCurrentValue(Selector.SelectedValueProperty, "synthetic");
                    Find<ComboBox>("UsageChoice").SetCurrentValue(Selector.SelectedValueProperty, "Test");
                    Find<CheckBox>("IncludeFile").SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                    await Settle();
                    var sample = vm.SelectedSample!;
                    check("sample and usage bindings", sample.RecordSha256 == selectedHash && sample.Usage == "Test"
                        && vm.Origin == "synthetic" && vm.IncludeFileLabels);
                    sample.Lot = "B";
                    sample.Specimen = "S3";
                    var row = vm.Rows[1];
                    savedStep = row.StepId;
                    sites.SetCurrentValue(Selector.SelectedItemProperty, row);
                    sites.ScrollIntoView(row);
                    await Settle();
                    var combo = Descendants(sites.ItemContainerGenerator.ContainerFromItem(row)).OfType<ComboBox>().First();
                    combo.SetCurrentValue(Selector.SelectedValueProperty, "NG");
                    await Settle();
                    check("label binding and defect editing", ReferenceEquals(vm.SelectedRow, row) && row.Expected == "NG" && row.CanDefect);
                    row.Name = "P2";
                    row.Defect = "Scratch";
                    combo.SetCurrentValue(Selector.SelectedValueProperty, "OK");
                    await Settle();
                    check("changing NG to OK clears defect", row.Expected == "OK" && !row.CanDefect && row.Defect.Length == 0);
                    combo.SetCurrentValue(Selector.SelectedValueProperty, "NG");
                    await Settle();
                    row.Defect = "Scratch";
                    vm.Rows[4].Expected = "Unset";
                    check("blank distinct from Unset", vm.Rows[4].Expected == "Unset" && string.IsNullOrEmpty(vm.Rows[0].Expected)
                        && !vm.CanSave && vm.CanSaveDraft);
                    await Click("SaveDraft", null);
                    check("draft cancellation", !File.Exists(draft) && vm.IsDirty && row.Defect == "Scratch");
                    await Click("SaveDraft", draft);
                    savedDraftHash = Hash(draft);
                    var draftText = File.ReadAllText(draft);
                    check("draft contains no inspection data", !draftText.Contains("raw-height", StringComparison.Ordinal)
                        && !draftText.Contains("\"metrics\"", StringComparison.OrdinalIgnoreCase)
                        && !draftText.Contains("\"actual\"", StringComparison.OrdinalIgnoreCase));
                    var refused = false;
                    try { ObjectValidationReport.Review(draft, recipe, records); }
                    catch (Exception ex) when (ex is InvalidDataException or JsonException) { refused = true; }
                    check("unfinished draft cannot be reviewed", refused);
                    continue;
                }

                await Click("OpenDraft", draft);
                check("resume by record and step identity", vm.SelectedSample?.RecordSha256 == selectedHash
                    && vm.SelectedRow?.StepId == savedStep && vm.SelectedRow.Expected == "NG" && vm.SelectedRow.Defect == "Scratch"
                    && vm.SelectedRow.Name == "P2" && vm.SelectedSample.Specimen == "S3" && vm.SelectedSample.Lot == "B"
                    && vm.Rows[4].Expected == "Unset" && string.IsNullOrEmpty(vm.Rows[0].Expected) && vm.IncludeFileLabels);
                check("draft order survives reversed record selection",
                    vm.Samples.Select(s => s.RecordSha256).SequenceEqual(records.Select(Hash)));
                await Capture("resumed");
                var selected = vm.SelectedSample!;
                check("loaded draft reflected in lists", samples.SelectedItem == selected && sites.SelectedItem == vm.SelectedRow);
                foreach (var list in new[] { samples, sites })
                {
                    var current = list.ItemContainerGenerator.ContainerFromItem(list.SelectedItem) as ListBoxItem;
                    check($"restored {list.Name} index {list.SelectedIndex}, selected={current?.IsSelected}",
                        current is { IsSelected: true } && list.SelectedIndex >= 0);
                }
                foreach (var path in new[] { recipe, records[0] })
                {
                    // Change only an isolated fixture copy, keeping the original file available for recovery.
                    var original = File.ReadAllBytes(path);
                    try
                    {
                        File.AppendAllText(path, " ");
                        check("draft rejects changed " + Path.GetFileName(path), !await vm.OpenDraftAsync(draft)
                            && vm.SelectedSample?.RecordSha256 == selectedHash && vm.SelectedRow?.Defect == "Scratch");
                    }
                    finally { File.WriteAllBytes(path, original); }
                }
                check("draft recovery", await vm.OpenDraftAsync(draft));
                FillReference(vm, Local("labels.json"));
                await Settle();
                check("all independent labels supplied", vm.CanSave && vm.IsDirty);
                var test = vm.Samples.Single(s => s.Specimen == "S3");
                var tuning = vm.Samples.Single(s => s.Usage == "Tuning");
                var lot = test.Lot;
                var badSave = Local("stale-labels.json");
                var unchanged = File.ReadAllBytes(records[1]);
                try
                {
                    File.AppendAllText(records[1], " ");
                    check("changed record refuses final save without losing labels",
                        !await vm.SaveAsync(badSave, false) && !File.Exists(badSave)
                        && vm.IsDirty && vm.CanSave && test.Specimen == "S3" && test.Rows[1].Defect == "Scratch");
                }
                finally { File.WriteAllBytes(records[1], unchanged); }
                test.Lot = tuning.Lot;
                check("Tuning/Test lot overlap", !vm.CanSave && !await vm.SaveAsync(rejected, false) && !File.Exists(rejected));
                test.Lot = lot;
                test.Specimen = tuning.Specimen;
                check("duplicate specimen", !vm.CanSave && !await vm.SaveAsync(rejected, false) && !File.Exists(rejected));
                test.Specimen = "S3";
                test.FileExpected = "";
                check("partial file labels rejected", !vm.CanSave);
                test.FileExpected = "NG";
                vm.SelectedSample = test;
                await Settle();
                await Capture("ready");
                await Click("SaveLabels", null);
                check("cancel final preserves draft", !File.Exists(final) && vm.CanSave && vm.IsDirty);
                await Click("SaveLabels", final);
                var review = ObjectValidationReport.Review(final, recipe, records);
                check("V03 independent denominators", review.Pads is { Total: 16, Judged: 12, Reject: 2, Escape: 1 }
                    && review.Files is { Total: 2, Judged: 1, Reject: 1, Escape: 0 });
                check("label identity restored", review.Rows.Single(r => r.Specimen == "S3" && r.Name == "P2") is { Expected: "NG", Defect: "Scratch" });
                check("prior draft unchanged", Hash(draft) == savedDraftHash);
                check("final path available for review", !vm.IsDirty && vm.FinalPath == final);
                var priorHash = Hash(final);
                vm.IncludeFileLabels = false;
                check("refuse overwrite without losing edits", !await vm.SaveAsync(final, false) && vm.IsDirty
                    && vm.FinalPath.Length == 0 && Hash(final) == priorHash);
                var padsOnly = Local("pads-only.json");
                check("optional file labels omitted", await vm.SaveAsync(padsOnly, false)
                    && !File.ReadAllText(padsOnly).Contains("fileExpected", StringComparison.OrdinalIgnoreCase)
                    && ObjectValidationReport.Review(padsOnly, recipe, records).Files is null);
            }
            finally { window.Close(); }
        }
        check("records and recipe untouched", inputs.All(pair => Hash(pair.Key) == pair.Value));
    }

    private static void FillReference(PadLabelEditorViewModel vm, string path)
    {
        using var expected = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = expected.RootElement;
        var names = root.GetProperty("objects").EnumerateArray().ToDictionary(
            item => item.GetProperty("stepId").GetString()!, item => item.GetProperty("name").GetString()!);
        foreach (var entry in root.GetProperty("records").EnumerateArray())
        {
            vm.SelectedSample = vm.Samples.Single(s => s.RecordSha256 == entry.GetProperty("recordSha256").GetString());
            var sample = vm.SelectedSample!;
            sample.Usage = entry.GetProperty("usage").GetString()!;
            sample.Specimen = entry.GetProperty("specimen").GetString()!;
            sample.Lot = entry.GetProperty("lot").GetString()!;
            sample.FileExpected = entry.GetProperty("fileExpected").GetString()!;
            foreach (var label in entry.GetProperty("labels").EnumerateArray())
            {
                var row = vm.Rows.Single(r => r.StepId == label.GetProperty("stepId").GetString());
                row.Name = names[row.StepId];
                row.Expected = label.GetProperty("expected").GetString()!;
                row.Defect = label.TryGetProperty("defect", out var defect) ? defect.GetString()! : "";
            }
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
