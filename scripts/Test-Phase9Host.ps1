#requires -Version 7.0
<#
.SYNOPSIS
Reports Windows WebAuthn ABI support without prompting for a key or opening a vault.
.DESCRIPTION
This is a preflight only. Neither a successful probe nor a recent SDK qualifies
an authenticator, a relying party, or an offline unlock for release.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$api = 0
if ($IsWindows) {
    if (-not ('YourSafe.Probes.WebAuthn' -as [type])) {
        Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
namespace YourSafe.Probes
{
    public static class WebAuthn
    {
        [DllImport("webauthn.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint WebAuthNGetApiVersionNumber();
    }
}
'@
    }
    try { $api = [YourSafe.Probes.WebAuthn]::WebAuthNGetApiVersionNumber() }
    catch [DllNotFoundException], [EntryPointNotFoundException] { $api = 0 }
}

# Windows SDK webauthn.h: API 4 adds GetAssertionOptions v6 and Assertion
# v3. API 6 adds MakeCredentialOptions v6 (bEnablePrf) for registration.
[pscustomobject]@{
    OperatingSystem = [Environment]::OSVersion.VersionString
    WebAuthnApiVersion = $api
    AssertionPrfFields = $api -ge 4
    RegistrationPrfFields = $api -ge 6
    HardwareMfa = if ($api) { 'Requires device test' } else { 'WebAuthn unavailable' }
    OfflineUnlock = if ($api -ge 6) { 'Requires enrollment and offline restart test' }
                    else { 'Blocked: missing Windows PRF fields' }
}
