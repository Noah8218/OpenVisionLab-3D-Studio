using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

namespace OpenVisionLab.ThreeD.Shell.Views.Workbench;

public partial class RecipeChainTransferWindow : Window
{
    private readonly RecipeChainTransferViewModel session;
    private readonly Func<FileDialog, string?> pick;

    internal RecipeChainTransferWindow(bool import, Func<FileDialog, string?>? pick = null)
    {
        session = new RecipeChainTransferViewModel(import);
        this.pick = pick ?? (dialog => dialog.ShowDialog(this) == true ? dialog.FileName : null);
        InitializeComponent();
        DataContext = session;
        FocusManager.SetFocusedElement(this, import ? ChainBrowse : RecipeBrowse);
    }

    internal bool Import => session.Import;

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        // A short picker can grow after the file is read. Keep its center until manually resized.
        if (IsVisible && SizeToContent == SizeToContent.Height && sizeInfo.PreviousSize.Height > 0 && sizeInfo.HeightChanged)
            Top += (sizeInfo.PreviousSize.Height - sizeInfo.NewSize.Height) / 2;
    }

    private async void Browse_Click(object sender, RoutedEventArgs e)
    {
        if (session.IsBusy) return;
        var chain = sender == ChainBrowse;
        var label = chain ? ChainLabel.Text : RecipeLabel.Text;
        var file = new OpenFileDialog
        {
            Title = label,
            Filter = $"{label}|*.json",
            CheckFileExists = true,
            InitialDirectory = Path.GetDirectoryName(chain ? session.ChainPath : session.RecipePath) ?? ""
        };
        if (pick(file) is not { } path) return;
        if (chain) await session.LoadChainAsync(path);
        else await session.LoadRecipeAsync(path);
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!session.CanSave) return;
        var label = SaveTransfer.Content.ToString();
        var dialog = new SaveFileDialog
        {
            Title = label,
            Filter = $"{label}|*.json",
            DefaultExt = ".json",
            FileName = Import ? "new-recipe.ov3d-recipe.json" : "steps.ov3d-chain.json",
            InitialDirectory = Path.GetDirectoryName(session.RecipePath) ?? "",
            OverwritePrompt = false
        };
        if (pick(dialog) is { } path) await session.SaveAsync(path);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape) Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (session.IsBusy) e.Cancel = true;
    }
}
