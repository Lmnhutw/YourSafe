# YourSafe Phase 6 release checks

Use disposable Windows profiles and synthetic accounts only. Record Windows version, TPM model, app build, observed outcome and any errors without recording passwords, OTP seeds, device shares or Recovery Keys.

## Independent release decisions

Release excludes session Hello and device enrollment by default. Define YOURSAFE_HELLO_VERIFIED and YOURSAFE_TPM_VERIFIED independently only after each corresponding hardware matrix passes. A build without device support cannot open a protected vault with its Master Password. Keep a compatible build and a verified independent encrypted backup before opting in. Avoid using a Debug build on a production profile.

## Session and memory

- Sign in with both factors. Lock and reopen with Hello. Cancel prompts, change credentials, switch users, suspend and resume, then restart Windows. Confirm fresh sign-in after expiry or process exit. Confirm the five-hour limit survives repeated unlocks and wall clock changes.
- Replace both files while locked with another test vault using the same password. Both unlock methods must require fresh sign-in.
- Lock while editing, copying, approving autofill, choosing a file and waiting on hardware. Confirm editors close, owned clipboard data clears, newer clipboard content survives and stale requests cannot complete. Inspect references to synthetic canaries after lock. Managed strings and external clipboard history cannot be guaranteed erased.
- OTP replay tracking is local to the running VaultService. Test current and adjacent time steps. Restarting the process clears this state.

## Device and recovery

Run the two hardware tests separately from a disposable Windows profile. Use a Debug build of the Presentation tests. Set YOURSAFE_TEST_TPM=1 only for DeviceKeyReopensWithHardwareProtection. It checks the provider flags, non-exportability and OAEP round trip, then creates a uniquely named test key, reopens it and attempts deletion in finally. Check for an orphaned YourSafe.Test key after an interrupted run. Set YOURSAFE_TEST_INTERACTIVE_HELLO=1 only for Hardware_requires_fresh_consent_and_returns_the_same_session_key_twice and respond to the two Windows prompts. Unset both variables after testing. Neither test qualifies cross-machine recovery or restart behavior by itself.

- Test two Windows machines with distinct TPMs and a third without a usable TPM. Verify the platform provider, persistent non-exportable RSA key, OAEP SHA-256 and reopening after restart. Test key loss on a disposable machine. Never clear a real user's TPM.
- Verify new protected enrollment, explicit v4 upgrade, password change, recovery reset, fresh authentication, snapshot rejection and cancellation. Verify an old snapshot still has its original protection. TPM binding cannot defend a running unlocked process against malware with equivalent access.
- Copy only .config and .storage to the second machine. Password login must fail. On an empty installation select the source .config next to .storage, enter the original Recovery Key and set up new credentials. Require explicit consent for standard protection. Compare both source files byte for byte after success, wrong key, missing or mismatched file, interrupted write and cancellation. Retry launch after interruption.
- Separately restore a .yoursafe and legacy .json v1 with their backup passwords. Verify supported item fields, counts, trash and group behavior. The v1 backup is item-based. An independent backup does not require the original device.
- Export CSV with TOTP off, on, then off again. Validate skipped counts, digits, algorithm and period. Reject stale exports and existing destinations. Test cancellation and disk errors. CSV exposes passwords and may contain spreadsheet formulas. Keep it out of synced folders and spreadsheet applications. A process crash during export may leave a plaintext temporary file.
