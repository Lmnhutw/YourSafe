#:project ../src/PasswordTool.Core/PasswordTool.Core.csproj
#:property PublishAot=false

using System.Diagnostics;
using PasswordTool.Core.Models;
using PasswordTool.Core.Services;

if (!OperatingSystem.IsWindows()) return 1;
const int interrupted = 73;
if (args is ["--child", var id] && Guid.TryParseExact(id, "N", out _))
{
    var directory = Path.Combine(Path.GetTempPath(), "YourSafe-Csv-" + id);
    if (!Directory.Exists(directory) || Directory.EnumerateFileSystemEntries(directory).Any()) return 1;
    var totp = new TotpService();
    var secret = totp.GenerateSecret();
    var password = Guid.NewGuid().ToString("N");
    using var vault = new VaultService(new VaultStorageService(directory), new EncryptionService(), totp);
    vault.InitializeNewVault(password, secret, totp.GetCurrentCode(secret).Code, RecoveryKeyService.Generate(), true);
    vault.AddItem(new VaultItem { Title = "Synthetic", Password = "csv-canary", Notes = new string('x', 16000) });
    vault.AddItem(new VaultItem { Title = "Second", Password = "csv-canary" });
    var checks = 0;
    vault.ExportCsv(Path.Combine(directory, "export.csv"), password, current: () =>
    {
        // The fifth check follows the writer flush and precedes clearing the Windows delete disposition.
        if (++checks == 5)
        {
            _ = Directory.GetFiles(directory, "export.csv.*.tmp").Single();
            Environment.Exit(interrupted);
        }
        return true;
    });
    return 1;
}

var token = Guid.NewGuid().ToString("N");
var root = Path.Combine(Path.GetTempPath(), "YourSafe-Csv-" + token);
if (Directory.Exists(root)) return 1;
Directory.CreateDirectory(root);
try
{
    var start = new ProcessStartInfo(Environment.ProcessPath ?? throw new InvalidOperationException())
    {
        UseShellExecute = false, CreateNoWindow = true
    };
    if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        start.ArgumentList.Add(typeof(Program).Assembly.Location);
    start.ArgumentList.Add("--child");
    start.ArgumentList.Add(token);
    using var child = Process.Start(start) ?? throw new InvalidOperationException();
    child.WaitForExit();
    if (child.ExitCode != interrupted || Directory.EnumerateFiles(root, "export.csv*").Any())
        throw new IOException("CSV interruption test failed.");
    Console.WriteLine("PASS: abrupt process exit after flush left no export or temporary CSV.");
    return 0;
}
finally
{
    Directory.Delete(root, recursive: true);
}
