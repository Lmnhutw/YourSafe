using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using PasswordTool.Core.Services;

namespace PasswordTool.Presentation;

[SupportedOSPlatform("windows")]
public sealed class WindowsHelloProvider : IWindowsHelloProvider
{
    private static readonly CngProvider Passport = new("Microsoft Passport Key Storage Provider");
    private static readonly CngProvider Platform = new("Microsoft Platform Crypto Provider");
    private const string CacheType = "NgcCacheType";
    private const int MandatoryGesture = 1;
    private const int Hardware = 1;
    private const int Software = 2;
    private const int Silent = 0x40;
    private const int Oaep = 4;
    private const int SilentContext = unchecked((int)0x80090022);
    private const int Cancelled = unchecked((int)0x80090036);
    private const int ShareSize = 32;

    public static void VerifyPlatformKey(CngKey key)
    {
        using var provider = key.ProviderHandle;
        if (key.Provider != Platform || key.ExportPolicy != CngExportPolicies.None ||
            NCryptGetProperty(provider, "Impl Type", out var flags, sizeof(int), out var size, 0) != 0 ||
            size != sizeof(int) || (flags & (Hardware | Software)) != Hardware)
            throw new CryptographicException("Hardware key protection could not be verified.");
    }

    public IWindowsHelloSession CreateSession(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User?.Value ?? throw new CryptographicException();
        var name = $"{sid}//YourSafe/Session/{Guid.NewGuid():N}";
        var tpm = CngKey.Create(CngAlgorithm.Rsa, null, Parameters(Platform));
        CngKey? hello = null;
        try
        {
            VerifyPlatformKey(tpm);
            if (!tpm.IsEphemeral) throw new CryptographicException();

            cancellationToken.ThrowIfCancellationRequested();
            var parameters = Parameters(Passport);
            parameters.Parameters.Add(Property(CacheType, MandatoryGesture));
            hello = CngKey.Create(CngAlgorithm.Rsa, name, parameters);
            ValidatePassport(hello);
            cancellationToken.ThrowIfCancellationRequested();
            return new Session(tpm, hello, name, WrapRandomShare(tpm), WrapRandomShare(hello));
        }
        catch
        {
            tpm.Dispose();
            if (hello is not null) DeletePassport(hello);
            throw;
        }
    }

    private static CngKeyCreationParameters Parameters(CngProvider provider) => new()
    {
        Provider = provider,
        KeyUsage = CngKeyUsages.Decryption,
        Parameters = { Property("Length", 2048) }
    };

    private static CngProperty Property(string name, int value) =>
        new(name, BitConverter.GetBytes(value), CngPropertyOptions.None);

    private static void ValidatePassport(CngKey key)
    {
        var policy = key.GetProperty(CacheType, CngPropertyOptions.None).GetValue();
        if (policy is not { Length: sizeof(int) } || BitConverter.ToInt32(policy) != MandatoryGesture ||
            key.ExportPolicy != CngExportPolicies.None || key.KeyUsage != CngKeyUsages.Decryption)
            throw new CryptographicException();
    }

    private static byte[] WrapRandomShare(CngKey key)
    {
        using var publicKey = RSA.Create();
        using var rsa = new RSACng(key);
        publicKey.ImportParameters(rsa.ExportParameters(false));
        var share = RandomNumberGenerator.GetBytes(ShareSize);
        try { return publicKey.Encrypt(share, RSAEncryptionPadding.OaepSHA256); }
        finally { CryptographicOperations.ZeroMemory(share); }
    }

    private sealed class Session(CngKey tpm, CngKey hello, string name, byte[] platformShare, byte[] passportShare)
        : IWindowsHelloSession
    {
        private int disposed;

        public byte[] Unseal(CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
            cancellationToken.ThrowIfCancellationRequested();
            var material = new byte[2 * ShareSize];
            try
            {
                // Reject a silent decrypt both before and after the gesture, including cached consent.
                RequirePrompt();
                using (var key = CngKey.Open(name, Passport))
                {
                    ValidatePassport(key);
                    key.SetProperty(Property("PinCacheIsGestureRequired", MandatoryGesture));
                    cancellationToken.ThrowIfCancellationRequested();
                    Decrypt(key, passportShare, material.AsSpan(0, ShareSize), silent: false);
                }
                cancellationToken.ThrowIfCancellationRequested();
                RequirePrompt();
                Decrypt(tpm, platformShare, material.AsSpan(ShareSize), silent: true);
                cancellationToken.ThrowIfCancellationRequested();
                ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
                var result = new byte[32];
                HKDF.DeriveKey(HashAlgorithmName.SHA256, material, result.AsSpan(), default, "YourSafe/Hello/v1"u8);
                return result;
            }
            finally { CryptographicOperations.ZeroMemory(material); }
        }

        private void RequirePrompt()
        {
            using var probe = CngKey.Open(name, Passport, CngKeyOpenOptions.Silent);
            ValidatePassport(probe);
            Decrypt(probe, passportShare, Span<byte>.Empty, silent: true);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            tpm.Dispose();
            DeletePassport(hello);
        }
    }

    private static void DeletePassport(CngKey key)
    {
        try { key.Delete(); }
        catch (CryptographicException)
        {
            // The unnamed TPM key has already been released. Never reuse this name.
            System.Diagnostics.Trace.TraceWarning("Could not remove the temporary YourSafe Hello key.");
        }
        finally { key.Dispose(); }
    }

    private static void Decrypt(CngKey key, byte[] ciphertext, Span<byte> destination, bool silent)
    {
        using var handle = key.Handle;
        var padding = new OaepInfo { Algorithm = "SHA256" };
        var buffer = new byte[ciphertext.Length];
        try
        {
            var status = NCryptDecrypt(handle, ciphertext, ciphertext.Length, ref padding, buffer,
                buffer.Length, out var count, Oaep | (silent ? Silent : 0));
            if (destination.IsEmpty)
            {
                if (status != SilentContext) throw new CryptographicException();
                return;
            }
            if (status == Cancelled) throw new OperationCanceledException();
            if (status != 0 || count != ShareSize) throw new CryptographicException();
            buffer.AsSpan(0, count).CopyTo(destination);
        }
        finally { CryptographicOperations.ZeroMemory(buffer); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OaepInfo
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string Algorithm;
        public IntPtr Label;
        public int LabelLength;
    }

    [DllImport("ncrypt.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NCryptGetProperty(SafeNCryptProviderHandle provider, string property,
        out int value, int size, out int written, int flags);

    [DllImport("ncrypt.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NCryptDecrypt(SafeNCryptKeyHandle key, [In] byte[] input, int length,
        ref OaepInfo padding, [Out] byte[] output, int capacity, out int written, int flags);
}
