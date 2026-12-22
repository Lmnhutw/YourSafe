# Windows release operations

## Automatic GitHub Releases from tags

For an unsigned app-only test prerelease without store extension IDs, push a tag such as `v0.1.1-test`. This uses `scripts/Publish-WindowsTestRelease.ps1`, omits browser autofill registration, and uploads an installer, ZIP, checksum, and explicit test status. It does not claim production release qualification.

`.github/workflows/windows-release.yml` builds and publishes a GitHub Release when a tag matching `v<major>.<minor>.<patch>` is pushed, for example `v1.0.0`. Commit and push the workflow before creating a tag, so the tagged commit includes it:

Browser integration is optional and does not block an app release. The workflow uses Chrome Web Store ID `lnlgmfdopjjjnjlepnpoohdfgfboheoh` unless the repository's `CHROME_EXTENSION_ID` Actions variable overrides it. Chrome and Brave share that ID. Set `EDGE_EXTENSION_ID` only when an actual Edge store ID is available; missing IDs omit the corresponding manifest and installer registration. Every supplied ID is validated; development/test IDs are not release configuration.

```powershell
git tag -a v1.0.0 -m "YourSafe 1.0.0"
git push origin v1.0.0
```

Use a new version for each release. The Windows runner installs .NET 10 and Inno Setup, runs the existing release pipeline checks, publishes the app, requires an installer EXE, and qualifies the artifacts before uploading the installer, portable ZIP, checksums, manifest, and signing status to GitHub Releases. Build or qualification failures stop publication. Users download `YourSafe-setup.exe` from the repository's Releases page.

Pushing a matching version tag triggers this automatic distribution flow. Ordinary branch pushes do not publish a Windows release. Inno Setup is installed on the disposable GitHub runner; the controlled-machine instructions below still apply to local releases. The workflow uses the built-in `GITHUB_TOKEN` with `contents: write`; no personal token is required. Repository or organization policy must permit Actions to create releases.

Protect the `windows-production` environment with required reviewers and restricted release tags. Keep signing inputs out of `windows-test`. Production requires environment variables configured as Actions variables `PASSWORDTOOL_SIGN_CERT_THUMBPRINT` and `PASSWORDTOOL_SIGN_TIMESTAMP_URL`, plus environment secrets `PASSWORDTOOL_SIGN_PFX_BASE64` and `PASSWORDTOOL_SIGN_CERT_PASSWORD`. Use this path only if the issuer permits an exportable signing key on a disposable hosted runner. Hardware-backed or managed signing needs a separate integration. Missing configuration blocks production publication.

The workflow audits NuGet dependencies, verifies the approved signer, generates a CycloneDX inventory of resolved NuGet packages and attests the installer, ZIP and inventory. The inventory excludes native tools and browser packages. Silent setup, same-version repair and removal run on the disposable runner. A real upgrade from an earlier version, downgrade rejection, interactive checks and hardware validation still need separate evidence.

## Release boundary

This is the only supported release-publish path for `PasswordTool.WinUI`:

```powershell
pwsh .\scripts\Publish-WindowsRelease.ps1 -Version 1.0.0 -ChromeExtensionId $chromeStoreId -EdgeExtensionId $edgeStoreId
```

It targets `win-x64` and uses the repository's .NET 10 release properties: self-contained, single-file, non-trimmed, deterministic publish with embedded debug information and no separate symbol files. Output is staged under `artifacts\releases\.staging` and finalized only as `artifacts\releases\<version>`. An existing version directory is always rejected rather than overwritten.

The release script publishes `PasswordTool.WinUI` and the standalone `PasswordTool.NativeHost`; it does not publish `PasswordTool.Api`, test projects, source files, or local user data. Both executables are self-contained. The WinUI payload includes the Windows App SDK runtime content for first-run extraction. Before archiving, the script rejects source files, logs, certificates, database files, and the vault paths `.config`, `.storage`, `.trusted-unlock`, and `.snapshots`. It also rejects missing or empty files, output outside its configured staging root, and payloads above the configured size limit.

Supply actual Chrome/Edge store extension IDs only for browsers being enabled. Malformed, known placeholder and development IDs are rejected; omitted IDs do not prevent desktop use. `YourSafe.NativeHost.exe` remains a required transport executable; per-browser Native Messaging manifests are optional and validated whenever present. Both executables are signed when signing is configured and independently qualified. The installer registers the production host in HKCU32 only when the corresponding manifest is installed, and removes only registration values still owned by that installation. The portable ZIP never changes the registry. See [browser integration instructions](../browser-extension/README.md) for development scripts and the separate Chrome/Edge manual E2E checklist.

The resulting directory contains:

- `publish\` — the validated self-contained application payload.
- `YourSafe-<version>-win-x64.zip` — the portable distribution archive.
- `checksums.sha256` — SHA-256 entries for the application payload and every ZIP/installer distribution artifact.
- `release-manifest.json` — public version, artifact name, SHA-256, and manual-update release notes only.
- `release-status.txt` — `UNSIGNED` developer/test status or `SIGNED` only after signing and verification succeed.

No vault, password, password history, TOTP secret, recovery code, key, backup passphrase, trusted-unlock token, snapshot, or local storage location is packaged, signed, checksummed, or serialized by this flow.

## Release qualification

Qualification is a separate, read-only step over a finalized release directory. Generate a new version with the publish command above, then run:

```powershell
pwsh .\scripts\Invoke-ReleaseQualification.ps1 -ReleaseDirectory .\artifacts\releases\1.0.0
```

The command does not trust the publish script's success output and does not write into the release directory. It independently:

- verifies the finalized versioned directory shape, unpackaged self-contained WinUI release contract, required payload, ZIP, checksums, manifest, and status file;
- compares every portable ZIP entry byte-for-byte with the validated `publish\` payload;
- recalculates every declared SHA-256 value and rejects missing, extra, duplicate, modified, or undeclared payload/distribution files;
- accepts only the public manifest fields `version`, `artifacts` (`fileName` and `sha256`), and `releaseNotes`;
- rejects API/test/source content, vault files and paths, logs, certificates, keys, likely secret material, links, and reparse points;
- verifies that `PasswordTool.Api` remains excluded and that the only allowed HTTP client in the Windows app sources belongs to the GitHub release check. The guard still checks for updater, telemetry, and logging code and for the `%LocalAppData%\PasswordTool` vault path;
- checks the Inno Setup template's per-user x64 identity, publisher field, upgrade identity, install location, payload source, Start Menu entry, and non-deletion contract.

A successful command means the automated artifact and source-contract checks passed. Read every status field and limitation in the result:

- `UNSIGNED_DEVELOPER_TEST_ONLY` is valid only for local developer/test evaluation. It is not a signed-release pass.
- `SIGNED_AND_TIMESTAMP_VERIFIED` is emitted only after independent `signtool verify /pa /all /tw /v` verification and a valid Authenticode timestamp certificate check succeed for every executable artifact.
- `MANUAL_QUALIFICATION_REQUIRED` means no installer was available to qualify. It is not an installer pass.
- `STATIC_CONTRACT_PASSED_MANUAL_SMOKE_REQUIRED` means the installer artifact and template passed static checks, but real install/upgrade/uninstall behavior still requires the controlled-machine smoke tests below.
- `ReleaseReadiness` remains `NOT_ESTABLISHED_UNTIL_REQUIRED_MANUAL_CHECKS_COMPLETE`. Do not infer production readiness from an automated script result alone.

Run the focused script checks before qualifying an artifact:

```powershell
pwsh .\scripts\Test-ReleasePipeline.ps1
pwsh .\scripts\Test-ReleaseQualification.ps1
```

## Installer

`installer\PasswordTool.iss` is a standard Inno Setup template. The local release script compiles it only if `ISCC.exe` is already available on the controlled release machine; it does not download an installer compiler. If the compiler is absent, the ZIP remains the supported reproducible developer artifact and the template is the explicit installer handoff. The GitHub Actions workflow installs Inno Setup on its disposable runner and requires an installer before publication.

When compiled, the installer is per-user and x64 scoped. It installs the validated release payload to `%LocalAppData%\Programs\YourSafe`, creates a `YourSafe` Start Menu entry, and keeps the same Inno Setup application identifier for in-place upgrades. It does not request administrator privileges.

Vault data remains in `%LocalAppData%\PasswordTool` outside the install directory. The installer and uninstaller leave profile data alone. On the first launch after upgrading, both installed and portable builds remove the obsolete `.trusted-unlock` file for the current user. If blocked, close older builds and relaunch to retry. The application never uses the file for authentication.

The installer records its executable path for **Settings → Startup**. The app writes the current user's startup entry when the user enables the option. When upgrading in place, also check that the startup choice is preserved. In a disposable Windows account, verify sign-in with the option on and off, including disabling YourSafe in Windows Startup Apps. Uninstall should remove an entry pointing to that installation and preserve the test vault.

When `ISCC.exe` is available and an installer is produced, qualification verifies the static installer contract and that the installer is the only file in `installer\`, is declared in both the checksums and public manifest, and is signed/timestamp-verified when the release claims `SIGNED`. On the controlled release machine, also perform a clean per-user install, launch from the Start Menu, upgrade over the prior approved version, and uninstall. Confirm throughout that `%LocalAppData%\PasswordTool` is neither the installation directory nor created, bundled, migrated, exposed, or removed by the installer.

When `ISCC.exe` is unavailable during a local release, do not report installer qualification as passed. Record the emitted `MANUAL_QUALIFICATION_REQUIRED` limitation and repeat installer build plus qualification on a controlled release machine where Inno Setup is already installed.

## Signing on a controlled release machine

Ordinary development does not require signing. With no signing environment variables, `-SigningMode Auto` produces a deliberately labeled unsigned developer/test release. `-SigningMode Required` fails if credentials or the toolchain are incomplete. `-SigningMode Disabled` is an explicit unsigned mode.

Use one of these certificate inputs, never both:

- `PASSWORDTOOL_SIGN_CERT_THUMBPRINT` — 40-hex-character thumbprint for a certificate available to the controlled release machine.
- `PASSWORDTOOL_SIGN_CERT_PATH` and `PASSWORDTOOL_SIGN_CERT_PASSWORD` — absolute path to a `.pfx`/`.p12` and its secure process environment value.

Also set:

- `PASSWORDTOOL_SIGN_TIMESTAMP_URL` — an approved HTTPS RFC 3161 timestamp service.
- `PASSWORDTOOL_SIGN_TOOL_PATH` — optional absolute path to `signtool.exe`; otherwise the script discovers `signtool.exe` from the installed Windows SDK.

Do not commit a certificate, private key, password, timestamp credential, token, a populated environment file, or a command line containing a real secret. Supply them only through the controlled release process's secure environment. Requested certificate paths must exist and be `.pfx`/`.p12`; signing targets are constrained to the staged release directory. The script signs application and installer executables, then runs `signtool verify /pa /tw`. Any unavailable tool, signing failure, verification failure, or timestamp verification failure stops the release rather than claiming it is signed.

Example, with secret values supplied by the release environment rather than pasted into source:

```powershell
$env:PASSWORDTOOL_SIGN_CERT_THUMBPRINT = '<40-hex-thumbprint>'
$env:PASSWORDTOOL_SIGN_TIMESTAMP_URL = 'https://<approved-timestamp-service>'
pwsh .\scripts\Publish-WindowsRelease.ps1 -Version 1.0.0 -ChromeExtensionId $chromeStoreId -EdgeExtensionId $edgeStoreId -SigningMode Required
```

## Verify a received release

Verify the checksum file from the release directory:

```powershell
Get-Content .\artifacts\releases\1.0.0\checksums.sha256 | ForEach-Object {
    $hash, $relativePath = $_ -split ' \*', 2
    $actual = (Get-FileHash (Join-Path .\artifacts\releases\1.0.0 $relativePath) -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $hash) { throw "Checksum mismatch: $relativePath" }
}
```

For a signed executable, verify its Authenticode signature and timestamp:

```powershell
signtool verify /pa /tw .\artifacts\releases\1.0.0\publish\YourSafe.exe
```

Verify the installer too when one was produced. A successful verification is the only basis for describing the release as signed.

Inspect the public manifest directly:

```powershell
Get-Content .\artifacts\releases\1.0.0\release-manifest.json -Raw | ConvertFrom-Json | Format-List
```

It may contain only the release version, distribution artifact names and SHA-256 values, and public release-notes text or URL. It must not contain certificate paths, credentials, machine paths, signing configuration, environment values, vault metadata, or other private fields. Match each manifest SHA-256 to the corresponding entry in `checksums.sha256` and to a fresh `Get-FileHash` result.

## Manual updates

The Windows app reads its version from the assembly version stamped by the release build. **Settings → YourSafe updates** checks GitHub's latest published release on demand. Users can opt in to daily checks while the app is open. The check makes a request for public release metadata, compares versions locally, and offers only a newer version with a published Windows package. It never downloads or runs an installer in the app.

Users can open the GitHub release page, review `release-status.txt`, verify the installer or portable ZIP, and install it manually. Normal installer upgrades keep `%LocalAppData%\PasswordTool` intact. The installer checks the registered per-user version. Manual ZIP extraction cannot enforce this check.

## Controlled-machine manual smoke checklist

Perform these checks against the exact qualified artifact. Record failures and unavailable tooling/environment steps as limitations; never convert a skipped or blocked check into a pass.

- **First launch:** Start with no YourSafe vault files, create a vault, and confirm no network access is required.
- **Existing-vault unlock:** Launch against a protected test vault at `%LocalAppData%\PasswordTool` and unlock with its Master Password.
- **Lock/relock:** Exercise manual lock and the fixed vault deadline, then unlock again and confirm sensitive state was cleared while locked. Activity must not extend either deadline.
- **Session authorization** — Verify that sign-in requires Master Password + TOTP and the Master Password can reopen the vault during that five-hour login. Check that Hello starts disabled.
- **Windows Hello and TPM** — Use a disposable v4 vault and a test Windows account with Hello and a TPM. Enable from Settings with both factors. Require an interactive gesture at enrollment and on two consecutive unlocks, including immediately after a previous success. Cancel a prompt and confirm the vault stays locked. Lock Windows or sign out during a prompt and reject late results. Test manual lock, timeout, Windows lock, and retained login deadline. Check that restart, expiry and credential rotation revoke Hello. Verify cleanup of the session Passport key on normal exit. Repeat on a machine without usable TPM protection and with Hello unavailable. The password path must remain usable. Block release of Hello if any silent probe succeeds or hardware verification cannot be demonstrated.
- **Interactive hardware test** — In a dedicated test account with Windows Hello configured, set `YOURSAFE_TEST_INTERACTIVE_HELLO=1` for the test process and run `dotnet test tests/PasswordTool.Presentation.Tests --filter FullyQualifiedName~WindowsHelloHardwareTests`. This creates a disposable pair of keys, checks silent refusal around each decryption and compares two independently unsealed keys. Confirm that Windows asks for consent twice. The test uses no vault. Leave the variable unset for unattended runs.
- **Manual lock:** Verify Lock keeps the app open and clears decrypted vault state. It shows Unlock Vault during a valid Login and Login after expiration.
- **Backup verification:** Export an encrypted backup to an external test path and complete authenticated verification with the separate backup passphrase; confirm no passphrase or plaintext secrets appear in release files or logs.
- **Security Check:** Run the local Security Check against known weak/reused/old test entries, edit through the protected workflow, and confirm the rescan updates without displaying password values.
- **Offline launch:** Disconnect networking before launch and exercise unlock plus normal vault use. Confirm no update, telemetry, cloud, account, API, or other network prompt/dependency appears.
- **Upgrade preserves vault data:** Install the prior approved version, create a disposable test vault, upgrade using the candidate installer, and confirm the same `%LocalAppData%\PasswordTool` vault unlocks unchanged.
- **Uninstall preserves vault data:** Uninstall the application and confirm `%LocalAppData%\PasswordTool` and its test vault remain. Reinstall and confirm the preserved test vault still unlocks.

Use disposable qualification data, never a real user vault. These scenarios validate the qualified behavior; they do not change the vault format, KDF, encrypted backup/recovery, password lifecycle, or Security Check rules.

## Release operator checklist

1. Run `pwsh .\scripts\Test-ReleasePipeline.ps1` and `pwsh .\scripts\Test-ReleaseQualification.ps1`.
2. Run the solution verification sequence from the root README/task requirements.
3. Choose a new numeric `major.minor.patch` version that does not already exist under `artifacts\releases`.
4. Set signing inputs only on the controlled release machine, or intentionally create an unsigned developer/test release.
5. Run `Publish-WindowsRelease.ps1`; do not manually copy files into its staging/output directory.
6. Run `Invoke-ReleaseQualification.ps1` against the newly finalized version directory.
7. Inspect the reported signing/installer status and every limitation. Independently verify checksums, the public manifest, Authenticode signatures, and timestamps.
8. Complete and record every applicable controlled-machine smoke scenario above. Unavailable tools and blocked environment checks remain explicit limitations, never passes.
9. Publish only when distribution is authorized. Pushing a matching version tag triggers the automatic GitHub publication described above; local build and qualification commands do not upload a release.
