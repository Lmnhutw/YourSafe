using System.Formats.Cbor;
using System.Security.Cryptography;
using System.Text;
using PasswordTool.Core.Services;

namespace YourSafe.Testing;

// Synthetic device. Uses real ES256 signatures, never opens the Windows authenticator.
internal sealed class TestAuthenticator : IPasskeyProvider, IDisposable
{
    private readonly ECDsa signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly byte[] credential = RandomNumberGenerator.GetBytes(32);
    private readonly byte[] secret = RandomNumberGenerator.GetBytes(32);
    public bool SupportsPrf { get; set; } = true;
    public byte Flags { get; set; } = 5;
    public bool WrongRp { get; set; }
    public bool WrongPrf { get; set; }
    public Action? DuringPrompt { get; set; }
    public byte[] Protect(byte[] bytes) => bytes;
    public byte[] Unprotect(byte[] bytes) => bytes;
    private byte[] Header(byte flags) =>
        [.. SHA256.HashData(Encoding.UTF8.GetBytes(WrongRp ? "other.invalid" : PasskeyRelyingParty.Id)), flags, 0, 0, 0, 0];

    public PasskeyRegistration Create(byte[] clientData, byte[] userId, bool external, bool requestPrf, CancellationToken token)
    {
        var q = signing.ExportParameters(false).Q;
        var writer = new CborWriter();
        writer.WriteStartMap(5);
        writer.WriteInt32(1); writer.WriteInt32(2);
        writer.WriteInt32(3); writer.WriteInt32(-7);
        writer.WriteInt32(-1); writer.WriteInt32(1);
        writer.WriteInt32(-2); writer.WriteByteString(q.X!);
        writer.WriteInt32(-3); writer.WriteByteString(q.Y!);
        writer.WriteEndMap();
        return new(credential.ToArray(), [.. Header(0x45), .. new byte[16], 0, 32, .. credential, .. writer.Encode()]);
    }

    public PasskeyAssertion Get(byte[] clientData, byte[] credentialId, bool external, byte[]? salt, CancellationToken token)
    {
        DuringPrompt?.Invoke();
        var data = Header(Flags);
        byte[] signed = [.. data, .. SHA256.HashData(clientData)];
        return new(credential.ToArray(), data,
            signing.SignData(signed, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence),
            salt == null ? null : WrongPrf ? RandomNumberGenerator.GetBytes(32) : HMACSHA256.HashData(secret, salt));
    }

    public void Dispose()
    {
        signing.Dispose();
        CryptographicOperations.ZeroMemory(secret);
    }
}
