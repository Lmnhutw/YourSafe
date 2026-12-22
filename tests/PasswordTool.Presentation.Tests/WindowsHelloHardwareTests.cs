using System.Security.Cryptography;

namespace PasswordTool.Presentation.Tests;

public sealed class WindowsHelloHardwareTests
{
#if DEBUG
    private sealed class TpmFactAttribute : FactAttribute
    {
        public TpmFactAttribute()
        {
            if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("YOURSAFE_TEST_TPM") != "1")
                Skip = "Requires explicit TPM opt-in in a disposable Windows profile.";
        }
    }

    [TpmFact]
    public void DeviceKeyReopensWithHardwareProtection()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.NotNull(PasswordTool_WinUI.PlatformDeviceKey.TryCreate());
        PasswordTool_WinUI.PlatformDeviceKey.VerifyIsolatedDevice();
    }
#endif
    // Explicit opt-in only. This test creates a unique Passport key and displays real Hello prompts.
    private sealed class InteractiveHelloFactAttribute : FactAttribute
    {
        public InteractiveHelloFactAttribute()
        {
            if (!OperatingSystem.IsWindows() || !Environment.UserInteractive ||
                Environment.GetEnvironmentVariable("YOURSAFE_TEST_INTERACTIVE_HELLO") != "1")
                Skip = "Requires a test Windows account with Hello, a TPM and explicit interactive opt-in.";
        }
    }

    [InteractiveHelloFact]
    public void Hardware_requires_fresh_consent_and_returns_the_same_session_key_twice()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using var session = new WindowsHelloProvider().CreateSession(CancellationToken.None);
        var first = session.Unseal(CancellationToken.None);
        try
        {
            Assert.Equal(32, first.Length);
            var second = session.Unseal(CancellationToken.None);
            try { Assert.True(CryptographicOperations.FixedTimeEquals(first, second)); }
            finally { CryptographicOperations.ZeroMemory(second); }
        }
        finally { CryptographicOperations.ZeroMemory(first); }

        session.Dispose();
        Assert.Throws<ObjectDisposedException>(() => session.Unseal(CancellationToken.None));
    }
}
