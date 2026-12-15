extern alias OvlMessageDialogs;

using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Input;
using Microsoft.Win32;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;
using OvlMessageDialogs::OpenVisionLab.Wpf.MessageDialogs;

namespace OpenVisionLab.ThreeD.Shell.Views.Workbench;

public partial class PadLabelEditorWindow : Window
{
    private readonly Func<FileDialog, string?> pick;
    internal PadLabelEditorViewModel Session { get; } = new();

    internal PadLabelEditorWindow(Func<FileDialog, string?>? pick = null)
    {
        this.pick = pick ?? (dialog => dialog.ShowDialog(this) == true ? dialog.FileName : null);
        InitializeComponent();
        DataContext = Session;
        Session.PropertyChanged += RestoreRowSelection;
    }

    private void SampleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource == SampleList && SampleList.SelectedItem is { } item)
            SampleList.ScrollIntoView(item);
    }

    private void RowChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource == SiteList && SiteList.SelectedItem is { } item)
            SiteList.ScrollIntoView(item);
    }

    private void RowFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (e.NewFocus is DependencyObject input && ItemsControl.ContainerFromElement(SiteList, input) is ListBoxItem row)
            row.IsSelected = true;
    }

    private async void OpenDraft_Click(object sender, RoutedEventArgs e)
    {
        if (Session.IsBusy) return;
        var title = OpenDraft.Content.ToString();
        var dialog = new OpenFileDialog { Title = title, Filter = $"{title}|*.json", CheckFileExists = true };
        if (pick(dialog) is { } path && AllowDiscard()) await Session.OpenDraftAsync(path);
    }

    private async void RestoreRowSelection(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(Session.Rows)) return;

        // ItemsSource replacement can recycle a container at the same index. Restore both highlights by identity.
        await Dispatcher.Yield(DispatcherPriority.Loaded);
        RestoreSelection(SampleList, Session.SelectedSample);
        RestoreSelection(SiteList, Session.SelectedRow);
    }

    private static void RestoreSelection(ListBox list, object? item)
    {
        if (item is null) return;
        list.ScrollIntoView(item);
        list.UpdateLayout();
        if (list.ItemContainerGenerator.ContainerFromItem(item) is ListBoxItem container)
            container.IsSelected = true;
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        var draft = sender == SaveDraft;
        if (!(draft ? Session.CanSaveDraft : Session.CanSave)) return;
        var title = (draft ? SaveDraft : SaveLabels).Content.ToString();
        var dialog = new SaveFileDialog
        {
            Title = title,
            Filter = $"{title}|*.json",
            DefaultExt = ".json",
            FileName = draft ? "pads.pad-draft.json" : "pads.pad-labels.json",
            OverwritePrompt = false
        };
        if (pick(dialog) is { } path) await Session.SaveAsync(path, draft);
    }

    private bool AllowDiscard()
    {
        if (!Session.IsDirty || !IsVisible) return true;
        return WpfMessageDialog.Show(this, new WpfMessageDialogOptions
        {
            Title = Title,
            Message = L("저장하지 않은 라벨을 버릴까요?", "Discard unsaved labels?"),
            Kind = WpfMessageDialogKind.Warning,
            Buttons = WpfMessageDialogButtons.YesNo,
            DefaultResult = WpfMessageDialogResult.No,
            PrimaryButtonText = L("버리기", "Discard"),
            SecondaryButtonText = L("취소", "Cancel")
        }) == WpfMessageDialogResult.Yes;
    }

    private static string L(string ko, string en) => OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English ? en : ko;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape) Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (Session.IsBusy || !AllowDiscard()) e.Cancel = true;
    }
}
