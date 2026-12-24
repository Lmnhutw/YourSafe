using System.Buffers.Binary;
using System.Formats.Cbor;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PasswordTool.Core.Services;

// The trusted local Windows client constructs clientDataJSON, never the extension.
// This reserved RP has no web origin and is not a credential for a website.
public static class PasskeyRelyingParty
{
    public const string Id = "vault.yoursafe.invalid";
}

public sealed record PasskeyRegistration(byte[] CredentialId, byte[] AuthenticatorData);
public sealed record PasskeyAssertion(byte[] CredentialId, byte[] AuthenticatorData, byte[] Signature, byte[]? Prf) : IDisposable
{
    public void Dispose()
    {
        if (Prf is not null) CryptographicOperations.ZeroMemory(Prf);
    }
}

public interface IPasskeyProvider
{
    bool SupportsPrf { get; }
    PasskeyRegistration Create(byte[] clientData, byte[] userId, bool external, bool requestPrf, CancellationToken token);
    PasskeyAssertion Get(byte[] clientData, byte[] credentialId, bool external, byte[]? salt, CancellationToken token);
    byte[] Protect(byte[] bytes);
    byte[] Unprotect(byte[] bytes);
}

internal sealed class PasskeyCeremony(bool registration)
{
    private static readonly byte[] RpHash = SHA256.HashData(Encoding.UTF8.GetBytes(PasskeyRelyingParty.Id));
    private readonly byte[] client = JsonSerializer.SerializeToUtf8Bytes(new
    {
        type = registration ? "webauthn.create" : "webauthn.get",
        challenge = System.Buffers.Text.Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32)),
        origin = "https://" + PasskeyRelyingParty.Id,
        crossOrigin = false
    });
    private int used;
    public byte[] ClientData => client.ToArray();

    private void Validate(byte[] data, bool create)
    {
        if (Interlocked.Exchange(ref used, 1) != 0 || create != registration ||
            data.Length is < 37 or > 16384 || !data.AsSpan(0, 32).SequenceEqual(RpHash))
            throw new CryptographicException();
        var flags = data[32];
        // UP and UV required. Reject backup state without eligibility and unexpected AT.
        if ((flags & 5) != 5 || (flags & 0x18) == 0x10 || ((flags & 0x40) != 0) != create)
            throw new CryptographicException();
    }

    public byte[] ReadPublicKey(PasskeyRegistration result)
    {
        var data = result.AuthenticatorData;
        Validate(data, true);
        var id = result.CredentialId;
        if (id.Length is < 1 or > 1023 || data.Length <= 55 + id.Length ||
            BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(53)) != id.Length ||
            !data.AsSpan(55, id.Length).SequenceEqual(id)) throw new CryptographicException();

        // Only ES256 / EC2 / P-256 is offered. Registration is not trusted until
        // the new key signs a second independent challenge.
        var reader = new CborReader(data.AsMemory(55 + id.Length), CborConformanceMode.Strict, allowMultipleRootLevelValues: true);
        if (reader.ReadStartMap() != 5) throw new CryptographicException();
        byte[]? x = null, y = null;
        for (var i = 0; i < 5; i++)
        {
            switch (reader.ReadInt32())
            {
                case 1 when reader.ReadInt32() == 2: break;
                case 3 when reader.ReadInt32() == -7: break;
                case -1 when reader.ReadInt32() == 1: break;
                case -2: x = reader.ReadByteString(); break;
                case -3: y = reader.ReadByteString(); break;
                default: throw new CryptographicException();
            }
        }
        reader.ReadEndMap();
        if ((data[32] & 128) != 0) reader.SkipValue();
        if (reader.BytesRemaining != 0 || x?.Length != 32 || y?.Length != 32)
            throw new CryptographicException();
        using var key = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = x, Y = y } });
        return key.ExportSubjectPublicKeyInfo();
    }

    public void Verify(PasskeyAssertion result, byte[] expectedId, byte[] publicKey)
    {
        Validate(result.AuthenticatorData, false);
        if (!result.CredentialId.AsSpan().SequenceEqual(expectedId)) throw new CryptographicException();
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(publicKey, out var read);
        byte[] signed = [.. result.AuthenticatorData, .. SHA256.HashData(client)];
        if (read != publicKey.Length || !key.VerifyData(signed, result.Signature, HashAlgorithmName.SHA256,
                DSASignatureFormat.Rfc3279DerSequence)) throw new CryptographicException();
    }
}
