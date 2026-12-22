#:project ../src/PasswordTool.Core/PasswordTool.Core.csproj
#:property PublishAot=false
using System.Diagnostics;
using PasswordTool.Core.Models;
using PasswordTool.Core.Services;

const string password = "Synthetic journal test password";
const string seed = "JBSWY3DPEHPK3PXP";
var totp = new TotpService();
string Code() => totp.GetCurrentCode(seed).Code;
var stages = new[] { "staged", "verified", "config-replaced", "vault-replaced" };
if (args is ["--child", var id, var checkpoint] && Guid.TryParseExact(id, "N", out _) && stages.Contains(checkpoint))
{
    var dir = Path.Combine(Path.GetTempPath(), "YourSafe-Recovery-" + id);
    if (!Directory.Exists(dir) || Directory.EnumerateFileSystemEntries(dir).Any()) return 1;
    var storage = new VaultStorageService(dir, stage => { if (stage == checkpoint) Environment.Exit(73); });
    using var vault = new VaultService(storage, new EncryptionService(), totp);
    var group = new VaultGroup { Name = "Journal" };
    var json = new VaultBackupService().CreateBackup(
        [new VaultItem { Title = "Canary", Password = "Synthetic", GroupId = group.Id }],
        password, DateTimeOffset.UtcNow, [group]);
    vault.RecoverFromBackup(new VaultRecoveryRequest
    {
        BackupJson = json, BackupPassphrase = password, NewMasterPassword = password,
        PreviewSourceId = vault.InspectBackupJson(json, password).SourceId,
        NewTotpSecretBase32 = seed, TotpConfirmationCode = Code(),
        RecoveryKey = RecoveryKeyService.Generate(), RecoveryKeySaved = true
    });
    return 1;
}

foreach (var stage in stages)
{
    var token = Guid.NewGuid().ToString("N");
    var root = Path.Combine(Path.GetTempPath(), "YourSafe-Recovery-" + token);
    if (Directory.Exists(root)) return 1;
    Directory.CreateDirectory(root);
    try
    {
        var start = new ProcessStartInfo(Environment.ProcessPath ?? throw new InvalidOperationException())
            { UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
        start.ArgumentList.Add("--child");
        start.ArgumentList.Add(token);
        start.ArgumentList.Add(stage);
        using var child = Process.Start(start) ?? throw new InvalidOperationException();
        child.WaitForExit();
        if (child.ExitCode != 73) throw new IOException($"Failed to interrupt {stage}.");
        for (int restart = 0; restart < 2; restart++)
        {
            var storage = new VaultStorageService(root);
            if (storage.HasPartialStorage || File.Exists(Path.Combine(root, ".state-transaction")))
                throw new IOException($"Incomplete recovery after {stage}.");
            if (stage is "staged" or "verified")
            {
                if (storage.IsInitialized) throw new IOException("Unexpected commit.");
                continue;
            }
            using var vault = new VaultService(storage, new EncryptionService(), totp);
            if (!vault.UnlockWithMasterPassword(password).Success || !vault.VerifyTotpForSession(Code()))
                throw new IOException($"Authentication failed after {stage}.");
            var item = vault.GetItems().Single();
            if (item.Title != "Canary" || item.GroupId != vault.GetGroups().Single().Id ||
                vault.GetPassword(item.Id, "") != "Synthetic") throw new IOException("Incorrect restored data.");
        }
        Console.WriteLine($"PASS: {stage}, two reopens");
    }
    finally { Directory.Delete(root, recursive: true); }
}
return 0;
