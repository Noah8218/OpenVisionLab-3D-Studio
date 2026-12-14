using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenVisionLab;
using OpenVisionLab.ThreeD.Presentation.Commands;
using OpenVisionLab.ThreeD.Shell.Dialogs;
using OpenVisionLab.ThreeD.Shell.ViewModels.Integration;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;
using OpenVisionLab.ThreeD.Shell.Verification.Smoke;
using OpenVisionLab.ThreeD.Shell.Views.Integration;
using OpenVisionLab.ThreeD.Shell.Views.Recipe;
using OpenVisionLab.ThreeD.Shell.Views.Shell;

namespace OpenVisionLab.ThreeD.Shell;

internal static class PathInputVerification
{
    public static bool Verify(string reportPath, out string summary)
    {
        var root = Path.ChangeExtension(Path.GetFullPath(reportPath), null);
        Directory.CreateDirectory(root);
        var baseline = Path.GetFileNameWithoutExtension(reportPath).EndsWith("-before", StringComparison.Ordinal);
        var lines = new List<string>
        {
            $"Assembly: {typeof(PathInputVerification).Assembly.Location}",
            $"Baseline: {baseline}",
            "Scope: in-process WPF rendering and programmatic binding/command checks; no Window, native dialog, physical pointer, native DPI or clipboard verification."
        };
        var passed = 0;
        var total = 0;
        void Check(string name, bool condition)
        {
            total++;
            if (condition) passed++;
            lines.Add($"{(condition ? "PASS" : "FAIL")} | {name}");
        }
        void Layout(FrameworkElement element, int width, int height)
        {
            // 첫 Measure가 접힌 자식을 미리 만들지 않도록 초기 Visibility Binding을 먼저 확정한다.
            Application.Current.Dispatcher.Invoke(DispatcherPriority.ContextIdle, new Action(() => { }));
            element.Measure(new Size(width, height));
            element.Arrange(new Rect(0, 0, width, height));
            element.UpdateLayout();
            Application.Current.Dispatcher.Invoke(DispatcherPriority.ContextIdle, new Action(() => { }));
            element.UpdateLayout();
        }
        void Capture(FrameworkElement content, int width, int height, string name)
        {
            var surface = new Border { Background = (Brush)Application.Current.FindResource("ThreeD.PanelBrush"), Padding = new Thickness(16), Child = content };
            Layout(surface, width, height);
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(surface);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            var path = Path.Combine(root, name + ".png");
            using (var output = File.Create(path)) encoder.Save(output);
            lines.Add($"Capture | {path} | {width}x{height} | Graphite | virtual96dpi | no native monitor");
            surface.Child = null;
        }

        var language = OpenVisionLanguageService.CurrentLanguage;
        ToolWorkbenchViewModel? workbench = null;
        ThreeDIntegrationViewModel? integration = null;
        var settingsPath = Path.Combine(root, "exchange-settings.json");
        var originalSettings = File.Exists(settingsPath) ? File.ReadAllBytes(settingsPath) : null;
        try
        {
            var longFolder = Path.Combine(root, "반도체 패키지 검사와 저장 경로", "같은 파일명을 구별할 수 있는 긴 작업 폴더", "원문 보존 확인");
            Directory.CreateDirectory(longFolder);
            var sourcePath = Path.Combine(longFolder, "두께 검사 입력.C3D");
            File.Copy(Path.Combine(Directory.GetCurrentDirectory(), "3D", "Samples", "ThicknessCouponV1", "thickness-coupon-v1.C3D"), sourcePath, true);
            workbench = new ToolWorkbenchViewModel(Path.Combine(root, "recent-recipes.json"));
            workbench.BeginFirstRecipeSetup();
            workbench.FirstRecipeName = "경로 입력 원문 보존";
            workbench.FirstRecipeFolderPath = longFolder;
            workbench.FirstRecipeSourcePath = sourcePath;
            integration = new ThreeDIntegrationViewModel(() => null, settingsPath);
            integration.ExchangeRoot = longFolder;
            var logCount = workbench.RunLog.Count;

            foreach (var selectedLanguage in new[] { OpenVisionLanguage.Korean, OpenVisionLanguage.English })
            {
                OpenVisionLanguageService.SetLanguage(selectedLanguage, save: false);
                foreach (var (width, height, size) in new[] { (1920, 1040, "wide"), (1280, 760, "compact") })
                {
                    var recipeView = new RecipeManagerView { DataContext = workbench };
                    Capture(recipeView, width, height, $"recipe-{size}-{selectedLanguage}");
                    var recipeInputs = Descendants<PathInput>(recipeView).ToArray();
                    Check($"{selectedLanguage}/{size} recipe uses expected path controls", recipeInputs.Length == (baseline ? 0 : 2));
                    var statusText = Descendants<TextBlock>(recipeView).Single(text => text.GetBindingExpression(TextBlock.TextProperty)?.ParentBinding.Path?.Path == nameof(ToolWorkbenchViewModel.FirstRecipeSetupStatus));
                    Check($"{selectedLanguage}/{size} valid recipe has no redundant ready panel", workbench.IsFirstRecipeSetupValid && string.IsNullOrEmpty(workbench.FirstRecipeSetupStatus) && statusText.Parent is Border { Visibility: Visibility.Collapsed });
                    var exchangeView = new ThreeDIntegrationExchangeView { DataContext = new { IntegrationExchange = integration } };
                    Capture(exchangeView, width, height, $"exchange-{size}-{selectedLanguage}");
                    Check($"{selectedLanguage}/{size} exchange uses expected path control", Descendants<PathInput>(exchangeView).Count() == (baseline ? 0 : 1));
                    foreach (var input in recipeInputs.Concat(Descendants<PathInput>(exchangeView)))
                    {
                        var editor = (TextBox)input.FindName("PathEditor");
                        var button = (System.Windows.Controls.Button)input.FindName("BrowseButton");
                        Check($"{input.InputAutomationId} keeps original text/tooltip and right browse button", editor.Text == input.Text && Equals(editor.ToolTip, input.Text) && button.TransformToAncestor(input).Transform(new Point()).X >= editor.ActualWidth && editor.ActualWidth > 40 && button.ActualWidth > 20);
                        var expectedSymbol = input.InputAutomationId == "FirstRecipeFolder" ? Wpf.Ui.Controls.SymbolRegular.Folder24 : Wpf.Ui.Controls.SymbolRegular.FolderOpen24;
                        var icon = ((Wpf.Ui.Controls.Button)button).Icon as Wpf.Ui.Controls.SymbolIcon;
                        var glyphVisible = icon is not null && Descendants<TextBlock>(icon).Any(text => !string.IsNullOrEmpty(text.Text));
                        lines.Add($"Icon | {selectedLanguage}/{size}/{input.InputAutomationId} | declared={input.GetValue(PathInput.BrowseSymbolProperty)} | actual={icon?.Symbol} | binding={icon?.GetBindingExpression(Wpf.Ui.Controls.SymbolIcon.SymbolProperty)?.Status} | glyph={glyphVisible}");
                        Check($"{selectedLanguage}/{size}/{input.InputAutomationId} preserves the original browse icon", Equals(input.GetValue(PathInput.BrowseSymbolProperty), expectedSymbol) && icon?.Symbol == expectedSymbol && glyphVisible);
                    }
                }
            }
            if (!baseline)
            {
                foreach (var selectedLanguage in new[] { OpenVisionLanguage.Korean, OpenVisionLanguage.English })
                {
                    OpenVisionLanguageService.SetLanguage(selectedLanguage, save: false);
                    workbench.CancelFirstRecipeSetupCommand.Execute(null);
                    var transitionView = new RecipeManagerView { DataContext = workbench };
                    Layout(transitionView, 1520, 890);
                    workbench.BeginFirstRecipeSetup();
                    Capture(transitionView, 1520, 890, $"recipe-browse-to-empty-setup-{selectedLanguage}");
                    foreach (var input in Descendants<PathInput>(transitionView))
                    {
                        var button = (Wpf.Ui.Controls.Button)input.FindName("BrowseButton");
                        var expectedSymbol = input.InputAutomationId == "FirstRecipeFolder" ? Wpf.Ui.Controls.SymbolRegular.Folder24 : Wpf.Ui.Controls.SymbolRegular.FolderOpen24;
                        var icon = button.Icon as Wpf.Ui.Controls.SymbolIcon;
                        var glyphVisible = icon is not null && Descendants<TextBlock>(icon).Any(text => !string.IsNullOrEmpty(text.Text));
                        lines.Add($"Icon | {selectedLanguage}/browse-to-empty-setup/{input.InputAutomationId} | declared={input.GetValue(PathInput.BrowseSymbolProperty)} | actual={icon?.Symbol} | binding={icon?.GetBindingExpression(Wpf.Ui.Controls.SymbolIcon.SymbolProperty)?.Status} | glyph={glyphVisible}");
                        Check($"{selectedLanguage}/browse-to-empty-setup/{input.InputAutomationId} preserves the original browse icon", Equals(input.GetValue(PathInput.BrowseSymbolProperty), expectedSymbol) && icon?.Symbol == expectedSymbol && glyphVisible);
                    }
                }
                workbench.FirstRecipeName = "경로 입력 원문 보존";
                workbench.FirstRecipeFolderPath = longFolder;
                workbench.FirstRecipeSourcePath = sourcePath;
            }
            Check("rendering/restoration does not run or replace source", workbench.RunLog.Count == logCount && string.IsNullOrEmpty(workbench.Source.Path) && workbench.FirstRecipeSourcePath == sourcePath);

            if (!baseline)
            {
                var converter = new PathSummaryConverter();
                foreach (var (raw, expected) in new[]
                {
                    (@"C:\scans\part42\scan.C3D", @"scan.C3D — …\part42"),
                    (@"D:\recipes\current\", @"current — …\recipes"),
                    (@"\\server\share\lot\scan.C3D", @"scan.C3D — …\lot"),
                    ("scan.C3D", "scan.C3D"),
                    (@"C:\", @"C:\"),
                    ("", "")
                }) Check($"path summary: {raw}", Equals(converter.Convert(raw, typeof(string), null, CultureInfo.InvariantCulture), expected));
                Check("summary cannot write into the raw binding", ReferenceEquals(converter.ConvertBack("short", typeof(string), null, CultureInfo.InvariantCulture), Binding.DoNothing));

                var source = new TextBlock { Text = sourcePath };
                var browseCount = 0;
                var canBrowse = true;
                var command = new RelayCommand(_ => browseCount++, _ => canBrowse);
                var input = new PathInput { Height = 34, BrowseText = "찾아보기", BrowseCommand = command, InputAutomationId = "PathInputFixture" };
                input.SetBinding(PathInput.TextProperty, new Binding(nameof(TextBlock.Text)) { Source = source, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
                Layout(input, 620, 34);
                var editor = (TextBox)input.FindName("PathEditor");
                var button = (System.Windows.Controls.Button)input.FindName("BrowseButton");
                editor.SetCurrentValue(TextBox.TextProperty, sourcePath + ".edited");
                editor.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
                Check("editor updates original two-way source without shortening", source.Text == sourcePath + ".edited" && input.Text == source.Text);
                source.Text = sourcePath;
                Layout(input, 620, 34);
                Check("external restoration reaches editor without replacing its binding", editor.Text == sourcePath && BindingOperations.IsDataBound(editor, TextBox.TextProperty) && BindingOperations.IsDataBound(input, PathInput.TextProperty));
                source.Text = Path.Combine(longFolder, new string('x', 160), "input.C3D");
                Capture(input, 360, 90, "path-long-parent");
                Check("a long parent does not hide the primary filename", ((TextBlock)input.FindName("PathSummary")).Text.StartsWith("input.C3D — ", StringComparison.Ordinal) && input.Text == source.Text);
                source.Text = sourcePath;
                Layout(input, 620, 34);
                var peer = new ButtonAutomationPeer(button);
                ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
                Layout(input, 620, 34);
                Check("browse button invokes existing command without changing path", browseCount == 1 && source.Text == sourcePath && ReferenceEquals(button.Command, command));
                canBrowse = false;
                command.RaiseCanExecuteChanged();
                Layout(input, 620, 34);
                Check("CanExecute disables browse", !button.IsEnabled);
                canBrowse = true;
                command.RaiseCanExecuteChanged();
                input.IsReadOnly = true;
                Layout(input, 620, 34);
                Check("read-only retains selectable raw text and disables browse", editor.IsReadOnly && editor.IsEnabled && !button.IsEnabled && editor.Text == sourcePath);
                Capture(input, 660, 90, "path-read-only");
                input.IsReadOnly = false;
                input.IsEnabled = false;
                Layout(input, 620, 34);
                Check("disabled retains raw text and full tooltip", !editor.IsEnabled && !button.IsEnabled && editor.Text == sourcePath && ToolTipService.GetShowOnDisabled(editor));
                Capture(input, 660, 90, "path-disabled");

                var selectedFolder = Path.Combine(root, "selected-exchange");
                Directory.CreateDirectory(selectedFolder);
                var dialog = new SelectionDialog { SelectedPath = selectedFolder };
                integration.SetDialogHost(dialog);
                var oldPath = integration.ExchangeRoot;
                integration.BrowseExchangeRootCommand.Execute(null);
                Check("cancel preserves current exchange path", integration.ExchangeRoot == oldPath && dialog.InitialDirectory == longFolder);
                dialog.Accept = true;
                integration.BrowseExchangeRootCommand.Execute(null);
                Check("selection applies the existing dialog result", integration.ExchangeRoot == selectedFolder);
                Check("path presentation does not write settings or recipe files", (originalSettings is null ? !File.Exists(settingsPath) : originalSettings.SequenceEqual(File.ReadAllBytes(settingsPath))) && string.IsNullOrEmpty(workbench.RecipePath));
                integration.SaveSetupCommand.Execute(null);
                var restored = new ThreeDIntegrationViewModel(() => null, settingsPath);
                try
                {
                    var restoredView = new ThreeDIntegrationExchangeView { DataContext = new { IntegrationExchange = restored } };
                    Layout(restoredView, 1280, 760);
                    var restoredInput = Descendants<PathInput>(restoredView).Single();
                    Check("saved path reopens as original text without scanning or execution", restored.ExchangeRoot == selectedFolder && restoredInput.Text == selectedFolder && restored.Transactions.Count == 0 && string.IsNullOrEmpty(restored.SelectedInputArtifactPath));
                }
                finally
                {
                    restored.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }

                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.Korean, save: false);
                workbench.FirstRecipeFolderPath = Path.Combine(root, "missing-folder-not-created");
                var errorView = new RecipeManagerView { DataContext = workbench };
                Capture(errorView, 1280, 760, "recipe-missing-folder-Korean");
                Check("missing-folder error stays visible and prevents Create", !workbench.IsFirstRecipeSetupValid && workbench.FirstRecipeSetupStatus == workbench.Localization.FirstRecipeFolderMissing && Descendants<TextBlock>(errorView).Any(text => text.Text == workbench.FirstRecipeSetupStatus && text.Parent is Border { Visibility: Visibility.Visible }));
                workbench.FirstRecipeFolderPath = longFolder;
                var wrongExtension = sourcePath + ".txt";
                File.Copy(sourcePath, wrongExtension, true);
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.English, save: false);
                workbench.FirstRecipeSourcePath = wrongExtension;
                errorView = new RecipeManagerView { DataContext = workbench };
                Capture(errorView, 1280, 760, "recipe-wrong-extension-English");
                Check("wrong-extension error stays visible and prevents Create", !workbench.IsFirstRecipeSetupValid && workbench.FirstRecipeSetupStatus == workbench.Localization.FirstRecipeSourceMustBeC3D && Descendants<TextBlock>(errorView).Any(text => text.Text == workbench.FirstRecipeSetupStatus && text.Parent is Border { Visibility: Visibility.Visible }));
                workbench.FirstRecipeSourcePath = sourcePath;
                Check("valid path recovers after validation failures without running", workbench.IsFirstRecipeSetupValid && workbench.RunLog.Count == logCount && string.IsNullOrEmpty(workbench.Source.Path));
            }
            Check("in-process verification creates no desktop Window", Application.Current.Windows.Count == 0);
        }
        catch (Exception exception)
        {
            Check("path input verification exception", false);
            lines.Add(exception.ToString());
        }
        finally
        {
            workbench?.Dispose();
            integration?.DisposeAsync().AsTask().GetAwaiter().GetResult();
            OpenVisionLanguageService.SetLanguage(language, save: false);
        }
        summary = $"Path input: {passed}/{total}";
        lines.Add(summary);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
        File.WriteAllLines(reportPath, lines);
        return total > 0 && passed == total;
    }

    public static bool VerifyFocus(string reportPath, out string summary)
    {
        var fullReport = Path.GetFullPath(reportPath);
        var root = Path.ChangeExtension(fullReport, null);
        Directory.CreateDirectory(root);
        var lines = new List<string>
        {
            $"Assembly: {typeof(PathInputVerification).Assembly.Location}",
            "Scope: live WPF Window, routed focus traversal and selection, mock browse cancellation. No physical keyboard, clipboard, native dialog or inspection."
        };
        var passed = 0;
        var total = 0;
        var originalLanguage = OpenVisionLanguageService.CurrentLanguage;
        var originalShutdownMode = Application.Current.ShutdownMode;
        var initialWindowCount = Application.Current.Windows.Count;
        Window? window = null;
        ThreeDIntegrationViewModel? integration = null;
        void Check(string name, bool condition, string detail = "")
        {
            total++;
            if (condition) passed++;
            lines.Add($"{(condition ? "PASS" : "FAIL")} | {name} | {detail}");
        }
        void Layout()
        {
            Application.Current.Dispatcher.Invoke(DispatcherPriority.ContextIdle, new Action(() => { }));
            window!.UpdateLayout();
        }
        try
        {
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            if (!ShellWindowNativeInterop.TryGetLeftmostWorkArea(out var workArea))
            {
                throw new InvalidOperationException("Leftmost work area could not be measured.");
            }
            var longPart = new string('가', 160);
            var parentA = Path.Combine(root, longPart, "한글 부모 A");
            var parentB = Path.Combine(root, longPart, "한글 부모 B");
            var first = Path.Combine(parentA, "같은 측정 파일.C3D");
            var second = Path.Combine(parentB, Path.GetFileName(first));
            var missing = Path.Combine(parentB, "존재하지 않는 폴더");
            Directory.CreateDirectory(parentA);
            Directory.CreateDirectory(parentB);
            // These files are path fixtures only. The controls never read them as C3D.
            File.WriteAllText(first, "path fixture A");
            File.WriteAllText(second, "path fixture B");
            var settingsPath = Path.Combine(root, "exchange-settings.json");
            integration = new ThreeDIntegrationViewModel(() => null, settingsPath);
            var dialog = new SelectionDialog();
            integration.SetDialogHost(dialog);
            var browseCount = 0;
            var browse = new RelayCommand(_ =>
            {
                browseCount++;
                integration.BrowseExchangeRootCommand.Execute(null);
            }, _ => integration.BrowseExchangeRootCommand.CanExecute(null));

            foreach (var language in new[] { OpenVisionLanguage.Korean, OpenVisionLanguage.English })
            foreach (var (width, height, size) in new[] { (1920, 1040, "wide"), (1280, 760, "compact") })
            {
                OpenVisionLanguageService.SetLanguage(language, save: false);
                var scenario = $"{language}-{size}";
                var isKorean = language == OpenVisionLanguage.Korean;
                var browseText = isKorean ? "찾아보기" : "Browse";
                var before = browseCount;
                integration.ExchangeRoot = missing;
                var a = new TextBlock { Text = first };
                var b = new TextBlock { Text = second };
                var locked = new TextBlock { Text = first };
                var off = new TextBlock { Text = second };
                PathInput Create(string name, object source, string property)
                {
                    var field = new PathInput { InputAutomationId = name, BrowseText = browseText, BrowseCommand = browse, Margin = new Thickness(0, 0, 0, 10) };
                    field.SetBinding(PathInput.TextProperty, new Binding(property) { Source = source, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
                    return field;
                }

                var fieldA = Create("FocusPathA", a, nameof(TextBlock.Text));
                var fieldB = Create("FocusPathB", b, nameof(TextBlock.Text));
                var readOnly = Create("FocusReadOnly", locked, nameof(TextBlock.Text));
                readOnly.IsReadOnly = true;
                var directory = Create("FocusMissingDirectory", integration, nameof(ThreeDIntegrationViewModel.ExchangeRoot));
                var disabled = Create("FocusDisabled", off, nameof(TextBlock.Text));
                disabled.IsEnabled = false;
                var anchor = new Button { Content = isKorean ? "다음 입력" : "Next field", HorizontalAlignment = HorizontalAlignment.Left };
                var panel = new StackPanel { Children = { fieldA, fieldB, readOnly, directory, disabled, anchor } };
                var surface = new Border { Padding = new Thickness(24), Background = (Brush)Application.Current.FindResource("ThreeD.PanelBrush"), Child = panel };
                window = new Window
                {
                    Title = "Path input focus verification", Content = surface, Width = width, Height = height,
                    Left = workArea.Left + 8, Top = workArea.Top + 8, WindowStyle = WindowStyle.None,
                    WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize
                };
                window.Show();
                Layout();
                File.AppendAllLines(fullReport + ".monitor.txt", [scenario]);
                ShellWindowNativeInterop.AppendWindowMonitorEvidence(window, fullReport + ".monitor.txt");
                var handle = new WindowInteropHelper(window).Handle;
                var bounds = new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight);
                Check($"{scenario} mounted at requested size on leftmost monitor",
                    handle != IntPtr.Zero && ShellWindowNativeInterop.TryGetWindowWorkArea(handle, out var actualArea)
                    && actualArea == workArea && workArea.IntersectsWith(bounds)
                    && window.ActualWidth == width && window.ActualHeight == height,
                    $"window={bounds}; workArea={workArea}; DPI={VisualTreeHelper.GetDpi(window).PixelsPerInchX}; active={window.IsActive}");

                var editorA = Editor(fieldA);
                var editorB = Editor(fieldB);
                var readOnlyEditor = Editor(readOnly);
                var directoryEditor = Editor(directory);
                var browseA = Browse(fieldA);
                var browseDirectory = Browse(directory);
                anchor.Focus();
                Layout();
                Check($"{scenario} same leaf stays distinct and complete",
                    Path.GetFileName(first) == Path.GetFileName(second)
                    && Summary(fieldA).Contains("한글 부모 A", StringComparison.Ordinal)
                    && Summary(fieldB).Contains("한글 부모 B", StringComparison.Ordinal)
                    && Equals(editorA.ToolTip, first) && Equals(editorB.ToolTip, second)
                    && editorA.Text == first && editorB.Text == second && first.Contains(longPart, StringComparison.Ordinal));
                Check($"{scenario} browse caption and missing path",
                    Equals(browseA.Content, browseText) && directoryEditor.Text == missing && !Directory.Exists(missing));

                var focusA = editorA.Focus();
                Layout();
                Check($"{scenario} focused editor shows selectable original",
                    focusA && editorA.IsKeyboardFocused && SummaryVisibility(fieldA) == Visibility.Collapsed
                    && editorA.Foreground is SolidColorBrush activeBrush && activeBrush.Color.A > 0 && editorA.Text == first);
                var forwardA = Move(editorA, FocusNavigationDirection.Next, browseA);
                var forwardB = Move(browseA, FocusNavigationDirection.Next, editorB);
                var backwardBrowse = Move(editorB, FocusNavigationDirection.Previous, browseA);
                var backwardA = Move(browseA, FocusNavigationDirection.Previous, editorA);
                Check($"{scenario} Tab and reverse Tab regain the same original",
                    forwardA && forwardB && backwardBrowse && backwardA && editorA.Text == first && editorB.Text == second,
                    $"next={forwardA}/{forwardB}; previous={backwardBrowse}/{backwardA}; focused={Keyboard.FocusedElement?.GetType().Name}");
                var edited = first + ".edit";
                editorA.SetCurrentValue(TextBox.TextProperty, edited);
                editorA.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
                Layout();
                var bindingUpdated = a.Text == edited;
                a.Text = first;
                Layout();
                Check($"{scenario} edit and original restoration retain both bindings",
                    bindingUpdated && editorA.Text == first && IsBound(fieldA) && IsBound(fieldB) && IsBound(directory));

                var focusedReadOnly = readOnlyEditor.Focus();
                ApplicationCommands.SelectAll.Execute(null, readOnlyEditor);
                Layout();
                Check($"{scenario} read-only original can be selected without browse",
                    focusedReadOnly && readOnlyEditor.IsKeyboardFocused && readOnlyEditor.IsReadOnly && readOnlyEditor.SelectedText == first
                    && !Browse(readOnly).IsEnabled && SummaryVisibility(readOnly) == Visibility.Collapsed,
                    $"focus={focusedReadOnly}; selected={readOnlyEditor.SelectionLength}/{first.Length}");
                Capture(surface, scenario + "-read-only-focus");
                var movedToDirectory = Move(readOnlyEditor, FocusNavigationDirection.Next, directoryEditor);
                var movedToBrowse = Move(directoryEditor, FocusNavigationDirection.Next, browseDirectory);
                var skippedDisabled = Move(browseDirectory, FocusNavigationDirection.Next, anchor);
                Check($"{scenario} Tab skips read-only browse and the disabled input",
                    movedToDirectory && movedToBrowse && skippedDisabled && !Editor(disabled).IsEnabled
                    && !Browse(disabled).IsEnabled && Editor(disabled).Text == second && Equals(Editor(disabled).ToolTip, second)
                    && SummaryVisibility(readOnly) == Visibility.Visible && directoryEditor.Text == missing,
                    $"next={movedToDirectory}/{movedToBrowse}/{skippedDisabled}");
                Check($"{scenario} presentation and traversal never invoke browse", browseCount == before);

                integration.ExchangeRoot = parentB;
                Layout();
                var peer = new ButtonAutomationPeer(browseDirectory);
                ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
                Layout();
                Check($"{scenario} explicit mocked browse cancellation preserves original and binding",
                    browseCount == before + 1 && dialog.InitialDirectory == parentB && integration.ExchangeRoot == parentB
                    && directoryEditor.Text == parentB && IsBound(directory) && a.Text == first && b.Text == second);
                window.Close();
                window = null;
            }
            Check("only the owned windows were opened and they closed", Application.Current.Windows.Count == initialWindowCount);
            Check("path fixtures and settings are preserved", File.ReadAllText(first) == "path fixture A"
                && File.ReadAllText(second) == "path fixture B" && !Directory.Exists(missing) && !File.Exists(settingsPath));
        }
        catch (Exception exception)
        {
            Check("focus verification exception", false, exception.ToString());
        }
        finally
        {
            window?.Close();
            integration?.DisposeAsync().AsTask().GetAwaiter().GetResult();
            Application.Current.ShutdownMode = originalShutdownMode;
            OpenVisionLanguageService.SetLanguage(originalLanguage, save: false);
        }
        summary = $"Path input focus: {passed}/{total}";
        lines.Add(summary);
        File.WriteAllLines(fullReport, lines);
        return total > 0 && passed == total;

        bool Move(UIElement source, FocusNavigationDirection direction, UIElement target)
        {
            var moved = source.MoveFocus(new TraversalRequest(direction));
            Layout();
            return moved && target.IsKeyboardFocused;
        }
        void Capture(FrameworkElement view, string name)
        {
            var dpi = VisualTreeHelper.GetDpi(view);
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth * dpi.DpiScaleX),
                (int)Math.Ceiling(view.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            bitmap.Render(view);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            var path = Path.Combine(root, name + ".png");
            using var output = File.Create(path);
            encoder.Save(output);
            lines.Add($"Capture | {path} | {bitmap.PixelWidth}x{bitmap.PixelHeight} | in-process Graphite render");
        }
        static TextBox Editor(PathInput field) => (TextBox)field.FindName("PathEditor");
        static Button Browse(PathInput field) => (Button)field.FindName("BrowseButton");
        static string Summary(PathInput field) => ((TextBlock)field.FindName("PathSummary")).Text;
        static Visibility SummaryVisibility(PathInput field) => ((TextBlock)field.FindName("PathSummary")).Visibility;
        static bool IsBound(PathInput field) => BindingOperations.IsDataBound(field, PathInput.TextProperty)
            && BindingOperations.IsDataBound(Editor(field), TextBox.TextProperty);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private sealed class SelectionDialog : IThreeDIntegrationDialogHost
    {
        public bool Accept { get; set; }
        public string SelectedPath { get; set; } = string.Empty;
        public string? InitialDirectory { get; private set; }

        public bool TrySelectExchangeRoot(string? initialDirectory, string title, out string path)
        {
            InitialDirectory = initialDirectory;
            path = Accept ? SelectedPath : string.Empty;
            return Accept;
        }
    }
}
