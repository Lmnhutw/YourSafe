using PasswordTool.Core.Services;

namespace PasswordTool.Presentation.Tests;

public sealed class SettingsViewModelTests : IDisposable
{
    private const string Password = "a strong master password";
    private const string Replacement = "a replacement master password";
    private readonly string directory = Path.Combine(Path.GetTempPath(), "PasswordTool.Presentation.Tests", Guid.NewGuid().ToString("N"));
    private readonly TotpService totp = new();
    private readonly string currentSecret;
    private readonly VaultService service;
    private readonly VaultOperationRunner runner = new();
    private readonly SettingsViewModel model;

    public SettingsViewModelTests()
    {
        currentSecret = totp.GenerateSecret();
        service = new VaultService(new VaultStorageService(directory), new EncryptionService(), totp);
        service.InitializeNewVault(Password, currentSecret, totp.GetCurrentCode(currentSecret).Code, RecoveryKeyService.Generate(), true);
        model = new SettingsViewModel(new AppFlowCoordinator(service, runner, totp), new UserErrorMapper());
    }

    [Fact]
    public async Task Settings_password_failure_is_field_local_and_corrected_retry_saves()
    {
        model.VaultDurationMinutes = 30;
        var original = File.ReadAllText(service.ConfigPath);

        Assert.False(await model.SaveAsync("incorrect password"));
        Assert.Equal(original, File.ReadAllText(service.ConfigPath));
        Assert.NotEmpty(model.SecuritySettingsPasswordError);
        Assert.False(model.IsStatusOpen);
        Assert.False(model.IsBusy);

        Assert.True(await model.SaveAsync(Password));
        Assert.Empty(model.SecuritySettingsPasswordError);
        Assert.Equal(30, service.SecuritySettings.VaultOpenDurationMinutes);
    }

    [Fact]
    public async Task Password_change_validates_form_and_requires_current_authenticator_code()
    {
        var original = File.ReadAllText(service.ConfigPath);
        Assert.False(await model.ValidateMasterPasswordChangeAsync(Password, "short", "short"));
        Assert.NotEmpty(model.NewMasterPasswordError);
        Assert.Empty(model.CurrentMasterPasswordError);
        Assert.False(await model.ValidateMasterPasswordChangeAsync(Password, Replacement, "mismatch"));
        Assert.NotEmpty(model.ConfirmMasterPasswordError);
        Assert.Empty(model.NewMasterPasswordError);
        Assert.False(await model.ValidateMasterPasswordChangeAsync("incorrect password", Replacement, Replacement));
        Assert.NotEmpty(model.CurrentMasterPasswordError);
        Assert.Empty(model.ConfirmMasterPasswordError);
        Assert.True(await model.ValidateMasterPasswordChangeAsync(Password, Replacement, Replacement));
        Assert.Empty(model.CurrentMasterPasswordError);
        Assert.False((await model.ChangeMasterPasswordAsync(Password, Replacement, string.Empty)).Success);
        Assert.False((await model.ChangeMasterPasswordAsync(Password, Replacement, WrongCode(currentSecret))).Success);
        Assert.False((await model.ChangeMasterPasswordAsync("incorrect password", Replacement, CurrentCode())).Success);
        Assert.Equal(original, File.ReadAllText(service.ConfigPath));

        Assert.True((await model.ChangeMasterPasswordAsync(Password, Replacement, CurrentCode())).Success);
        Assert.True(service.ValidateMasterPassword(Replacement));
        Assert.False(service.ValidateMasterPassword(Password));
    }

    [Fact]
    public async Task Authenticator_requires_current_credentials_and_verifies_only_the_latest_setup()
    {
        var original = File.ReadAllText(service.ConfigPath);

        var invalidPassword = await model.AuthorizeAuthenticatorChangeAsync("incorrect password", CurrentCode());
        Assert.False(invalidPassword.Result.Success);
        Assert.Null(invalidPassword.Setup);
        var invalidOtp = await model.AuthorizeAuthenticatorChangeAsync(Password, WrongCode(currentSecret));
        Assert.False(invalidOtp.Result.Success);
        Assert.Null(invalidOtp.Setup);

        var authorized = await model.AuthorizeAuthenticatorChangeAsync(Password, CurrentCode());
        Assert.True(authorized.Result.Success);
        var initialSetup = Assert.IsType<AuthenticatorSetup>(authorized.Setup);
        var refreshed = Assert.IsType<AuthenticatorSetup>(await model.RefreshAuthenticatorChangeAsync(initialSetup));
        Assert.NotEqual(initialSetup.SecretBase32, refreshed.SecretBase32);
        Assert.False(await model.ResetAuthenticatorAsync(initialSetup, totp.GetCurrentCode(initialSetup.SecretBase32).Code));
        Assert.False(await model.ResetAuthenticatorAsync(refreshed, WrongCode(refreshed.SecretBase32)));
        Assert.NotEmpty(model.AuthenticatorCodeError);
        Assert.Equal(original, File.ReadAllText(service.ConfigPath));

        Assert.True(await model.ResetAuthenticatorAsync(refreshed, totp.GetCurrentCode(refreshed.SecretBase32).Code));
        Assert.Empty(model.AuthenticatorCodeError);
        Assert.NotEqual(original, File.ReadAllText(service.ConfigPath));
        Assert.False(await model.ResetAuthenticatorAsync(refreshed, totp.GetCurrentCode(refreshed.SecretBase32).Code));
        Assert.True((await model.AuthorizeAuthenticatorChangeAsync(Password, totp.GetCurrentCode(refreshed.SecretBase32).Code)).Result.Success);
    }

    [Fact]
    public async Task Authenticator_setup_is_revoked_by_cancel_or_credential_change()
    {
        var authorized = await model.AuthorizeAuthenticatorChangeAsync(Password, totp.GetCurrentCode(currentSecret, DateTimeOffset.UtcNow.AddSeconds(-30)).Code);
        var firstSetup = Assert.IsType<AuthenticatorSetup>(authorized.Setup);
        model.CancelAuthenticatorChange();
        Assert.Null(await model.RefreshAuthenticatorChangeAsync(firstSetup));
        Assert.False(await model.ResetAuthenticatorAsync(firstSetup, totp.GetCurrentCode(firstSetup.SecretBase32).Code));

        authorized = await model.AuthorizeAuthenticatorChangeAsync(Password, CurrentCode());
        var secondSetup = Assert.IsType<AuthenticatorSetup>(authorized.Setup);
        Assert.True((await model.ChangeMasterPasswordAsync(Password, Replacement, totp.GetCurrentCode(currentSecret, DateTimeOffset.UtcNow.AddSeconds(30)).Code)).Success);
        Assert.False(await model.ResetAuthenticatorAsync(secondSetup, totp.GetCurrentCode(secondSetup.SecretBase32).Code));
    }

    private string CurrentCode() => totp.GetCurrentCode(currentSecret).Code;

    private string WrongCode(string secret) => Enumerable.Range(0, 10)
        .Select(value => value.ToString("D6")).First(code => !totp.VerifyCode(secret, code));

    public void Dispose()
    {
        service.Dispose();
        runner.Dispose();
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }
}
