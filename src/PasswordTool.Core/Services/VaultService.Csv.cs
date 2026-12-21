using System.Security.Cryptography;
using System.Text;
using PasswordTool.Core.Models;

namespace PasswordTool.Core.Services;

public sealed partial class VaultService
{
    public int CountOtpOnly()
    {
        EnsureOpen();
        return vaultData!.Items.Count(i => !i.IsDeleted && i.Password.Length == 0 && i.GetTotpConfiguration() is not null);
    }

    public void ExportCsv(string path, string password, bool includeTotp = false, Func<bool>? current = null)
    {
        void Check()
        {
            EnsureOpen();
            if (current?.Invoke() == false) throw new OperationCanceledException();
        }
        Check();
        if (!path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Choose a CSV file.");
        var config = storageService.LoadConfig();
        byte[] verification = [];
        try
        {
            if (!MatchesSession(config) || !TryVerifyCurrentMasterPassword(password, config, out verification))
                throw new UnauthorizedAccessException();
        }
        finally { CryptographicOperations.ZeroMemory(verification); }

        static string Quote(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
        static string UriFor(VaultItem i)
        {
            var label = (i.TotpIssuer.Length > 0 ? Uri.EscapeDataString(i.TotpIssuer) + ":" : "") +
                Uri.EscapeDataString(i.TotpAccountName.Length > 0 ? i.TotpAccountName : i.Title);
            return $"otpauth://totp/{label}?secret={Uri.EscapeDataString(i.TotpSecretBase32)}&issuer={Uri.EscapeDataString(i.TotpIssuer)}" +
                $"&algorithm={i.TotpAlgorithm.ToString().ToUpperInvariant()}&digits={i.TotpDigits}&period={i.TotpPeriod}";
        }

        Check();
        var temporary = Path.GetFullPath(path) + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var writer = new StreamWriter(new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None), new UTF8Encoding(false)))
            {
                writer.WriteLine("name,username,password,url,notes,totp");
                foreach (var item in vaultData!.Items)
                {
                    Check();
                    if (item.IsDeleted) continue;
                    var otp = includeTotp && item.GetTotpConfiguration() is not null ? UriFor(item) : "";
                    if (item.Password.Length == 0 && otp.Length == 0) continue;
                    writer.WriteLine(string.Join(",", new[] { item.Title, item.Username, item.Password, item.Url, item.Notes, otp }.Select(Quote)));
                }
            }
            Check();
            File.Move(temporary, path);
        }
        finally { File.Delete(temporary); }
    }
}
