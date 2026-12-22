using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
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
        path = Path.GetFullPath(path);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var stream = CreatePrivateCsv(temporary);
        var published = false;
        try
        {
            using (stream)
            {
                // Keep the temporary file pending deletion until all rows and the final session check pass.
                if (OperatingSystem.IsWindows()) SetCsvDeletion(stream.SafeFileHandle, true);
                using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
                writer.WriteLine("name,username,password,url,notes,totp");
                foreach (var item in vaultData!.Items)
                {
                    Check();
                    if (item.IsDeleted) continue;
                    var otp = includeTotp && item.GetTotpConfiguration() is not null ? UriFor(item) : "";
                    if (item.Password.Length == 0 && otp.Length == 0) continue;
                    writer.WriteLine(string.Join(",", new[] { item.Title, item.Username, item.Password, item.Url, item.Notes, otp }.Select(Quote)));
                }
                writer.Flush();
                Check();
                if (OperatingSystem.IsWindows()) SetCsvDeletion(stream.SafeFileHandle, false);
            }
            Check();
            File.Move(temporary, path);
            published = true;
        }
        finally { if (!published) File.Delete(temporary); }
    }

    private static FileStream CreatePrivateCsv(string path)
    {
        if (!OperatingSystem.IsWindows())
            return new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            });

        using var identity = WindowsIdentity.GetCurrent();
        var acl = new FileSecurity();
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        acl.AddAccessRule(new FileSystemAccessRule(identity.User ?? throw new UnauthorizedAccessException(),
            FileSystemRights.FullControl, AccessControlType.Allow));
        return new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Write | FileSystemRights.Delete, FileShare.None, 4096,
            FileOptions.None, acl);
    }

    private static void SetCsvDeletion(SafeFileHandle handle, bool delete)
    {
        const int fileDispositionInfo = 4;
        byte disposition = delete ? (byte)1 : (byte)0;
        if (!SetFileInformationByHandle(handle, fileDispositionInfo, ref disposition, sizeof(byte)))
            throw new IOException("Cannot protect the temporary CSV file.", Marshal.GetLastWin32Error());
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int infoClass, ref byte info, uint size);
}
