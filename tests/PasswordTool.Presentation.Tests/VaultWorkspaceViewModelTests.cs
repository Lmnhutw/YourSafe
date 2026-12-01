using PasswordTool.Core.Models;
using PasswordTool.Core.Services;

namespace PasswordTool.Presentation.Tests;

public sealed class VaultWorkspaceViewModelTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "PasswordTool.Presentation.Tests", Guid.NewGuid().ToString("N"));
    private readonly VaultService vault;
    private readonly VaultOperationRunner runner = new();
    private readonly VaultWorkspaceViewModel workspace;
    private readonly VaultGroup work;
    private readonly VaultGroup personal;

    public VaultWorkspaceViewModelTests()
    {
        var totp = new TotpService();
        var secret = totp.GenerateSecret();
        vault = new(new VaultStorageService(directory), new EncryptionService(), totp);
        vault.InitializeNewVault("correct horse battery staple", secret, totp.GetCurrentCode(secret).Code, RecoveryKeyService.Generate(), true);
        work = vault.AddGroup("Work", "#336699");
        personal = vault.AddGroup("Personal");
        vault.AddGroup("Empty");
        vault.AddItem(new VaultItem { Title = "GitHub work", Username = "work-user", Password = "test-password", GroupId = work.Id, IsFavorite = true });
        vault.AddItem(new VaultItem { Title = "Alpha", Username = "alpha-user", Password = "test-password", GroupId = work.Id });
        vault.AddItem(new VaultItem { Title = "GitHub personal", Password = "test-password", GroupId = personal.Id });
        vault.AddItem(new VaultItem { Title = "Recovery", Type = VaultItemType.RecoveryCodes, RecoveryCodes = ["test-code-1", "test-code-2"] });
        workspace = new(new AppFlowCoordinator(vault, runner, totp));
    }

    [Fact]
    public async Task Locked_page_metadata_does_not_prompt_but_using_a_vault_function_does()
    {
        var flow = new AppFlowCoordinator(vault, runner, new TotpService());
        var prompts = 0;
        flow.RequestActionPasswordAsync = _ => { prompts++; return Task.FromResult<string?>(null); };
        await flow.GetGroupsAsync();
        var items = await flow.GetListItemsAsync();
        await flow.LockTableAsync();
        await flow.GetSettingsAsync();
        await flow.GetSnapshotsAsync();
        await flow.GetDeletedItemsAsync();
        Assert.Equal(0, prompts);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => flow.RestoreDeletedItemAsync(items[0].Id));
        Assert.Equal(1, prompts);
        Assert.Equal(AppFlowState.TableLocked, flow.FlowState);
    }

    [Fact]
    public async Task Clear_filters_resets_group_search_favorites_and_sort()
    {
        await workspace.RefreshAsync();
        Assert.False(workspace.CanClearFilters);
        var defaultSort = Sort(VaultSortOrder.TitleAscending);
        var sort = Sort(VaultSortOrder.TitleDescending);
        workspace.SelectedSortOrder = sort;
        Assert.True(workspace.CanClearFilters);
        workspace.SelectedSortOrder = defaultSort;
        Assert.True(workspace.CanClearFilters);
        workspace.SelectedSortOrder = sort;

        workspace.SearchText = "github";
        workspace.FavoritesOnly = true;
        workspace.SelectGroup(Group(work.Id));
        Assert.True(workspace.CanClearFilters);
        workspace.ClearFilters();

        Assert.Same(workspace.AllGroup, workspace.SelectedGroup);
        Assert.Equal(string.Empty, workspace.SearchText);
        Assert.False(workspace.FavoritesOnly);
        Assert.Same(defaultSort, workspace.SelectedSortOrder);
        Assert.False(workspace.CanClearFilters);
        Assert.Equal(["Alpha", "GitHub personal", "GitHub work", "Recovery"], workspace.Items.Select(item => item.Title));
    }

    [Fact]
    public async Task Defaults_show_all_sorted_and_chips_include_empty_groups()
    {
        await workspace.RefreshAsync();
        Assert.Same(workspace.AllGroup, workspace.SelectedGroup);
        Assert.False(workspace.FavoritesOnly);
        Assert.Equal(["Alpha", "GitHub personal", "GitHub work", "Recovery"], workspace.Items.Select(item => item.Title));
        Assert.Equal(["Work", "Personal", "Empty"], workspace.Groups.Select(group => group.Name));
        Assert.Equal(["All", "Work", "Personal", "Empty"], workspace.GroupOptions.Select(group => group.Label));
        Assert.Null(workspace.GroupOptions[0].GroupId);
        Assert.All(workspace.Groups, group => Assert.NotNull(group.Id));
        Assert.Equal(4, workspace.AllGroup.Count);
        var empty = workspace.Groups.Single(group => group.Name == "Empty");
        Assert.Equal(0, empty.Count);
        workspace.SelectGroup(empty);
        Assert.Empty(workspace.Items);
        Assert.True(workspace.IsEmpty);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Group_search_favorites_and_sort_compose_in_either_order(bool groupFirst)
    {
        await workspace.RefreshAsync();
        var group = Group(work.Id);
        var sort = Sort(VaultSortOrder.UsernameDescending);
        if (groupFirst) workspace.SelectGroup(group);

        workspace.SearchText = "github";
        workspace.FavoritesOnly = true;
        workspace.SelectedSortOrder = sort;
        if (!groupFirst) workspace.SelectGroup(group);

        Assert.Equal("GitHub work", Assert.Single(workspace.Items).Title);
        workspace.SelectGroup(Group(personal.Id));
        Assert.Empty(workspace.Items);
        workspace.SelectGroup(workspace.AllGroup);
        Assert.Equal("GitHub work", Assert.Single(workspace.Items).Title);
        Assert.Equal("github", workspace.SearchText);
        Assert.True(workspace.FavoritesOnly);
        Assert.Same(sort, workspace.SelectedSortOrder);

        workspace.FavoritesOnly = false;
        Assert.Equal("github", workspace.SearchText);
        Assert.Same(workspace.AllGroup, workspace.SelectedGroup);
        Assert.Equal(["GitHub work", "GitHub personal"], workspace.Items.Select(item => item.Title));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task Clearing_search_preserves_group_favorites_and_sort(string clearedSearch)
    {
        await workspace.RefreshAsync();
        workspace.SelectGroup(Group(work.Id));
        workspace.FavoritesOnly = true;
        var sort = Sort(VaultSortOrder.TitleDescending);
        workspace.SelectedSortOrder = sort;
        workspace.SearchText = "no matching title";
        Assert.Empty(workspace.Items);
        Assert.True(workspace.IsEmpty);
        workspace.SearchText = clearedSearch;
        Assert.Equal(work.Id, workspace.SelectedGroup.Id);
        Assert.True(workspace.FavoritesOnly);
        Assert.Same(sort, workspace.SelectedSortOrder);
        Assert.Equal("GitHub work", Assert.Single(workspace.Items).Title);
    }

    [Fact]
    public async Task Notes_sort_uses_only_visible_notes()
    {
        const string withPassword = "Column sort account";
        const string withoutPassword = "Column sort recovery entry";
        vault.AddItem(new VaultItem
        {
            Title = withPassword, Password = "synthetic-password", Notes = "zeta", HideNotes = true
        });
        vault.AddItem(new VaultItem
        {
            Title = withoutPassword, Type = VaultItemType.RecoveryCodes,
            RecoveryCodes = ["test-code-1", "test-code-2"], Notes = "alpha"
        });
        await workspace.RefreshAsync();
        workspace.SearchText = "Column sort";

        AssertSort(VaultSortOrder.NotesAscending, withPassword, withoutPassword);
        AssertSort(VaultSortOrder.NotesDescending, withoutPassword, withPassword);

        void AssertSort(VaultSortOrder order, string first, string second)
        {
            workspace.SelectedSortOrder = Sort(order);
            Assert.Equal([first, second], workspace.Items.Select(item => item.Title));
        }
    }

    [Fact]
    public async Task Username_sort_and_filter_keep_selection_by_id_until_row_is_excluded()
    {
        await workspace.RefreshAsync();
        workspace.SelectGroup(Group(work.Id));
        var selected = workspace.Items.Single(item => item.Title == "Alpha");
        workspace.SelectedItem = selected;

        workspace.SelectedSortOrder = Sort(VaultSortOrder.UsernameDescending);
        Assert.Equal(["work-user", "alpha-user"], workspace.Items.Select(item => item.Username));
        Assert.Equal(selected.Id, workspace.SelectedItem?.Id);
        workspace.SelectedSortOrder = Sort(VaultSortOrder.UsernameAscending);
        Assert.Equal(["alpha-user", "work-user"], workspace.Items.Select(item => item.Username));
        Assert.Equal(selected.Id, workspace.SelectedItem?.Id);

        workspace.FavoritesOnly = true;
        Assert.Equal("GitHub work", Assert.Single(workspace.Items).Title);
        Assert.Null(workspace.SelectedItem);
    }

    [Fact]
    public async Task Refresh_preserves_group_and_selection_after_rename_and_select_item_can_escape_scope()
    {
        await workspace.RefreshAsync();
        workspace.SelectGroup(Group(work.Id));
        workspace.SelectedItem = workspace.Items[0];
        var selectedId = workspace.SelectedItem.Id;
        vault.UpdateGroup(work.Id, "Renamed", "#224466");
        await workspace.RefreshAsync();
        Assert.Equal(work.Id, workspace.SelectedGroup.Id);
        Assert.Equal("Renamed", workspace.SelectedGroup.Name);
        Assert.Equal("#224466", workspace.SelectedGroup.AccentColor);
        Assert.Equal(selectedId, workspace.SelectedItem?.Id);

        workspace.SearchText = "github";
        workspace.FavoritesOnly = true;
        workspace.SelectedSortOrder = Sort(VaultSortOrder.UsernameDescending);
        var other = vault.GetItems().Single(item => item.GroupId == personal.Id);
        Assert.True(workspace.SelectItem(other.Id));
        AssertDefaultView();
        Assert.Equal(other.Id, workspace.SelectedItem?.Id);
        Assert.Contains(workspace.Items, item => item.GroupId is null);

        workspace.Clear();
        AssertDefaultView();
        Assert.Null(workspace.SelectedItem);
        Assert.Equal(0, workspace.AllGroup.Count);
        var allOption = Assert.Single(workspace.GroupOptions);
        Assert.Equal("All", allOption.Label);
        Assert.Null(allOption.GroupId);
    }

    private VaultItemGroup Group(Guid? id) => workspace.Groups.Single(group => group.Id == id);

    private VaultSortOption Sort(VaultSortOrder order) => workspace.SortOrders.Single(option => option.Value == order);

    private void AssertDefaultView()
    {
        Assert.Same(workspace.AllGroup, workspace.SelectedGroup);
        Assert.Equal(string.Empty, workspace.SearchText);
        Assert.False(workspace.FavoritesOnly);
        Assert.Equal(VaultSortOrder.TitleAscending, workspace.SelectedSortOrder.Value);
    }

    public void Dispose()
    {
        runner.Dispose();
        vault.Dispose();
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }
}
