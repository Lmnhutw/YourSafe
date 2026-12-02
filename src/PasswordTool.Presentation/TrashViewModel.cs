using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PasswordTool.Presentation;

public sealed partial class TrashViewModel(
    AppFlowCoordinator flow,
    IUserDialogService dialogs,
    IUserErrorMapper errorMapper,
    VaultWorkspaceViewModel vault) : ObservableObject
{
    public ObservableCollection<TrashItemListItem> Items { get; } = [];
    public ObservableCollection<TrashItemListItem> VisibleItems { get; } = [];
    [ObservableProperty] public partial string SearchText { get; set; } = string.Empty;
    [ObservableProperty] public partial TrashItemListItem? SelectedItem { get; set; }
    [ObservableProperty] public partial int SelectedCount { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial string ErrorMessage { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsErrorOpen { get; set; }
    private long loadVersion;

    public async Task LoadAsync()
    {
        var version = flow.LifecycleVersion;
        var request = ++loadVersion;
        try
        {
            var items = await flow.GetDeletedItemsAsync();
            if (request != loadVersion || !flow.IsCurrentUnlock(version)) return;
            Items.Clear();
            foreach (var item in items) Items.Add(item);
            RefreshVisibleItems();
        }
        catch (Exception exception)
        {
            if (request == loadVersion && flow.IsCurrentUnlock(version)) ShowError(exception);
        }
    }

    partial void OnSearchTextChanged(string value) => RefreshVisibleItems();

    private void RefreshVisibleItems()
    {
        var query = SearchText.Trim();
        SelectedItem = null;
        SelectedCount = 0;
        VisibleItems.Clear();
        foreach (var item in Items)
        {
            if (item.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.Url.Contains(query, StringComparison.OrdinalIgnoreCase))
                VisibleItems.Add(item);
        }
    }

    public Task RestoreSelectedAsync() => SelectedItem is { } item ? RestoreAsync([item]) : Task.CompletedTask;

    public Task PermanentlyDeleteSelectedAsync() =>
        SelectedItem is { } item ? PermanentlyDeleteAsync([item]) : Task.CompletedTask;

    public Task RestoreAsync(IReadOnlyList<TrashItemListItem> items) => UpdateAsync(items, delete: false);

    public Task PermanentlyDeleteAsync(IReadOnlyList<TrashItemListItem> items) => UpdateAsync(items, delete: true);

    public Task EmptyAsync() => UpdateAsync(Items.ToArray(), delete: true, emptyTrash: true);

    private async Task UpdateAsync(IReadOnlyList<TrashItemListItem> items, bool delete, bool emptyTrash = false)
    {
        var version = flow.LifecycleVersion;
        if (IsBusy || items.Count == 0 || !flow.IsCurrentUnlock(version)) return;

        IsBusy = true;
        IsErrorOpen = false;
        ErrorMessage = string.Empty;
        try
        {
            var ids = items.Select(item => item.Id).ToArray();
            var single = items.Count == 1;
            var subject = single ? $"'{items[0].Title}'" : $"{items.Count:N0} items";
            var title = delete ? (emptyTrash ? "Empty Trash" : "Delete permanently") : (single ? "Restore item" : "Restore items");
            var message = delete
                ? $"Permanently delete {subject} from Trash? This cannot be undone."
                : $"Restore {subject} to your vault?";
            if (!await dialogs.ConfirmAsync(title, message, delete ? title : "Restore") || !flow.IsCurrentUnlock(version)) return;

            if (delete)
                await flow.PermanentlyDeleteItemsAsync(ids, string.Empty);
            else
                await flow.RestoreDeletedItemsAsync(ids);

            if (!flow.IsCurrentUnlock(version)) return;
            await LoadAsync();
            if (!delete && flow.IsCurrentUnlock(version)) await vault.RefreshAsync();
        }
        catch (Exception exception)
        {
            if (flow.IsCurrentUnlock(version)) ShowError(exception);
        }
        finally { IsBusy = false; }
    }

    private void ShowError(Exception exception)
    {
        if (exception is OperationCanceledException) return;
        ErrorMessage = errorMapper.Map(exception);
        IsErrorOpen = true;
    }

    public void Clear()
    {
        loadVersion++;
        Items.Clear();
        VisibleItems.Clear();
        SelectedItem = null;
        SelectedCount = 0;
        SearchText = string.Empty;
        ErrorMessage = string.Empty;
        IsErrorOpen = false;
    }
}
