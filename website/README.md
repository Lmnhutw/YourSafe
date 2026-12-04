# YourSafe landing page

Static English/Vietnamese website: HTML, CSS, JavaScript, local fonts and captioned product screenshots. No build step, framework, package installation or backend.

## Languages

Vietnamese is the default. Each page has a globe at the far right of the header, after the download button. It stays visible on mobile. Click it to choose Tiếng Việt or English; the current language is marked. Switching opens the same page in the other language. Internal links stay in the selected language. The native dropdown works without JavaScript and does not use cookies or local storage. With JavaScript, Escape or clicking outside closes it.

| Page | Vietnamese | English |
| --- | --- | --- |
| Home | `home.html` | `home-en.html` |
| Login demo | `demo-login.html` | `demo-login-en.html` |
| Privacy policy | `privacy-policy.html` | `privacy-policy-en.html` |

Both languages share styles, scripts, fonts and images. Keep page structure and links in sync when editing. Both languages describe the **Open YourSafe** button, the vault lock countdown, and URL eligibility for autofill. The desktop screenshots use a dedicated synthetic vault. English public routes are `home-en`, `demo-login-en`, and `privacy-policy-en`. The Pages workflow publishes their matching HTML files.

`node website/verify.cjs --languages-only` checks both languages at root and project URLs, with and without JavaScript, at widths from 320px to 1440px. It covers switching, internal links, layout, shared images, and English demo submission and clipboard messages. It does not save screenshots.

## Preview

The homepage source is `website/home.html`. To preview through an existing basic static server, from the repository root when Python is installed:

```powershell
python -m http.server 4173 --bind 127.0.0.1 --directory website
```

Open [the local preview](http://127.0.0.1:4173/home.html). With Python's basic server, open `home.html`, `demo-login.html` and `privacy-policy.html` directly; clean internal page links such as `/home` and `/demo-login` require extensionless HTML routing, as provided by GitHub Pages and the verification server. On those hosts, navigation, FAQ, content and release links work without JavaScript. All three hero articles are visible without JavaScript; enhancement enables unboxed SVG arrows, labeled pagination, arrow/Home/End keys and horizontal touch swipes. Slides advance every five seconds, and pause while hovered, focused or the page is hidden. There is no stop button. Both the outgoing and incoming slides crossfade for 400ms without horizontal movement; rapid navigation cancels the previous fade. Only the selected slide is accessible during a transition. Reduced motion disables autoplay and cancels fades; the enhanced stage keeps the same height across slides. The slide selector sits inside the blue header at right, opposite the slide count. The title sits at the lower left and the caption at the lower right. Previous and next arrows sit below.

## Publish on GitHub Pages

`website/` cannot be selected as a branch publishing folder: GitHub's branch publishing supports `/` or `/docs`. Use the included GitHub Actions workflow, which uploads only the page files and assets.

1. Commit and push the website and `.github/workflows/website-pages.yml` to the repository's default branch when ready.
2. In the GitHub repository, open **Settings → Pages → Build and deployment → Source → GitHub Actions**.
3. In **Actions**, select **Publish YourSafe website**, then **Run workflow** on the default branch.
4. Open the URL reported by the deployment. The requested public routes are [YourSafe home](https://lmnhutw.github.io/YourSafe/home) and [the login demo](https://lmnhutw.github.io/YourSafe/demo-login); the workflow output is authoritative for the deployment base URL.

The workflow is manual, so editing or pushing app code does not publish a website. It uploads `home.html`, `privacy-policy.html`, the legacy `privacy.html` redirect, a generated `index.html` copy for the root URL, `styles.css`, `navigation.js`, `script.js`, `analytics.js`, `demo-login.html`, `demo-login.js`, `google481cfd7a3ecb26f2.html` for Google site verification, and `assets/` only; it does not build or publish Windows packages. The privacy-policy URL is `/YourSafe/privacy-policy`; `/YourSafe/privacy` redirects there for existing links. Page links omit `.html`, while source files retain the extension for correct HTML serving. Deployment status and the configured Pages URL must be checked in GitHub Actions.

Reference: [GitHub publishing-source documentation](https://docs.github.com/en/pages/getting-started-with-github-pages/configuring-a-publishing-source-for-your-github-pages-site).

## Content and releases

The public website and desktop use **YourSafe**; the desktop executable is `YourSafe.exe`, while repository/project names and `%LocalAppData%\PasswordTool` retain `PasswordTool`. The root [README](../README.md) and [release operations](../docs/release-operations.md) describe current behavior. Windows download links default to `https://github.com/Lmnhutw/YourSafe/releases/latest/download/YourSafe-setup.exe`. This requests the latest regular release's installer; it requires that release to include an asset named `YourSafe-setup.exe`. Keep that filename as a compatibility fallback. The release workflow also uploads an identical copy named YourSafe-v0-1-11.exe (using the actual release version); both Home pages prefer that versioned asset when GitHub metadata confirms it. Link configuration does not establish that a download is available or signed; check the release notes and `release-status.txt`. Asset origins and font license are in [PROVENANCE.md](assets/PROVENANCE.md) and [OFL.txt](assets/OFL.txt).

The hero and closing download buttons have a separate chevron for choosing **Installer (.exe)** or **No Installer (.zip)**. The download icon sits before the label. Installer is selected on each page load. Both pickers share the selection and update their links and instructions together; header and installation-step links remain installer links. The description shows the versioned installer name when available (otherwise `YourSafe-setup.exe`) or the ZIP asset's real filename, including its version, once found. The dropdown supports keyboard activation, Tab, Escape and outside clicks. Without JavaScript, the installer link remains usable and the dropdown stays hidden.

Selecting No Installer makes one public request to `https://api.github.com/repos/Lmnhutw/YourSafe/releases/latest` to find a `YourSafe-<version>-win-x64.zip` asset. Successful results are reused for the rest of the page visit. The response is checked before assigning a GitHub download URL. While loading, or if the lookup fails, the ZIP action leads to the latest release page; the text explains that the visitor can choose the ZIP there. Failed lookups can be retried by selecting No Installer again. This lookup does not include credentials or a referrer. It does not check release signing or download a package automatically.

Features include credentials with recovery codes, local password generation/review, encrypted external backup and optional Chrome/Edge/Brave extension password fill and TOTP viewing. Public extension copy describes account selection in the popup, separate Windows approval for filling/viewing/copying, and the unlocked vault/browser connection requirements. Development installation details stay in the [extension guide](../browser-extension/README.md). The header, showcase, FAQ and closing guidance links lead to `#extension`. The hero link beside the Windows button and the extension section's primary button target the [configured Chrome Web Store listing](https://chromewebstore.google.com/detail/yoursafe/lnlgmfdopjjjnjlepnpoohdfgfboheoh). No Edge Add-ons URL is configured; store availability is not established by source review. The extension section's adjacent link opens the sample login page, and `#extension-help` remains the usage FAQ. Installation copy covers the installer, ZIP extraction and recovery key, with technical release details linked separately. Screenshots use demo data. Extension captures run actual popup source with synthetic transport responses and do not prove live integration. Product images share a viewport-contained preview on hover or keyboard focus, except the large vault overview and extension/web context images marked `data-no-preview`. Escape, blur or leaving an eligible image closes its preview. Images retain their aspect ratio and rounded corners, and do not link to image files. Captions use centered 0.8rem text at 85% opacity. Touch devices show the original images without a hover overlay.

The storage illustration shows the original encrypted vault inside a Windows computer and a separate backup device. A copy moves along the arrow three times when the figure first becomes visible, then stops after 4.8 seconds. The underlined “Bản sao mã hóa” text replays the illustration; it does not export data. Resizing switches the path from horizontal to vertical on mobile. Reduced motion and JavaScript-disabled browsing retain all labels without animation; the replay action is disabled. This interactive illustration stays in place rather than opening an image-hover overlay.

The sticky header keeps navigation and a primary download button available while scrolling. Its homepage height is 68px on desktop and 60px with the mobile menu closed; download actions retain a 44px target. Navigation links underline on hover/focus, and include the login demo. The footer shows the brand description, copyright, LinkedIn/GitHub links and a short invitation to share feedback or ask questions. Inline links open a new GitHub issue page or the visitor's mail app addressed to `lmnhut0211@gmail.com`; both work without JavaScript. There is no feedback form or automatic issue/email sending.

Replacement screenshot requirements and filenames: [captures-inbox/README.md](assets/captures-inbox/README.md). Visible copy before and after: [CONTENT-CHANGES.md](CONTENT-CHANGES.md).

Existing native desktop images are recorded `winapp ui screenshot` captures of an isolated Debug vault with YouTube, Google, GitHub, Facebook, Netflix, Spotify, Microsoft and Discord. Service URLs are real; all credential values are fake. The opt-in seed test is `Create_opt_in_disposable_landing_vault` (`PASSWORDTOOL_LANDING_TEST_DIRECTORY`); Debug must launch with the same directory as `PASSWORDTOOL_UI_TEST_DIRECTORY`. [Capture-WebsiteDesktop.ps1](../scripts/Capture-WebsiteDesktop.ps1) requires both `-ProcessId` and `-TestDirectory`, verifies the Debug marker before sign-in/navigation/capture, writes native captures `01`, `02`, `04`, `05` and `06` into the inbox, and records `capture-results.json` in the disposable vault directory. It does not refresh the homepage copies automatically. The inbox also contains extension popup and browser-context illustrations with synthetic transport; none establishes live browser/Desktop integration.

## Google Analytics 4

The homepage (including the generated root `index.html`) and privacy page load the official asynchronous [Google tag](https://developers.google.com/tag-platform/gtagjs) for `G-1GP0TS974S`. The stream ID `16125363999` is not used by the tag. Shared deferred `analytics.js` queues commands and initializes once per document; `config` sends the automatic `page_view`, with no extra manual pageview. Query strings and fragments are omitted from `page_location`, and only the referring origin is supplied as `page_referrer`. Google Signals and ad personalization signals are disabled.

Only real primary clicks, keyboard activation and middle clicks on explicitly marked links send the following custom events. Hover, scripted clicks, forms and unmarked links are not tracked by this script. Tracking never delays or cancels navigation.

| Event | Existing links | Parameters |
| --- | --- | --- |
| `download_click` | Four homepage Windows installer links, plus the privacy header | `platform: windows`; `location: header`, `hero`, `install`, `closing`, or `privacy_header` |
| `github_click` | Repository, security details, release documentation, footer repository and new-issue links | `location: header`, `local`, `install`, or `footer` |
| `extension_click` | Six extension links: two Chrome Web Store destinations and four in-page guidance links in the header, hero, features, FAQ and closing CTA | `browser: chrome_edge_brave`; `location: header`, `hero`, `features`, `faq`, or `closing` |

Both Chrome Web Store and in-page extension links use the fixed `browser: chrome_edge_brave` parameter; it does not identify the visitor's browser. These events record link activation, not successful installation. Windows links request a direct installer download; `download_click` records intent and does not prove the download completed. The credential demo keeps its `connect-src 'none'` policy and contains no analytics tag, so its visits and header download clicks are excluded. Neither the desktop app nor extension receives analytics code.

After publishing through **Publish YourSafe website**, open the site and check the measurement ID and events with [Tag Assistant](https://tagassistant.google.com/) and GA4 Realtime/DebugView. In GA4, register event-scoped custom dimensions for `location`, `platform` and `browser` to use those parameters in reports. Enhanced measurement is configured in the GA4 property and can produce additional Google-managed events; review those settings separately. Browser privacy tools can block collection. Local verification mocks the Google script and checks the command queue without sending traffic to the property; it cannot confirm ingestion into your account.

The English homepage and privacy page use the same analytics settings and marked links. The English login demo also excludes analytics.

## Login demo

The header and CTA link to `demo-login`, and links back to the homepage use `home`. The demo's visible address and copy action omit `.html`, even when opened through the legacy `.html` URL. Any username/password (including blank values) succeeds locally after explicit submission. Extension Fill only populates the fields. Submitting or retrying clears the values; leaving the page clears them too. There are no credential requests, logs, cookies, or storage writes. A page CSP blocks form navigation and network connections; inputs stay disabled until the submit handler is attached. The demo does not query extension installation state.

To try the real extension, serve the site over HTTPS or loopback HTTP, unlock YourSafe, enable browser integration, and save a disposable credential with the demo page's exact origin (scheme, host and port). Use the page's address-copy button; GitHub credentials do not match the GitHub Pages site. Select Fill and approve on the desktop, then click Đăng nhập. Opening the HTML as a `file:` URL supports manual demonstration but not extension fill.

`assets/captures-inbox/08-extension-login-context.png` is a labeled illustration rendered from the real demo page and extension popup source, with synthetic transport and fake credentials. It is not live Native Messaging qualification. Reproduce only this capture with `node scripts/Capture-WebsiteExtension.cjs --login-context` using the existing Playwright/esbuild installations; requests for the illustrated public address are intercepted locally.

## Verification

With an existing Playwright installation resolvable by Node (including through `NODE_PATH`), installed Microsoft Edge on Windows or Playwright Chromium elsewhere, and `browser-extension/node_modules/esbuild` for the full demo checks:

```powershell
node --check website/script.js
node --check website/navigation.js
node --check website/demo-login.js
node --check website/analytics.js
node website/verify.cjs --downloads-only
node website/verify.cjs --languages-only
node website/verify.cjs --analytics-only
node website/verify.cjs
git diff --check
```

`verify.cjs` checks 1440px desktop, 768px tablet, 390px mobile and 320px narrow screens, with additional storage/privacy/CTA checks at widths up to 1920px. It covers document overflow, assets, menu state and Escape handling, FAQ, clipboard success/failure, reduced motion, JavaScript-disabled behavior, clean routes, and a `/YourSafe/` project base path. Its temporary loopback server mirrors GitHub Pages' extensionless HTML lookup and serves the root from `home.html`. It also checks analytics initialization, all marked links, fixed event parameters, primary/keyboard/middle clicks, absence of hover/programmatic tracking and functionality with Google blocked. Use `--analytics-only` for those focused checks. Google requests are intercepted locally in all test contexts. The full run writes screenshots to `.impeccable/review/` and closes the server on completion. It makes no external requests and does not touch any vault or desktop application. These checks do not verify public downloads, store availability or GA4 ingestion.

The demo checks additionally bundle the installed extension's `fields.ts` with its existing esbuild dependency and exercise field discovery, visibility, origin validation and Fill on the real page. They verify Enter submission, arbitrary/empty input, success/reset/focus, absence of requests/storage, address-copy failures, root/project paths, and disabled inputs without JavaScript or with a failed script. These are browser compatibility checks, not live Desktop/Native Messaging E2E.
