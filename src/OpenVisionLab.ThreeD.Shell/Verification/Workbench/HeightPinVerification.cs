using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Shapes;
using System.Windows.Input;
using OpenVisionLab.ThreeD.Shell.Behaviors;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;
using OpenVisionLab.ThreeD.Shell.Views.Workbench;

namespace OpenVisionLab.ThreeD.Shell;

internal static class HeightPinVerification
{
    internal static void Verify(ToolWorkbenchViewModel workbench, HeightImageViewerView view, Action<string, bool, string> check)
    {
        var model = workbench.HeightViewerPane.HeightImage;
        var frame = model.Frame!;
        var dirty = workbench.IsDirty;
        var before = view.ProfileState;
        var index = 0;
        while (index < frame.DisplayValues.Length && !double.IsFinite(frame.DisplayValues.Span[index])) index++;
        var column = index % frame.Width;
        var row = index / frame.Width;
        view.PinCellCommand!.Execute((column, row));
        model.UpdateHover((column + 1) % frame.Width, row);
        model.ClearHover();
        view.UpdateLayout();
        var panel = (Border)view.FindName("HeightPinnedProfile");
        var x = (ToggleButton)view.FindName("HeightProfileX");
        var y = (ToggleButton)view.FindName("HeightProfileY");
        var pin = workbench.SharedHeightCursor.PinnedPoint;
        check("U12 height pin survives pointer leave and shares the exact original cell",
            panel.IsVisible && x.IsChecked == true && model.LinkedCursorRow == row && model.LinkedCursorColumn == column
            && pin?.RawHeight == frame.DisplayValues.Span[index] && pin?.SourceContentSha256 == frame.SourceContentSha256
            && workbench.HeightImageViewer.PinnedProfile?.Point == pin && ((Path)view.FindName("HeightPinTrace")).Data is not null,
            $"cell={column},{row};pin={pin};panel={panel.RenderSize}");
        var original = model.PinnedProfile;
        y.Command!.Execute(y.CommandParameter);
        view.UpdateLayout();
        var vertical = model.PinnedProfile;
        var ySelected = y.IsChecked == true && x.IsChecked == false;
        x.Command!.Execute(x.CommandParameter);
        view.UpdateLayout();
        check("U13 X Y X retains every native index and the pinned height",
            original is { IsX: true } && vertical is { IsY: true } && model.PinnedProfile is { IsX: true } restored
            && ySelected && x.IsChecked == true && y.IsChecked == false
            && original.Values.SequenceEqual(frame.DisplayValues.Slice(row * frame.Width, frame.Width).ToArray())
            && vertical.Values.SequenceEqual(Enumerable.Range(0, frame.Height).Select(i => frame.DisplayValues.Span[i * frame.Width + column]))
            && restored.Values.SequenceEqual(original.Values) && vertical.Values[row] == restored.Values[column],
            $"width={original?.Values.Count};height={vertical?.Values.Count};restored={model.PinnedProfile?.Axis}");
        check("U12 editing a value leaves the pin intact on Escape",
            !HeightImageViewerKeyboardBehavior.TryExecute(view, new TextBox(), Key.Escape, ModifierKeys.None) && model.HasPinnedPoint,
            $"pinned={model.HasPinnedPoint}");
        check("U12 Escape on the height image releases a pin",
            HeightImageViewerKeyboardBehavior.TryExecute(view, view, Key.Escape, ModifierKeys.None)
            && !model.HasPinnedPoint && workbench.SharedHeightCursor.PinnedPoint is null,
            $"pinned={model.HasPinnedPoint}");
        view.PinCellCommand.Execute((column, row));
        var clear = (Button)view.FindName("HeightUnpin");
        clear.Command!.Execute(null);
        view.UpdateLayout();
        check("U12 unpin restores hover without changing A-B, the recipe or inspection",
            !panel.IsVisible && !model.HasPinnedPoint && workbench.SharedHeightCursor.PinnedPoint is null
            && before.EndpointSummary == view.ProfileState.EndpointSummary && dirty == workbench.IsDirty
            && !workbench.IsOrderedRunRunning && !workbench.IsSelectedStepPreviewRunning,
            $"pinned={model.HasPinnedPoint};dirty={workbench.IsDirty}");

        using var fixture = new HeightImageViewerViewModel(workbench.Localization, new SharedHeightCursorSession());
        var missing = C3DHeightImageFrame.Create(C3DHeightFieldSnapshot.CreateForVerification("pin", 5, 2,
            [double.NaN, 7, 0, 3, double.NaN, 9, 6, 5, 4, 3]));
        fixture.EnsureSharedSourceAsync(missing.SourcePath, () => Task.FromResult(((C3DHeightImageFrame?)missing, string.Empty))).GetAwaiter().GetResult();
        fixture.PinCellCommand.Execute((1, 0));
        fixture.PinCellCommand.Execute((2, 0));
        var trace = fixture.PinnedProfile;
        fixture.ClearSource();
        check("U12 U13 missing cells reject replacement and retain gaps including the edges until source clear",
            trace is { Point.Column: 1, Point.RawHeight: 7 } && trace.Values.SequenceEqual(new[] { double.NaN, 7, double.NaN, 3, double.NaN })
            && trace.Minimum == 3 && trace.Maximum == 7 && !fixture.HasPinnedPoint && !fixture.HasLinkedCursor,
            $"trace={trace?.Values.Count};pin={trace?.Point};cleared={!fixture.HasPinnedPoint}");
    }
}
