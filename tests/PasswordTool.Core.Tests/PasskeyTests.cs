using System.Security.Cryptography;
using PasswordTool.Core.Models;
using PasswordTool.Core.Services;
using YourSafe.Testing;

namespace PasswordTool.Core.Tests;

public sealed class PasskeyTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("YourSafe-Passkey-");
    private const string Password = "YourSafe synthetic test vault";
    private readonly TotpService totp = new();
    private readonly TestAuthenticator provider = new();
    private readonly string secret;
    private readonly VaultStorageService store;

    public PasskeyTests()
    {
        secret = totp.GenerateSecret();
        store = new VaultStorageService(root.FullName);
    }

    public void Dispose()
    {
        provider.Dispose();
        root.Delete(true);
    }

    private sealed class Device : IDeviceKeyProvider
    {
        private readonly byte[] shareKey = RandomNumberGenerator.GetBytes(32);
        public string Seal(byte[] share) => new EncryptionService().EncryptKey(share, shareKey, "test");
        public byte[] Unseal(string slot) => new EncryptionService().DecryptKey(slot, shareKey, "test");
    }

    private VaultService Open(IDeviceKeyProvider? device = null) => new(store, new EncryptionService(), totp, device: device);
    private string Code => totp.GetCurrentCode(secret).Code;

    private VaultService.KeyEntry Register(VaultService vault, TestAuthenticator authenticator, string otp)
    {
        var attempt = vault.AuthorizeKeyChange(authenticator, Password, otp);
        var creation = new PasskeyCeremony(true);
        var registration = authenticator.Create(creation.ClientData, new byte[32], true, true, default);
        var entry = VaultService.NewKey(attempt, "Test key", true, true, creation, registration);
        var proof = new PasskeyCeremony(false);
        using var assertion = authenticator.Get(proof.ClientData, entry.Credential, true, null, default);
        vault.RegisterKey(authenticator, attempt, entry, proof, assertion, default);
        return entry;
    }

    private void Enable(VaultService vault, VaultService.KeyEntry entry)
    {
        var attempt = vault.AuthorizeKeyChange(provider, Password, Code);
        var salt = RandomNumberGenerator.GetBytes(32);
        var a = new PasskeyCeremony(false);
        var b = new PasskeyCeremony(false);
        using var first = provider.Get(a.ClientData, entry.Credential, true, salt, default);
        using var second = provider.Get(b.ClientData, entry.Credential, true, salt, default);
        vault.EnableOffline(provider, attempt, entry.Id, salt, a, first, b, second, default);
    }

    private void Login(VaultService vault, Guid id, bool offline, TestAuthenticator? other = null)
    {
        var authenticator = other ?? provider;
        var attempt = vault.BeginKeySignIn(authenticator);
        var entry = attempt.Before.Entries.Single(e => e.Id == id);
        var challenge = new PasskeyCeremony(false);
        using var result = authenticator.Get(challenge.ClientData, entry.Credential, true, entry.Salt, default);
        vault.CompleteKeySignIn(authenticator, attempt, id, challenge, result, offline ? "" : Password, "", offline, default);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Fresh_service_opens_existing_vault_only_with_registered_key_and_original_device(bool protectedVault)
    {
        var device = protectedVault ? new Device() : null;
        VaultService.KeyEntry key;
        byte[] before;
        byte[] payload;
        using (var vault = Open(device))
        {
            vault.InitializeNewVault(Password, secret, Code, RecoveryKeyService.Generate(), true);
            vault.AddItem(new VaultItem { Title = "Synthetic item", Password = "sample" });
            before = File.ReadAllBytes(store.ConfigPath);
            payload = File.ReadAllBytes(store.VaultPath);
            key = Register(vault, provider, Code);
        }
        using (var vault = Open(device))
        {
            Assert.Throws<UnauthorizedAccessException>(() => Login(vault, key.Id, true));
            Login(vault, key.Id, false);
            Enable(vault, key);
        }
        if (protectedVault)
        {
            using var wrong = Open(new Device());
            Assert.ThrowsAny<CryptographicException>(() => Login(wrong, key.Id, true));
            Assert.False(wrong.IsVaultUnlocked);
        }
        using (var vault = Open(device))
        {
            provider.WrongPrf = true;
            Assert.ThrowsAny<CryptographicException>(() => Login(vault, key.Id, true));
            Assert.False(vault.IsVaultUnlocked);
            provider.WrongPrf = false;
            Login(vault, key.Id, true);
            Assert.Equal("Synthetic item", Assert.Single(vault.GetItems()).Title);
            Assert.Throws<UnauthorizedAccessException>(() => vault.AuthorizeKeyChange(provider, Password, "invalid"));
            Assert.Throws<UnauthorizedAccessException>(() => vault.AuthorizeKeyChange(provider, "wrong", Code));
            Assert.Throws<UnauthorizedAccessException>(() => vault.ExportCsv(Path.Combine(root.FullName, "blocked.csv"), "wrong"));
            var attempt = vault.AuthorizeKeyChange(provider, Password, Code);
            vault.ChangeKey(provider, attempt, key.Id, PasskeyChange.Remove, "", default);
            Assert.Empty(vault.ListPasskeys(provider));
        }
        Assert.Equal(before, File.ReadAllBytes(store.ConfigPath));
        Assert.Equal(payload, File.ReadAllBytes(store.VaultPath));
        using var fallback = Open(device);
        Assert.Empty(fallback.ListPasskeys(provider));
        Assert.True(fallback.UnlockWithMasterPassword(Password).Success);
        Assert.True(fallback.VerifyTotpForSession(Code));
    }

    [Fact]
    public void Backup_key_remains_usable_and_tampered_policy_is_rejected()
    {
        using var backup = new TestAuthenticator();
        VaultService.KeyEntry primary, spare;
        using (var vault = Open())
        {
            vault.InitializeNewVault(Password, secret, Code, RecoveryKeyService.Generate(), true);
            primary = Register(vault, provider, Code);
        }
        using (var vault = Open())
        {
            Login(vault, primary.Id, false);
            spare = Register(vault, backup, Code);
            Assert.Equal(2, vault.ListPasskeys(backup).Length);
        }
        using var fresh = Open();
        Login(fresh, spare.Id, false, backup);
        var change = fresh.AuthorizeKeyChange(backup, Password, Code);
        fresh.ChangeKey(backup, change, primary.Id, PasskeyChange.Remove, "", default);
        Assert.Equal(spare.Id, Assert.Single(fresh.ListPasskeys(backup)).Id);
        fresh.ClearSession();
        var file = Path.Combine(root.FullName, ".passkeys");
        var json = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(File.ReadAllText(file)));
        store.SavePasskeys(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(json.Replace("Test key", "Other key"))));
        Assert.ThrowsAny<CryptographicException>(() => Login(fresh, spare.Id, false, backup));
        Assert.False(fresh.IsVaultUnlocked);
    }

    [Fact]
    public void PasskeyQualification_Trial_checks_the_offline_slot_once_without_changing_the_session()
    {
        VaultService.KeyEntry key;
        using (var initial = Open())
        {
            initial.InitializeNewVault(Password, secret, Code, RecoveryKeyService.Generate(), true);
            key = Register(initial, provider, Code);
        }
        using var vault = Open();
        Login(vault, key.Id, false);
        Enable(vault, key);
        var path = Path.Combine(root.FullName, ".passkeys");
        var before = File.ReadAllBytes(path);
        var session = (vault.MutationVersion, vault.LoginExpiresAt, vault.VaultExpiresAt);
        var trial = vault.BeginKeyTrial(provider, key.Id);
        Assert.NotNull(trial.Salt);
        using var result = provider.Get(trial.Proof.ClientData, trial.Credential, trial.External, trial.Salt, default);
        vault.VerifyKeyTrial(provider, trial, result, default);
        Assert.Throws<CryptographicException>(() => vault.VerifyKeyTrial(provider, trial, result, default));

        provider.WrongPrf = true;
        var next = vault.BeginKeyTrial(provider, key.Id);
        using var wrong = provider.Get(next.Proof.ClientData, next.Credential, next.External, next.Salt, default);
        Assert.ThrowsAny<CryptographicException>(() => vault.VerifyKeyTrial(provider, next, wrong, default));
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(session, (vault.MutationVersion, vault.LoginExpiresAt, vault.VaultExpiresAt));
        Assert.True(vault.IsVaultUnlocked);
    }

    [Fact]
    public void PasskeyQualification_Revocation_invalidates_an_outstanding_response_in_another_instance()
    {
        VaultService.KeyEntry key;
        using (var initial = Open())
        {
            initial.InitializeNewVault(Password, secret, Code, RecoveryKeyService.Generate(), true);
            key = Register(initial, provider, Code);
        }
        using var pending = Open();
        var attempt = pending.BeginKeySignIn(provider);
        var proof = new PasskeyCeremony(false);
        using var signed = provider.Get(proof.ClientData, key.Credential, true, null, default);
        using (var admin = Open())
        {
            Login(admin, key.Id, false);
            var authorization = admin.AuthorizeKeyChange(provider, Password, Code);
            admin.ChangeKey(provider, authorization, key.Id, PasskeyChange.Remove, "", default);
        }
        Assert.Throws<OperationCanceledException>(() => pending.CompleteKeySignIn(
            provider, attempt, key.Id, proof, signed, Password, "", false, default));
        Assert.False(pending.IsVaultUnlocked);
        Assert.False(pending.IsSignInSessionActive);
        Assert.Empty(pending.ListPasskeys(provider));
    }

    [Fact]
    public void PasskeyQualification_Independent_restore_does_not_inherit_the_original_offline_key()
    {
        const string passphrase = "correct backup horse battery staple";
        const string newPassword = "restored synthetic vault password";
        var backup = Path.Combine(root.FullName, "backup.json");
        VaultService.KeyEntry key;
        using (var source = Open())
        {
            source.InitializeNewVault(Password, secret, Code, RecoveryKeyService.Generate(), true);
            source.AddItem(new VaultItem { Title = "Restore marker", Password = "sample" });
            key = Register(source, provider, Code);
        }
        using (var source = Open())
        {
            Login(source, key.Id, false);
            Enable(source, key);
        }
        using (var source = Open())
        {
            Login(source, key.Id, true);
            source.CreateExternalBackupFile(backup, passphrase, Code);
        }
        var other = new VaultStorageService(Path.Combine(root.FullName, "restored"));
        var newSecret = totp.GenerateSecret();
        using (var restored = new VaultService(other, new EncryptionService(), totp))
        {
            var json = File.ReadAllText(backup);
            var preview = restored.InspectBackupJson(json, passphrase);
            restored.RecoverFromBackup(new VaultRecoveryRequest
            {
                BackupJson = json, PreviewSourceId = preview.SourceId, BackupPassphrase = passphrase,
                NewMasterPassword = newPassword, NewTotpSecretBase32 = newSecret,
                TotpConfirmationCode = totp.GetCurrentCode(newSecret).Code,
                RecoveryKey = RecoveryKeyService.Generate(), RecoveryKeySaved = true
            });
            Assert.Empty(restored.ListPasskeys(provider));
        }
        File.Copy(Path.Combine(root.FullName, ".passkeys"), Path.Combine(other.AppDirectory, ".passkeys"));
        using var fresh = new VaultService(other, new EncryptionService(), totp);
        Assert.Empty(fresh.ListPasskeys(provider));
        Assert.True(fresh.UnlockWithMasterPassword(newPassword).Success);
        Assert.True(fresh.VerifyTotpForSession(totp.GetCurrentCode(newSecret).Code));
        Assert.Equal("Restore marker", Assert.Single(fresh.GetItems()).Title);
        Assert.Empty(fresh.ListPasskeys(provider));
    }

    [Fact]
    public void Assertion_is_single_use_and_requires_presence_verification_origin_and_current_challenge()
    {
        var create = new PasskeyCeremony(true);
        var result = provider.Create(create.ClientData, [], false, false, default);
        var key = create.ReadPublicKey(result);
        var proof = new PasskeyCeremony(false);
        using var signed = provider.Get(proof.ClientData, result.CredentialId, false, null, default);
        proof.Verify(signed, result.CredentialId, key);
        Assert.Throws<CryptographicException>(() => proof.Verify(signed, result.CredentialId, key));
        Assert.Throws<CryptographicException>(() => new PasskeyCeremony(false).Verify(signed, result.CredentialId, key));
        foreach (byte flags in new byte[] { 1, 4, 5 })
        {
            provider.Flags = flags;
            provider.WrongRp = flags == 5;
            var challenge = new PasskeyCeremony(false);
            using var invalid = provider.Get(challenge.ClientData, result.CredentialId, false, null, default);
            Assert.Throws<CryptographicException>(() => challenge.Verify(invalid, result.CredentialId, key));
        }
    }
}
