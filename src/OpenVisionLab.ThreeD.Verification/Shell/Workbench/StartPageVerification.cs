using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using OpenVisionLab.ThreeD.Shell;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;
using OpenVisionLab.ThreeD.Shell.Views.Shell;
using OpenVisionLab.ThreeD.Verification.Viewer;
using OpenVisionLab.ThreeD.Viewer.Rendering;

namespace OpenVisionLab.ThreeD.Verification.Shell.Workbench;

/// <summary>Projects the start panel from the supplied Shell markup, without running MainWindow startup.</summary>
internal static class StartPageVerification
{
    public static bool Verify(string xamlPath, string reportPath, out string summary)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(reportPath))!;
        Directory.CreateDirectory(folder);
        var lines = new List<string>();
        var total = 0;
        var passed = 0;
        void Check(string name, bool ok, string detail)
        {
            total++;
            if (ok) passed++;
            lines.Add($"{(ok ? "PASS" : "FAIL")} | {name} | {detail}");
        }
        try
        {
            var xaml = File.ReadAllBytes(xamlPath);
            var baseline = Path.GetFileName(xamlPath).Equals("StartBefore.xaml", StringComparison.OrdinalIgnoreCase);
            var shellAssembly = typeof(StudioHeaderView).Assembly.Location;
            lines.Add($"Start projection | baseline={baseline} | xaml={Path.GetFullPath(xamlPath)} | sha256={Convert.ToHexString(SHA256.HashData(xaml))}");
            lines.Add($"Shell={shellAssembly} | sha256={Hash(shellAssembly)} | Graphite | 96 DPI | in-process, no native input");
            var lifetime = VerificationStaOperation.Run(
                () => CreateShell(folder),
                (shell, token) => Render(shell, xaml, folder, baseline, lines, Check, token),
                shell => shell.Dispose(), CancellationToken.None, TimeSpan.FromSeconds(90), TimeSpan.FromSeconds(10));
            Check("STA released", lifetime.ThreadExited && lifetime.CleanupCompleted && lifetime.PendingBodyTasks == 0, lifetime.ToString());
        }
        catch (Exception error) { Check("Projection", false, error.ToString()); }
        summary = $"StartPage | {passed}/{total} passed";
        File.WriteAllLines(reportPath, lines.Append(summary));
        return passed == total && total > 1;
    }

    private static ShellMainWindowViewModel CreateShell(string folder)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new global::Wpf.Ui.Markup.ThemesDictionary { Theme = global::Wpf.Ui.Appearance.ApplicationTheme.Dark });
        app.Resources.MergedDictionaries.Add(new global::Wpf.Ui.Markup.ControlsDictionary());
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/OpenVisionLab.ThreeD.Shell;component/Themes/OpenVisionThreeDTheme.xaml")
        });
        app.Resources["BoolToVisibilityConverter"] = new BooleanToVisibilityConverter();
        var state = Path.Combine(folder, $"isolated-{Guid.NewGuid():N}");
        Directory.CreateDirectory(state);
        var shell = new ShellMainWindowViewModel(recentRunRecordsPath: Path.Combine(state, "runs.json"),
            recentRecipesPath: Path.Combine(state, "recipes.json"), orderedRunRecordRoot: Path.Combine(state, "runs"),
            integrationSettingsPath: Path.Combine(state, "integration.json"));
        shell.ShowStartPage();
        return shell;
    }

    private static FrameworkElement ReadPage(byte[] markup)
    {
        using var stream = new MemoryStream(markup, writable: false);
        var document = XDocument.Load(stream);
        var panel = new XElement(document.Descendants()
            .Single(e => (string?)e.Attribute("AutomationProperties.AutomationId") == "RecipeStartPage"));
        foreach (var ns in document.Root!.Attributes().Where(a => a.IsNamespaceDeclaration))
        {
            var value = ns.Value;
            if (value.StartsWith("clr-namespace:OpenVisionLab.ThreeD.Shell", StringComparison.Ordinal)
                && !value.Contains(";assembly=", StringComparison.Ordinal))
                value += ";assembly=OpenVisionLab.ThreeD.Shell";
            panel.SetAttributeValue(ns.Name, value);
        }
        return (FrameworkElement)XamlReader.Parse(panel.ToString());
    }

    private static async Task Render(ShellMainWindowViewModel shell, byte[] markup, string folder, bool baseline,
        List<string> lines, Action<string, bool, string> check, CancellationToken token)
    {
        var recipe = CouponRecipe();
        using var document = JsonDocument.Parse(File.ReadAllBytes(recipe));
        var source = document.RootElement.GetProperty("source");
        var file = Path.GetFullPath(source.GetProperty("path").GetString()!, Path.GetDirectoryName(recipe)!);
        var sha = Hash(file);
        check("same nonempty sample", new FileInfo(file).Length > 8 && sha == source.GetProperty("contentSha256").GetString(),
            $"recipe={recipe}, source={file}, sha256={sha}");

        var page = ReadPage(markup);
        var header = new StudioHeaderView();
        var surface = new Grid { Background = (Brush)Application.Current.Resources["ThreeD.AppBackgroundBrush"] };
        surface.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        surface.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(page, 1);
        surface.Children.Add(header);
        surface.Children.Add(page);
        FocusManager.SetIsFocusScope(surface, true);
        var window = new Window
        {
            DataContext = shell, Content = surface,
            Foreground = (Brush)Application.Current.Resources["ThreeD.TextBrush"],
            Background = surface.Background, WindowStyle = WindowStyle.None
        };
        var workbench = shell.Workbench;
        var runs = 0;
        workbench.OrderedRunCompleted += (_, _) => runs++;
        var initial = workbench.CurrentOrderedRunResult;
        try
        {
            foreach (var state in new[] { "single", "long", "empty" })
            {
                var recent = workbench.RecentRecipes;
                recent.Clear();
                if (state == "single")
                    recent.Add(new ToolWorkbenchRecentRecipeItem(recipe, "inspection-recipe", true));
                if (state == "long")
                {
                    for (var i = 0; i < 8; i++)
                    {
                        var path = i == 7 ? Path.Combine(folder, "unavailable-recipe.json") : recipe;
                        var caption = i switch
                        {
                            1 => "P2",
                            3 => "기판 측면 4",
                            7 => "이전 위치에서 이동한 레시피",
                            _ => $"기판 {i + 1} · 패키지 측면 패드 높이 측정 및 부품별 허용 범위 확인용 장기 신뢰성 시험 레시피"
                        };
                        recent.Add(new ToolWorkbenchRecentRecipeItem(path, caption, i != 7)
                        {
                            Description = i == 1 ? "" : "상면 측정과 기준면의 높이 차를 기록하고 이전 측정값과 비교하는 공정 검토용 시편입니다."
                        });
                    }
                }
                foreach (var (width, height) in new[] { (2559, 1389), (2560, 1392), (1920, 1040), (1280, 760), (1000, 560) })
                {
                    token.ThrowIfCancellationRequested();
                    window.Width = width;
                    window.Height = height;
                    var size = new Size(width, height);
                    for (var i = 0; i < 3; i++)
                    {
                        surface.Measure(size);
                        surface.Arrange(new Rect(size));
                        surface.UpdateLayout();
                        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                    }
                    var name = $"{state}-{width}x{height}";
                    var elements = Descendants(page).ToArray();
                    var open = (Button)elements.Single(e => Id(e) == "StartOpenRecipe");
                    var create = (Button)elements.Single(e => Id(e) == "StartNewRecipe");
                    var list = elements.Single(e => Id(e) == "StartRecentRecipes");
                    var items = elements.OfType<Button>().Where(e => Id(e) == "StartRecentRecipeItem").ToArray();
                    var view = new Rect(size);
                    Rect Box(FrameworkElement e) => new(e.TranslatePoint(new Point(), surface), e.RenderSize);
                    var captions = elements.OfType<TextBlock>().Where(t => t.ActualWidth > 0 && t.ActualHeight > 0
                        && t.Visibility == Visibility.Visible && !t.IsDescendantOf(open) && !t.IsDescendantOf(create)).ToArray();
                    var empty = captions.Any(t => t.Text is "최근 레시피 없음" or "No recent recipes");
                    var headings = captions.Where(t => baseline ? t.Text is "레시피 열기" or "Open a recipe"
                        : t.Text == "OpenVisionLab 3D Studio").ToArray();
                    var recentHeading = captions.Where(t => t.Text is "최근 수정한 레시피" or "Recently modified recipes").ToArray();
                    check(name + " heading and visibility", shell.IsStartPageSelected && page.Visibility == Visibility.Visible
                        && header.ActualHeight > 0 && headings.Length == 1 && recentHeading.Length == 1
                        && headings.Concat(recentHeading).All(t => view.Contains(Box(t)))
                        && items.Length == recent.Count && (recent.Count == 0) == empty && view.Contains(Box(list)),
                        $"titles={headings.Length}, recentHeadings={recentHeading.Length}, empty={empty}, rows={items.Length}, header={header.ActualHeight}, recent={Box(list)}");
                    check(name + " actions", ReferenceEquals(open.Command, workbench.OpenTeachingRecipeCommand)
                        && ReferenceEquals(create.Command, workbench.NewTeachingRecipeCommand) && open.IsEnabled && create.IsEnabled
                        && view.Contains(Box(open)) && view.Contains(Box(create)) && !Box(open).IntersectsWith(Box(create)),
                        $"open={Box(open)}, new={Box(create)}");

                    var layout = true;
                    var bound = true;
                    var scroll = Descendants(list).OfType<ScrollViewer>().FirstOrDefault();
                    var viewport = scroll is null ? list : Descendants(scroll).OfType<ScrollContentPresenter>().FirstOrDefault() ?? list;
                    var viewportBounds = Box(viewport);
                    var arrowEdges = new List<double>();
                    var edgeDelta = 0d;
                    var fullText = true;
                    foreach (var row in items)
                    {
                        var item = (ToolWorkbenchRecentRecipeItem)row.DataContext;
                        var children = Descendants(row).ToArray();
                        var icon = children.FirstOrDefault(e => Id(e) == "StartRecentIcon");
                        var text = children.FirstOrDefault(e => Id(e) == "StartRecentText");
                        var arrow = children.FirstOrDefault(e => Id(e) == "StartRecentArrow");
                        if (baseline)
                        {
                            var grid = (Grid)row.Content;
                            icon ??= (FrameworkElement)grid.Children[0];
                            text ??= (FrameworkElement)grid.Children[1];
                            arrow ??= (FrameworkElement)grid.Children[2];
                        }
                        if (icon is null || text is null || arrow is null)
                            throw new InvalidDataException("Missing recent recipe visual identifiers.");
                        var title = children.OfType<TextBlock>().Single(t => t.Text == item.Name);
                        var reference = item.Description.Length == 0 ? title : text;
                        double Center(FrameworkElement e) => Box(e).Top + e.ActualHeight / 2;
                        var centers = new[] { Center(icon), Center(reference), Center(arrow), Center(row) };
                        var delta = centers.Max() - centers.Min();
                        var inside = Box(row);
                        inside.Inflate(1, 1);
                        var geometry = delta <= 1 && title.ActualWidth > 0 && title.ActualHeight > 0
                            && inside.Contains(Box(icon)) && inside.Contains(Box(arrow)) && inside.Contains(Box(title))
                            && Box(icon).Right <= Box(text).Left + 1 && Box(text).Right <= Box(arrow).Left + 1;
                        layout &= geometry;
                        var rowRight = Box(row).Right;
                        edgeDelta = Math.Max(edgeDelta, Math.Abs(rowRight - viewportBounds.Right));
                        arrowEdges.Add(Box(arrow).Right);
                        if (!baseline)
                        {
                            var details = Descendants(text).OfType<TextBlock>().Where(block => block != title).ToArray();
                            fullText &= Equals(row.ToolTip, item.Path) && Equals(title.ToolTip, item.Name)
                                && AutomationProperties.GetName(row) == item.Name
                                && (item.Description.Length == 0
                                    ? details.All(block => block.Visibility == Visibility.Collapsed)
                                    : details.Any(block => block.Text == item.Description && Equals(block.ToolTip, item.Description)));
                        }
                        bound &= ReferenceEquals(row.Command, workbench.OpenRecentTeachingRecipeCommand)
                            && ReferenceEquals(row.CommandParameter, item) && row.IsEnabled == item.IsAvailable
                            && row.Command?.CanExecute(item) == item.IsAvailable
                            && (item.Description.Length == 0 || children.OfType<TextBlock>().Any(t => t.Text == item.Description && t.ActualHeight > 0));
                        lines.Add(FormattableString.Invariant(
                            $"OBSERVED | {name} | {recent.IndexOf(item) + 1} | row={Center(row):F2} icon={Center(icon):F2} name={Center(title):F2} text={Center(text):F2} arrow={Center(arrow):F2} maxDelta={delta:F2} rowRight={rowRight:F2} viewportRight={viewportBounds.Right:F2} arrowRight={Box(arrow).Right:F2} description={item.Description.Length > 0} aligned={geometry}"));
                    }
                    if (!baseline && items.Length > 0)
                    {
                        check(name + " alignment", layout && (scroll is null || scroll.ScrollableWidth < 1), "maximum center deviation 1 DIP");
                        var arrowDelta = arrowEdges.Max() - arrowEdges.Min();
                        check(name + " row width", edgeDelta <= 1 && arrowDelta <= 1,
                            $"viewportRight={viewportBounds.Right:F2}, maxRightDelta={edgeDelta:F2}, maxArrowDelta={arrowDelta:F2}");
                        check(name + " caption projection", fullText, "full title and path, description collapsed only when empty");
                        if (width == 1920 && state == "single") VerifyRowTemplate(items[0], check);
                    }
                    var visibleRows = items.Where(r => viewportBounds.IntersectsWith(Box(r))).ToArray();
                    check(name + " recent bindings", bound && (items.Length == 0 || visibleRows.Length > 0),
                        $"visible={visibleRows.Length}, viewport={scroll?.ViewportHeight}, scroll={scroll?.ScrollableHeight}");
                    if (state == "single" && items.Length == 1)
                    {
                        var unused = (scroll?.ActualHeight ?? items[0].ActualHeight) - items[0].ActualHeight;
                        lines.Add($"OBSERVED | {name} | single row height={items[0].ActualHeight}, unused viewport={unused:F2}, area={Box(list)}");
                        if (!baseline) check(name + " compact single row", unused <= 1, "no empty reserved list viewport");
                    }
                    var bitmap = WpfScreenshotCapture.Capture(surface);
                    WpfScreenshotCapture.Save(bitmap.Bitmap, Path.Combine(folder, name + ".png"));
                    var rect = Box(list);
                    rect.Intersect(view);
                    var left = (int)Math.Floor(rect.Left);
                    var top = (int)Math.Floor(rect.Top);
                    var crop = new Int32Rect(left, top, (int)Math.Ceiling(rect.Right) - left, (int)Math.Ceiling(rect.Bottom) - top);
                    WpfScreenshotCapture.Save(new CroppedBitmap(bitmap.Bitmap, crop), Path.Combine(folder, name + "-recent.png"));
                    check(name + " render", bitmap.Bitmap.PixelWidth == width && bitmap.Bitmap.PixelHeight == height
                        && bitmap.Quality.IsAcceptable, bitmap.Quality.Summary);
                    var focus = new[] { open, create }.Concat(items.Where(b => b.IsEnabled).Take(1));
                    foreach (var button in focus)
                    {
                        FocusManager.SetFocusedElement(surface, button);
                        check(name + " focus " + Id(button), button.Focusable && button.IsTabStop
                            && ReferenceEquals(FocusManager.GetFocusedElement(surface), button) && button.IsFocused,
                            $"logical={button.IsFocused}, nativeKeyboard={button.IsKeyboardFocused}");
                    }
                    FocusManager.SetFocusedElement(surface, null);
                    if (state == "long" && items.Length > 0 && scroll is not null)
                    {
                        scroll.ScrollToBottom();
                        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                        surface.UpdateLayout();
                        var last = items[^1];
                        var bounds = Box(last);
                        var atBottom = Box(viewport);
                        var missing = Descendants(last).OfType<TextBlock>().Any(t => t.Text is "파일 없음" or "File missing");
                        check(name + " last row accessible", !last.IsEnabled && (baseline || missing)
                            && bounds.Top >= atBottom.Top - 1 && bounds.Bottom <= atBottom.Bottom + 1,
                            $"offset={scroll.VerticalOffset}, row={bounds}, viewport={atBottom}, missing={missing}");
                        WpfScreenshotCapture.Save(WpfScreenshotCapture.Capture(surface).Bitmap, Path.Combine(folder, name + "-bottom.png"));
                        scroll.ScrollToTop();
                        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                    }
                }
            }
            var canLeave = shell.SelectWorkspaceCommand.CanExecute(ShellWorkspaceMode.Teach);
            if (canLeave) shell.SelectWorkspaceCommand.Execute(ShellWorkspaceMode.Teach);
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            check("navigation leaves the start page", canLeave && !shell.IsStartPageSelected
                && page.Visibility == Visibility.Collapsed && shell.IsNavigationRailVisible
                && shell.SelectedWorkspaceMode == ShellWorkspaceMode.Teach && !workbench.IsOrderedRunRunning,
                $"mode={shell.SelectedWorkspaceMode}, page={page.Visibility}, executions={runs}");
            check("no execution", runs == 0 && ReferenceEquals(initial, workbench.CurrentOrderedRunResult)
                && !window.IsVisible && PresentationSource.FromVisual(surface) is null, $"executions={runs}");
        }
        finally { window.Close(); }
    }

    private static void VerifyRowTemplate(Button row, Action<string, bool, string> check)
    {
        bool Uses(DependencyProperty property, DependencyProperty target, string key) =>
            row.Template.Triggers.OfType<Trigger>().Where(t => t.Property == property && Equals(t.Value, true))
                .SelectMany(t => t.Setters.OfType<Setter>()).Any(s => s.TargetName == "RowSurface" && s.Property == target
                    && s.Value is DynamicResourceExtension resource && Equals(resource.ResourceKey, key));
        check("hover and focus template resources", Uses(UIElement.IsMouseOverProperty, Border.BackgroundProperty, "ThreeD.HoverSurfaceBrush")
            && Uses(UIElement.IsKeyboardFocusedProperty, Border.BorderBrushProperty, "ThreeD.AccentBrush"),
            "Actual template triggers only; no native hover or keyboard input.");

        var probe = new PressProbe { Template = row.Template, Width = row.ActualWidth, Height = row.ActualHeight };
        probe.Measure(new Size(probe.Width, probe.Height));
        probe.Arrange(new Rect(probe.DesiredSize));
        var surface = (Border)probe.Template.FindName("RowSurface", probe);
        var normal = surface.Background;
        probe.Press(true);
        var pressed = surface.Background;
        probe.Press(false);
        check("pressed template and release", ReferenceEquals(pressed, probe.FindResource("ThreeD.PressedSurfaceBrush"))
            && !ReferenceEquals(normal, pressed) && ReferenceEquals(normal, surface.Background),
            $"normal={normal}, pressed={pressed}. Unshown probe uses the row's actual template, no mouse input.");
    }

    private sealed class PressProbe : Button
    {
        public void Press(bool value) => IsPressed = value;
    }

    private static string Id(FrameworkElement element) => AutomationProperties.GetAutomationId(element);

    private static IEnumerable<FrameworkElement> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement element) yield return element;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private static string CouponRecipe([CallerFilePath] string file = "") => Path.GetFullPath(
        "../../../../3D/Samples/ThicknessCouponV1/inspection-recipe.ov3d-recipe.json", Path.GetDirectoryName(file)!);

    private static string Hash(string path)
    {
        using var input = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input));
    }
}
