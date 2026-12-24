using CommunityToolkit.Mvvm.ComponentModel;
using PasswordTool.Core.Models;

namespace PasswordTool.Presentation;

public sealed record ProtectionStatus(
    string Priority, string Vault, string Password, string SignIn, string Hello,
    string Recovery, string Backup, bool BackupDue, string Deadline, string SessionEnd)
{
    public static ProtectionStatus Empty { get; } = new("", "", "", "", "", "", "", false, "", "");
}

public sealed partial class SecurityCheckViewModel(
    AppFlowCoordinator flow,
    IUserErrorMapper errorMapper) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastCheck), nameof(ScoreText), nameof(ScorePercent), nameof(ScoreStatus), nameof(ScoreDetail),
        nameof(HasPasswordRisk), nameof(HasPassingScore), nameof(HasReusedPasswords), nameof(ReusedCount), nameof(WeakCount),
        nameof(MissingCount), nameof(PassingCount), nameof(ReuseSummary), nameof(AllFilter), nameof(ReusedFilter),
        nameof(WeakFilter), nameof(MissingFilter), nameof(OldFilter), nameof(ShowResults))]
    public partial VaultSecurityReport? Report { get; private set; }
    [ObservableProperty] public partial ProtectionStatus Protection { get; private set; } = ProtectionStatus.Empty;
    [ObservableProperty] public partial IReadOnlyList<VaultSecurityFinding> VisibleFindings { get; private set; } = [];
    [ObservableProperty] public partial VaultSecurityFinding? SelectedFinding { get; set; }
    [ObservableProperty] public partial string SearchQuery { get; set; } = string.Empty;
    [ObservableProperty] public partial VaultSecurityFindingType? SelectedType { get; set; }
    [ObservableProperty] public partial string Summary { get; private set; } = "Run a full check to review your vault.";
    [ObservableProperty] public partial string EmptyMessage { get; private set; } = "Run full check to see results.";
    [ObservableProperty] public partial string ErrorMessage { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsErrorOpen { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }

    private int PasswordItemsWithFindings => Report?.Findings.Where(finding => finding.Type != VaultSecurityFindingType.MissingAuthenticator)
        .Select(finding => finding.ItemId).Distinct().Count() ?? 0;
    private int PassedPasswordItems => (Report?.PasswordItemCount ?? 0) - PasswordItemsWithFindings;
    public bool HasPasswordScore => Report?.PasswordItemCount > 0;
    public bool HasPasswordRisk => HasPasswordScore && PasswordItemsWithFindings > 0;
    public bool HasPassingScore => HasPasswordScore && !HasPasswordRisk;
    public bool HasReusedPasswords => Count(VaultSecurityFindingType.ReusedPassword) > 0;
    public double ScorePercent => Report is { PasswordItemCount: > 0 } report ? 100d * PassedPasswordItems / report.PasswordItemCount : 0;
    public string ScoreText => HasPasswordScore ? $"{ScorePercent:0.#}%" : "—";
    public string ScoreDetail => Report is { PasswordItemCount: > 0 } report
        ? $"{PassedPasswordItems:N0} of {report.PasswordItemCount:N0} password items passed"
        : "Checks for weak, reused and old passwords";
    public string ScoreStatus => Report is null ? "Awaiting check" : !HasPasswordScore ? "No passwords to check"
        : HasPasswordRisk ? "Needs attention" : "Passed password checks";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowResults), nameof(LastCheck))]
    public partial bool PreviewInitial { get; set; }
    public bool ShowResults => Report != null && !PreviewInitial;
    public string LastCheck => Report is null || PreviewInitial ? "Last check · Not run yet" : $"Last check · {Report.CheckedAt.ToLocalTime():g}";
    public string ReusedCount => MetricCount(VaultSecurityFindingType.ReusedPassword);
    public string WeakCount => MetricCount(VaultSecurityFindingType.WeakPassword);
    public string MissingCount => MetricCount(VaultSecurityFindingType.MissingAuthenticator);
    public string PassingCount => Report is null ? "—" : $"{PassedPasswordItems:N0}";
    public string ReuseSummary => Report?.ReuseClusterCount switch
    {
        null => "Exact password matches",
        0 => "No shared passwords",
        1 => "Across 1 shared password group",
        int count => $"Across {count:N0} shared password groups"
    };
    public string AllFilter => FilterLabel("All issues", Report?.Findings.Count ?? 0);
    public string ReusedFilter => FilterLabel("Reused", Count(VaultSecurityFindingType.ReusedPassword));
    public string WeakFilter => FilterLabel("Weak", Count(VaultSecurityFindingType.WeakPassword));
    public string MissingFilter => FilterLabel("Missing 2FA", Count(VaultSecurityFindingType.MissingAuthenticator));
    public string OldFilter => FilterLabel("Old", Count(VaultSecurityFindingType.OldPassword));

    private int Count(VaultSecurityFindingType type) => Report?.Findings.Count(finding => finding.Type == type) ?? 0;
    private string MetricCount(VaultSecurityFindingType type) => Report is null ? "—" : $"{Count(type):N0}";
    private string FilterLabel(string title, int count) => Report is null ? title : $"{title} ({count:N0})";

    partial void OnSearchQueryChanged(string value) => RefreshVisibleFindings();
    partial void OnSelectedTypeChanged(VaultSecurityFindingType? value) => RefreshVisibleFindings();
    partial void OnReportChanged(VaultSecurityReport? value) => RefreshVisibleFindings();

    public async Task RefreshProtectionAsync()
    {
        var version = flow.LifecycleVersion;
        try
        {
            var status = await flow.GetProtectionAsync();
            if (flow.IsCurrentUnlock(version)) Protection = status;
        }
        catch (Exception exception)
        {
            if (!flow.IsCurrentUnlock(version) || exception is OperationCanceledException) return;
            Protection = ProtectionStatus.Empty;
            ErrorMessage = errorMapper.Map(exception);
            IsErrorOpen = true;
        }
    }

    public async Task RunAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        var version = flow.LifecycleVersion;
        IsErrorOpen = false;
        try
        {
            var (report, protection) = await flow.GetSecurityCenterAsync();
            if (!flow.IsCurrentUnlock(version)) return;
            Protection = protection;
            Report = report;
            PreviewInitial = false;
        }
        catch (Exception exception)
        {
            if (flow.IsCurrentUnlock(version) && exception is not OperationCanceledException)
            {
                ErrorMessage = errorMapper.Map(exception);
                IsErrorOpen = true;
            }
        }
        finally
        {
            if (flow.IsCurrentUnlock(version)) IsBusy = false;
        }
    }

    private void RefreshVisibleFindings()
    {
        SelectedFinding = null;
        var query = SearchQuery.Trim();
        var report = Report;
        if (report is null)
        {
            VisibleFindings = [];
            Summary = "Run a full check to review your vault.";
            EmptyMessage = "Run full check to see results.";
            return;
        }

        VisibleFindings = report.Findings.Where(finding => (SelectedType is null || finding.Type == SelectedType)
            && (query.Length == 0 || finding.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || finding.Username.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || finding.Domain.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
        var affected = report.Findings.Select(finding => finding.ItemId).Distinct().Count();
        Summary = report.Findings.Count == 0
            ? $"Checked {report.PasswordItemCount:N0} password items"
            : $"Showing {VisibleFindings.Count:N0} of {report.Findings.Count:N0} findings  ·  {affected:N0} affected items";
        EmptyMessage = VisibleFindings.Count > 0 ? string.Empty : report.PasswordItemCount == 0 ? "No password items to check."
            : report.Findings.Count == 0 ? "No issues found in the local checks." : "No findings match this filter.";
    }

    public void Clear()
    {
        Report = null;
        PreviewInitial = false;
        Protection = ProtectionStatus.Empty;
        SearchQuery = string.Empty;
        SelectedType = null;
        SelectedFinding = null;
        ErrorMessage = string.Empty;
        IsErrorOpen = false;
        IsBusy = false;
    }
}
