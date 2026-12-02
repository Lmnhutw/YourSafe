namespace PasswordTool.Core.Models;

public enum VaultSecurityFindingType
{
    WeakPassword,
    ReusedPassword,
    OldPassword,
    MissingAuthenticator
}

public sealed record VaultSecurityFinding(Guid ItemId, string Title, VaultSecurityFindingType Type, string Description)
{
    public string DisplayLabel => Type switch
    {
        VaultSecurityFindingType.WeakPassword => "Weak password",
        VaultSecurityFindingType.ReusedPassword => "Reused password",
        VaultSecurityFindingType.OldPassword => "Password older than one year",
        VaultSecurityFindingType.MissingAuthenticator => "No saved 2FA",
        _ => "Security finding"
    };

    public string Recommendation => Description;

    public DateTimeOffset? PasswordChangedAt { get; init; }
    public string Username { get; init; } = string.Empty;
    public string Domain { get; init; } = string.Empty;
    public int RelatedItemCount { get; init; }
}

public sealed record VaultSecurityReport(DateTimeOffset CheckedAt, int PasswordItemCount, int ReuseClusterCount,
    IReadOnlyList<VaultSecurityFinding> Findings);
