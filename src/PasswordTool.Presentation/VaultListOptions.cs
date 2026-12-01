namespace PasswordTool.Presentation;

public enum VaultSortOrder
{
    TitleAscending,
    TitleDescending,
    UpdatedNewest,
    UpdatedOldest,
    UsernameAscending,
    UsernameDescending,
    NotesAscending,
    NotesDescending
}

public sealed record VaultSortOption(string Label, VaultSortOrder Value);
public sealed record VaultGroupOption(string Label, Guid? GroupId);
