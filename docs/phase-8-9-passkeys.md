# YourSafe · Desktop passkeys and security keys

Phase 8 adds native Windows passkey enrollment and sign-in. Phase 9 extends it to external authenticators and optional offline unlock. The separate phase-8-review.md covers browser test infrastructure. YourSafe does not supply website credentials as a passkey provider.

## Sign-in policy

| Choice | Master Password | Local Authenticator code |
|---|---|---|
| Existing sign-in | Required | Required |
| Registered MFA key | Required | Required unless explicitly replaced for this key |
| Offline-enabled key and compatible Windows host | Not required | Required unless explicitly replaced for this key |
| Windows Hello session unlock | Existing rules | Existing rules |

The key path always requests user verification. A key that cannot provide verification is not eligible. This implementation targets discoverable ES256 credentials. An external authenticator selection is not hardware attestation. Names appear on the sign-in screen, so use nonsensitive labels. A preference only selects the initial method. A failed or canceled operation never silently retries another one.

## Security boundaries

The native client supplies the whole client data including a random challenge and a reserved local RP (vault.yoursafe.invalid). No browser or pipe may supply an RP, client data, proof or a choice of key. The application trusts Windows and the current user session. A local RP is not exclusive proof of a signed executable. Review this trust boundary and RP compatibility on supported Windows versions before release.

Enrollment requires the current password, a fresh TOTP and a separate signed challenge after creation. The native call runs outside the vault runner. Core verifies the enrolled credential ID, RP hash, flags, challenge-bound signature, vault identity, operation lifetime and local index. The app only accepts a verified credential for its own operation. Canceled registration can leave a credential on the authenticator. Remove it through its manager if necessary.

The .passkeys file is separate from .config and .storage. Windows DPAPI CurrentUser protects the file and a key derived from the vault key authenticates the index. Changing credential identity invalidates the index. A restored vault or a different Windows profile should enroll afresh. Existing v1–v5 readers stay unchanged. Key registration is limited to v4/v5 with recovery configured. The password and OTP path remains independent. Removing a local entry does not erase a credential on a device or revoke copies of an older index or backup. Protect historical copies. There is no external monotonic rollback counter.

Offline enrollment uses two independently signed PRF evaluations and verifies a local wrap/unwrap before commit. TPM-bound vaults still require the original device share. No raw PRF result, PIN or password is persisted. A changed or missing TPM needs the existing recovery process. Backup credentials are separate from recovery keys. Existing export, OTP change and backup policies remain in force. VerifyTotpForSensitiveAction is a session check in this codebase. Key administration explicitly requires fresh password and TOTP verification.

In Settings, select a registered key and choose **Test this key** to verify a fresh assertion. For a passwordless key the app also unwraps and compares the vault key, then clears the temporary copy. This action does not change the sign-in policy or extend the session. Security Check warns when only one key has passwordless enabled, even if other keys are registered for MFA.

## Qualification

Release defaults remain off. YOURSAFE_PASSKEYS_VERIFIED controls the native flow and YOURSAFE_OFFLINE_KEYS_VERIFIED separately permits PRF unlock. Neither changes Hello or TPM release decisions. Debug requires the explicit isolated launcher below. Run only in a Windows test account with disposable data and test keys. Never reset a physical authenticator or clear the TPM.

1. Run pwsh -File scripts/Test-Phase9Host.ps1. The current enrollment path needs Windows WebAuthn API 6 or newer for PRF. The presence of the fields alone cannot qualify any device.
2. Build Debug x64. Run pwsh -File scripts/Start-PasskeyQualification.ps1 and keep the resume command. Create a synthetic vault, store the test recovery key separately and add a recognizable fake item. Test a second profile with -WithTpm on a provisioned test machine. The app uses a separate named test key. Keep this profile and test key until recovery checks finish.
3. In Settings register a platform credential, then a separate external key. Check the confirmation prompt, rename, preference, replacement of the sign-in code, and password fallback after canceling. Verify that the correct key is required. Try an incorrect key, cancel, unplug, lock Windows during a prompt, and let a prompt expire. There must be no open session. Verify that the test instance does not accept browser requests.
4. On a supported machine enable passwordless, complete both prompts, close the app and restart Windows offline. Use the same resume command. Open the fake item without a Master Password. Check both OTP policies. Repeat with a second registered key and no primary key. Verify removal, password plus OTP fallback and that CSV export still needs the password.
5. Test backup restoration in an independent empty profile. Recheck after restart. Do not move a live vault or remove real hardware keys. Check keyboard focus, screen reader labels, scaling, dark/light and contrast modes. Record only OS build, API version, key model/firmware, transport and outcome. Never collect credential IDs, codes, passwords or PRF values.
6. Retain the compatible build and verified backup before rollback. Disable offline unlock or remove local credentials after checking password + OTP. Older builds ignore the sidecar. Clean up only the test credentials and isolated Windows profile after qualification.

## Local qualification record

Working tree based on 1720d0a. Do not enable release flags based on this record.

| Check | Outcome | Limits |
|---|---|---|
| Windows 10 build 19045 | WebAuthn API 2 | No PRF fields for this implementation. MFA still needs a device test. |
| WinUI Debug x64 | Built, zero warnings and errors | No physical key proof |
| WinUI isolated profile on Windows 10 | Signed in to a synthetic vault, navigated to Settings, selected Register passkey, canceled at Master Password, and verified no .passkeys file was created | No hardware prompt, no enrollment. The Debug process exited separately from the installed YourSafe instance. |
| Core, earlier run | 346 passed | Synthetic ES256 assertions and PRF, simulated v5 device, fresh service instance rather than OS restart |
| Presentation, earlier run | 257 passed, 2 skipped | Interactive Windows Hello and physical TPM checks skipped |
| Settings key trial and follow-up cases | Build only | Key trial, cancellation, independent restore, revocation during sign-in, timeout and concurrent prompts still need execution. The rerun was limited to Chrome smoke. |
| Extension typecheck, contract, worker, popup and campaign self-checks | Passed before the desktop changes | Does not prove installed extension E2E |
| Debug NativeHost and published single-file pipe check | Passed | Pipe peer checks only |
| Headless Chrome DOM fixture | 42 checks passed and popup checks passed in Light, Dark and forced colors after rebuilding the fixture | An earlier run reported targetChanged. A diagnostic rerun passed before the fixture change, so the original cause remains unconfirmed. The fixture now waits for a paint before filling and checks that negative cases actually reached the username mutation. No production guard or retry behavior changed. |

Local TRX reports are in .tmp/phase9-validation. Physical enrollment, cancellation, restart, offline read and real TPM checks are deferred. Independent restore, accessibility and installed extension E2E still need qualification. The Chrome smoke fixture uses a synthetic worker and never opens a vault. Test sign-in and sensitive actions separately. No physical device verification is inferred from an automated pass.

References: [Windows WebAuthn SDK](https://github.com/microsoft/webauthn/blob/master/webauthn.h) and [WebAuthn Level 3](https://www.w3.org/TR/webauthn-3/).
