using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Shell;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;
using OpenVisionLab.ThreeD.Shell.Views.Shell;
using OpenVisionLab.ThreeD.Shell.Views.Workbench;
using OpenVisionLab.ThreeD.Verification.Viewer;
using OpenVisionLab.ThreeD.Viewer.Rendering;

namespace OpenVisionLab.ThreeD.Verification.Shell.Workbench;

/// <summary>Transfer the saved first coupon step to the second pair of ROIs without touching the open draft.</summary>
internal static class RecipeChainTransferVerification
{
    public static bool Verify(string recipe, string output, out string summary)
    {
        var root = Directory.CreateDirectory(Path.GetFullPath(output)).FullName;
        if (Directory.EnumerateFileSystemEntries(root).Any())
            throw new IOException("Choose a new verification output directory.");
        var log = new List<string>();
        void Check(string name, bool ok) => log.Add($"{(ok ? "PASS" : "FAIL")} | {name}");
        try
        {
            var path = Path.GetFullPath(recipe);
            var source = Path.Combine(Path.GetDirectoryName(path)!, "thickness-coupon-v1.C3D");
            var inputs = new[] { path, source }.ToDictionary(p => p, Hash);
            var lifetime = VerificationStaOperation.Run(CreateApp, async (_, token) =>
            {
                var prior = OpenVisionLanguageService.CurrentLanguage;
                try
                {
                    foreach (var language in new[] { OpenVisionLanguage.Korean, OpenVisionLanguage.English })
                    {
                        OpenVisionLanguageService.SetLanguage(language, save: false);
                        var lang = language == OpenVisionLanguage.Korean ? "ko" : "en";
                        var folder = Directory.CreateDirectory(Path.Combine(root, lang)).FullName;
                        File.Copy(source, Path.Combine(folder, Path.GetFileName(source)));
                        File.Copy(path, Path.Combine(folder, "source.json"));
                        await Exercise(folder, (name, ok) => Check($"{lang} {name}", ok), token);
                    }
                }
                finally { OpenVisionLanguageService.SetLanguage(prior, save: false); }
            }, app => app.Shutdown(), CancellationToken.None, TimeSpan.FromSeconds(90), TimeSpan.FromSeconds(10));
            Check("STA cleanup", lifetime.ThreadExited && lifetime.CleanupCompleted && lifetime.PendingBodyTasks == 0);
            Check("original fixture unchanged", inputs.All(pair => Hash(pair.Key) == pair.Value));
        }
        catch (Exception error) { log.Add($"FAIL | {error}"); }
        var passed = log.Count(line => line.StartsWith("PASS", StringComparison.Ordinal));
        summary = $"RecipeChainTransfer | {passed}/{log.Count} passed";
        File.WriteAllLines(Path.Combine(root, "report.txt"), log.Append(summary).Append(
            "Graphite WPF 96 DPI. Unshown surfaces, simulated picker responses. No native input or dialog claim."));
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
        string Local(string name) => Path.Combine(folder, name);
        var source = Local("source.json");
        var target = Local("target.json");
        var chain = Local("steps.json");
        var result = Local("imported.json");
        var recipe = ToolRecipeDocumentStore.Load(source);
        var first = recipe.Steps[0];
        var second = recipe.Steps[1];
        if (recipe.Source.Path != "thickness-coupon-v1.C3D" || first.ToolId != "thickness" || second.ToolId != "thickness")
            throw new InvalidDataException("Expected the bundled Thickness Coupon inspection recipe.");
        ToolRecipeDocumentStore.SaveNew(target, recipe with { Name = "Transfer target" });
        var inputs = new[] { source, target, Local(recipe.Source.Path) }.ToDictionary(p => p, Hash);
        ShellMainWindowViewModel Shell(string key) => new(recentRunRecordsPath: Local(key + "-runs.json"),
            recentRecipesPath: Local(key + "-recipes.json"), orderedRunRecordRoot: Local(key + "-runs"),
            integrationSettingsPath: Local(key + "-integration.json"));
        using var shell = Shell("draft");
        int runs = 0;
        shell.Workbench.OrderedRunCompleted += (_, _) => runs++;
        if (!shell.Workbench.TryOpenTeachingRecipe(source, out var error)) throw new InvalidDataException(error);
        shell.Workbench.SelectPipelineStep(first.Id);
        var draft = (ThicknessStepProperties)shell.Workbench.SelectedStepPropertyDraft!;
        draft.MaximumThickness = 15;
        shell.Workbench.MarkSelectedStepParameterDraftDirtyCommand.Execute(null);
        var header = new StudioHeaderView { DataContext = shell, VerticalAlignment = VerticalAlignment.Top };
        if (header.FindName("TitleBar") is not StudioTitleBarView { MenuContent: Menu menu })
            throw new InvalidOperationException("Missing title menu.");
        int exports = 0, imports = 0;
        header.RecipeChainExportRequested += (_, _) => exports++;
        header.RecipeChainImportRequested += (_, _) => imports++;
        foreach (bool import in new[] { false, true })
        {
            var id = import ? "RecipeChainImportMenu" : "RecipeChainExportMenu";
            var entry = menu.Items.OfType<MenuItem>().SelectMany(m => m.Items.OfType<MenuItem>())
                .Single(m => AutomationProperties.GetAutomationId(m) == id);
            entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, entry));
            check(id, entry.IsEnabled && exports == 1 && imports == (import ? 1 : 0) && runs == 0);
            string? pick = null;
            FileDialog? picker = null;
            var window = new RecipeChainTransferWindow(import, dialog => { picker = dialog; return pick; });
            try
            {
                var vm = (RecipeChainTransferViewModel)window.DataContext;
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
                var save = Find<ButtonBase>("SaveTransfer");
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
                async Task Click(string name, string? selected)
                {
                    pick = selected;
                    picker = null;
                    var button = Find<ButtonBase>(name);
                    if (!button.IsEnabled) throw new InvalidOperationException($"{name} disabled: {vm.Status}");
                    button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
                    await Settle();
                    check(name + " picker", name == "SaveTransfer" ? picker is SaveFileDialog : picker is OpenFileDialog);
                }
                async Task Capture(string state)
                {
                    foreach (var (width, height) in new[] { (1920, 1040), (1280, 760) })
                    {
                        panel.Width = width == 1920 ? window.Width : window.MinWidth;
                        panel.MinHeight = window.MinHeight;
                        panel.MaxHeight = window.MaxHeight;
                        panel.Height = double.NaN;
                        surface.Measure(new Size(width, height));
                        surface.Arrange(new Rect(0, 0, width, height));
                        await Settle();
                        var key = $"{state}-{width}x{height}";
                        var shot = WpfScreenshotCapture.Capture(surface);
                        var origin = panel.TranslatePoint(new Point(), surface);
                        var area = new Int32Rect((int)Math.Round(origin.X), (int)Math.Round(origin.Y),
                            (int)panel.ActualWidth, (int)panel.ActualHeight);
                        WpfScreenshotCapture.Save(shot.Bitmap, Local(key + ".png"));
                        WpfScreenshotCapture.Save(new CroppedBitmap(shot.Bitmap, area), Local(key + "-dialog.png"));
                        var viewport = new Rect(panel.RenderSize);
                        var visible = new[] { save, Find<ButtonBase>("RecipeBrowse") };
                        check($"{key} {area}", !window.IsVisible && shot.Quality.IsAcceptable && visible.All(b =>
                            b.ActualWidth > 0 && b.ActualHeight > 0 && viewport.Contains(new Rect(b.TranslatePoint(new Point(), panel), b.RenderSize))));
                    }
                }
                await Capture(import ? "import-empty" : "export-empty");
                check("window title and maximum height", !string.IsNullOrEmpty(window.Title) && window.MaxHeight <= 640);
                check("initial save disabled", !vm.CanSave && !save.IsEnabled);
                await Click("RecipeBrowse", import ? target : source);
                if (!import)
                {
                    var list = Find<ItemsControl>("StepList");
                    var box = Child<CheckBox>(list.ItemContainerGenerator.ContainerFromIndex(0));
                    box.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                    await Settle();
                    check("only first saved step selected", vm.Steps.Count(s => s.Selected) == 1 && vm.Steps[0].Selected && save.IsEnabled);
                    await Capture("export");
                    await Click("SaveTransfer", null);
                    check("cancel export", !File.Exists(chain) && vm.CanSave);
                    await Click("SaveTransfer", chain);
                    check("saved chain", File.Exists(chain) && vm.OutputPath == chain);
                    inputs.Add(chain, Hash(chain));
                    vm.Steps[1].Selected = true;
                    var bundle = Local("two-steps.json");
                    await Click("SaveTransfer", bundle);
                    check("new selection exports both steps", vm.OutputPath == bundle && Hash(chain) == inputs[chain]);
                    continue;
                }
                await Click("ChainBrowse", chain);
                check("must map both ports", vm.Ports.Count == 2 && !save.IsEnabled && !vm.CanSave);
                var ports = Find<ItemsControl>("PortList");
                var boxes = vm.Ports.Select(p => Child<ComboBox>(ports.ItemContainerGenerator.ContainerFromItem(p))).ToArray();
                var mappings = vm.Ports.ToArray();
                async Task Map(int index, string id)
                {
                    boxes[index].SetCurrentValue(Selector.SelectedItemProperty, mappings[index].Options.Single(option => option.Id == id));
                    await Settle();
                    check("port selection reaches model", mappings[index].Selected?.Id == id);
                }
                var reference = Array.FindIndex(mappings, p => p.Id == first.InputEntityIds[1]);
                var measurement = Array.FindIndex(mappings, p => p.Id == first.InputEntityIds[2]);
                await Map(reference, second.InputEntityIds[1]);
                check("missing port blocked", !save.IsEnabled);
                await Map(measurement, second.InputEntityIds[1]);
                check("duplicate ROI blocked", !save.IsEnabled && !vm.CanSave);
                await Capture("duplicate");
                await Map(measurement, second.InputEntityIds[2]);
                check("distinct ROIs enable save", save.IsEnabled && vm.CanSave);
                check("review source and limits", Find<ItemsControl>("ImportedSteps").Items.Count == 1
                    && vm.Steps[0].Detail.Contains("7.75", StringComparison.Ordinal) && vm.Steps[0].Detail.Contains("8.25", StringComparison.Ordinal)
                    && vm.Coordinates.Contains(recipe.Source.Unit, StringComparison.Ordinal)
                    && vm.FrameId == recipe.Source.FrameId && vm.ChainFrameId == vm.FrameId);
                check("both destination geometries", mappings.All(port => port.Selected!.Geometry.Contains('×')));
                await Capture("import");
                await Click("SaveTransfer", null);
                check("cancel retains mappings", !File.Exists(result) && vm.CanSave && mappings.All(p => p.Selected is not null));
                var badPath = Local("unreadable.json");
                File.WriteAllText(badPath, "{");
                await Click("ChainBrowse", badPath);
                check("broken step file preserves reviewed mapping", vm.ChainPath == chain && vm.Ports.SequenceEqual(mappings)
                    && vm.CanSave && vm.Ports.All(p => p.Selected is not null));
                await Click("RecipeBrowse", badPath);
                check("broken target preserves reviewed mapping", vm.RecipePath == target && vm.Ports.SequenceEqual(mappings)
                    && vm.CanSave && vm.Ports.All(p => p.Selected is not null));
                var elsewhere = Local(Path.Combine("moved", "copy.json"));
                check("reject different folder", !await vm.SaveAsync(elsewhere) && !File.Exists(elsewhere) && vm.CanSave);
                await Click("SaveTransfer", result);
                check("saved new recipe", vm.OutputPath == result && File.Exists(result));
                await Capture("saved");
                var fullPaths = Find<CheckBox>("ShowPaths");
                fullPaths.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                await Settle();
                await Capture("paths");
                fullPaths.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
                await Settle();
                var hash = Hash(result);
                check("no overwrite", !await vm.SaveAsync(result) && Hash(result) == hash);
                var reopened = ToolRecipeDocumentStore.Load(result);
                var inserted = reopened.Steps[^1];
                check("target source, geometry and original steps preserved",
                    reopened.Source == recipe.Source && JsonSerializer.Serialize(reopened.Selections) == JsonSerializer.Serialize(recipe.Selections)
                    && reopened.Steps.Count == recipe.Steps.Count + 1
                    && JsonSerializer.Serialize(reopened.Steps.Take(recipe.Steps.Count)) == JsonSerializer.Serialize(recipe.Steps));
                check("distinct output, reviewed inputs and saved limits", inserted.InputEntityIds.SequenceEqual(second.InputEntityIds)
                    && inserted.DualRoiRouting == second.DualRoiRouting
                    && inserted.Parameters!.SequenceEqual(first.Parameters!)
                    && recipe.Steps.All(step => step.Id != inserted.Id && step.OutputEntityId != inserted.OutputEntityId));
                await Click("ChainBrowse", Local("two-steps.json"));
                check("replacement clears single-step mapping", vm.Steps.Count == 2 && vm.Ports.Count == 4
                    && !vm.CanSave && vm.OutputPath.Length == 0 && vm.Ports.All(port => port.Selected is null));
                foreach (var port in vm.Ports) port.Selected = port.Options.Single(option => option.Id == port.Id);
                await Settle();
                await Capture("multiple");
                var pair = Local("pair.json");
                await Click("SaveTransfer", pair);
                var combined = ToolRecipeDocumentStore.Load(pair);
                check("multi-step order and identities", combined.Steps.Count == recipe.Steps.Count + 2
                    && combined.Steps[^2].InputEntityIds.SequenceEqual(first.InputEntityIds)
                    && combined.Steps[^1].InputEntityIds.SequenceEqual(second.InputEntityIds)
                    && combined.Steps.Select(step => step.Id).Distinct().Count() == combined.Steps.Count
                    && combined.Steps.Select(step => step.OutputEntityId).Distinct().Count() == combined.Steps.Count);
                await CheckRejections(vm, chain, target, folder, check);
            }
            finally { window.Close(); }
        }
        check("working draft unchanged", shell.Workbench.HasPendingStepParameterChanges
            && ReferenceEquals(shell.Workbench.SelectedStepPropertyDraft, draft) && draft.MaximumThickness == 15 && runs == 0);
        using var other = Shell("reopened");
        other.Workbench.OrderedRunCompleted += (_, _) => runs++;
        check("reopen remains passive", other.Workbench.TryOpenTeachingRecipe(result, out error)
            && other.Workbench.PipelineSteps.Count == recipe.Steps.Count + 1 && !other.Workbench.HasOrderedRunResult && runs == 0);
        check("inputs unchanged", inputs.All(pair => Hash(pair.Key) == pair.Value));
    }

    private static async Task CheckRejections(RecipeChainTransferViewModel vm, string chain, string target, string folder,
        Action<string, bool> check)
    {
        foreach (var field in new[] { "unit", "frameId", "dependency" })
        {
            var node = JsonNode.Parse(File.ReadAllBytes(chain))!;
            if (field == "dependency") node["steps"]![0]!["inputEntityIds"]![0] = "missing.upstream";
            else node[field] = "other";
            var path = Path.Combine(folder, field + ".json");
            File.WriteAllText(path, node.ToJsonString());
            await vm.LoadChainAsync(path);
            check(field + " mismatch", !vm.CanSave && vm.Ports.All(p => p.Selected is null) && !string.IsNullOrWhiteSpace(vm.Status));
        }
        var stale = Path.Combine(folder, "stale.json");
        var rejected = Path.Combine(folder, "rejected.json");
        File.Copy(chain, stale);
        await vm.LoadChainAsync(stale);
        await vm.LoadRecipeAsync(target);
        foreach (var port in vm.Ports) port.Selected = port.Options.Single(option => option.Id == port.Id);
        check("valid inputs recover", vm.CanSave);
        File.AppendAllText(stale, " ");
        check("recheck reviewed bytes", !await vm.SaveAsync(rejected) && !File.Exists(rejected));
        var changed = Path.Combine(folder, "changed.json");
        File.Copy(target, changed);
        await vm.LoadRecipeAsync(changed);
        await vm.LoadChainAsync(chain);
        foreach (var port in vm.Ports) port.Selected = port.Options.Single(option => option.Id == port.Id);
        File.AppendAllText(changed, " ");
        check("recheck target bytes", vm.CanSave && !await vm.SaveAsync(rejected) && !File.Exists(rejected));
        await vm.LoadRecipeAsync(target);
        check("target reload resets mappings", !vm.CanSave && vm.Ports.All(p => p.Selected is null));
    }

    private static T Child<T>(DependencyObject? root) where T : FrameworkElement =>
        Find<T>(root) ?? throw new InvalidOperationException($"Missing {typeof(T).Name}.");

    private static T? Find<T>(DependencyObject? root) where T : FrameworkElement
    {
        if (root is T control) return control;
        for (var i = 0; root is not null && i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (Find<T>(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }
}
