# YourSafe V3
User-approved 35 second bilingual Windows product demo. Each language has a music mix and an effects-only alternate. Source is src/v3.tsx with src/v3.json, the unchanged local fonts, screenshots and SFX described in BRIEF.md, plus the website's synthetic extension-verification-code.png. Browser and native host interactions are staged, using YourSafe Demo and demo@example.test throughout. The website form is a local demo. No real credentials are used or changed.

- Frames 0–149 use trailer-grammar-moves (trailer-bumper) with three 9f cuts, 6f silent black, and lead-word-zoom-assemble. Slogan A is “Your passwords. Your control.” or “Mật khẩu của bạn. Quyền kiểm soát của bạn.”
- 150–269 show the five functions connected to the local vault in the supplied integration-hub-map layout.
- 270–389 type YourSafe and open the filtered result with row-embed and type-and-filter.
- 390–539 use cursor-flyover to Generate (432), Save item (491) and return to the highlighted row.
- 540–839 open the toolbar extension (584), Fill (635), Approve in the application (694) and manually submit the same tab (744).
- 840–1049 return to the app, Lock vault (874), strip the UI away and morph the button into the eye, light the keyhole, then reveal the wordmark, “Your passwords, Your Safe.” in English on both, localized Windows download line and URL.

Rendering uses node render3.cjs render, node render3.cjs lock (refreshes the status-free insert at 874–917), node sound3.cjs, node deliver3.cjs vi en and node play3.cjs. Review frames in qa/{vi,en}-final-v3.jpg in order 4,14,24,47,96,230,319,364,415,432,491,523,584,635,694,744,786,874,905,928,940,973,997,1049. Source demo references in installed video-shotcraft include demos/rhythm/trailer-grammar-moves/TrailerBumper.tsx and demos/typography/lead-word-zoom-assemble/LeadWordZoomAssemble.tsx plus the V2 references. Batch exports are in ../V3.
