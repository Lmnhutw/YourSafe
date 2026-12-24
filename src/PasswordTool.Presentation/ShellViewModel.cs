using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PasswordTool.Core.Models;

namespace PasswordTool.Presentation;

public sealed partial class ShellViewModel : ObservableObject
{
    private readonly AppFlowCoordinator flow;
    private readonly INavigationService navigation;
    private readonly ISensitiveClipboardService clipboard;
    private readonly IFilePickerService filePicker;
    private readonly IUserErrorMapper errorMapper;
    private readonly IUserDialogService dialogs;
    private bool backupReminderOffered;
    private bool beginningAddItem;
    private SubmittedUnlock? submittedUnlock;

    private sealed record SubmittedUnlock(long Version, AppFlowState PreviousState, bool PreserveSignIn)
    {
        public VaultUnlockResult? Result { get; set; }
        public Task? Cancellation { get; set; }
    }

    public ShellViewModel(
        AppFlowCoordinator flow,
        VaultWorkspaceViewModel vault,
        HashToolViewModel hashTool,
        SettingsViewModel settings,
        BackupViewModel backup,
        SecurityCheckViewModel securityCheck,
        TrashViewModel trash,
        INavigationService navigation,
        ISensitiveClipboardService clipboard,
        IFilePickerService filePicker,
        IUserErrorMapper errorMapper,
        IUserDialogService dialogs)
    {
        this.flow = flow;
        this.navigation = navigation;
        this.clipboard = clipboard;
        this.filePicker = filePicker;
        this.errorMapper = errorMapper;
        this.dialogs = dialogs;
        if (dialogs is not null) flow.RequestActionPasswordAsync = dialogs.PromptMasterPasswordAsync;
        Vault = vault;
        HashTool = hashTool;
        Settings = settings;
        Backup = backup;
        SecurityCheck = securityCheck;
        Trash = trash;
        FlowState = flow.FlowState;
        CurrentRoute = navigation.CurrentRoute;
    }

    public VaultWorkspaceViewModel Vault { get; }
    public HashToolViewModel HashTool { get; }
    public SettingsViewModel Settings { get; }
    public BackupViewModel Backup { get; }
    public SecurityCheckViewModel SecurityCheck { get; }
    public TrashViewModel Trash { get; }

    [ObservableProperty] public partial AppFlowState FlowState { get; set; }
    [ObservableProperty] public partial AppRoute CurrentRoute { get; set; } = AppRoute.Vault;
    [ObservableProperty] public partial string StatusMessage { get; set; } = string.Empty;
    [ObservableProperty] public partial string StatusTitle { get; set; } = "Unable to complete action";
    [ObservableProperty] public partial bool IsStatusSuccess { get; set; }
    [ObservableProperty] public partial bool IsStatusOpen { get; set; }
    [ObservableProperty] public partial bool IsSavingItem { get; set; }
    [ObservableProperty] public partial bool IsRecovering { get; set; }
    [ObservableProperty] public partial bool IsBackupReminderOpen { get; set; }
    [ObservableProperty] public partial string RecoveryPath { get; set; } = string.Empty;
    [ObservableProperty]
    public partial string RecoverySummary { get; set; } = string.Empty;
    public bool CanContinueRecovery => !string.IsNullOrWhiteSpace(RecoverySummary);
    private long recoveryPreviewVersion;
    [ObservableProperty] public partial string MasterPasswordError { get; set; } = string.Empty;
    [ObservableProperty] public partial string RecoveryPasswordError { get; set; } = string.Empty;
    [ObservableProperty] public partial AuthenticatorSetup? PendingAuthenticatorSetup { get; set; }

    public bool IsUnlocked => FlowState is AppFlowState.Unlocked or AppFlowState.TableLocked;
    public bool IsTableLocked => FlowState == AppFlowState.TableLocked;
    public bool IsSignedIn => flow.IsSignedIn;
    public bool IsVaultSessionActive => flow.IsVaultSessionActive;
    public bool HelloEnabled => flow.HelloEnabled;

    public async Task<bool> SignInWithPasskeyAsync(Guid id, string password, string otp, bool offline, CancellationToken token)
    {
        if (submittedUnlock != null) return false;
        var operation = flow.SignInWithPasskeyAsync(id, password, otp, offline, token);
        var version = LifecycleVersion;
        await operation;
        if (!IsCurrentNormalUnlock(version)) return false;
        FlowState = flow.FlowState;
        ClearAuthenticationStatus();
        await CompleteUnlockAsync(new VaultUnlockResult(VaultUnlockStatus.Unlocked));
        return IsCurrentNormalUnlock(version);
    }

    public async Task<bool> UnlockWithHelloAsync(CancellationToken token = default, string otp = "")
    {
        if (submittedUnlock is not null) return false;
        var fresh = !IsSignedIn;
        var unlocking = flow.UnlockWithHelloAsync(token, otp);
        var version = LifecycleVersion;
        if (!await unlocking || !IsCurrentNormalUnlock(version)) return false;
        FlowState = flow.FlowState;
        ClearAuthenticationStatus();
        if (fresh) await CompleteUnlockAsync(new VaultUnlockResult(VaultUnlockStatus.Unlocked));
        else await Vault.RefreshAsync(token);
        return IsCurrentNormalUnlock(version);
    }

    public TimeSpan? VaultLockRemaining => flow.VaultLockRemaining;
    public bool NeedsRecoveryKey => flow.NeedsRecoveryKey;
    public Task<bool> ValidateAuthenticatorSetupAsync(AuthenticatorSetup setup, string code) => flow.ValidateAuthenticatorSetupAsync(setup, code);
    public async Task SaveRecoveryKeyAsync(string password, string key, bool saved)
    {
        var version = LifecycleVersion;
        await flow.SaveRecoveryKeyAsync(password, key, saved);
        if (version != LifecycleVersion || !flow.IsVaultSessionActive) return;
        FlowState = flow.FlowState;
        await CompleteUnlockAsync(new VaultUnlockResult(VaultUnlockStatus.Unlocked));
    }
    public void BeginRecoveryKeyReset()
    {
        flow.BeginRecoveryKeyReset();
        FlowState = flow.FlowState;
        ClearAuthenticationStatus();
    }
    public async Task ValidateRecoveryKeyAsync(string key)
    {
        await flow.ValidateRecoveryKeyAsync(key);
    }
    public void PrepareRecoveryKeyReset(string masterPassword, string confirmation)
    {
        flow.PrepareRecoveryKeyReset(masterPassword, confirmation);
    }
    public Task PrepareRecoveryKeyResetAsync(string masterPassword, string confirmation, CancellationToken cancellationToken = default) =>
        flow.PrepareRecoveryKeyResetAsync(masterPassword, confirmation, cancellationToken);
    public void RefreshFlowState() => FlowState = flow.FlowState;
    public AuthenticatorSetup CreateAuthenticatorSetup() => flow.CreateAuthenticatorSetup();
    public void ConfirmRecoveryKeySaved(bool saved)
    {
        flow.ConfirmRecoveryKeySaved(saved);
        FlowState = flow.FlowState;
    }
    public void CancelRecoveryKeyReset()
    {
        flow.CancelRecoveryKeyReset();
        PendingAuthenticatorSetup = null;
        FlowState = flow.FlowState;
        ClearAuthenticationStatus();
    }
    public async Task ResetWithRecoveryKeyAsync(RecoveryKeyResetRequest request, CancellationToken cancellationToken = default)
    {
        await flow.ResetWithRecoveryKeyAsync(request, cancellationToken);
    }
    public long LifecycleVersion => flow.LifecycleVersion;
    public bool IsCurrentUnlock(long version) => flow.IsCurrentUnlock(version) && IsUnlocked;
    public bool IsCurrentNormalUnlock(long version) => flow.IsCurrentNormalUnlock(version);
    public bool HasPartialStorage => flow.HasPartialStorage;
    public bool IsVaultRoute => CurrentRoute == AppRoute.Vault;
    public bool IsHashToolRoute => CurrentRoute == AppRoute.HashTool;

    public async Task<bool> ValidateMasterPasswordAsync(string masterPassword)
    {
        var version = LifecycleVersion;
        IsStatusOpen = false;
        MasterPasswordError = string.Empty;
        if (string.IsNullOrEmpty(masterPassword))
        {
            MasterPasswordError = "Enter your Master Password.";
            return false;
        }
        try
        {
            var valid = await flow.ValidateMasterPasswordAsync(masterPassword);
            if (version != LifecycleVersion) return false;
            if (valid) return true;
            MasterPasswordError = "The Master Password is incorrect. Please try again.";
        }
        catch (Exception exception) { if (version == LifecycleVersion) ShowMappedError(exception); }
        return false;
    }

    public async Task UnlockAsync(string masterPassword, string totpCode)
    {
        IsStatusOpen = false;
        var result = await SubmitUnlockAsync(masterPassword, totpCode);
        await CompleteSubmittedUnlockAsync(result);
    }

    public async Task<VaultUnlockResult> SubmitUnlockAsync(string masterPassword, string totpCode, CancellationToken cancellationToken = default)
    {
        await CancelSubmittedUnlockAsync();
        cancellationToken.ThrowIfCancellationRequested();
        var previousState = flow.FlowState;
        if (previousState is not (AppFlowState.Unlock or AppFlowState.TableLocked))
            throw new InvalidOperationException("Unlock is unavailable in the current state.");
        var preserveSignIn = flow.IsSignedIn;
        var operation = flow.UnlockAsync(masterPassword, totpCode, cancellationToken);
        var submission = new SubmittedUnlock(LifecycleVersion, previousState, preserveSignIn);
        submittedUnlock = submission;
        try
        {
            var result = await operation;
            if (cancellationToken.IsCancellationRequested || !ReferenceEquals(submittedUnlock, submission) || submission.Version != LifecycleVersion)
            {
                if (ReferenceEquals(submittedUnlock, submission)) await CancelSubmittedUnlockAsync();
                return new VaultUnlockResult(VaultUnlockStatus.Failed, "Unlock cancelled.");
            }
            submission.Result = result;
            return result;
        }
        catch
        {
            if (ReferenceEquals(submittedUnlock, submission)) await CancelSubmittedUnlockAsync();
            throw;
        }
    }

    public async Task CancelSubmittedUnlockAsync()
    {
        var submission = submittedUnlock;
        if (submission is null) return;
        try
        {
            submission.Cancellation ??= flow.DiscardUnlockAsync(submission.Version, submission.PreviousState, submission.PreserveSignIn);
            await submission.Cancellation;
        }
        finally
        {
            if (ReferenceEquals(submittedUnlock, submission)) submittedUnlock = null;
        }
    }

    public async Task<bool> CompleteSubmittedUnlockAsync(VaultUnlockResult result)
    {
        var submission = submittedUnlock;
        if (submission is null || !ReferenceEquals(submission.Result, result)) return false;
        if (submission.Version != LifecycleVersion)
        {
            await CancelSubmittedUnlockAsync();
            return false;
        }
        if (result.Success && !flow.IsVaultSessionActive)
        {
            await CancelSubmittedUnlockAsync();
            return false;
        }
        submittedUnlock = null;
        FlowState = flow.FlowState;
        if (!result.Success)
        {
            StatusMessage = result.Message;
            IsStatusOpen = true;
            return false;
        }

        try { if (!NeedsRecoveryKey) await CompleteUnlockAsync(result); }
        catch (OperationCanceledException) { return false; }
        return true;
    }

    public void BeginNewVault()
    {
        IsRecovering = false;
        flow.BeginNewVault();
        FlowState = flow.FlowState;
        ClearAuthenticationStatus();
    }

    public void BeginRecovery()
    {
        IsRecovering = true;
        flow.BeginRecovery();
        FlowState = flow.FlowState;
        ClearAuthenticationStatus();
    }

    public async Task SelectRecoveryFileAsync()
    {
        var version = LifecycleVersion;
        var path = await filePicker.PickOpenPathAsync();
        if (version == LifecycleVersion) SelectRecoveryFile(path);
    }

    public void SelectRecoveryFile(string? path)
    {
        if (FlowState != AppFlowState.Recover || string.IsNullOrWhiteSpace(path)) return;
        RecoveryPath = path;
        InvalidateRecoveryPreview();
        RecoveryPasswordError = string.Empty;
        ClearAuthenticationStatus();
    }

    private string recoverySourceId = string.Empty;

    public void InvalidateRecoveryPreview()
    {
        recoverySourceId = string.Empty;
        recoveryPreviewVersion++;
        RecoverySummary = string.Empty;
    }

    public async Task InspectRecoveryAsync(string passphrase)
    {
        var version = LifecycleVersion;
        InvalidateRecoveryPreview();
        var preview = recoveryPreviewVersion;
        var path = RecoveryPath;
        RecoveryPasswordError = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            StatusMessage = "Choose a backup file to verify.";
            IsStatusOpen = true;
            return;
        }
        IsStatusOpen = false;
        bool IsCurrent() => version == LifecycleVersion && preview == recoveryPreviewVersion && FlowState == AppFlowState.Recover;
        try
        {
            if (!AppFlowCoordinator.IsPair(path)) PasswordTool.Core.Services.VaultBackupService.ValidatePassphrase(passphrase);
        }
        catch (ArgumentException)
        {
            RecoveryPasswordError = "Use a backup password with at least 12 characters.";
            return;
        }
        try
        {
            var inspection = await flow.InspectRecoveryBackupAsync(path, passphrase);
            if (!IsCurrent()) return;
            recoverySourceId = inspection.SourceId;
            RecoverySummary = FormatInspection(inspection);
            ClearAuthenticationStatus();
        }
        catch (Exception exception)
        {
            if (!IsCurrent()) return;
            if (AppFlowCoordinator.IsPair(path))
                RecoveryPasswordError = "Check the Recovery Key and ensure .config and .storage are a complete matching pair.";
            else if (exception is System.Security.Cryptography.CryptographicException)
                RecoveryPasswordError = "The backup password is incorrect, or the backup file was modified.";
            else if (exception is BackupOperationException backup) RecoveryPasswordError = backup.Message;
            else ShowMappedError(exception);
        }
    }

    public void ContinueRecovery()
    {
        if (string.IsNullOrWhiteSpace(RecoverySummary)) return;
        flow.BeginNewVault();
        FlowState = flow.FlowState;
    }

    public void PrepareAuthenticator(string masterPassword, string confirmation)
    {
        try
        {
            PendingAuthenticatorSetup = flow.PrepareAuthenticator(masterPassword, confirmation);
            FlowState = flow.FlowState;
            ClearAuthenticationStatus();
        }
        catch (Exception exception)
        {
            ShowMappedError(exception);
        }
    }

    public async Task CompleteAuthenticatorSetupAsync(
        string masterPassword,
        string backupPassphrase,
        string confirmationCode,
        string recoveryKey,
        bool recoveryKeySaved,
        bool allowStandard = false)
    {
        if (PendingAuthenticatorSetup is null) return;
        try
        {
            if (IsRecovering)
            {
                await flow.CompleteRecoveryAsync(
                    RecoveryPath,
                    recoverySourceId,
                    backupPassphrase,
                    masterPassword,
                    PendingAuthenticatorSetup,
                    confirmationCode,
                    recoveryKey,
                    recoveryKeySaved, allowStandard: allowStandard);
            }
            else
            {
                await flow.CompleteNewVaultAsync(masterPassword, PendingAuthenticatorSetup, confirmationCode, recoveryKey, recoveryKeySaved);
            }

            FlowState = flow.FlowState;
            PendingAuthenticatorSetup = null;
            RecoveryPath = string.Empty;
            RecoverySummary = string.Empty;
            await CompleteUnlockAsync(new VaultUnlockResult(VaultUnlockStatus.Unlocked));
        }
        catch (BackupOperationException exception) when (IsRecovering)
        {
            PendingAuthenticatorSetup = null;
            InvalidateRecoveryPreview();
            BeginRecovery();
            RecoveryPasswordError = exception.Message;
        }
        catch (Exception exception)
        {
            ShowMappedError(exception);
        }
    }

    public void BackToMasterPasswordSetup()
    {
        if (FlowState != AppFlowState.SetupAuthenticator) return;
        PendingAuthenticatorSetup = null;
        flow.BeginNewVault();
        FlowState = flow.FlowState;
        ClearAuthenticationStatus();
    }

    public void CancelFirstLaunchStep()
    {
        PendingAuthenticatorSetup = null;
        RecoveryPath = string.Empty;
        RecoverySummary = string.Empty;
        IsRecovering = false;
        flow.ReturnToFirstLaunch();
        FlowState = flow.FlowState;
        ClearAuthenticationStatus();
    }

    [RelayCommand]
    private Task LockAsync() => LockWorkspaceAsync(logout: false);

    private async Task LockWorkspaceAsync(bool logout, bool explicitLogout = false)
    {
        var discardFreshSignIn = submittedUnlock is { PreserveSignIn: false };
        submittedUnlock = null;
        var locking = explicitLogout ? flow.LogoutAsync() : logout || discardFreshSignIn ? flow.EndSessionAsync() : flow.LockAsync();
        var version = LifecycleVersion;
        var clearing = ClearClipboardOnLockAsync();
        FlowState = AppFlowState.Unlock;
        ClearWorkspaceSecrets();
        Vault.Clear();
        PendingAuthenticatorSetup = null;
        RecoveryPath = RecoverySummary = string.Empty;
        IsRecovering = false;
        navigation.ResetForLock();
        CurrentRoute = navigation.CurrentRoute;
        await Task.WhenAll(locking, clearing);
        if (version != LifecycleVersion) return;
        Vault.Clear();
        FlowState = flow.FlowState;
        OnPropertyChanged(nameof(IsSignedIn));
    }

    private void ClearWorkspaceSecrets()
    {
        IsBackupReminderOpen = false;
        Trash.Clear();
        SecurityCheck.Clear();
        Backup.Clear();
        Settings.Clear();
        ClearAuthenticationStatus();
    }

    private async Task ClearClipboardOnLockAsync()
    {
        try { await clipboard.ClearOwnedValueAsync(CancellationToken.None); }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException
            or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("Clipboard cleanup was unavailable during lock.");
        }
    }

    public async Task LockTableAsync(bool preserveCurrentRoute = false)
    {
        if (!IsSignedIn || submittedUnlock is { PreserveSignIn: false }) { await LockWorkspaceAsync(logout: true); return; }
        var locking = flow.LockTableAsync();
        var version = LifecycleVersion;
        var clearing = ClearClipboardOnLockAsync();
        ClearWorkspaceSecrets();
        Vault.EndRefreshOnLock();
        if (!preserveCurrentRoute || CurrentRoute == AppRoute.ItemEditor)
        {
            navigation.ResetForLock();
            CurrentRoute = navigation.CurrentRoute;
        }
        FlowState = flow.FlowState;
        await Task.WhenAll(locking, clearing);
        if (version != LifecycleVersion) return;
        if (!IsSignedIn) { await LockWorkspaceAsync(logout: true); return; }
        FlowState = flow.FlowState;
        OnPropertyChanged(nameof(IsTableLocked));
    }

    public async Task<bool> UnlockTableAsync()
    {
        var version = LifecycleVersion;
        var password = await dialogs.PromptMasterPasswordAsync();
        if (password is null || !IsCurrentUnlock(version)) return false;
        var unlocking = UnlockAsync(password, string.Empty);
        var unlockVersion = LifecycleVersion;
        await unlocking;
        OnPropertyChanged(nameof(IsTableLocked));
        return IsCurrentNormalUnlock(unlockVersion);
    }

    [RelayCommand]
    private Task LogoutAsync() => LockWorkspaceAsync(logout: true, explicitLogout: true);

    public void Navigate(AppRoute route)
    {
        if (!IsUnlocked || !IsSignedIn) return;
        navigation.Navigate(route);
        CurrentRoute = navigation.CurrentRoute;
        OnPropertyChanged(nameof(IsVaultRoute));
        OnPropertyChanged(nameof(IsHashToolRoute));
    }

    public async Task<bool> BeginAddItemAsync()
    {
        if (beginningAddItem || !IsUnlocked || CurrentRoute == AppRoute.ItemEditor) return false;
        beginningAddItem = true;
        try
        {
            if (!IsSignedIn) { await LockWorkspaceAsync(logout: true); return false; }
            if (!IsTableLocked && !IsVaultSessionActive)
            {
                var locking = LockTableAsync(preserveCurrentRoute: true);
                var version = LifecycleVersion;
                await locking;
                if (version != LifecycleVersion) return false;
            }
            if (IsTableLocked && !await UnlockTableAsync())
            {
                if (!IsSignedIn) await LockWorkspaceAsync(logout: true);
                return false;
            }
            if (!IsCurrentNormalUnlock(LifecycleVersion)) return false;
            Navigate(AppRoute.ItemEditor);
            return CurrentRoute == AppRoute.ItemEditor;
        }
        catch (Exception exception) { ShowMappedError(exception); return false; }
        finally { beginningAddItem = false; }
    }

    public async Task<VaultItem?> GetSelectedItemForEditingAsync()
    {
        if (Vault.SelectedItem is not { } selected) return null;
        return await GetItemForEditingAsync(selected.Id);
    }

    public async Task<VaultItem?> GetItemForEditingAsync(Guid itemId)
    {
        var version = LifecycleVersion;
        try
        {
            var item = await flow.GetItemForEditingAsync(itemId, string.Empty);
            return IsCurrentUnlock(version) ? item : null;
        }
        catch (Exception exception)
        {
            if (IsCurrentUnlock(version)) ShowMappedError(exception);
            return null;
        }
    }

    public async Task<bool> SaveItemAsync(VaultItemEditorInput input)
    {
        if (IsSavingItem) return false;
        IsSavingItem = true;
        var version = LifecycleVersion;
        try
        {
            var item = input.ToVaultItem();
            if (input.Id is null) await flow.AddItemAsync(item);
            else await flow.UpdateItemAsync(item);
            if (!IsCurrentUnlock(version)) return false;
            await Vault.RefreshAsync();
            if (!IsCurrentUnlock(version)) return false;
            Navigate(AppRoute.Vault);
            ClearAuthenticationStatus();
            if (input.Id is null && !backupReminderOffered)
            {
                try
                {
                    if ((await flow.GetListItemsAsync()).Count == 1
                        && (await flow.GetDeletedItemsAsync()).Count == 0)
                    {
                        var settings = await flow.GetSettingsAsync();
                        if (!IsCurrentUnlock(version)) return false;
                        backupReminderOffered = true;
                        IsBackupReminderOpen = settings.LastExternalBackupAt is null;
                    }
                }
                catch { /* Saving the item succeeded; a reminder must not turn it into a failure. */ }
            }
            return true;
        }
        catch (Exception exception)
        {
            if (IsCurrentUnlock(version)) ShowMappedError(exception);
            return false;
        }
        finally { IsSavingItem = false; }
    }

    public async Task<VaultGroup?> CreateGroupAsync(string name, string? accentColor = null)
    {
        var version = LifecycleVersion;
        try
        {
            var group = await flow.AddGroupAsync(name, accentColor);
            await Vault.RefreshAsync();
            if (!IsCurrentUnlock(version)) return null;
            StatusMessage = $"Group “{group.Name}” created.";
            StatusTitle = "Group created";
            IsStatusSuccess = true;
            IsStatusOpen = true;
            return group;
        }
        catch (Exception exception) { ShowMappedError(exception); return null; }
    }

    public async Task<bool> UpdateGroupAsync(Guid id, string name, string? accentColor)
    {
        var version = LifecycleVersion;
        try { await flow.UpdateGroupAsync(id, name, accentColor); await Vault.RefreshAsync(); return IsCurrentUnlock(version); }
        catch (Exception exception) { ShowMappedError(exception); return false; }
    }

    public async Task DeleteGroupAsync(Guid id, string name)
    {
        var version = LifecycleVersion;
        var confirmation = await dialogs.ConfirmGroupDeletionAsync(name);
        if (confirmation is null || !IsCurrentUnlock(version)) return;
        try { await flow.DeleteGroupAsync(id, confirmation.Value.Confirmation, confirmation.Value.TotpCode); await Vault.RefreshAsync(); }
        catch (UnauthorizedAccessException exception) { ShowMappedError(exception); }
        catch (Exception exception) { ShowMappedError(exception); }
    }

    public async Task DeleteItemAsync(Guid itemId)
    {
        var version = LifecycleVersion;
        var title = Vault.Items.FirstOrDefault(item => item.Id == itemId)?.Title;
        if (title is null || !await dialogs.ConfirmAsync("Move to Trash", $"Move '{title}' to Trash?", "Move to Trash") || !IsCurrentUnlock(version)) return;
        try
        {
            await flow.DeleteItemAsync(itemId);
            await Vault.RefreshAsync();
            if (!IsCurrentUnlock(version)) return;
            ClearAuthenticationStatus();
        }
        catch (Exception exception)
        {
            ShowMappedError(exception);
        }
    }

    public async Task MoveItemToGroupAsync(Guid itemId, Guid? groupId)
    {
        var version = LifecycleVersion;
        try
        {
            await flow.MoveItemToGroupAsync(itemId, groupId);
            if (!IsCurrentUnlock(version)) return;
            await Vault.RefreshAsync();
        }
        catch (Exception exception) { ShowMappedError(exception); }
    }

    public async Task CopyUsernameAsync(Guid itemId)
    {
        var version = LifecycleVersion;
        try
        {
            var value = await flow.GetUsernameAsync(itemId);
            if (IsCurrentUnlock(version)) await clipboard.CopyAsync(value, () => IsCurrentUnlock(version));
        }
        catch (Exception exception)
        {
            ShowMappedError(exception);
        }
    }

    public async Task RevealPasswordAsync(Guid itemId)
    {
        var version = LifecycleVersion;
        try
        {
            var value = await flow.GetPasswordAsync(itemId, string.Empty);
            if (IsCurrentUnlock(version)) await dialogs.ShowSecretAsync("Password", value, multiline: false);
        }
        catch (Exception exception)
        {
            ShowMappedError(exception);
        }
    }

    public async Task RevealRecoveryCodesAsync(Guid itemId)
    {
        var version = LifecycleVersion;
        try
        {
            var codes = await flow.GetRecoveryCodesAsync(itemId, string.Empty);
            if (!IsCurrentUnlock(version)) return;
            await dialogs.ShowSecretAsync("Recovery codes", string.Join(Environment.NewLine, codes), multiline: true);
        }
        catch (Exception exception)
        {
            ShowMappedError(exception);
        }
    }

    public async Task RevealNotesAsync(Guid itemId)
    {
        var version = LifecycleVersion;
        var item = Vault.Items.FirstOrDefault(candidate => candidate.Id == itemId);
        if (item is null || !item.HasNotes) return;

        var notes = item.Notes;
        if (item.HideNotes || IsTableLocked)
        {
            var fullItem = await GetItemForEditingAsync(itemId);
            if (fullItem is null) return;
            notes = fullItem.Notes;
        }

        try
        {
            if (!IsCurrentUnlock(version)) return;
            await dialogs.ShowSecretAsync("Notes", notes, multiline: true);
        }
        catch (Exception exception)
        {
            ShowMappedError(exception);
        }
    }

    public async Task CopyPasswordAsync(Guid itemId)
    {
        var version = LifecycleVersion;
        try
        {
            var value = await flow.GetPasswordAsync(itemId, string.Empty);
            if (IsCurrentUnlock(version)) await clipboard.CopyAsync(value, () => IsCurrentUnlock(version));
        }
        catch (Exception exception)
        {
            ShowMappedError(exception);
        }
    }

    public async Task ViewPasswordHistoryAsync(Guid itemId)
    {
        var version = LifecycleVersion;
        if (Vault.Items.All(item => item.Id != itemId || !item.HasPassword)) return;
        try
        {
            var history = await flow.GetPasswordHistoryAsync(itemId, string.Empty);
            if (!IsCurrentUnlock(version)) return;
            var text = history.Count == 0
                ? "No previous passwords are stored for this item."
                : string.Join(Environment.NewLine + Environment.NewLine, history.Select(entry =>
                    $"Changed {entry.ChangedAt.ToLocalTime():g}{Environment.NewLine}{entry.Password}"));
            await dialogs.ShowSecretAsync("Password history", text, multiline: true);
        }
        catch (Exception exception)
        {
            ShowMappedError(exception);
        }
    }

    partial void OnFlowStateChanged(AppFlowState value)
    {
        Settings.RefreshBrowserIntegrationStatus();
        OnPropertyChanged(nameof(IsUnlocked));
        OnPropertyChanged(nameof(IsTableLocked));
        OnPropertyChanged(nameof(IsSignedIn));
    }

    partial void OnStatusMessageChanged(string value)
    {
        StatusTitle = "Unable to complete action";
        IsStatusSuccess = false;
    }

    private async Task CompleteUnlockAsync(VaultUnlockResult result)
    {
        var version = LifecycleVersion;
        if (!IsCurrentUnlock(version)) return;
        StatusMessage = result.Message;
        IsStatusOpen = !string.IsNullOrWhiteSpace(result.Message);
        await Vault.RefreshAsync();
    }

    private void ShowMappedError(Exception exception)
    {
        if (exception is OperationCanceledException) return;
        StatusMessage = exception is UnauthorizedAccessException { Message: "The Master Password is incorrect." }
            ? "The Master Password is incorrect. Please try again."
            : errorMapper.Map(exception);
        IsStatusOpen = true;
    }

    private void ClearAuthenticationStatus()
    {
        StatusMessage = string.Empty;
        MasterPasswordError = RecoveryPasswordError = string.Empty;
        IsStatusOpen = false;
    }

    private static string FormatInspection(VaultBackupInspection inspection) =>
        $"{inspection.Format} v{inspection.Version} · {inspection.TotalItemCount:N0} items · " +
        $"{inspection.ActiveItemCount:N0} active · {inspection.TrashItemCount:N0} in Trash";

}
