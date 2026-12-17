# YourSafe on Windows · V2

The user chose guided creation and approved the VI and EN style frames in ../Frames-VI-EN.png, the feature mapping, then this 30 s storyboard for YouTube and the website. The audience is Windows users who want local password storage, fast lookup and a browser sign-in. Each version uses localized titles and login pages. The original application controls stay in English. No narration. No live credentials or Windows wallpaper. Reference PRODUCT.md, README.vi.md, website/assets/PROVENANCE.md, website/styles.css in the repository.

V2 supersedes the detached login layout from the initial style frames. The revised brief calls for a browser mockup with the extension pinned to its toolbar and approval visible within the Windows app. A single tab persists, first empty, then filled after approval, then showing the demo success page. Source page captures come from website/demo-login*.html. The original Windows test dialog has demo account labels and sits inside the same dimmed vault as in the opener. Only the website demo form runs in a local browser. No live account or actual extension-to-desktop request is used.

Use Be Vietnam Pro 700 for 80–91 px display text, 400 for the address, display spacing around -0.05 em, background #f5f6f2, ink #182321 and cobalt #204bdb. Keep the UI legible on a bright canvas. Deep navy behind the five-function map and final lockup is the approved contrast change.

| Frames inclusive | Picture and copy | Sound |
|---|---|---|
| 0–164 | GitHub row to masked local vault. Mật khẩu của bạn. Ngay trên máy bạn. / Your passwords. On your device. | Opening sweep |
| 165–434 | Open the YourSafe extension. Choose a login and click Fill. Approve in the YourSafe app. Back in the browser, sign in. VI uses Mở tiện ích YourSafe. Chọn tài khoản và bấm Fill. Xác nhận trong ứng dụng YourSafe. Trở lại trình duyệt và đăng nhập. Four clicks at 209, 260, 319, 369. Approval and extension are staged using demo captures. Test page success is from the actual local demo form. | Four clicks and a short positive note |
| 435–584 | One vault on your device. / Một kho trên máy bạn. Flip and five simultaneous icons then five pipes for passwords, verification codes, recovery codes, extension and backups. | Flip and chord |
| 585–719 | Find your account by name. / Gõ tên. Tìm đúng tài khoản. Type GitHub, seat the single result in the first slot with row-embed and open the masked editor. | Keys and click |
| 720–899 | Click Lock vault and strip away the interface. Download YourSafe for Windows / Tải YourSafe cho Windows. Hold yoursafe.vincverse.id.vn. | Lock and music fade |

## Shotcraft references

Paths are relative to ~/.codex/skills/video-shotcraft. Each style key equals its card name. See gallery/api/library.json.

- [crane-rise-reveal](https://vincentwei1021.github.io/video-shotcraft/media/crane-rise-reveal.mp4) in references/shots/opening/crane-rise-reveal.md and demos/opening/crane-rise-reveal/CraneRiseReveal.tsx
- [cursor-flyover](https://vincentwei1021.github.io/video-shotcraft/media/cursor-flyover.mp4) in references/shots/camera/cursor-flyover.md and demos/camera/cursor-flyover/CursorFlyover.tsx
- [integration-hub-map](https://vincentwei1021.github.io/video-shotcraft/media/integration-hub-map.mp4) in references/shots/ui-entrance/integration-hub-map.md and demos/ui-entrance/integration-hub-map/IntegrationHubMap.tsx
- [type-and-filter](https://vincentwei1021.github.io/video-shotcraft/media/type-and-filter.mp4) in references/shots/interaction/type-and-filter.md and demos/interaction/type-and-filter/TypeAndFilter.tsx
- [ui-strip-away-outro](https://vincentwei1021.github.io/video-shotcraft/media/ui-strip-away-outro.mp4) in references/shots/outro/ui-strip-away-outro.md and demos/outro/ui-strip-away-outro/UiStripAwayOutro.tsx

- [row-embed](https://vincentwei1021.github.io/video-shotcraft/media/row-embed.mp4) in references/shots/ui-entrance/row-embed.md and demos/ui-entrance/row-embed/RowEmbed.tsx. The 12-frame approach is scaled to the 44 px vault row. The blue contact line is tied to frame 640. The chapter title and word relay concepts would introduce a separate visual hierarchy during the short interaction, so we retained the four action prompts above the windows.

## Production

Use the existing public textures for rerenders. assets.cjs optionally refreshes them from the workspace and the local Playwright install. The approval card uses the exact interior of a synthetic UI test with demo-only account and origin labels. Remotion runs through render.cjs and the parameterized timeline in src/. The 120 BPM score in sound.cjs is original. Six CC0 sources are documented in public/audio/sfx. Each is mixed at a measured peak with speed and gain in qa/cues.json. The bgm switch produces music and effects-only AAC tracks, muxed against the same H.264 stream. Each language has its own probe, sync log and contact sheet in qa/. Frame numbers in each final sheet are 0,42,135,197,209,235,260,299,319,344,369,425,456,490,540,613,637,647,692,754,779,800,851,899.

For a fresh export with Node, Chrome, and FFmpeg on Windows, run npm ci, node render.cjs render, node sound.cjs, then node deliver.cjs vi en. The four V2 exports go to ../V2/. V1 exports remain in ../. Opening file is src/index.tsx.
