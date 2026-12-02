using PasswordTool.Core.Models;

namespace PasswordTool.Presentation;

public sealed record TrashItemListItem(Guid Id, string Title, VaultItemType Type, DateTimeOffset? DeletedAt)
{
    public string Url { get; init; } = string.Empty;

    public override string ToString() => Title;

    public static TrashItemListItem FromVaultItem(VaultItem item) =>
        new(item.Id, item.Title, item.Type, item.DeletedAt) { Url = item.HideUrl ? string.Empty : item.Url ?? string.Empty };
}
