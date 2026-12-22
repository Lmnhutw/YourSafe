![YourSafe — Your passwords. On your device.](docs/yoursafe-banner.png)

# YourSafe

**English** · [Tiếng Việt](README.vi.md) · [MIT License](LICENSE)

> Your passwords. On your device.

YourSafe is a local Windows password manager for passwords, website verification codes (TOTP), and account recovery codes. It includes an encrypted vault, password and passphrase generation, a local security check, and optional Chrome, Edge, and Brave integration.

Vault data stays on your device. The desktop app uses WinUI 3 and works without an online account, cloud service, telemetry, or an internet connection. Encrypted backups and updates are managed manually.

When you add or change a visible website address, YourSafe can connect directly to the website's HTTPS origin to download its icon. It sends neither the saved sign-in page address nor credentials. **Settings → Appearance → App Icon** controls whether YourSafe downloads and displays website icons. The browser extension reads the local icon cache and follows the setting when you open or refresh the popup.

![YourSafe sample vault with a lock countdown, filters and 2FA controls](website/assets/homepage/desktop-vault.png)

WinUI Debug capture with synthetic demo accounts. [Open full size](website/assets/homepage/desktop-vault.png) · [Diagram collection and editable sources](docs/diagrams/README.md).

## Contents

- [Features](#what-is-included)
- [Download and install](#download-and-install)
- [First-time setup](#first-time-setup)
- [Everyday use](#everyday-use)
- [Browser autofill](#browser-autofill)
- [Backup and recovery](#backup-and-recovery)
- [Security model and limits](#security-model-and-limits)
- [Local files](#local-files)
- [Password hashing utility and API](#password-hashing-utility-and-api)
- [Build from source](#build-from-source)
- [Windows releases](#windows-releases)
- [Repository layout](#repository-layout)
- [License](#license)

## What is included

| Feature | What you can do |
| --- | --- |
| **Encrypted vault** | Store passwords, website TOTP, recovery codes, usernames, URLs, and notes in an AES-256-GCM encrypted local file. |
| **Organization** | Search locally, mark favorites, and organize entries with groups. All includes every entry; new entries default to All. |
| **Password generation** | Generate cryptographically random passwords and readable passphrases with strength feedback. |
| **Browser integration** | Fill a selected account or view/copy its website TOTP after a separate approval on the unlocked desktop. |
| **Local Security Check** | Find weak, exactly reused, or old passwords without sending them to an online service. |
| **Password history and Trash** | Keep up to 10 previous passwords per entry and restore deleted items from a 30-day Trash. |
| **Recovery Key** | Reset the current vault's Master Password and sign-in Authenticator when either is lost. |
| **Backup and import** | Create and verify encrypted external backups, recover on a new Windows installation, and preview CSV imports. |

A separate **Hash Tool** generates, verifies, and inspects password hashes. Its optional HTTP API is for local development and is independent of the vault and browser integration.

### Understand the main flows

The [diagram guide](docs/diagrams/README.md) follows the implementation from the user action to validation, authorization, storage, and failure handling. Start with the question you want answered:

| Question | Read this diagram |
| --- | --- |
| What runs on my PC, and how does the browser reach it? | [Components and data paths](docs/diagrams/README.md#system-architecture) |
| What is created during setup, and when is an OTP required? | [First launch](docs/diagrams/README.md#first-launch) and [sign-in](docs/diagrams/README.md#sign-in) |
| What does locking actually clear? | [Login and lock lifecycle](docs/diagrams/README.md#login-and-lock-lifecycle) |
| What is stored, and how is a failed save handled? | [Vault data model](docs/diagrams/README.md#vault-data-model) and [paired persistence](docs/diagrams/README.md#paired-persistence) |
| Should I use a Recovery Key, snapshot, recovery, or import? | [Choose a recovery path](docs/diagrams/README.md#choose-a-recovery-path) |

## Download and install

Download a Windows x64 package from [GitHub Releases](https://github.com/Lmnhutw/PasswordTool.Core/releases) and read its release notes and `release-status.txt` before running it.

- **Installer (`YourSafe-setup.exe`):** installs for the current Windows user and adds a YourSafe Start Menu shortcut without requiring administrator access.
- **Portable ZIP:** extract the complete archive to a folder you control, then run `YourSafe.exe`. Keep the executable and its adjacent files together.

In the installer version, **Settings → Startup** lets you open YourSafe when you sign in to Windows. It is off by default. When enabled, YourSafe opens its sign-in window with the vault locked. You can also disable it in Windows **Settings → Apps → Startup**.

The automated tag workflow currently produces `UNSIGNED` builds for developer/test evaluation. Windows may show an unknown-publisher warning. Signed distribution requires separately configured signing; do not assume a release is signed because it has a version tag.

Compare the downloaded package's SHA-256 value with its entry in `checksums.sha256`:

```powershell
Get-FileHash .\YourSafe-<version>-win-x64.zip -Algorithm SHA256
```

If a release is marked `SIGNED`, also verify the executable's signature through **Properties → Digital Signatures**, or use `signtool verify /pa /tw <file>` with the Windows SDK tools.

Release builds are self-contained. You do not need to install .NET or the Windows App SDK runtime separately.

YourSafe checks for a new Windows release at startup. In **Settings → YourSafe updates**, you can also check manually or enable daily checks while the app is open. Daily checks are off by default. When an update is available, an in-app notice links to the download page so you can install it when you are ready.

### Upgrade, uninstall, and portable use

- Installer upgrades keep the existing vault. Uninstall removes application binaries and keeps vault data.
- The portable package still stores its vault in the current Windows profile; carrying the application folder to another PC does not carry the vault with it.
- To move data to another Windows installation, use an encrypted external backup. Do not copy only `.config` or only `.storage`.
- Delete the local vault directory only when you intend to erase it and have a usable backup if needed.

## First-time setup

1. Open YourSafe and choose **Create a new vault**. To restore an existing encrypted backup on a fresh installation, choose **Recover from encrypted backup** instead.
2. Create a strong, unique Master Password of at least 12 characters.
3. Scan the setup QR code with Google Authenticator or another compatible TOTP app, then enter the current six-digit code.
4. Save the displayed Recovery Key outside this device and confirm that you saved it. Setup does not commit before this confirmation. The key can reset both the Master Password and sign-in Authenticator, so protect it separately.
5. Add a test item, lock and unlock the vault, then create and verify an encrypted external backup before relying on it for important data.

The **vault sign-in Authenticator** protects access to YourSafe. **Website TOTP** belongs to individual saved accounts. They are separate secrets and are configured separately.

<details>
<summary>See the setup and sign-in steps, including rejected and cancelled actions</summary>

![First launch branches for an existing, missing or partial vault pair, followed by verified new-vault setup](docs/diagrams/first-launch.svg)

![Master Password precheck, OTP for a new login and final serialized unlock checks](docs/diagrams/sign-in.svg)

[Setup source](docs/diagrams/first-launch.mmd) · [Sign-in source](docs/diagrams/sign-in.mmd) · [Detailed explanation](docs/diagrams/README.md#sign-in).

</details>

## Everyday use

### Save a credential

Choose **Add item**, enter a title, username, and password, then enter a website URL or select **No URL**. Website TOTP and recovery codes are optional. Recovery codes require at least two different codes supplied by the website, separated by newlines or commas. Select **Save item**. Assign an existing group and a favorite marker as needed; All leaves the entry without a group.

Password and TOTP edits stay in the editor draft until you save; Cancel discards them. The desktop editor requires Title, Username and Password, plus a URL or **No URL**; imported TOTP-only items remain readable and usable. Core validates the entry, encrypts the vault payload, and saves the config/storage pair through a staged transaction. Failed writes attempt to restore both files and undo the in-memory change. A pending journal lets startup complete an interrupted pair; see [paired persistence](docs/diagrams/README.md#paired-persistence) for the failure limits.

<details>
<summary>See validation, password history, encrypted saving and failure paths</summary>

![Saving a credential through validation, encryption and paired commit, with failure paths](docs/diagrams/save-credential.svg)

Only a validated draft reaches encryption and storage. The vault pair includes encrypted `.storage` and `.config` metadata with wrapped keys. [Full size](docs/diagrams/save-credential.svg) · [Mermaid source](docs/diagrams/save-credential.mmd) · [Desktop editor screenshot](website/assets/homepage/desktop-editor.png).

</details>

### Find, reveal, or copy

Search for the account and use its explicit reveal or copy action. The app checks the current session before returning a secret; list rows do not hold password values or TOTP secrets.

While the vault is unlocked, ordinary actions do not request another Authenticator code. If the table is locked during an active login, a desktop action can request the Master Password, open the vault for that action, and immediately relock it. **Unlock vault** instead opens it for the configured duration.

The vault shows the remaining time before it locks. Clearing the search box keeps the current filters. Password and 2FA cells show dots when a value is present and stay blank otherwise. Use the eye and copy icons in the 2FA column to view or copy the current code. The item editor shows whether the saved URL is eligible for browser autofill.

Sensitive copies use best-effort clipboard cleanup after 30 seconds and on lock, while YourSafe still owns the copied value. A value you replace is preserved. Cleanup cannot retract an earlier paste or a copy already read by another application.

<details>
<summary>See authorization, temporary unlock and clipboard cleanup</summary>

![Authorization before a selected password is revealed or copied](docs/diagrams/reveal-copy.svg)

Temporary access always relocks, including on failure. [Full size](docs/diagrams/reveal-copy.svg) · [Mermaid source](docs/diagrams/reveal-copy.mmd).

</details>

### Use website verification codes

Add or edit TOTP in a credential's editor and save the item. View current codes through the vault's **2FA** action, Details, or the browser popup. Website TOTP supports SHA1/SHA256/SHA512, six or eight digits, and custom periods.

Live desktop code panels require an unlocked vault and stop on closure or lock. Copy generates the current code again. Browser **View code** and **Copy code** each require their own desktop approval; a countdown does not automatically fetch another code.

See [website TOTP flows](docs/diagrams/README.md#website-totp) for the difference between a live desktop panel, a one-time browser code, and desktop clipboard delivery.

### Review and organize

- Use favorites, groups, and local search. Right-click a group tab to rename it or change its color; Settings offers horizontal/vertical tabs and System/Light/Dark themes.
- Run **Local Security Check** for weak passwords, exact reuse, and passwords at least 365 days old. Open the affected item through the protected editor and rescan after changes.
- Changing a password retains its latest 10 previous values inside the encrypted vault. Deleted items stay in Trash for 30 days unless restored or permanently deleted.
- CSV import previews new and duplicate accounts and adds only new accounts. CSV exports contain plaintext secrets; protect them and remove them when no longer needed.

The [password lifecycle diagram](docs/diagrams/README.md#password-lifecycle-and-trash) connects password changes, history, Local Security Check and Trash. The [import diagram](docs/diagrams/README.md#import-into-an-existing-vault) shows how backup IDs and CSV account comparisons differ; CSV comparison also includes the complete TOTP configuration.

### Sign-in and locking

| State or action | Behavior |
| --- | --- |
| **Sign in** | Requires the Master Password and a current six-digit Authenticator code. Starts a fixed five-hour login. |
| **Unlock again** | Use your Master Password or, if enabled for this login, Windows Hello. Neither extends the login. |
| **Windows Hello** | Off by default. With the vault unlocked, choose **Settings → Windows Hello → Enable for this session** and confirm your Master Password, Authenticator code and Windows Hello. Requires a compatible TPM. Anyone who can use your Windows Hello PIN or enrolled biometrics can reopen the vault during this login. |
| **Vault duration** | Locks after a fixed duration from unlock, one minute by default. Activity does not extend it. Choices are 1, 2, 5, 10, 30, 60, 120, or 300 minutes, capped by login expiry. |
| **Manual/table lock** | Clears decrypted vault contents and the vault key. Cached list metadata, including visible account details, can remain in the workspace. |
| **Windows lifecycle lock** | Windows lock/disconnect, suspend, or resume locks the vault, clears cached workspace metadata, and cancels pending authentication and secret actions. |
| **Login expiry or app restart** | Requires a new sign-in with the Master Password and a current Authenticator code. |

Choose a vault duration, then select **Save security settings** and enter the current Master Password once. Cancel or an incorrect password keeps your selection without saving it. Saving from a table-locked session relocks immediately. The new duration takes effect after closing and reopening the app. Creating a new Recovery Key has its own password prompt and requires an explicitly unlocked vault. There is no Authenticator-only sign-in or never-lock setting.

![Login, unlocked, table-locked, temporary-action and screen-locked state transitions](docs/diagrams/vault-lifecycle.svg)

For an enrolled vault: login and vault-open deadlines are separate. Windows lifecycle lock clears cached metadata; table lock keeps it. [Full size](docs/diagrams/vault-lifecycle.svg) · [Mermaid source](docs/diagrams/vault-lifecycle.mmd).

## Browser autofill

Browser integration is optional and starts disabled each app session. Protocol v3 permits status checks and **Open YourSafe** while integration is off. Clicking **Open YourSafe** brings the desktop forward or starts the installed app if it is closed. Account discovery and access to secrets require enabling integration and unlocking the vault on the desktop.

The integration-off reminder appears only on Vault. Its close button hides it for the current app session; opening Settings or another page hides it without dismissing it.

1. Save an account with its complete website URL in the desktop app, then enable browser integration in **Settings**.
2. Open the matching website and the YourSafe browser popup. Discovery returns matching account titles, usernames, and password/TOTP capability flags without another desktop prompt.
3. Choose an account and **Fill**, **View code**, or **Copy code**. Each action requests a separate one-time approval on the desktop.
4. Review the account, stored website, reported website, and requested action. After approval, Fill populates eligible fields; it never submits the form. If the vault is locked, use **Open YourSafe**, unlock on the desktop, and reopen the popup. Use **Refresh** if the popup stayed open. While approval is pending, **Open YourSafe** and **Cancel** remain available; opening the app does not restart or extend the request.

Matching uses the URL's origin: scheme, normalized host, and effective port. Paths do not restrict matching; a different subdomain or port is a different origin. Public HTTPS and explicitly allowed loopback HTTP are supported. Missing, invalid, and unrelated URLs are excluded.

The extension worker communicates with `YourSafe.NativeHost.exe` through browser Native Messaging using standard input/output. NativeHost relays requests to the running desktop through a Windows named pipe; Core performs vault lookups and TOTP generation. Control requests have a separate 30-per-minute quota. The optional hash API is not involved. Ship desktop, NativeHost, and extension together for protocol v3; older protocol versions require updating both desktop and extension.

The official extension checks the current browser document and destination fields. The desktop compares the stored origin with the origin reported by the client, but cannot independently confirm that website address; its approval dialog makes this limit explicit. Integration opt-in allows metadata discovery, while secret access still needs individual approval.

The extension does not automatically capture or save new passwords. It never receives the Master Password, vault key, website TOTP seed, or account recovery codes. **Copy code** writes through the desktop clipboard service; **View code** returns only the current code and its time window.

<details>
<summary>See each browser and desktop check before one approved Fill</summary>

![One approved password request crossing extension, NativeHost and desktop boundaries](docs/diagrams/browser-fill.svg)

This follows explicit account selection; denied or stale requests release no password. The reported website remains unverified to the desktop. [Full size](docs/diagrams/browser-fill.svg) · [Mermaid source](docs/diagrams/browser-fill.mmd) · [Metadata discovery sequence](docs/diagrams/README.md#browser-discovery).

</details>

See the [extension guide](browser-extension/README.md) for supported browser versions, development installation, Native Messaging registration, production integration, and verification. Browser support does not establish store approval or availability.

## Backup and recovery

Recovery Key reset, local snapshot restore, fresh-installation recovery, and importing into an existing vault have different inputs and effects. Use the [recovery decision diagram](docs/diagrams/README.md#choose-a-recovery-path) before selecting an operation.

### Encrypted external backups

Use **Backup & Recovery Center** to export a backup with a separate passphrase of at least 12 characters. Store it away from the PC and use the authenticated verification action to check it. The app records successful external backup and verification times and warns when no backup is recorded or the latest is older than 30 days.

New desktop backups use v2. The encrypted payload includes passwords, website TOTP, recovery codes, notes, favorites, password history, Trash and the group catalog. Full recovery preserves empty groups, names, colors, order and membership. Import into an existing vault adds groups referenced by new entries and reuses local groups with matching names. The Master Password configuration, sign-in Authenticator, vault key and appearance settings stay outside the backup.

Use a v2-capable desktop for recovery. It also reads v1 backups, which lack group definitions. Keep older backups until you verify recovery. If the backup or either vault file changes after preview, verify the source again before restoring.

Vault data version 3 removes the old built-in Ungrouped group once after successful authentication. Its entries, including Trash entries, keep their contents and timestamps and become unassigned. Renamed groups are preserved. Use the updated desktop with migrated vaults: older apps can assign unassigned items to a group again.

On a fresh installation, choose **Recover from encrypted backup**, enter its passphrase, review the item counts, and set up a new Master Password, sign-in Authenticator, and Recovery Key. Recovery creates a new vault key and credentials. It is available only when neither `.config` nor `.storage` exists; a partial pair must be resolved without overwriting it.

Importing an encrypted backup into an existing vault validates the full backup first and previews new, duplicate, and conflicting IDs. Only new entries are added; existing entries are not overwritten.

<details>
<summary>See backup inspection, new credentials and fresh-vault recovery</summary>

![Creating a fresh vault from an encrypted external backup using new credentials and a new DEK](docs/diagrams/backup-recovery.svg)

The backup passphrase decrypts entry data; newly confirmed credentials protect a fresh vault. A Recovery Key does not decrypt backups. [Full size](docs/diagrams/backup-recovery.svg) · [Mermaid source](docs/diagrams/backup-recovery.mmd) · [Separate export, snapshot and reset flows](docs/diagrams/README.md#export-an-encrypted-backup).

</details>

### Recovery Key reset

If you lose the Master Password or sign-in Authenticator, choose **Forgot Master Password** and use the current Recovery Key. The reset requires a new Master Password, confirmation that a fresh Recovery Key was saved, and verification of a replacement Authenticator before committing. It preserves the current vault data and returns to sign-in.

Settings can rotate the Recovery Key with the current Master Password. Older snapshots retain their own credentials and security state; changing live credentials does not rewrite those copies.

### Local snapshots and lost access

Up to five paired `.config` and `.storage` snapshots can undo local changes. Restore verifies the selected pair and requires the current Master Password plus the snapshot's Master Password when different. A successful restore ends the login; sign in again with the restored credentials. Snapshots remain on the same disk and do not protect against losing the computer or disk.

| Lost access | Recovery path |
| --- | --- |
| Master Password or sign-in Authenticator | Use the current Recovery Key to replace both. |
| Computer or Windows profile | Recover an encrypted external backup on a fresh installation using its separate passphrase. |
| Backup passphrase | That backup cannot be decrypted. The live vault remains usable with its own sign-in credentials. |
| Sign-in credentials, Recovery Key, and all usable backups | There is no hosted copy or account recovery service. |

## Security model and limits

YourSafe encrypts saved vault contents with authenticated encryption. Masked text and Hidden/System file attributes are not security boundaries.

- **Vault encryption:** a random 256-bit Data Encryption Key (DEK) encrypts the vault payload and vault sign-in Authenticator secret with AES-256-GCM and separate purpose-bound contexts.
- **Master Password:** Argon2id derives a Key Encryption Key (KEK) using three passes, 64 MiB of memory, parallelism two, and a random 32-byte salt. This key wraps the DEK; the Master Password itself is not stored.
- **Recovery Key:** independently wraps the same DEK, allowing credential reset without the old Master Password or Authenticator. Keep it protected outside the device.
- **Sign-in TOTP:** authorizes the application's login session. It does not derive or wrap an encryption key and is not an independent encryption factor against someone directly attacking copied vault files.
- **Backup encryption:** a separate backup passphrase derives its own key using PBKDF2-SHA256 with 600,000 iterations and a random salt; AES-256-GCM encrypts the exported entries.

Protected reads and writes check session deadlines. Lock clears application-held keys and decrypted secret state where the runtime permits; encrypted files remain encrypted. Plaintext is necessarily present in process memory while the vault is unlocked.

![Independent Master Password and Recovery Key wrappers leading to the same DEK and authenticated vault decryption](docs/diagrams/vault-keys.svg)

The two wrappers live in `.config`; TOTP is a separate app sign-in gate. Recovery Key access follows the reset wizard and does not itself open a login session. [Full size](docs/diagrams/vault-keys.svg) · [Mermaid source](docs/diagrams/vault-keys.mmd).

| Protection | Limit |
| --- | --- |
| Authenticated encryption protects saved vault contents. | Malware, screen capture, memory inspection, or a compromised unlocked Windows account can expose secrets. |
| Master Password plus TOTP gates normal application sign-in. | This does not make a weak Master Password safe or protect an already-unlocked session. |
| Explicit copy actions attempt clipboard cleanup. | Other applications, clipboard history/sync, and already-pasted copies are outside that guarantee. |
| Recovery Key, external backups, and local snapshots offer different recovery paths. | There is no server copy. Local snapshots cannot recover a lost disk, and backups require their passphrase. |

Use a strong unique Master Password, protect recovery material separately, lock Windows when away, and keep verified encrypted backups outside the device. See the [architecture guide](docs/architecture.md) for storage formats and compatibility details, and the [verification record](docs/demo-security-verification.md) for tested behavior and remaining qualification.

## Local files

The vault uses the existing data directory:

```text
%LocalAppData%\PasswordTool
```

| File | Contents |
| --- | --- |
| `.config` | Master and Recovery key slots wrapping the DEK, credential revision, encrypted sign-in Authenticator secret, session settings, and backup-health timestamps. |
| `.storage` | AES-256-GCM encrypted vault payload. |
| `.snapshots` | Up to five previous paired config/vault states. |
| `.state-transaction` | Temporary journal containing the target config/storage pair for an interrupted commit; handled during startup. |
| `appearance.json` | Theme, tab placement, and built-in tab names/colors, separate from the encrypted vault. |
| `.trusted-unlock` | Obsolete. Installed and portable builds delete this legacy file on startup for the current Windows user. If blocked, cleanup retries on the next launch. The file is never read or recreated. |

Do not manually edit, mix, or partially restore these files. If only `.config` or `.storage` is present, the app stops rather than overwriting partial storage. The installer uses `%LocalAppData%\Programs\YourSafe`; that application directory is separate from vault data.

## Password hashing utility and API

The desktop **Hash Tool** and optional API share the implementations in `PasswordTool.Core`. Argon2id is the default recommendation; bcrypt, PBKDF2, scrypt, and ASP.NET Core Identity formats are also supported. MD5 and fast SHA options are labeled educational-only and must not be used for production password storage. Vault passwords use reversible encryption so they can be retrieved; the Hash Tool is a separate utility.

The API exposes hash, verify, inspect, and algorithm-list endpoints for local development. It enforces loopback peer/Host checks, a 32 KiB request limit, 60 requests per minute, and at most two concurrent expensive hash/verify operations. Responses disable caching and hash generation rejects educational-only algorithms. Local callers are not authenticated; public deployment requires a separate security design. See the [API guide](src/PasswordTool.Api/README.md).

The [API request diagram](docs/diagrams/README.md#optional-hash-api) shows the gates, route-specific behavior, and 400/403/429 rejection paths.

## Build from source

### Requirements

- Windows x64, Windows 10 version 1809 or later
- .NET 10 SDK
- PowerShell 7 (`pwsh`) for repository scripts
- Node.js/npm when building the optional browser extension
- Git when cloning

The solution and project paths below retain their existing technical names.

```powershell
git clone https://github.com/Lmnhutw/PasswordTool.Core.git
cd PasswordTool.Core
dotnet restore PasswordTool.slnx
dotnet run --project src\PasswordTool.WinUI\PasswordTool.WinUI.csproj --configuration Debug -p:Platform=x64
```

On first launch, follow the setup flow above. A local build does not establish release signing or distribution readiness.

### Verification

```powershell
dotnet build PasswordTool.slnx
dotnet test tests\PasswordTool.Core.Tests
dotnet test tests\PasswordTool.Presentation.Tests
```

The pipe-peer test requires Windows. These commands do not build or test the TypeScript extension; follow the [extension guide](browser-extension/README.md) for its npm checks and registration. The [test guide](tests/README.md) covers unit, browser, native UI, and release checks, including disposable test vaults. Native UI scripts must never target a user vault.

## Windows releases

Version tags trigger the Windows release workflow. Production tags require a configured signing identity and qualification. Only tags ending in `-test` publish unsigned prereleases. See [release operations](docs/release-operations.md) for configuration and manual checks.

Production Chrome/Edge extension IDs are optional inputs to desktop publishing. Supplied IDs must be valid store IDs; omitted IDs skip the corresponding Native Messaging manifest and installer registration. The portable ZIP does not register browser integration automatically. The extension is built separately from the .NET solution.

See [release operations](docs/release-operations.md) for version tags, test prereleases, local publishing, signing, installer prerequisites, artifact qualification, and manual upgrade/uninstall checks.

## Repository layout

```text
src/
  PasswordTool.Core/          # cryptography, vault workflows, hash implementations
  PasswordTool.Presentation/  # platform-neutral MVVM state and orchestration
  PasswordTool.WinUI/         # YourSafe Windows interface and platform adapters
  PasswordTool.NativeHost/    # browser Native Messaging and named-pipe transport
  PasswordTool.Api/           # optional local-development hash API
tests/
  PasswordTool.Core.Tests/    # domain behavior and security rules
  PasswordTool.Presentation.Tests/ # application flows and native protocol checks
browser-extension/            # standalone TypeScript Chrome/Edge/Brave extension
docs/                         # architecture, release, and verification guides
website/                      # static English/Vietnamese website
```

For implementation boundaries and compatibility rules, read the [architecture guide](docs/architecture.md) and [Core contract](src/PasswordTool.Core/README.md).

![Desktop layers, optional extension and NativeHost, local storage, backups and independent hashing API](docs/diagrams/system-architecture.svg)

Arrows show runtime calls and data paths; NativeHost relays to the running desktop and has no Core project reference. [Full size](docs/diagrams/system-architecture.svg) · [Mermaid source](docs/diagrams/system-architecture.mmd) · [Responsibilities and source map](docs/diagrams/README.md#system-architecture).

## License

YourSafe is licensed under the [MIT License](LICENSE).

Copyright (c) 2026 Lmnhutw.
