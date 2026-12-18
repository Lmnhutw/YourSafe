using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using PasswordTool.Core.Models;

namespace PasswordTool.Presentation;

public sealed partial class VaultWorkspaceViewModel : ObservableObject
{
    private readonly AppFlowCoordinator flow;
    private IReadOnlyList<VaultItemListItem> allItems = [];
    private IReadOnlyList<VaultGroup> groups = [];
    private bool updatingView;
    private bool hasExplicitSort;

    public VaultWorkspaceViewModel(AppFlowCoordinator flow)
    {
        this.flow = flow;
        updatingView = true;
        SelectedGroup = AllGroup;
        SelectedSortOrder = SortOrders[0];
        updatingView = false;
    }

    public ObservableCollection<VaultItemListItem> Items { get; } = [];
    public VaultItemGroup AllGroup { get; } = new(null, "All", null, -1, isAll: true);
    public ObservableCollection<VaultItemGroup> Groups { get; } = [];
    public ObservableCollection<VaultGroupOption> GroupOptions { get; } = [new("All", null)];
    public IReadOnlyList<VaultSortOption> SortOrders { get; } =
    [
        new("Title A–Z", VaultSortOrder.TitleAscending),
        new("Title Z–A", VaultSortOrder.TitleDescending),
        new("Username A–Z", VaultSortOrder.UsernameAscending),
        new("Username Z–A", VaultSortOrder.UsernameDescending),
        new("Recently updated", VaultSortOrder.UpdatedNewest),
        new("Oldest updated", VaultSortOrder.UpdatedOldest),
        new("Notes A–Z", VaultSortOrder.NotesAscending),
        new("Notes Z–A", VaultSortOrder.NotesDescending)
    ];

    [ObservableProperty] public partial string SearchText { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial bool FavoritesOnly { get; set; }
    [ObservableProperty] public partial VaultSortOption SelectedSortOrder { get; set; }
    [ObservableProperty] public partial VaultItemListItem? SelectedItem { get; set; }
    [ObservableProperty] public partial VaultItemGroup SelectedGroup { get; set; }
    public string ItemCountText => $"{Items.Count:N0} item{(Items.Count == 1 ? string.Empty : "s")}";
    public bool IsEmpty => Items.Count == 0 && !IsBusy;
    public string EmptyMessage => allItems.Count == 0 ? "Your vault has no items yet." : "No items match these filters.";
    public bool CanClearFilters => SearchText.Length > 0 || FavoritesOnly || !SelectedGroup.IsAll || hasExplicitSort;

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        IsBusy = true;
        var version = flow.LifecycleVersion;
        try
        {
            var loadedGroups = await flow.GetGroupsAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!flow.IsCurrentUnlock(version)) return;
            var loadedItems = await flow.GetListItemsAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!flow.IsCurrentUnlock(version)) return;
            allItems = loadedItems;
            groups = loadedGroups;
            RefreshGroupOptions();
            RefreshGroups();
            ApplyFilter();
        }
        finally
        {
            if (version == flow.LifecycleVersion) { IsBusy = false; OnPropertyChanged(nameof(IsEmpty)); }
        }
    }

    internal void EndRefreshOnLock()
    {
        IsBusy = false;
        OnPropertyChanged(nameof(IsEmpty));
    }

    public void Clear()
    {
        allItems = []; groups = []; GroupOptions.Clear();
        GroupOptions.Add(new("All", null));
        RefreshGroups();
        ResetToDefaultView();
        IsBusy = false; SelectedItem = null;
        OnPropertyChanged(nameof(ItemCountText)); OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CanClearFilters));
    }

    public bool SelectItem(Guid id)
    {
        ResetToDefaultView();
        SelectedItem = Items.FirstOrDefault(candidate => candidate.Id == id);
        return SelectedItem is not null;
    }

    public void SelectGroup(VaultItemGroup group) => SelectedGroup = group;

    public void ClearFilters() => ResetToDefaultView();

    public void ResetToDefaultView()
    {
        updatingView = true;
        try
        {
            SelectedGroup = AllGroup;
            SearchText = string.Empty;
            FavoritesOnly = false;
            hasExplicitSort = false;
            SelectedSortOrder = SortOrders[0];
        }
        finally { updatingView = false; }
        ApplyFilter();
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();
    partial void OnFavoritesOnlyChanged(bool value) => ApplyFilter();
    partial void OnSelectedSortOrderChanged(VaultSortOption value)
    {
        if (!updatingView) hasExplicitSort = true;
        ApplyFilter();
    }
    partial void OnSelectedGroupChanged(VaultItemGroup value) => ApplyFilter();

    private void ApplyFilter()
    {
        if (updatingView || SelectedGroup is null || SelectedSortOrder is null) return;
        var selectedId = SelectedItem?.Id;
        var query = SearchText.Trim();
        IEnumerable<VaultItemListItem> filtered = SelectedGroup.IsAll ? allItems : allItems.Where(item => item.GroupId == SelectedGroup.Id);
        if (query.Length > 0)
            filtered = filtered.Where(item => item.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                item.Username.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                item.Url.Contains(query, StringComparison.CurrentCultureIgnoreCase));
        if (FavoritesOnly) filtered = filtered.Where(item => item.IsFavorite);

        var textComparer = StringComparer.CurrentCultureIgnoreCase;
        var ordered = SelectedSortOrder.Value switch
        {
            VaultSortOrder.TitleDescending => filtered.OrderByDescending(item => item.Title, textComparer),
            VaultSortOrder.UsernameAscending => filtered.OrderBy(item => item.Username, textComparer),
            VaultSortOrder.UsernameDescending => filtered.OrderByDescending(item => item.Username, textComparer),
            VaultSortOrder.NotesAscending => filtered.OrderBy(item => item.Notes, textComparer),
            VaultSortOrder.NotesDescending => filtered.OrderByDescending(item => item.Notes, textComparer),
            VaultSortOrder.UpdatedNewest => filtered.OrderByDescending(item => item.UpdatedAt),
            VaultSortOrder.UpdatedOldest => filtered.OrderBy(item => item.UpdatedAt),
            _ => filtered.OrderBy(item => item.Title, textComparer)
        };
        var visible = ordered.ThenBy(item => item.Id).ToList();
        Items.Clear();
        for (var index = 0; index < visible.Count; index++) Items.Add(visible[index] with { IsLastInGroup = index == visible.Count - 1 });
        SelectedItem = Items.FirstOrDefault(item => item.Id == selectedId);
        OnPropertyChanged(nameof(ItemCountText)); OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyMessage));
        OnPropertyChanged(nameof(CanClearFilters));
    }

    private void RefreshGroups()
    {
        var previous = SelectedGroup;
        updatingView = true;
        try
        {
            AllGroup.Count = allItems.Count;
            var itemCounts = allItems.ToLookup(item => item.GroupId);
            Groups.Clear();
            foreach (var group in groups.OrderBy(group => group.SortOrder).ThenBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase))
                Groups.Add(new(group.Id, group.Name, group.AccentColor, group.SortOrder) { Count = itemCounts[group.Id].Count() });
            SelectedGroup = previous is { IsAll: false } ? Groups.FirstOrDefault(group => group.Id == previous.Id) ?? AllGroup : AllGroup;
        }
        finally { updatingView = false; }
    }

    private void RefreshGroupOptions()
    {
        GroupOptions.Clear();
        GroupOptions.Add(new("All", null));
        foreach (var group in groups.OrderBy(group => group.SortOrder).ThenBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase)) GroupOptions.Add(new(group.Name, group.Id));
    }
}
