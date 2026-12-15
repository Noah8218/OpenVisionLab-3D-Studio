using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;
using OpenVisionLab.ThreeD.Viewer.Hosting;

namespace OpenVisionLab.ThreeD.Shell.Views.Workbench;

public partial class ViewerPresentationBar : UserControl
{
    private Window? displaySettingsKeyboardOwner;

    public static readonly DependencyProperty ViewerHostProperty =
        DependencyProperty.Register(
            nameof(ViewerHost),
            typeof(IOpenVisionThreeDViewerHost),
            typeof(ViewerPresentationBar),
            new PropertyMetadata(null, OnViewerHostChanged));

    public static readonly DependencyProperty DialogPlacementTargetProperty =
        DependencyProperty.Register(
            nameof(DialogPlacementTarget),
            typeof(FrameworkElement),
            typeof(ViewerPresentationBar),
            new PropertyMetadata(null));

    public static readonly DependencyProperty PresentationProperty =
        DependencyProperty.Register(
            nameof(Presentation),
            typeof(ViewerPresentationBarViewModel),
            typeof(ViewerPresentationBar),
            new PropertyMetadata(null));

    public static readonly DependencyProperty SlotLabelProperty =
        DependencyProperty.Register(
            nameof(SlotLabel),
            typeof(string),
            typeof(ViewerPresentationBar),
            new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty RoiCaptureCommandProperty = DependencyProperty.Register(nameof(RoiCaptureCommand), typeof(ICommand), typeof(ViewerPresentationBar));
    public static readonly DependencyProperty HeightImageProperty = DependencyProperty.Register(nameof(HeightImage), typeof(HeightImageViewerViewModel), typeof(ViewerPresentationBar), new PropertyMetadata(null, OnViewerHostChanged));
    public static readonly DependencyProperty FitRoiCommandProperty = DependencyProperty.Register(nameof(FitRoiCommand), typeof(ICommand), typeof(ViewerPresentationBar));

    public ViewerPresentationBar()
    {
        InitializeComponent();
        UpdatePresentationVisibility();
        Unloaded += OnPresentationBarUnloaded;
    }

    public IOpenVisionThreeDViewerHost? ViewerHost
    {
        get => (IOpenVisionThreeDViewerHost?)GetValue(ViewerHostProperty);
        set => SetValue(ViewerHostProperty, value);
    }

    public FrameworkElement? DialogPlacementTarget
    {
        get => (FrameworkElement?)GetValue(DialogPlacementTargetProperty);
        set => SetValue(DialogPlacementTargetProperty, value);
    }

    public ViewerPresentationBarViewModel? Presentation
    {
        get => (ViewerPresentationBarViewModel?)GetValue(PresentationProperty);
        private set => SetValue(PresentationProperty, value);
    }

    public string SlotLabel
    {
        get => (string)GetValue(SlotLabelProperty);
        set => SetValue(SlotLabelProperty, value);
    }

    public ICommand? RoiCaptureCommand
    {
        get => (ICommand?)GetValue(RoiCaptureCommandProperty);
        set => SetValue(RoiCaptureCommandProperty, value);
    }

    public ICommand? FitRoiCommand
    {
        get => (ICommand?)GetValue(FitRoiCommandProperty);
        set => SetValue(FitRoiCommandProperty, value);
    }

    public HeightImageViewerViewModel? HeightImage
    {
        get => (HeightImageViewerViewModel?)GetValue(HeightImageProperty);
        set => SetValue(HeightImageProperty, value);
    }

    private static void OnViewerHostChanged(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs args)
    {
        var bar = (ViewerPresentationBar)dependencyObject;
        bar.Presentation?.Dispose();
        bar.Presentation = bar.ViewerHost is IOpenVisionThreeDViewerHost viewerHost
            ? new ViewerPresentationBarViewModel(viewerHost, bar.HeightImage, new OpenVisionLab.ThreeD.Shell.Dialogs.ShellSourceFileDialogService(() => Window.GetWindow(bar)).SelectC3DTextureImage)
            : null;
        bar.UpdatePresentationVisibility();
    }

    private void UpdatePresentationVisibility() =>
        Visibility = Presentation is null
            ? Visibility.Collapsed
            : Visibility.Visible;

    private void OnViewerDisplaySettingsPopupOpened(object? sender, EventArgs args)
    {
        ReleaseDisplaySettingsKeyboardOwner();
        displaySettingsKeyboardOwner = Window.GetWindow(this);
        if (displaySettingsKeyboardOwner is { } owner)
        {
            owner.PreviewKeyDown += OnDisplaySettingsPreviewKeyDown;
            PositionDisplaySettings(owner);
        }
        Keyboard.Focus(ViewerHeightRangeAuto);
    }

    private void PositionDisplaySettings(Window owner)
    {
        var popup = ViewerDisplaySettingsPopup;
        const double gap = 6;
        popup.HorizontalOffset = 0;
        popup.VerticalOffset = gap;
        if (popup.PlacementTarget != ViewerDisplaySettingsButton || ViewerHost is not FrameworkElement { IsVisible: true }) return;

        // Keep the workspace clear, including the other pane during a split comparison.
        DependencyObject? ancestor = this;
        while (ancestor is not null && ancestor is not ViewerWorkspaceView)
            ancestor = System.Windows.Media.VisualTreeHelper.GetParent(ancestor);
        if (ancestor is not ViewerWorkspaceView workspace) return;
        var size = popup.Child.RenderSize;
        var left = workspace.TranslatePoint(new Point(), owner).X - size.Width - gap;
        if (left < gap || size.Width <= 0 || size.Height <= 0 || size.Height + 2 * gap > owner.ActualHeight) return;

        var anchor = ViewerDisplaySettingsButton.TranslatePoint(new Point(0, ViewerDisplaySettingsButton.ActualHeight), owner);
        popup.HorizontalOffset = left - anchor.X;
        popup.VerticalOffset = Math.Min(gap, owner.ActualHeight - size.Height - gap - anchor.Y);
    }

    private void OnGeometryPreviewKeyDown(object sender, KeyEventArgs args)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || args.OriginalSource is not RadioButton current
            || sender is not StackPanel panel) return;

        var direction = args.Key switch
        {
            Key.Left or Key.Up => -1,
            Key.Right or Key.Down => 1,
            _ => 0
        };
        if (direction == 0) return;

        args.Handled = true;
        var count = panel.Children.Count;
        var index = panel.Children.IndexOf(current);
        for (var offset = 1; offset < count; offset++)
        {
            index = (index + direction + count) % count;
            if (panel.Children[index] is not RadioButton { IsEnabled: true, IsVisible: true } next) continue;
            next.Focus();
            next.SetCurrentValue(RadioButton.IsCheckedProperty, true);
            break;
        }
    }

    private void OnDisplaySettingsPreviewKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key != Key.Escape) return;
        if (ViewerHeightBandCountSelector.IsDropDownOpen)
        {
            // Closing the nested popup releases mouse capture; keep its parent open while focus returns.
            var staysOpen = ViewerDisplaySettingsPopup.StaysOpen;
            try
            {
                ViewerDisplaySettingsPopup.SetCurrentValue(System.Windows.Controls.Primitives.Popup.StaysOpenProperty, true);
                ViewerHeightBandCountSelector.SetCurrentValue(ComboBox.IsDropDownOpenProperty, false);
                Keyboard.Focus(ViewerHeightBandCountSelector);
            }
            finally
            {
                ViewerDisplaySettingsPopup.SetCurrentValue(System.Windows.Controls.Primitives.Popup.StaysOpenProperty, staysOpen);
            }
            args.Handled = true;
            return;
        }
        ViewerDisplaySettingsPopup.SetCurrentValue(System.Windows.Controls.Primitives.Popup.IsOpenProperty, false);
        args.Handled = true;
    }

    private void OnViewerDisplaySettingsPopupClosed(object? sender, EventArgs args)
    {
        ReleaseDisplaySettingsKeyboardOwner();
        if (DialogPlacementTarget is { IsVisible: true } anchor) Keyboard.Focus(anchor);
        else if (ViewerDisplaySettingsButton.IsLoaded)
        {
            Keyboard.Focus(ViewerDisplaySettingsButton);
        }
    }

    private void OnPresentationBarUnloaded(object sender, RoutedEventArgs args)
    {
        ViewerDisplaySettingsPopup.SetCurrentValue(System.Windows.Controls.Primitives.Popup.IsOpenProperty, false);
        ReleaseDisplaySettingsKeyboardOwner();
    }

    private void ReleaseDisplaySettingsKeyboardOwner()
    {
        if (displaySettingsKeyboardOwner is not null) displaySettingsKeyboardOwner.PreviewKeyDown -= OnDisplaySettingsPreviewKeyDown;
        displaySettingsKeyboardOwner = null;
    }
}
