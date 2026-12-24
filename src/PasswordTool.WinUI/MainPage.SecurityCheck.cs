using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PasswordTool.Core.Models;
using PasswordTool.Presentation;

namespace PasswordTool_WinUI;

public sealed partial class MainPage
{
    private static readonly VaultSecurityFindingType?[] AuditFilterTypes =
    [
        null, VaultSecurityFindingType.ReusedPassword, VaultSecurityFindingType.WeakPassword,
        VaultSecurityFindingType.MissingAuthenticator, VaultSecurityFindingType.OldPassword
    ];

    public static Visibility AuditShowMessage(string message, bool isBusy) =>
        BoolToVisibility(!isBusy && message.Length > 0);

    public static Visibility AuditShowResultsFooter(string message, bool isBusy) =>
        BoolToVisibility(isBusy || message.Length == 0);

    public static string AuditAccountDetail(string username, string domain) =>
        string.IsNullOrWhiteSpace(username) ? domain : username;

    public static string AuditRelatedText(int count) =>
        count == 1 ? "Shared with 1 other item" : $"Shared with {count:N0} other items";

    public static Visibility AuditShowRelated(int count) => BoolToVisibility(count > 0);

    public static string AuditRotationAge(DateTimeOffset? changedAt)
    {
        if (changedAt is not { } date) return "—";
        var days = Math.Max(0, (int)(DateTimeOffset.UtcNow - date).TotalDays);
        return days switch { 0 => "Today", 1 => "1 day ago", _ => $"{days:N0} days ago" };
    }

    public static string AuditSiteUrl(string domain) => domain.Length == 0 ? string.Empty : "https://" + domain;

    public static Style AuditFindingPill(VaultSecurityFindingType type)
    {
        var style = type switch
        {
            VaultSecurityFindingType.ReusedPassword => "AuditCriticalPillStyle",
            VaultSecurityFindingType.WeakPassword => "AuditWarningPillStyle",
            VaultSecurityFindingType.MissingAuthenticator => "AuditNoticePillStyle",
            _ => "AuditAgePillStyle"
        };
        return (Style)Application.Current.Resources[style];
    }

    public static string AuditFindingAction(VaultSecurityFindingType type) => type switch
    {
        VaultSecurityFindingType.MissingAuthenticator => "Add 2FA key",
        VaultSecurityFindingType.ReusedPassword => "Resolve",
        _ => "Edit password"
    };

    private void SecurityCheckPage_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Leave room for the results list and its actions on short windows.
        AuditOverview.MaxHeight = Math.Max(160, e.NewSize.Height - 200);
    }

    private void AuditMetrics_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is not Grid grid || e.NewSize.Width <= 0) return;
        var count = grid.Children.Count;
        var columns = e.NewSize.Width >= 850 ? count : (count + 1) / 2;
        grid.RowSpacing = columns == count ? 0 : 12;
        for (var index = 0; index < grid.ColumnDefinitions.Count; index++)
            grid.ColumnDefinitions[index].Width = index < columns ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        for (var index = 0; index < grid.Children.Count; index++)
        {
            var card = (FrameworkElement)grid.Children[index];
            Grid.SetRow(card, index / columns);
            Grid.SetColumn(card, index % columns);
        }
    }

    private void AuditToolbar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is not Grid grid || e.NewSize.Width <= 0) return;
        var compact = e.NewSize.Width < 820;
        grid.RowSpacing = compact ? 8 : 0;
        grid.ColumnSpacing = compact ? 0 : 14;
        grid.ColumnDefinitions[0].Width = compact ? new GridLength(1, GridUnitType.Star) : new GridLength(220);
        grid.ColumnDefinitions[1].Width = compact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetRow(AuditFilter, compact ? 1 : 0);
        Grid.SetColumn(AuditFilter, compact ? 0 : 1);
    }

    private void AuditSearch_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
            ViewModel.SecurityCheck.SearchQuery = sender.Text;
    }

    private void AuditFilter_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var index = sender.Items.IndexOf(sender.SelectedItem);
        if (index >= 0) ViewModel.SecurityCheck.SelectedType = AuditFilterTypes[index];
    }

    private void RestoreAuditFilter() =>
        AuditFilter.SelectedItem = AuditFilter.Items[Array.IndexOf(AuditFilterTypes, ViewModel.SecurityCheck.SelectedType)];

    private async void RunSecurityCheckButton_Click(object sender, RoutedEventArgs e) => await ViewModel.SecurityCheck.RunAsync();

    private void ReviewReusedPasswords_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.SecurityCheck.SearchQuery = string.Empty;
        AuditFilter.SelectedItem = AuditReusedFilter;
        AuditFilter.StartBringIntoView();
        AuditReusedFilter.Focus(FocusState.Programmatic);
    }

    private async void SecurityFindingAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: VaultSecurityFinding finding }) return;
        if (finding.Type == VaultSecurityFindingType.MissingAuthenticator)
            await ManageTotpAsync(finding.ItemId);
        else
            await OpenEditorAsync(finding.ItemId);
    }

    private async void EditSecurityFindingButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SecurityCheck.SelectedFinding is { } finding)
            await OpenEditorAsync(finding.ItemId);
    }
}
