using System.Security.Cryptography;
using System.Text.Json;
using PasswordTool.Core.Models;
using OtpNet;

namespace PasswordTool.Core.Services;

public sealed partial class VaultService
{
    private string? sessionIdentity;
    private readonly HashSet<(string Seed, long Step)> usedCodes = [];

    // Keep the original deadline even after a wall-clock correction. TOTP uses UTC separately.
    private static Func<DateTimeOffset> CreateDeadlineClock()
    {
        var start = DateTimeOffset.UtcNow;
        var ticks = Environment.TickCount64;
        return () => start.AddMilliseconds(Environment.TickCount64 - ticks);
    }

    private static string Identity(AppConfig config) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new { config.Version, config.DeviceSlot, config.CredentialRevision, config.MasterKeySlot,
            config.RecoveryKeySlot, config.SaltBase64, config.KdfAlgorithm, config.KdfIterations,
            config.KdfMemorySizeKb, config.KdfParallelism, config.KeySizeBytes, config.EncryptedTotpSecret })));

    private bool MatchesSession(AppConfig config)
    {
        if (sessionIdentity == Identity(config)) return true;
        ClearSession();
        return false;
    }

    // The desktop serializes credential operations. Keep replay state across logout, never the seed.
    private bool ConsumeCode(string secret, string code) => ConsumeCode(secret, code, out _);

    private bool ConsumeCode(string secret, string code, out (string Seed, long Step) reservation)
    {
        reservation = default;
        var bytes = Base32Encoding.ToBytes(secret);
        try
        {
            var now = DateTimeOffset.UtcNow;
            var normalized = code?.Trim() ?? "";
            if (normalized.Length != 6 || !normalized.All(char.IsAsciiDigit) ||
                !new Totp(bytes).VerifyTotp(now.UtcDateTime, normalized, out var step, new VerificationWindow(1, 1)))
                return false;
            var seed = Convert.ToHexString(SHA256.HashData(bytes));
            lock (usedCodes)
            {
                usedCodes.RemoveWhere(entry => entry.Step < now.ToUnixTimeSeconds() / 30 - 1);
                reservation = (seed, step);
                return usedCodes.Add(reservation);
            }
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
