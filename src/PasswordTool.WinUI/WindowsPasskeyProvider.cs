using System.Runtime.InteropServices;
using System.Security.Cryptography;
using PasswordTool.Core.Services;

namespace PasswordTool_WinUI;

// x64 Windows SDK webauthn.h. Only access result members covered by dwVersion.
// All native calls are synchronous and every input pointer stays pinned until return.
internal sealed unsafe class WindowsPasskeyProvider(nint window) : IPasskeyProvider
{
    private const string Dll = "webauthn.dll";
    private const int Required = 1, Platform = 1, CrossPlatform = 2;
    private static readonly byte[] Entropy = "YourSafe/local-passkeys/1"u8.ToArray();
    public byte[] Protect(byte[] bytes) => ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser);
    public byte[] Unprotect(byte[] bytes) => ProtectedData.Unprotect(bytes, Entropy, DataProtectionScope.CurrentUser);

    public static uint Api
    {
        get
        {
            try { return WebAuthNGetApiVersionNumber(); }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return 0; }
        }
    }

    public bool SupportsPrf => Api >= 6;

    public PasskeyRegistration Create(byte[] clientData, byte[] userId, bool external, bool requestPrf, CancellationToken token)
    {
        Marshal.ThrowExceptionForHR(WebAuthNGetCancellationId(out var cancel));
        using var registration = CancelOnRequest(token, cancel);
        fixed (byte* json = clientData, uid = userId)
        fixed (char* rpId = PasskeyRelyingParty.Id, title = "YourSafe", label = "Local vault", type = "public-key", hash = "SHA-256")
        {
            var rp = new RelyingParty { Version = 1, Id = rpId, Name = title };
            var user = new User { Version = 1, IdSize = userId.Length, Id = uid, Name = label, DisplayName = label };
            var algorithm = new Algorithm { Version = 1, Type = type, Value = -7 };
            var algorithms = new Items { Count = 1, Pointer = &algorithm };
            var client = new Client { Version = 1, DataSize = clientData.Length, Data = json, Hash = hash };
            var prf = requestPrf && SupportsPrf;
            var options = new MakeOptions
            {
                Version = prf ? 6 : 3, Timeout = 60000, Attachment = external ? CrossPlatform : Platform,
                Resident = 1, Verification = Required, Attestation = 1, Cancellation = &cancel, EnablePrf = prf ? 1 : 0
            };
            token.ThrowIfCancellationRequested();
            Marshal.ThrowExceptionForHR(WebAuthNAuthenticatorMakeCredential(window, &rp, &user, &algorithms, &client, &options, out var result));
            try
            {
                token.ThrowIfCancellationRequested();
                if (result == null || result->Version < 1) throw new CryptographicException();
                return new(result->Id.Copy(1023), result->Data.Copy(16384));
            }
            finally { WebAuthNFreeCredentialAttestation(result); }
        }
    }

    public PasskeyAssertion Get(byte[] clientData, byte[] credentialId, bool external, byte[]? salt, CancellationToken token)
    {
        if (salt != null && (!SupportsPrf || salt.Length != 32)) throw new PlatformNotSupportedException();
        Marshal.ThrowExceptionForHR(WebAuthNGetCancellationId(out var cancel));
        using var registration = CancelOnRequest(token, cancel);
        fixed (byte* json = clientData, id = credentialId, input = salt)
        fixed (char* rpId = PasskeyRelyingParty.Id, type = "public-key", hash = "SHA-256")
        {
            var credential = new Credential { Version = 1, IdSize = credentialId.Length, Id = id, Type = type };
            var client = new Client { Version = 1, DataSize = clientData.Length, Data = json, Hash = hash };
            var values = new Salts { First = new Blob(input, salt?.Length ?? 0) };
            var salts = new SaltValues { Global = &values };
            var options = new GetOptions
            {
                Version = salt == null ? 4 : 6, Timeout = 60000, Attachment = external ? CrossPlatform : Platform,
                Verification = Required, Cancellation = &cancel,
                Credentials = new Items { Count = 1, Pointer = &credential }, Prf = salt == null ? null : &salts
            };
            token.ThrowIfCancellationRequested();
            Marshal.ThrowExceptionForHR(WebAuthNAuthenticatorGetAssertion(window, rpId, &client, &options, out var result));
            try
            {
                token.ThrowIfCancellationRequested();
                if (result == null || result->Version < 1) throw new CryptographicException();
                var prf = salt != null && result->Version >= 3 ? result->Prf : null;
                return new(new Blob(result->Credential.Id, result->Credential.IdSize).Copy(1023), new Blob(result->Data, result->DataSize).Copy(16384),
                    result->Signature.Copy(256), prf == null ? null : prf->First.Copy(32));
            }
            finally { WebAuthNFreeAssertion(result); }
        }
    }

    private static CancellationTokenRegistration CancelOnRequest(CancellationToken token, Guid id) =>
        token.Register(() => WebAuthNCancelCurrentOperation(in id));

    private struct Blob(byte* data, int length)
    {
        public int Size = length;
        public byte* Data = data;
        public byte[] Copy(int max) => Size > 0 && Size <= max && Data != null
            ? new ReadOnlySpan<byte>(Data, Size).ToArray() : throw new CryptographicException();
    }

#pragma warning disable CS0649 // Native outputs and reserved zero-initialized fields.
    private struct Items { public int Count; public void* Pointer; }
    private struct RelyingParty { public int Version; public char* Id, Name, Icon; }
    private struct User { public int Version, IdSize; public byte* Id; public char* Name, Icon, DisplayName; }
    private struct Algorithm { public int Version; public char* Type; public int Value; }
    private struct Client { public int Version, DataSize; public byte* Data; public char* Hash; }
    private struct Credential { public int Version, IdSize; public byte* Id; public char* Type; }
    private struct Salts { public Blob First, Second; }
    private struct SaltValues { public Salts* Global; public Items PerCredential; }
    private struct MakeOptions
    {
        public int Version, Timeout;
        public Items Credentials, Extensions;
        public int Attachment, Resident, Verification, Attestation, Flags;
        public Guid* Cancellation;
        public void* Exclude;
        public int Enterprise, LargeBlob, PreferResident, PrivateMode, EnablePrf;
    }
    private struct GetOptions
    {
        public int Version, Timeout;
        public Items Credentials, Extensions;
        public int Attachment, Verification, Flags;
        public void* AppId, IsAppId;
        public Guid* Cancellation;
        public void* Allow;
        public int Operation, BlobSize;
        public byte* LargeBlob;
        public SaltValues* Prf;
    }
    private struct Attestation
    {
        public int Version;
        public char* Format;
        public Blob Data, Statement;
        public int DecodeType;
        public void* Decoded;
        public Blob Object, Id;
    }
    private struct Assertion
    {
        public int Version, DataSize;
        public byte* Data;
        public Blob Signature;
        public Credential Credential;
        public Blob UserId;
        public Items Extensions;
        public Blob LargeBlob;
        public int Status;
        public Salts* Prf;
    }
#pragma warning restore CS0649

    [DllImport(Dll, ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint WebAuthNGetApiVersionNumber();
    [DllImport(Dll, ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WebAuthNGetCancellationId(out Guid id);
    [DllImport(Dll, ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WebAuthNCancelCurrentOperation(in Guid id);
    [DllImport(Dll, ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WebAuthNAuthenticatorMakeCredential(nint window, RelyingParty* rp, User* user, Items* parameters,
        Client* client, MakeOptions* options, out Attestation* attestation);
    [DllImport(Dll, ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void WebAuthNFreeCredentialAttestation(Attestation* attestation);
    [DllImport(Dll, ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WebAuthNAuthenticatorGetAssertion(nint window, char* rp, Client* client,
        GetOptions* options, out Assertion* assertion);
    [DllImport(Dll, ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void WebAuthNFreeAssertion(Assertion* assertion);
}
