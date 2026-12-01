using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PasswordTool.Core.Models;
using PasswordTool.Presentation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace PasswordTool_WinUI;

public sealed partial class MainPage
{
    public static Visibility BackupTextVisibility(string text) => BoolToVisibility(!string.IsNullOrWhiteSpace(text));
    public static string BackupFileLabel(string fileName, string placeholder) =>
        string.IsNullOrEmpty(fileName) ? placeholder : fileName;
    public static string BackupSnapshotDate(DateTimeOffset createdAt) => createdAt.ToLocalTime().ToString("g");

    private void BackupSections_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0) return;
        var wide = e.NewSize.Width >= 840;
        if (wide == (Grid.GetColumn(CsvImportSection) == 1)) return;
        BackupSections.ColumnDefinitions[0].Width = new GridLength(wide ? 3 : 1, GridUnitType.Star);
        BackupSecondaryColumn.Width = wide ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
        BackupSections.ColumnSpacing = wide ? 18 : 0;
        BackupSections.RowSpacing = wide ? 0 : 16;
        Grid.SetColumn(CsvImportSection, wide ? 1 : 0);
        Grid.SetRow(CsvImportSection, wide ? 0 : 1);
    }

    private async void BrowseBackupImport_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.Backup.BrowseImportSourceAsync(csv: false);

    private async void BrowseCsvImport_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.Backup.BrowseImportSourceAsync(csv: true);

    private void BackupImport_DragOver(object sender, DragEventArgs e)
    {
        e.AcceptedOperation = !ViewModel.Backup.IsBusy && e.DataView.Contains(StandardDataFormats.StorageItems)
            ? DataPackageOperation.Copy : DataPackageOperation.None;
        e.Handled = true;
    }

    private async void BackupImport_Drop(object sender, DragEventArgs e)
    {
        var version = ViewModel.LifecycleVersion;
        if (ViewModel.Backup.IsBusy || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.Handled = true;
        var deferral = e.GetDeferral();
        string? path = null;
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            if (items.Count == 1 && items[0] is StorageFile file) path = file.Path;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or COMException or InvalidOperationException) { }
        finally { deferral.Complete(); }

        if (ViewModel.CurrentRoute == AppRoute.Backup && ViewModel.IsCurrentUnlock(version))
            ViewModel.Backup.SelectDroppedImportSource(sender is FrameworkElement { Tag: "Csv" }, path);
    }

    private void SelectBackupSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: VaultSnapshotInfo snapshot }) return;
        ViewModel.Backup.SelectedSnapshot = snapshot;
        SnapshotMasterPassword.Focus(FocusState.Programmatic);
        SnapshotMasterPassword.StartBringIntoView();
    }
}
