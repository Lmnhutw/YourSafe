using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using PasswordTool.Core.Services;
using PasswordTool.Presentation;

namespace PasswordTool_WinUI;

public sealed partial class MainPage
{
    private bool syncingTrashSelection;

    public static string TrashSelectionLabel(int count) => $"{count:N0} selected";
    public static bool TrashActionEnabled(int count, bool busy) => count > 0 && !busy;
    public static Visibility TrashUrlVisibility(string url) => BoolToVisibility(!string.IsNullOrWhiteSpace(url));
    public static string TrashRowActionName(string action, string title) => $"{action} {title}";
    public static string TrashDeletedOn(DateTimeOffset? deletedAt) => deletedAt?.ToLocalTime().ToString("G") ?? "—";
    public static string TrashEmptyTitle(int count) => count == 0 ? "Trash is empty" : "No matching items";
    public static string TrashEmptyDescription(int count) => count == 0
        ? "Items you delete from the vault will appear here."
        : "Try another item name or URL.";

    public static string TrashRetentionNotice() =>
        $"Items stay in Trash for {VaultService.TrashRetentionDays} days. Expired items are removed when you open the vault. Restored items return to their original group.";

    public static string TrashPurgeLabel(DateTimeOffset? deletedAt)
    {
        if (deletedAt is not { } deleted) return "—";

        var remaining = deleted.AddDays(VaultService.TrashRetentionDays) - DateTimeOffset.UtcNow;
        return remaining.TotalDays switch
        {
            <= 0 => "Due for purge",
            < 1 => "Less than a day",
            < 2 => "1 day left",
            _ => $"{remaining.Days} days left"
        };
    }

    private void TrashToolbar_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (sender is not Grid toolbar || TrashBulkActions is null || args.NewSize.Width <= 0) return;

        var sideBySide = args.NewSize.Width >= 690;
        Grid.SetColumn(TrashBulkActions, sideBySide ? 1 : 0);
        Grid.SetRow(TrashBulkActions, sideBySide ? 0 : 1);
        toolbar.RowSpacing = sideBySide ? 0 : 8;
    }

    private void TrashList_SelectionChanged(object sender, SelectionChangedEventArgs args) => UpdateTrashSelection();

    private void TrashRowCheckBox_Loaded(object sender, RoutedEventArgs args)
    {
        if (sender is not CheckBox checkBox) return;

        for (var parent = VisualTreeHelper.GetParent(checkBox); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is not ListViewItem row) continue;

            checkBox.SetBinding(CheckBox.IsCheckedProperty, new Binding
            {
                Source = row,
                Path = new PropertyPath(nameof(ListViewItem.IsSelected)),
                Mode = BindingMode.TwoWay
            });
            return;
        }
    }

    private void TrashSelectAll_Changed(object sender, RoutedEventArgs args)
    {
        if (syncingTrashSelection || TrashList is null || ViewModel.Trash.VisibleItems.Count == 0) return;

        if (TrashList.SelectedItems.Count == ViewModel.Trash.VisibleItems.Count)
            TrashList.SelectedItems.Clear();
        else
            TrashList.SelectAll();

        UpdateTrashSelection();
    }

    private void UpdateTrashSelection()
    {
        if (TrashList is null || TrashSelectAll is null) return;

        var count = TrashList.SelectedItems.Count;
        syncingTrashSelection = true;
        try
        {
            ViewModel.Trash.SelectedCount = count;
            TrashSelectAll.IsChecked = count > 0 && count == ViewModel.Trash.VisibleItems.Count;
        }
        finally { syncingTrashSelection = false; }
    }

    private async void RestoreTrashButton_Click(object sender, RoutedEventArgs args) =>
        await ViewModel.Trash.RestoreAsync(TrashList.SelectedItems.OfType<TrashItemListItem>().ToArray());

    private async void DeleteTrashPermanentlyButton_Click(object sender, RoutedEventArgs args) =>
        await ViewModel.Trash.PermanentlyDeleteAsync(TrashList.SelectedItems.OfType<TrashItemListItem>().ToArray());

    private async void RestoreTrashRow_Click(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: TrashItemListItem item }) await ViewModel.Trash.RestoreAsync(new[] { item });
    }

    private async void DeleteTrashRow_Click(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: TrashItemListItem item }) await ViewModel.Trash.PermanentlyDeleteAsync(new[] { item });
    }

    private async void EmptyTrashButton_Click(object sender, RoutedEventArgs args) => await ViewModel.Trash.EmptyAsync();
}
