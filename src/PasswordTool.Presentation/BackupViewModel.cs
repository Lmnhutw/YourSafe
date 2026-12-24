using System.Collections.ObjectModel;
using System.Security.Cryptography;
using CommunityToolkit.Mvvm.ComponentModel;
using PasswordTool.Core.Models;
using PasswordTool.Core.Services;

namespace PasswordTool.Presentation;

public sealed partial class BackupViewModel(
    AppFlowCoordinator flow,
    IFilePickerService filePicker,
    IUserErrorMapper errorMapper,
    VaultWorkspaceViewModel vault) : ObservableObject
{
    private string backupImportSource = string.Empty;
    private string csvImportSource = string.Empty;

    [ObservableProperty] public partial string SelectedBackupPath { get; set; } = string.Empty;
    [ObservableProperty] public partial string SelectedCsvPath { get; set; } = string.Empty;
    [ObservableProperty] public partial string BackupImportFileName { get; private set; } = string.Empty;
    [ObservableProperty] public partial string CsvImportFileName { get; private set; } = string.Empty;
    [ObservableProperty] public partial string Summary { get; set; } = string.Empty;
    [ObservableProperty] public partial string StatusMessage { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsStatusOpen { get; set; }
    [ObservableProperty] public partial bool CanImportBackup { get; set; }
    [ObservableProperty] public partial bool CanImportCsv { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial string BackupPassword { get; set; } = string.Empty;
    [ObservableProperty] public partial string ConfirmBackupPassword { get; set; } = string.Empty;
    [ObservableProperty] public partial string BackupPasswordError { get; set; } = string.Empty;
    [ObservableProperty] public partial string ConfirmBackupPasswordError { get; set; } = string.Empty;
    [ObservableProperty] public partial string SnapshotMasterPasswordError { get; set; } = string.Empty;
    [ObservableProperty] public partial string SnapshotRestoreError { get; set; } = string.Empty;
    [ObservableProperty] public partial VaultSnapshotInfo? SelectedSnapshot { get; set; }

    public ObservableCollection<VaultSnapshotInfo> Snapshots { get; } = [];

    public async Task LoadAsync()
    {
        var version = flow.LifecycleVersion;
        IReadOnlyList<VaultSnapshotInfo> snapshots;
        try { snapshots = await flow.GetSnapshotsAsync(); }
        catch (OperationCanceledException) { return; }
        if (!flow.IsCurrentUnlock(version)) return;
        Snapshots.Clear();
        foreach (var snapshot in snapshots) Snapshots.Add(snapshot);
    }

    public async Task ExportAsync(Func<Task<string?>>? requestPassword = null)
    {
        if (IsBusy) return;
        ClearBackupValidation();
        if (requestPassword is null)
        {
            if (!ValidateBackupPassword()) return;
            if (!string.Equals(BackupPassword, ConfirmBackupPassword, StringComparison.Ordinal))
            {
                ConfirmBackupPasswordError = "The backup passwords do not match.";
                return;
            }
        }
        await RunAsync(async version =>
        {
            var password = requestPassword is null ? BackupPassword : await requestPassword();
            EnsureCurrent(version);
            if (password is null) return;
            var path = await filePicker.PickSavePathAsync($"YourSafe-backup-{DateTime.Now:yyyyMMdd-HHmm}.yoursafe");
            EnsureCurrent(version);
            if (path is null) return;
            await flow.CreateExternalBackupAsync(path, password, string.Empty);
            EnsureCurrent(version);
            BackupPassword = ConfirmBackupPassword = string.Empty;
            ShowStatus("Backup created and verified.");
        });
    }

    public async Task VerifyAsync(Func<string, Task<string?>>? requestPassword = null)
    {
        if (IsBusy) return;
        ClearBackupValidation();
        if (requestPassword is null && !ValidateBackupPassword()) return;
        await RunAsync(async version =>
        {
            var path = requestPassword is not null && backupImportSource.Length > 0 ? backupImportSource : await filePicker.PickImportPathAsync(csv: false);
            EnsureCurrent(version);
            if (path is null) return;
            if (requestPassword is not null && backupImportSource.Length == 0) SetImportSource(csv: false, path);
            var password = requestPassword is null ? BackupPassword : await requestPassword(path);
            EnsureCurrent(version);
            if (password is null) return;
            if (requestPassword is not null) BackupPassword = string.Empty;
            CanImportBackup = false;
            SelectedBackupPath = Summary = string.Empty;
            var inspection = await flow.VerifyExternalBackupAsync(path, password);
            EnsureCurrent(version);
            SelectedBackupPath = path;
            Summary = FormatInspection(inspection);
            BackupPassword = ConfirmBackupPassword = string.Empty;
            ShowStatus("Backup verified. Check it again later to confirm it is still readable.");
        }, encryptedBackup: true, showPasswordErrorInStatus: requestPassword is not null);
    }

    public Task BrowseImportSourceAsync(bool csv) => RunAsync(async version =>
    {
        var path = await filePicker.PickImportPathAsync(csv);
        EnsureCurrent(version);
        if (path is not null) SetImportSource(csv, path);
    });

    public void SelectDroppedImportSource(bool csv, string? path)
    {
        if (IsBusy) return;
        if (string.IsNullOrWhiteSpace(path))
        {
            ShowStatus("Choose one local file to preview for import.");
            return;
        }
        SetImportSource(csv, path);
    }

    private void SetImportSource(bool csv, string path)
    {
        IsStatusOpen = false;
        Summary = string.Empty;
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (csv ? extension != ".csv" : extension is not (".yoursafe" or ".json"))
        {
            if (csv)
            {
                csvImportSource = CsvImportFileName = SelectedCsvPath = string.Empty;
                CanImportCsv = false;
            }
            else
            {
                backupImportSource = BackupImportFileName = SelectedBackupPath = BackupPassword = string.Empty;
                CanImportBackup = false;
            }
            ShowStatus(csv ? "Choose a .csv file." : "Choose a .yoursafe file or an older encrypted .json backup.");
            return;
        }
        if (csv)
        {
            csvImportSource = path;
            CsvImportFileName = Path.GetFileName(path);
            SelectedCsvPath = string.Empty;
            CanImportCsv = false;
        }
        else
        {
            BackupPassword = string.Empty;
            backupImportSource = path;
            BackupImportFileName = Path.GetFileName(path);
            SelectedBackupPath = string.Empty;
            CanImportBackup = false;
        }
    }

    public async Task PreviewImportAsync(Func<string, Task<string?>>? requestPassword = null)
    {
        if (IsBusy) return;
        ClearBackupValidation();
        if (requestPassword is null && !ValidateBackupPassword()) return;
        await RunAsync(async version =>
        {
            var path = backupImportSource.Length > 0 ? backupImportSource : await filePicker.PickImportPathAsync(csv: false);
            EnsureCurrent(version);
            if (path is null) return;
            if (requestPassword is not null) SetImportSource(csv: false, path);
            var password = requestPassword is null ? BackupPassword : await requestPassword(path);
            EnsureCurrent(version);
            if (password is null) return;
            BackupImportFileName = Path.GetFileName(path);
            CanImportBackup = false;
            SelectedBackupPath = Summary = string.Empty;
            var plan = await flow.PreviewBackupImportAsync(path, password, string.Empty);
            EnsureCurrent(version);
            SelectedBackupPath = path;
            Summary = $"{plan.NewItemCount:N0} new · {plan.DuplicateCount:N0} duplicate · {plan.ConflictCount:N0} conflict";
            if (requestPassword is not null && plan.NewItemCount > 0) BackupPassword = password;
            CanImportBackup = plan.NewItemCount > 0;
            ShowStatus("Backup preview is ready. Only new items will be added; existing items will stay unchanged.");
        }, encryptedBackup: true, showPasswordErrorInStatus: requestPassword is not null);
    }

    public async Task ImportBackupAsync(bool showPasswordErrorInStatus = false)
    {
        if (IsBusy || !CanImportBackup) return;
        ClearBackupValidation();
        if (!ValidateBackupPassword())
        {
            if (showPasswordErrorInStatus) ShowStatus(BackupPasswordError);
            return;
        }
        await RunAsync(async version =>
        {
            var count = await flow.ImportBackupAsync(SelectedBackupPath, BackupPassword, string.Empty);
            EnsureCurrent(version);
            await vault.RefreshAsync();
            EnsureCurrent(version);
            CanImportBackup = false;
            BackupPassword = ConfirmBackupPassword = string.Empty;
            ShowStatus($"Imported {count:N0} new item{(count == 1 ? string.Empty : "s")}.");
        }, encryptedBackup: true, showPasswordErrorInStatus: showPasswordErrorInStatus);
    }

    public async Task PreviewCsvAsync()
    {
        await RunAsync(async version =>
        {
            var path = csvImportSource.Length > 0 ? csvImportSource : await filePicker.PickImportPathAsync(csv: true);
            EnsureCurrent(version);
            if (path is null) return;
            CsvImportFileName = Path.GetFileName(path);
            CanImportCsv = false;
            SelectedCsvPath = Summary = string.Empty;
            var plan = await flow.PreviewCsvImportAsync(path, string.Empty);
            EnsureCurrent(version);
            SelectedCsvPath = path;
            Summary = $"{plan.NewItemCount:N0} new · {plan.DuplicateCount:N0} duplicate";
            CanImportCsv = plan.NewItemCount > 0;
            ShowStatus("CSV preview is ready. YourSafe imports the items without keeping a copy of the CSV file. Delete the file when you're done.");
        });
    }

    public async Task ImportCsvAsync()
    {
        if (!CanImportCsv) return;
        await RunAsync(async version =>
        {
            var count = await flow.ImportCsvAsync(SelectedCsvPath, string.Empty);
            EnsureCurrent(version);
            await vault.RefreshAsync();
            EnsureCurrent(version);
            CanImportCsv = false;
            ShowStatus($"Imported {count:N0} new item{(count == 1 ? string.Empty : "s")}.");
        });
    }

    public async Task<bool> RestoreSnapshotAsync(string masterPassword, string? snapshotMasterPassword = null)
    {
        if (IsBusy || SelectedSnapshot is not { } snapshot) return false;
        SnapshotMasterPasswordError = SnapshotRestoreError = string.Empty;
        IsStatusOpen = false;
        var restored = false;
        await RunAsync(async version =>
        {
            var validPassword = await flow.ValidateMasterPasswordAsync(masterPassword);
            EnsureCurrent(version);
            if (!validPassword)
            {
                SnapshotMasterPasswordError = "The Master Password is incorrect.";
                return;
            }
            var result = await flow.RestoreSnapshotAsync(snapshot.Id, masterPassword, snapshotMasterPassword: snapshotMasterPassword);
            if (!result.Success) SnapshotRestoreError = result.Message;
            restored = result.Success;
        });
        return restored;
    }

    private async Task RunAsync(Func<long, Task> action, bool encryptedBackup = false, bool showPasswordErrorInStatus = false)
    {
        if (IsBusy) return;
        IsBusy = true;
        var version = flow.LifecycleVersion;
        try
        {
            await action(version);
        }
        catch (Exception exception)
        {
            if (flow.IsCurrentUnlock(version) && exception is not OperationCanceledException)
            {
                if (encryptedBackup && exception is CryptographicException)
                {
                    const string message = "The backup could not be verified. Check the backup password and file, then try again.";
                    if (showPasswordErrorInStatus) ShowStatus(message);
                    else BackupPasswordError = message;
                }
                else ShowStatus(errorMapper.Map(exception));
            }
        }
        finally
        {
            if (version == flow.LifecycleVersion) IsBusy = false;
        }
    }

    partial void OnBackupPasswordChanged(string value)
    {
        CanImportBackup = false;
        BackupPasswordError = ConfirmBackupPasswordError = string.Empty;
    }

    partial void OnConfirmBackupPasswordChanged(string value) => ConfirmBackupPasswordError = string.Empty;

    partial void OnSelectedSnapshotChanged(VaultSnapshotInfo? value) => SnapshotMasterPasswordError = SnapshotRestoreError = string.Empty;

    private bool ValidateBackupPassword()
    {
        try { VaultBackupService.ValidatePassphrase(BackupPassword); return true; }
        catch (ArgumentException)
        {
            BackupPasswordError = "Use a backup password between 12 and 4096 characters.";
            return false;
        }
    }

    private void ClearBackupValidation()
    {
        BackupPasswordError = ConfirmBackupPasswordError = string.Empty;
        IsStatusOpen = false;
    }

    public void Clear()
    {
        backupImportSource = csvImportSource = string.Empty;
        BackupImportFileName = CsvImportFileName = string.Empty;
        BackupPassword = ConfirmBackupPassword = string.Empty;
        SelectedBackupPath = SelectedCsvPath = Summary = StatusMessage = string.Empty;
        CanImportBackup = CanImportCsv = IsStatusOpen = false;
        IsBusy = false;
        SelectedSnapshot = null;
        BackupPasswordError = ConfirmBackupPasswordError = SnapshotMasterPasswordError = SnapshotRestoreError = string.Empty;
        Snapshots.Clear();
    }

    private void ShowStatus(string message)
    {
        StatusMessage = message;
        IsStatusOpen = true;
    }

    private void EnsureCurrent(long version)
    {
        if (!flow.IsCurrentUnlock(version)) throw new OperationCanceledException("The vault was locked or the sign-in session expired.");
    }

    private static string FormatInspection(VaultBackupInspection inspection) =>
        $"{inspection.Format} v{inspection.Version} · {inspection.TotalItemCount:N0} items · " +
        $"{inspection.ActiveItemCount:N0} active · {inspection.TrashItemCount:N0} in Trash";
}
