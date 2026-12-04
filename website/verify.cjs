"use strict";

// Uses an existing Playwright installation; no package download or test framework.
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const http = require("node:http");
const { chromium } = require("playwright");

const root = __dirname;
const extensionStoreUrl = 'https://chromewebstore.google.com/detail/yoursafe/lnlgmfdopjjjnjlepnpoohdfgfboheoh';
const mime = {
  ".html": "text/html; charset=utf-8",
  ".css": "text/css",
  ".js": "text/javascript",
  ".png": "image/png",
  ".svg": "image/svg+xml",
  ".ttf": "font/ttf",
};
const server = http.createServer((request, response) => {
  const pathname = new URL(request.url, "http://localhost").pathname;
  const relative =
    pathname.replace(/^\/(?:YourSafe|PasswordTool\.Core)\//, "/").replace(/^\//, "") ||
    "home";
  const file = path.resolve(root, path.extname(relative) ? relative : `${relative}.html`);
  if (
    !file.startsWith(root + path.sep) ||
    !fs.existsSync(file) ||
    !fs.statSync(file).isFile()
  ) {
    response.writeHead(404).end();
    return;
  }
  response.setHeader(
    "Content-Type",
    mime[path.extname(file)] || "application/octet-stream",
  );
  fs.createReadStream(file).pipe(response);
});

async function offlineContext(browser, options) {
  const context = await browser.newContext(options);
  // Inspect the gtag queue locally without sending test traffic to the real GA4 property.
  await context.route('https://www.googletagmanager.com/**', route => route.fulfill({ contentType: 'text/javascript', body: '' }));
  await context.route('https://api.github.com/repos/Lmnhutw/YourSafe/releases/latest', route => route.fulfill({ json: { assets: [] } }));
  return context;
}


async function verifyFeaturesRefresh(browser, base) {
  const context = await offlineContext(browser, { reducedMotion: 'reduce' });
  const page = await context.newPage();
  for (const route of ['home', 'home-en']) {
    for (const width of [1920, 1440, 768, 390, 320]) {
      await page.setViewportSize({width, height: 1000});
      await page.goto(base + route);
      await page.evaluate(() => document.fonts.ready);
      const features = page.locator('#features');
      assert.equal(await features.evaluate(node => {
        const token = document.createElement('div');
        token.style.backgroundColor = 'var(--tint)';
        node.append(token);
        const same = getComputedStyle(node).backgroundColor === getComputedStyle(token).backgroundColor;
        token.remove();
        return same && node.clientWidth === innerWidth;
      }), true, 'Features uses the full-width tint');

      assert.equal(await page.locator('#features #extension').count(), 0, 'Extension is no longer inside Features');
      assert.equal(await page.locator('#features + section#extension[aria-labelledby="extension-title"]').count(), 1);
      assert.equal(await page.locator('#extension > .feature-extension h2#extension-title').count(), 1);
      const background = await page.evaluate(() => {
        const get = selector => getComputedStyle(document.querySelector(selector)).backgroundColor;
        const paper = get('html');
        const tint = get('#features');
        return {
          alternating: get('#extension') === 'rgba(0, 0, 0, 0)' &&
            get('section[aria-labelledby="local-title"]') === tint &&
            get('#install') === 'rgba(0, 0, 0, 0)' &&
            get('#faq') === tint && tint !== paper,
          accent: get('.closing') !== tint && get('.closing') !== paper
        };
      });
      assert.deepEqual(background, {alternating: true, accent: true});
      const cardStyles = await features.locator('.feature-overview, .feature-editor, .feature-tools').evaluateAll(cards =>
        cards.map(card => {
          const {backgroundColor, borderRadius, padding} = getComputedStyle(card);
          return {backgroundColor, borderRadius, padding};
        }));
      assert.equal(cardStyles.length, 3);
      assert.deepEqual(cardStyles[0], cardStyles[1], 'Vault card matches Account Details');
      assert.deepEqual(cardStyles[0], cardStyles[2], 'Vault card matches Passwords and Backups');
      assert.equal(await page.locator('#extension .extension-steps li').count(), 3);
      assert.equal(await page.locator('#extension .extension-visuals img').count(), 2);
      const demoRoute = route === 'home-en' ? 'demo-login-en' : 'demo-login';
      const demoLink = page.locator('#extension .extension-demo-action');
      assert.equal(await demoLink.getAttribute('href'), './' + demoRoute);
      assert.equal(await demoLink.textContent(), route === 'home-en' ? 'Try the demo login page ↗' : 'Thử trên trang đăng nhập mẫu ↗');
      const linkStyle = await demoLink.evaluate(node => {
        const style = getComputedStyle(node);
        return [style.textDecorationLine, style.borderTopWidth, style.backgroundColor];
      });
      assert.deepEqual(linkStyle, ['underline', '0px', 'rgba(0, 0, 0, 0)']);
      assert.ok((await page.locator('#extension .extension-browser-bar code').textContent()).endsWith('/' + demoRoute));
      assert.equal(await page.locator('#extension .extension-browser-body form').count(), 0, 'landing preview never accepts credentials');
      const demoImage = page.locator('#extension .extension-demo-page img');
      await demoImage.evaluate(node => { node.loading = 'eager'; return node.decode(); });
      const expectedContext = 'extension-demo-context-' + (width > 680 ? 'wide' : 'narrow') + '-' + (route === 'home-en' ? 'en' : 'vi') + '.png';
      assert.ok((await demoImage.evaluate(node => node.currentSrc)).endsWith(expectedContext));
      assert.deepEqual(await demoImage.evaluate(node => [node.naturalWidth, node.naturalHeight]), width > 680 ? [1280, 647] : [520, 778]);
      assert.equal(await demoImage.evaluate(node => getComputedStyle(node.closest(".extension-browser")).overflow), "hidden", "the browser frame clips the full-width page screenshot");
      const popup = page.locator('#extension .extension-browser-body .extension-mockup-popup');
      assert.match(await popup.getAttribute('src'), /extension-matching-login\.png$/);
      await popup.evaluate(node => { node.loading = 'eager'; return node.decode(); });
      const demoBounds = await demoImage.boundingBox();
      const popupBounds = await popup.boundingBox();
      assert.ok(popupBounds.x >= demoBounds.x && popupBounds.x + popupBounds.width <= demoBounds.x + demoBounds.width + 1);
      if (width > 680) {
        assert.ok(popupBounds.y >= demoBounds.y + demoBounds.height * 0.51, 'popup leaves the introduction visible');
        assert.ok(popupBounds.y + popupBounds.height <= demoBounds.y + demoBounds.height, 'popup stays inside the demo page');
        assert.ok(popupBounds.x + popupBounds.width < demoBounds.x + demoBounds.width * 0.63, 'popup leaves the login form visible');
      } else {
        assert.ok(popupBounds.y >= demoBounds.y + demoBounds.height - 1, 'mobile popup follows the demo page');
      }
      const originals = await page.locator('#features img, #extension img').all();
      assert.equal(originals.length, 6);
      for (const img of originals) {
        await img.evaluate(node => { node.loading = 'eager'; return node.decode(); });
        assert.ok(await img.evaluate(node => node.naturalWidth > 0 && node.getBoundingClientRect().right <= innerWidth));
      }
      assert.equal(await features.locator('.feature-vault-frame').evaluate(node => getComputedStyle(node).padding), '0px', 'spacing is in the native screenshot, not the frame');
      const vault = features.locator('.feature-overview img');
      assert.equal(await vault.getAttribute('width'), '1242');
      assert.equal(await vault.getAttribute('height'), '244');
      assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true);
      if (route === 'home' && [1440, 390].includes(width)) {
        const dir = path.join(root, '../.tmp/hero-refresh-review');
        fs.mkdirSync(dir, {recursive:true});
        await features.locator('.feature-overview').screenshot({ style: '.site-header, .skip-link {visibility:hidden !important}', path: path.join(dir, 'features-' + width + '.png') });
        await page.locator('#extension').screenshot({style: '.site-header, .skip-link {visibility:hidden !important}', path:path.join(dir, 'extension-redesign-' + width + '.png')});
      }
    }
  }
  await context.close();
  console.log('PASS standalone Extension, alternating section backgrounds and all six screenshot instances: VI/EN, 1920/1440/768/390/320.');
}

async function verifyHeroRefresh(browser, base) {
  for (const route of ['home', 'home-en']) {
    const context = await offlineContext(browser, { reducedMotion: 'reduce' });
    const page = await context.newPage();
    for (const width of [1440, 768, 390, 320]) {
      await page.setViewportSize({ width, height: 1100 });
      await page.goto(`${base}${route}`);
      await page.evaluate(() => document.fonts.ready);
      assert.equal(await page.locator('.hero-benefits li').count(), 4);
      assert.equal(await page.locator('.hero-copy h2').count(), 1);
      assert.equal(await page.locator('.hero-copy [data-download-link]').count(), 1);
      assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true);
      const gallery = page.locator('.showcase');
      const initial = await gallery.boundingBox();
      const stage = await gallery.locator('.showcase-slides').boundingBox();
      const tabs = gallery.locator('.showcase-tabs button');
      assert.equal(await tabs.count(), 3);
      for (const tab of await tabs.all()) {
        const bounds = await tab.boundingBox();
        assert.ok(bounds.y >= stage.y && bounds.y + bounds.height < stage.y + 80, 'all three tabs sit inside the blue header');
        assert.equal(await tab.evaluate(node => getComputedStyle(node).borderRadius), '0px');
        assert.equal(await tab.evaluate(node => getComputedStyle(node).backgroundColor), 'rgba(0, 0, 0, 0)');
      }
      const rightTab = await tabs.last().boundingBox();
      assert.ok(stage.x + stage.width - (rightTab.x + rightTab.width) < 30, 'tabs align with the inner right edge');
      for (const [i, slideId] of ['desktop', 'extension', 'backup'].entries()) {
        await page.locator(`[data-slide="${i}"]`).click();
        await assertSlide(page, i);
        const slide = page.locator(`#showcase-${slideId}`);
        const header = slide.locator('.manual-top');
        const label = await header.boundingBox();
        assert.match(await tabs.nth(i).evaluate(node => getComputedStyle(node).textDecorationLine), /underline/, 'the active tab is underlined');
        assert.equal(await slide.locator('.showcase-footer a').count(), 0, 'no feature link remains beside the title');
        const notes = await slide.locator('.showcase-footer').boundingBox();
        const title = await slide.locator('.showcase-footer h3').boundingBox();
        const caption = await slide.locator('.showcase-footer p').boundingBox();
        const count = await header.locator('.slide-number').boundingBox();
        const firstTab = await tabs.first().boundingBox();
        assert.ok(Math.abs(count.x - label.x) <= 1 && count.x + count.width < firstTab.x, JSON.stringify({ route, width, slideId, count, label, firstTab }));
        assert.ok(Math.abs(title.x - notes.x) <= 1 && title.x + title.width <= caption.x, 'title stays left of the caption');
        assert.ok(Math.abs(caption.x + caption.width - (notes.x + notes.width)) <= 1, 'caption aligns right');
        assert.equal(await slide.locator('.showcase-footer p').evaluate(node => getComputedStyle(node).textAlign), 'right');
        const images = await slide.locator('img:visible').all();
        assert.equal(images.length, slideId === 'extension' && width > 420 ? 2 : 1);
        for (const image of images) {
          assert.match(await image.getAttribute('src'), /assets\/homepage\/hero-/);
          await image.evaluate(img => img.decode());
          const rect = await image.boundingBox();
          if (slideId === 'desktop') {
            assert.equal(await image.evaluate(node => getComputedStyle(node).borderRadius), '14px');
            const ratio = await image.evaluate(node => node.naturalWidth / node.naturalHeight);
            assert.ok(Math.abs(rect.width / rect.height - ratio) < 0.015, 'the visible bitmap reaches its rounded edges');
          }
          assert.ok(rect.height > 90 && rect.width > 90, `usable product photo at ${width}`);
          assert.ok(rect.y > label.y + label.height && rect.y + rect.height < notes.y, JSON.stringify({ route, width, slideId, rect, notes }));
        }
        const actual = await gallery.boundingBox();
        assert.ok(Math.abs(actual.height - initial.height) < 1, 'changing tabs does not shift page layout');
        if (width === 1440 || (width === 390 && i === 1)) {
          const dir = path.join(root, '../.tmp/hero-refresh-review');
          fs.mkdirSync(dir, {recursive:true});
          await page.locator('.hero').screenshot({style: '.site-header, .skip-link, .image-preview { visibility: hidden !important; }', path:path.join(dir, `${route}-${width}-${slideId}.png`)});
        }
      }
    }
    await context.close();
  }
  console.log('PASS refreshed hero: VI/EN, three real screenshot panels, three flat underlined tabs at the upper right and 1440/768/390/320 widths.');
}

async function verifyDownloadPicker(browser, base) {
  const api = 'https://api.github.com/repos/Lmnhutw/YourSafe/releases/latest';
  const installer = 'https://github.com/Lmnhutw/YourSafe/releases/latest/download/YourSafe-setup.exe';
  const zip = 'https://github.com/Lmnhutw/YourSafe/releases/download/v1.2.3/YourSafe-1.2.3-win-x64.zip';
  const release = { tag_name: 'v1.2.3', assets: [
    { name: 'YourSafe-extension-1.2.3.zip', browser_download_url: 'https://example.test/extension.zip' },
    { name: 'YourSafe-1.2.3-win-x64.zip', browser_download_url: zip },
  ] };
  for (const route of ['home', 'home-en']) {
    const context = await offlineContext(browser, { reducedMotion: 'reduce' });
    const page = await context.newPage();
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    let lookups = 0;
    await context.route(api, request => { lookups++; return request.fulfill({ json: release }); });
    for (const width of [1440, 1024, 768, 390, 320]) {
      await page.setViewportSize({ width, height: 900 });
      await page.goto(`${base}${route}`);
      await page.evaluate(() => document.fonts.ready);
      await page.evaluate(() => latestRelease);
      const initialLookups = lookups;
      const controls = page.locator('[data-download-control]');
      const links = page.locator('[data-download-link]');
      const notes = page.locator('[data-download-description]');
      assert.equal(await controls.count(), 2, 'hero and closing each have a picker');
      assert.deepEqual(await links.evaluateAll(items => items.map(item => item.href)), [installer, installer], 'installer is the default');
      assert.equal(await notes.evaluateAll(items => items.every(item => item.textContent.startsWith('YourSafe-setup.exe ·'))), true, 'default instructions show the real installer filename');
      assert.equal(await page.locator('[data-download-package="installer"][aria-pressed="true"]').count(), 2);
      assert.equal(await links.first().evaluate(link => link.firstElementChild.tagName.toLowerCase()), 'svg', 'download icon is before the label');
      for (const control of await controls.all()) {
        const toggle = control.locator('.download-toggle');
        await toggle.click();
        assert.equal(await toggle.getAttribute('aria-expanded'), 'true');
        const menu = await control.locator('.download-menu').boundingBox();
        assert.ok(menu.x >= 0 && menu.x + menu.width <= width, `dropdown fits at ${width}`);
        assert.equal(await control.locator('[aria-pressed="true"]').evaluate(element => element === document.activeElement), true);
        assert.equal(await control.locator('.download-menu button').first().evaluate(element => {
          const bounds = element.getBoundingClientRect();
          return element.contains(document.elementFromPoint(bounds.x + bounds.width / 2, bounds.y + bounds.height / 2));
        }), true, 'dropdown is not hidden behind page content');
        await page.keyboard.press('Escape');
        assert.equal(await toggle.getAttribute('aria-expanded'), 'false');
        assert.equal(await toggle.evaluate(element => element === document.activeElement), true);
      }
      assert.equal(lookups, initialLookups, 'opening a picker does not fetch release data');
      const hero = controls.first();
      await hero.locator('.download-toggle').focus();
      await page.keyboard.press('ArrowDown');
      await page.keyboard.press('Tab');
      await page.keyboard.press('Enter');
      await page.waitForFunction(expected => [...document.querySelectorAll('[data-download-link]')].every(link => link.href === expected), zip);
      assert.deepEqual(await notes.evaluateAll(items => items.map(item => item.textContent)), await notes.evaluateAll(items => items.map(item => item.dataset.portableDescription.replace('{filename}', 'YourSafe-1.2.3-win-x64.zip'))), 'actual ZIP filename and instructions update in both locations');
      assert.equal(await page.locator('[data-download-package="portable"][aria-pressed="true"]').count(), 2);
      assert.equal(await hero.locator('.download-menu').isVisible(), false, 'selection closes the dropdown');
      const closing = controls.last();
      await closing.locator('.download-toggle').click();
      await closing.locator('[data-download-package="installer"]').click();
      assert.deepEqual(await links.evaluateAll(items => items.map(item => item.href)), [installer, installer]);
      assert.deepEqual(await notes.evaluateAll(items => items.map(item => item.textContent)), await notes.evaluateAll(items => items.map(item => item.dataset.installerDescription)), 'installer instructions are restored');
      await closing.locator('.download-toggle').click();
      await closing.locator('[data-download-package="portable"]').click();
      assert.equal(lookups, initialLookups, 'both pickers reuse the initial release lookup');
      await page.evaluate(() => document.addEventListener('click', event => { if (event.target.closest('[data-download-link]')) event.preventDefault(); }));
      const before = await page.evaluate(() => window.dataLayer.length);
      await links.last().click();
      assert.deepEqual(await page.evaluate(() => Array.from(window.dataLayer.at(-1))), ['event', 'download_click', { location: 'closing', platform: 'windows' }]);
      assert.equal(await page.evaluate(() => window.dataLayer.length), before + 1, 'one analytics event for the download');
      await hero.locator('.download-toggle').click();
      await page.locator('.hero-copy h2').click();
      assert.equal(await hero.locator('.download-menu').isVisible(), false, 'outside click closes the menu');
      await hero.locator('.download-toggle').click();
      await page.keyboard.press('Tab');
      assert.equal(await hero.locator('.download-menu').isVisible(), false, 'Tab leaving the last option closes the menu');
      assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true, `selected ZIP fits at ${width}`);
    }
    assert.deepEqual(errors, []);
    await context.close();
  }
  console.log('PASS verifyDownloadPicker: default installer, icon/caret, EN/VI hero/footer synchronization, dynamic instructions, ZIP asset selection/cache, keyboard/Escape/Tab/outside click, analytics and 1440/1024/768/390/320 layouts.');

  const versionedName = 'YourSafe-v1-2-3.exe';
  const versionedUrl = `https://github.com/Lmnhutw/YourSafe/releases/download/v1.2.3/${versionedName}`;
  for (const route of ['home', 'home-en']) {
    const context = await offlineContext(browser, { reducedMotion: 'reduce' });
    const page = await context.newPage();
    await context.route(api, request => request.fulfill({
      json: { ...release, assets: [...release.assets, { name: versionedName, browser_download_url: versionedUrl }] },
    }));
    await context.route(versionedUrl, request => request.fulfill({
      contentType: 'application/octet-stream',
      headers: { 'Content-Disposition': `attachment; filename="${versionedName}"` },
      body: 'synthetic download fixture',
    }));
    await page.goto(`${base}${route}`);
    await page.waitForFunction(expected => [...document.querySelectorAll('[data-download-link]')].every(link => link.href === expected), versionedUrl);
    assert.equal(await page.locator('.header-download').getAttribute('href'), versionedUrl);
    assert.equal(await page.locator('[data-download-description]').evaluateAll(items => items.every(item => item.textContent.startsWith('YourSafe-v1-2-3.exe'))), true);
    const download = await Promise.all([page.waitForEvent('download'), page.locator('[data-download-link]').first().click()]).then(([file]) => file);
    assert.equal(download.suggestedFilename(), versionedName);
    await context.close();
  }
  {
    const context = await offlineContext(browser);
    const page = await context.newPage();
    await context.route(api, request => request.fulfill({ json: {
      ...release, assets: [{ name: versionedName, browser_download_url: `https://example.test/${versionedName}` }],
    } }));
    await page.goto(`${base}home`);
    await page.evaluate(() => latestRelease);
    assert.equal(await page.locator('[data-download-link]').first().getAttribute('href'), installer, 'untrusted versioned installer falls back to the official installer');
    await context.close();
  }
  console.log('PASS versioned installer: expected download filename, both languages, and trusted fallback.');

  for (const failure of ['http-error', 'missing-zip', 'untrusted-url', 'network-error']) {
    const context = await offlineContext(browser, { reducedMotion: 'reduce' });
    const page = await context.newPage();
    await context.route(api, request => {
      if (failure === 'network-error') return request.abort();
      if (failure === 'http-error') return request.fulfill({ status: 503, body: '' });
      if (failure === 'missing-zip') return request.fulfill({ json: { assets: [] } });
      return request.fulfill({ json: { tag_name: 'v1.2.3', assets: [{ name: 'YourSafe-1.2.3-win-x64.zip', browser_download_url: 'https://example.test/YourSafe-1.2.3-win-x64.zip' }] } });
    });
    await page.goto(`${base}home-en`);
    await page.locator('.hero-copy .download-toggle').click();
    await page.locator('#hero-download-menu [data-download-package="portable"]').click();
    await page.waitForFunction(() => document.querySelector('[data-download-description]').textContent.includes('Open the release page'));
    assert.deepEqual(await page.locator('[data-download-link]').evaluateAll(items => items.map(item => item.href)), [
      'https://github.com/Lmnhutw/YourSafe/releases/latest', 'https://github.com/Lmnhutw/YourSafe/releases/latest',
    ], 'unavailable ZIP falls back to the trusted release page');
    await context.close();
  }
  const context = await offlineContext(browser, { reducedMotion: 'reduce' });
  let pending;
  await context.route(api, request => { pending = request; });
  const page = await context.newPage();
  await page.goto(`${base}home`);
  await page.locator('.hero-copy .download-toggle').click();
  await page.locator('#hero-download-menu [data-download-package="portable"]').click();
  await page.waitForFunction(() => document.querySelector('[data-download-description]').textContent.includes('Đang tìm'));
  await page.locator('.hero-copy .download-toggle').click();
  await page.locator('#hero-download-menu [data-download-package="installer"]').click();
  assert.ok(pending);
  await pending.fulfill({ json: release });
  await page.waitForFunction(() => portableState === 'ready');
  assert.deepEqual(await page.locator('[data-download-link]').evaluateAll(items => items.map(item => item.href)), [installer, installer], 'late ZIP lookup cannot replace an installer selection');
  await context.close();

  const noJs = await offlineContext(browser, { javaScriptEnabled: false });
  const plain = await noJs.newPage();
  for (const route of ['home', 'home-en']) {
    await plain.goto(`${base}${route}`);
    assert.equal(await plain.locator('.download-toggle:visible').count(), 0);
    assert.deepEqual(await plain.locator('[data-download-link]').evaluateAll(items => items.map(item => item.href)), [installer, installer], 'installer remains available without JavaScript');
  }
  await noJs.close();
  console.log('PASS verifyDownloadFallback: HTTP/network/missing ZIP/untrusted URL fallback, stale-response handling and no-JS installer links.');
}

async function verifyLanguages(browser, base) {
  for (const javaScriptEnabled of [true, false]) {
    const context = await offlineContext(browser, { javaScriptEnabled, reducedMotion: 'reduce' });
    const page = await context.newPage();
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    for (const width of [1440, 1024, 961, 960, 768, 390, 320]) {
      await page.setViewportSize({ width, height: 900 });
      for (const route of ['home', 'demo-login', 'privacy-policy']) {
        await page.goto(`${base}${route}`);
        for (const language of ['vi', 'en']) {
          const suffix = language === 'en' ? '-en' : '';
          if (language === 'en') {
            await page.locator('.language-switch > summary').click();
            await page.locator('.language-switch a[lang="en"]').click();
          }
          assert.equal(page.url(), `${base}${route}${suffix}`, 'switch stays on the same page');
          assert.equal(await page.locator('html').getAttribute('lang'), language);
          assert.equal(await page.locator('.language-switch a[aria-current="page"]').getAttribute('lang'), language);
          if (javaScriptEnabled) {
            await page.evaluate(() => document.fonts.ready);
            assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true, `${route}/${language} fits at ${width}`);
            const links = await page.locator('a[href^="./"]:not(.language-switch a)').evaluateAll(items => items.map(item => item.getAttribute('href')));
            assert.ok(links.every(link => language === 'en' ? link.includes('-en') : !link.includes('-en')), 'internal navigation keeps the language');
            if (route === 'home') {
              await page.locator('[data-slide="1"]').click();
              await assertSlide(page, 1);
              await page.locator('[data-slide="0"]').click();
            }
          }
          const globe = page.locator('.language-switch > summary');
          assert.equal(await globe.isVisible(), true, 'globe is visible outside the mobile menu');
          assert.equal(await page.locator('.site-header > :last-child').getAttribute('class'), 'language-switch', 'globe is the final header control');
          const globeBounds = await globe.boundingBox();
          const downloadBounds = await page.locator('.header-download').boundingBox();
          assert.ok(globeBounds.width >= 44 && globeBounds.height >= 44, 'globe has a full touch target');
          assert.ok(globeBounds.x >= downloadBounds.x + downloadBounds.width, 'globe is to the right of download');
          assert.equal(await page.locator('.language-switch a[lang="en"]').isVisible(), false, 'language options start collapsed');
          await globe.click();
          assert.equal(await page.locator('.language-switch a[lang="vi"]').isVisible(), true);
          assert.equal(await page.locator('.language-switch a[lang="en"]').isVisible(), true);
          assert.equal(await globe.locator('svg circle').count(), 1, 'trigger uses the globe icon');
          assert.equal(await globe.evaluate(element => getComputedStyle(element, '::after').content), 'none', 'FAQ plus/minus styles do not leak into the globe');
          const languageMenu = await page.locator('.language-menu').boundingBox();
          assert.ok(languageMenu.x >= 0 && languageMenu.x + languageMenu.width <= width, 'language dropdown fits viewport');
          if (javaScriptEnabled) {
            assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true, 'language menu fits');
            for (const link of await page.locator('.language-switch a').all()) {
              const bounds = await link.boundingBox();
              assert.ok(bounds.width >= 36 && bounds.height >= 44, 'language links have usable touch targets');
            }
            await page.keyboard.press('Escape');
            assert.equal(await page.locator('.language-switch').getAttribute('open'), null, 'Escape closes language dropdown');
            assert.equal(await globe.evaluate(element => element === document.activeElement), true, 'Escape returns focus to globe');
            await globe.press('Enter');
            await page.mouse.click(1, 200);
            assert.equal(await page.locator('.language-switch').getAttribute('open'), null, 'outside click closes language dropdown');
          } else {
            await globe.click();
          }
        }
        await page.locator('.language-switch > summary').press('Enter');
        await page.locator('.language-switch a[lang="vi"]').press('Enter');
        assert.equal(page.url(), `${base}${route}`, 'keyboard switching returns to Vietnamese');
      }
    }
    assert.deepEqual(errors, []);
    await context.close();
  }

  const context = await offlineContext(browser, { reducedMotion: 'reduce' });
  const page = await context.newPage();
  await page.goto(`${base}home-en`);
  await page.locator('.site-nav a[href="./demo-login-en"]').click();
  assert.equal(await page.locator('h1').innerText(), 'Try autofill\nwith YourSafe.');
  await page.locator('.demo-home a[href="./home-en"]').click();
  await page.locator('.faq-privacy a').click();
  assert.equal(await page.locator('h1').innerText(), 'Privacy policy');
  await page.locator('.demo-home a[href="./home-en#faq"]').click();
  assert.equal(page.url(), `${base}home-en#faq`, 'privacy returns to the English FAQ');
  await page.locator('.site-header a.brand[href="#home"]').click();
  assert.equal(page.url(), `${base}home-en#home`, 'the home link keeps the clean English URL');
  const assets = await page.locator('img').evaluateAll(images => images.map(image => image.getAttribute('src')));
  for (const asset of new Set(assets)) {
    const response = await context.request.get(new URL(asset, page.url()).href);
    assert.equal(response.ok(), true, `English asset loads: ${asset}`);
  }
  await context.close();
  console.log('PASS verifyLanguages: EN/VI switching, keyboard, no-JS, language-preserving navigation, carousel, assets and 1440/1024/961/960/768/390/320 layouts.');
}

async function verifyEnglishDemo(browser, base) {
  const context = await offlineContext(browser, { reducedMotion: 'reduce' });
  await context.addInitScript(() => {
    Object.defineProperty(navigator, 'clipboard', { value: { writeText: async text => { window.copiedAddress = text; } } });
  });
  const page = await context.newPage();
  await page.goto(`${base}demo-login-en`);
  await page.waitForLoadState('networkidle');
  const requests = [];
  page.on('request', request => requests.push(request.url()));
  await page.getByRole('button', { name: 'Copy', exact: true }).click();
  assert.equal(await page.locator('#address-status').textContent(), 'Address copied.');
  assert.equal(await page.evaluate(() => window.copiedAddress), `${base}demo-login-en`);
  await page.evaluate(() => { navigator.clipboard.writeText = async () => { throw new Error('denied'); }; });
  await page.getByRole('button', { name: 'Copy', exact: true }).click();
  assert.equal(await page.locator('#address-status').textContent(), 'Could not copy. Select and copy the address above.');
  await page.getByLabel('Username', { exact: true }).fill('demo@example.test');
  await page.getByLabel('Password', { exact: true }).fill('fake-demo-password');
  await page.getByLabel('Password', { exact: true }).press('Enter');
  assert.equal(await page.locator('#login-success').isVisible(), true);
  assert.equal(await page.locator('#demo-status').textContent(), 'Demo sign-in complete');
  assert.equal(await page.locator('#demo-password').inputValue(), '');
  await page.getByRole('button', { name: 'Try again', exact: true }).click();
  assert.equal(await page.getByLabel('Username', { exact: true }).inputValue(), '');
  assert.equal(await page.getByLabel('Username', { exact: true }).evaluate(element => element === document.activeElement), true);
  await page.getByRole('button', { name: 'Sign in', exact: true }).click();
  assert.equal(await page.locator('#login-success').isVisible(), true, 'empty demo input still succeeds');
  assert.deepEqual(requests, [], 'demo interaction sends no requests');
  assert.deepEqual(await page.evaluate(() => [localStorage.length, sessionStorage.length, document.cookie]), [0, 0, '']);
  await context.close();

  for (const javaScriptEnabled of [true, false]) {
    const blocked = await offlineContext(browser, { javaScriptEnabled });
    if (javaScriptEnabled) await blocked.route('**/demo-login.js', route => route.abort());
    const disabled = await blocked.newPage();
    await disabled.goto(`${base}demo-login-en`);
    assert.equal(await disabled.getByLabel('Password', { exact: true }).isDisabled(), true, 'demo stays disabled if its handler cannot run');
    await blocked.close();
  }
  console.log('PASS verifyEnglishDemo: localized copy success/failure, correct page address, keyboard sign-in/reset, no requests/storage and no-JS/script-failure safety.');
}

async function verifyAnalytics(browser, base) {
  const context = await offlineContext(browser, { reducedMotion: 'reduce', viewport: { width: 1440, height: 900 } });
  const page = await context.newPage();
  const queue = () => page.evaluate(() => window.dataLayer.map(command => Array.from(command)));
  for (const route of ['', 'home', 'home.html', 'privacy-policy', 'home-en', 'privacy-policy-en']) {
    const privacy = route.startsWith('privacy-policy');
    const english = route.includes('-en');
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(`${base}${route}?private=do-not-track#private-fragment`);
    const tag = page.locator('script[src^="https://www.googletagmanager.com/gtag/js"]');
    assert.equal(await tag.count(), 1, 'one Google tag per document');
    assert.equal(await tag.getAttribute('src'), 'https://www.googletagmanager.com/gtag/js?id=G-1GP0TS974S');
    assert.equal(await tag.getAttribute('async'), '', 'Google tag loads asynchronously');
    assert.equal(await page.locator('script[src="./analytics.js"]').getAttribute('defer'), '', 'local initialization does not block rendering');
    const initial = await queue();
    assert.equal(initial.length, 2, 'only js and config initialize analytics');
    assert.equal(initial[0][0], 'js');
    assert.equal(initial[1][0], 'config');
    assert.equal(initial[1][1], 'G-1GP0TS974S');
    assert.equal(initial[1][2].page_location, `${base}${route}`, 'page URL excludes query and fragment');
    assert.equal(initial[1][2].allow_google_signals, false);
    assert.equal(initial[1][2].allow_ad_personalization_signals, false);
    assert.equal(initial[1][2].send_page_view, undefined, 'config sends the automatic page_view');
    await page.addScriptTag({ url: `${base}analytics.js` });
    assert.deepEqual(await queue(), initial, 'loading initialization twice does not duplicate config or listeners');
    // Cancel navigation after the analytics handler has observed a real user click.
    await page.evaluate(() => {
      document.addEventListener('click', event => event.preventDefault());
      document.addEventListener('auxclick', event => event.preventDefault());
      document.querySelectorAll('details').forEach(details => { details.open = true; });
    });
    if (!privacy) {
      assert.equal(await page.locator('.faq-privacy a').getAttribute('href'), english ? './privacy-policy-en' : './privacy-policy');
      await page.locator('[aria-controls="showcase-extension"]').press('Enter');
      assert.equal(await page.locator('a[data-analytics-event="download_click"]').count(), 4);
      assert.equal(await page.locator('a[data-analytics-event="github_click"]').count(), 5);
      assert.equal(await page.locator('a[data-analytics-event="extension_click"]').count(), 5);
      assert.equal(await page.locator(`a[href="${extensionStoreUrl}"]`).count(), 2, 'installation links open the published extension');
      for (const selector of ['a[href$="/YourSafe-setup.exe"]', 'a[href="#extension"]', `a[href="${extensionStoreUrl}"]`]) {
        assert.equal(await page.locator(`${selector}:not([data-analytics-event])`).count(), 0, `all relevant ${selector} links are tracked`);
      }
    }
    const links = page.locator('a[data-analytics-event]');
    for (const link of await links.all()) {
      const name = await link.getAttribute('data-analytics-event');
      const location = await link.getAttribute('data-analytics-location');
      if (name === 'download_click') assert.equal(await link.getAttribute('href'), 'https://github.com/Lmnhutw/YourSafe/releases/latest/download/YourSafe-setup.exe', 'download links target the latest installer directly');
      const before = (await queue()).length;
      await link.hover();
      await link.evaluate(element => element.click());
      assert.equal((await queue()).length, before, 'hover and programmatic clicks are not tracked');
      await link.click();
      const after = await queue();
      assert.equal(after.length, before + 1, 'one event per real click');
      const expected = { location };
      if (name === 'download_click') expected.platform = 'windows';
      if (name === 'extension_click') expected.browser = 'chrome_edge_brave';
      assert.deepEqual(after.at(-1), ['event', name, expected], 'only fixed event metadata is collected');
    }
    if (privacy) {
      for (const width of [390, 320]) {
        await page.setViewportSize({ width, height: 844 });
        assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true, `analytics disclosure fits at ${width}`);
      }
    }
    const before = (await queue()).length;
    await links.first().press('Enter');
    assert.equal((await queue()).length, before + 1, 'keyboard activation is tracked once');
    await links.first().click({ button: 'middle' });
    assert.equal((await queue()).length, before + 2, 'middle click is tracked once');
    await page.locator('.brand').first().press('Enter');
    assert.equal((await queue()).length, before + 2, 'unmarked links are not tracked');
  }
  await page.route('https://www.googletagmanager.com/**', route => route.abort());
  for (const route of ['privacy', 'privacy.html']) {
    await page.goto(`${base}${route}`);
    await page.waitForURL(`${base}privacy-policy`);
    assert.equal(await page.locator('section[aria-labelledby="privacy-website"] a').first().getAttribute('href'), 'https://policies.google.com/technologies/partner-sites', 'legacy policy links reach the shortened disclosure');
  }
  await page.goto(`${base}home`, { referer: `${base}privacy-policy?email=do-not-track` });
  assert.equal((await queue())[1][2].page_referrer, new URL(base).origin, 'referrer only contains the origin');
  await page.setViewportSize({ width: 390, height: 844 });
  await page.locator('.menu-toggle').click();
  assert.equal(await page.locator('.site-nav').isVisible(), true, 'blocked analytics does not break navigation');
  await page.keyboard.press('Escape');
  await page.evaluate(() => document.addEventListener('click', event => event.preventDefault()));
  await page.locator('.header-download').press('Enter');
  assert.equal((await queue()).at(-1)[1], 'download_click', 'clicks queue safely when Google is blocked');
  await page.goto(`${base}demo-login`);
  assert.equal(await page.locator('.header-download').getAttribute('href'), 'https://github.com/Lmnhutw/YourSafe/releases/latest/download/YourSafe-setup.exe', 'protected demo also links directly to the installer');
  assert.equal(await page.locator('script[src*="analytics"], script[src*="googletagmanager"]').count(), 0, 'credential demo stays free of third-party analytics');
  assert.match(await page.locator('meta[http-equiv="Content-Security-Policy"]').getAttribute('content'), /connect-src 'none'/);
  assert.ok(fs.readFileSync(path.join(root, '../.github/workflows/website-pages.yml'), 'utf8').includes('website/analytics.js'), 'Pages workflow publishes analytics script');
  await context.close();
  console.log('PASS: GA4 async tag, automatic page_view config, duplicate initialization guard, all download/repository/extension links, actual clicks only, fixed parameters, clean page URLs and protected demo.');
}

async function assertSlide(page, index) {
  const state = await page.locator(".showcase").evaluate((showcase) => ({
    slides: [...showcase.querySelectorAll(".showcase-slide")].map((slide) => ({ hidden: slide.hidden, inert: slide.inert, ariaHidden: slide.getAttribute('aria-hidden') })),
    current: [...showcase.querySelectorAll("[data-slide]")].map((button) => button.getAttribute("aria-current")),
  }));
  state.slides.forEach((slide, position) => {
    assert.equal(slide.inert, position !== index);
    assert.equal(slide.ariaHidden, String(position !== index));
    if (position === index) assert.equal(slide.hidden, false);
  });
  assert.deepEqual(state.current, [0, 1, 2].map((position) => String(position === index)));
}

async function verifySliderFade(browser, base) {
  const context = await offlineContext(browser, { reducedMotion: 'no-preference' });
  const page = await context.newPage();
  for (const width of [1440, 390]) {
    await page.setViewportSize({ width, height: 900 });
    await page.goto(base);
    assert.equal(await page.locator('.showcase-autoplay').count(), 0);
    await page.locator('[data-direction="1"]').click();
    const motion = await page.locator('.showcase-slides').evaluate(stage => {
      const animations = stage.getAnimations({ subtree: true });
      animations.forEach(animation => { animation.pause(); animation.currentTime = 200; });
      const bounds = stage.getBoundingClientRect();
      return { frames: animations.map(animation => animation.effect.getKeyframes().map(frame => frame.opacity)),
        offsets: [...stage.querySelectorAll('.showcase-slide:not([hidden])')].map(slide => slide.getBoundingClientRect().x - bounds.x),
        opacity: [...stage.querySelectorAll('.showcase-slide:not([hidden])')].map(slide => Number(getComputedStyle(slide).opacity)) };
    });
    assert.deepEqual(motion.frames, [['1', '0'], ['0', '1']]);
    assert.ok(motion.offsets.every(x => Math.abs(x) < 1), 'fade does not move the slides horizontally');
    assert.ok(motion.opacity.every(value => value > 0 && value < 1), 'both slides crossfade');
    await page.locator('.showcase-slides').evaluate(stage => stage.getAnimations({ subtree: true }).forEach(animation => animation.play()));
    await page.waitForFunction(() => document.querySelector('.showcase-slides').getAnimations({ subtree: true }).length === 0);
    assert.equal(await page.locator('.showcase-slide:not([hidden])').count(), 1, 'outgoing slide is removed after motion');
    await page.locator('[data-direction="-1"]').click();
    const reverse = await page.locator('.showcase-slides').evaluate(stage => stage.getAnimations({ subtree: true }).map(animation => animation.effect.getKeyframes().map(frame => frame.opacity)));
    assert.deepEqual(reverse, [['1', '0'], ['0', '1']]);
    await page.locator('[data-direction="1"]').click();
    await page.locator('[data-direction="1"]').click();
    await assertSlide(page, 2);
    await page.emulateMedia({ reducedMotion: 'reduce' });
    await page.waitForFunction(() => document.querySelector('.showcase-slides').getAnimations({ subtree: true }).length === 0);
    assert.equal(await page.locator('.showcase-slide:not([hidden])').count(), 1, 'reduced motion cancels the transition');
    await page.emulateMedia({ reducedMotion: 'no-preference' });
  }
  await context.close();
}

async function verifyPrivacyAndClosing(browser, base) {
  const context = await offlineContext(browser, { reducedMotion: 'reduce' });
  const page = await context.newPage();
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  for (const width of [1920, 1440, 1280, 1100, 1024, 961, 960, 768, 681, 680, 390, 320]) {
    await page.setViewportSize({ width, height: 900 });
    await page.goto(base);
    await page.evaluate(() => document.fonts.ready);
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true, `home fits at ${width}`);
    assert.equal(await page.locator('.site-nav a[href="./demo-login"]').textContent(), 'Demo');
    assert.equal(await page.locator('.site-nav a[href="#extension"]').textContent(), 'Tiện ích');
    assert.equal(await page.locator('.extension-actions .button-primary').getAttribute('href'), extensionStoreUrl);
    assert.equal(await page.locator('.extension-actions .text-link').getAttribute('href'), './demo-login');
    assert.equal(await page.locator('.closing-extension-actions a[href="#extension"]').count(), 1);
    const extensionLayout = await page.locator('.feature-extension').evaluate(panel => {
      const title = panel.querySelector('h2').getBoundingClientRect();
      const bounds = panel.getBoundingClientRect();
      const images = [...panel.querySelectorAll('.extension-visuals .product-image')].map(image => image.getBoundingClientRect());
      const download = panel.querySelector('.extension-actions .button-primary').getBoundingClientRect();
      const demo = panel.querySelector('.extension-actions .text-link').getBoundingClientRect();
      return {
        imagesFit: images.length === 2 && images.every(image => image.top >= title.top && image.bottom <= bounds.bottom && image.left >= bounds.left && image.right <= bounds.right),
        actionsBeside: download.right < demo.left && Math.abs((download.top + download.bottom) / 2 - (demo.top + demo.bottom) / 2) < 1,
      };
    });
    assert.equal(extensionLayout.imagesFit, true, `extension images stay below title and inside panel at ${width}`);
    if (width >= 1280) assert.equal(extensionLayout.actionsBeside, true, `download and demo actions sit beside each other at ${width}`);
    if (width <= 960) {
      await page.getByRole('button', { name: 'Menu' }).click();
      assert.equal(await page.getByRole('link', { name: 'Demo', exact: true }).isVisible(), true);
      assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true, `open menu fits at ${width}`);
      await page.keyboard.press('Escape');
    }
    const socialsAbove = await page.locator('.footer-copyright').evaluate(element => {
      return element.querySelector('.footer-socials').getBoundingClientRect().bottom <= element.querySelector('p').getBoundingClientRect().top;
    });
    assert.equal(socialsAbove, true, `footer icons above copyright at ${width}`);
    const link = page.locator('.faq-privacy a');
    assert.equal(await link.getAttribute('href'), './privacy-policy');
    if (width > 960) {
      const installHeadings = await page.locator('.install-steps h3').evaluateAll(headings => headings.map(heading => heading.getBoundingClientRect().top));
      assert.ok(Math.max(...installHeadings) - Math.min(...installHeadings) < 1, `installation steps align at ${width}`);
      const layout = await page.evaluate(() => ({
        footer: document.querySelector('.site-footer').getBoundingClientRect().toJSON(),
        closing: document.querySelector('.closing-inner').getBoundingClientRect().toJSON(),
        section: document.querySelector('.closing').getBoundingClientRect().toJSON(),
        brand: document.querySelector('.footer-brand').getBoundingClientRect().toJSON(),
        feedback: document.querySelector('.footer-feedback').getBoundingClientRect().toJSON(),
        feedbackText: document.querySelector('.footer-feedback p').getBoundingClientRect().toJSON(),
      }));
      assert.ok(layout.footer.height < 160, `compact footer at ${width}`);
      assert.ok(layout.section.height >= 464, `restored CTA height at ${width}`);
      assert.ok(Math.abs(layout.closing.x - Math.min(width * 0.0525, 100)) < 1, `CTA desktop gutter at ${width}`);
      assert.ok(Math.abs(layout.closing.x - (width - layout.closing.right)) < 1, `equal CTA outer spacing at ${width}`);
      assert.ok(Math.abs(layout.brand.x - layout.closing.x) < 1 && Math.abs(layout.feedback.right - layout.closing.right) < 1, `footer aligns with CTA at ${width}`);
      assert.ok(Math.abs(layout.feedbackText.right - layout.feedback.right) < 1, `feedback text uses its full column at ${width}`);
      assert.equal(layout.footer.width, width, `footer spans desktop at ${width}`);
    }
    if ([1920, 1440, 390].includes(width)) {
      await page.locator('.feature-extension').screenshot({ path: path.join(root, `../.impeccable/review/extension-install-${width}.png`), style: '.site-header, .skip-link { visibility: hidden !important; }' });
      await page.locator('#faq').screenshot({ path: path.join(root, `../.impeccable/review/faq-${width}.png`) });
      await page.locator('.closing').screenshot({ path: path.join(root, `../.impeccable/review/closing-${width}.png`) });
      await page.locator('.site-footer').screenshot({ path: path.join(root, `../.impeccable/review/footer-${width}.png`) });
    }
    if ([1440, 390].includes(width)) {
      await page.locator('.install-guide summary').click();
      await page.locator('#install').screenshot({ path: path.join(root, `../.impeccable/review/install-simple-${width}.png`), style: '.site-header, .skip-link { visibility: hidden !important; }' });
      await page.locator('.install-guide summary').click();
    }
    await link.click();
    assert.equal(page.url(), `${base}privacy-policy`);
    assert.equal(await page.title(), 'Chính sách quyền riêng tư — YourSafe');
    assert.equal(await page.locator('.privacy h1').textContent(), 'Chính sách quyền riêng tư');
    assert.equal(await page.locator('.privacy li').count(), 4);
    assert.equal(await page.locator('.privacy a[href^="mailto:"]').getAttribute('href'), 'mailto:lmnhut0211@gmail.com');
    await page.evaluate(() => document.fonts.ready);
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true, `privacy fits at ${width}`);
    if ([1440, 390].includes(width)) await page.screenshot({ path: path.join(root, `../.impeccable/review/privacy-${width}.png`), fullPage: true });
    await page.getByRole('link', { name: 'Về hỏi đáp' }).click();
    assert.equal(page.url(), `${base}home#faq`);
  }
  assert.deepEqual(errors, []);
  await context.close();
}

async function assertImage(image) {
  const state = await image.evaluate((img) => {
    const bounds = img.getBoundingClientRect();
    const style = getComputedStyle(img);
    return { width: bounds.width, height: bounds.height, naturalWidth: img.naturalWidth, naturalHeight: img.naturalHeight, declaredWidth: Number(img.getAttribute("width")), declaredHeight: Number(img.getAttribute("height")), radius: parseFloat(style.borderTopLeftRadius), fit: style.objectFit, alt: img.alt };
  });
  assert.ok(state.naturalWidth > 0 && state.width > 0, "product image loaded and visible");
  assert.equal(state.declaredWidth, state.naturalWidth, "declared image width");
  assert.equal(state.declaredHeight, state.naturalHeight, "declared image height");
  assert.ok(state.fit === 'contain' || Math.abs(state.width / state.height - state.naturalWidth / state.naturalHeight) < 0.005, "native image aspect ratio or contained image in a fixed gallery stage");
  assert.ok(state.radius >= 8, "image itself has rounded edges");
  assert.notEqual(state.fit, "cover", "image is not cropped");
  assert.ok(state.alt.length > 20, "descriptive image alternative");
}

async function swipe(page, start, end, cancel = false) {
  await page.locator(".showcase-slides").evaluate((stage, { start, end, cancel }) => {
    stage.dispatchEvent(new PointerEvent("pointerdown", { bubbles: true, pointerType: "touch", isPrimary: true, clientX: start[0], clientY: start[1] }));
    stage.dispatchEvent(new PointerEvent(cancel ? "pointercancel" : "pointerup", { bubbles: true, pointerType: "touch", isPrimary: true, clientX: end[0], clientY: end[1] }));
  }, { start, end, cancel });
}

async function verifyStorageLayout(browser, base) {
  const context = await offlineContext(browser, { reducedMotion: 'reduce' });
  const page = await context.newPage();
  for (const width of [1920, 1536, 1440, 1280, 1024, 961, 960, 768, 681, 680, 390, 320]) {
    await page.setViewportSize({ width, height: 900 });
    await page.goto(base);
    await page.evaluate(() => document.fonts.ready);
    const layout = await page.locator('.storage-figure').evaluate(figure => {
      const bounds = figure.getBoundingClientRect();
      const items = [...figure.querySelectorAll('.storage-origin-title, .storage-computer, .storage-transfer, .storage-backup-title, .storage-destination')];
      const boxes = items.map(item => item.getBoundingClientRect());
      return {
        fits: items.every((item, index) => boxes[index].left >= bounds.left - 1 && boxes[index].right <= bounds.right + 1 && item.scrollWidth <= item.clientWidth + 1),
        inline: figure.querySelector('.storage-origin-title[style], .storage-backup-title[style]') !== null,
        labels: figure.getAttribute('aria-labelledby').split(' ').every(id => document.querySelectorAll(`#${id}`).length === 1),
        stacked: boxes.slice(1).every((box, index) => box.top >= boxes[index].bottom - 1),
        aligned: Math.abs(boxes[0].top - boxes[3].top) < 1,
      };
    });
    assert.equal(layout.fits, true, `storage titles and diagram fit at ${width}`);
    assert.equal(layout.inline, false, 'static storage styles belong in CSS');
    assert.equal(layout.labels, true, 'storage labels have unique IDs');
    assert.equal(width <= 680 ? layout.stacked : layout.aligned, true, `storage heading order at ${width}`);
    if ([1440, 768, 390].includes(width)) {
      await page.locator('.storage-figure').screenshot({ path: path.join(root, `../.impeccable/review/storage-${width}.png`) });
    }
  }
  await context.close();
  console.log('PASS: storage headings, unique accessible labels, no inline CSS and responsive layout at 12 widths from 320 to 1920.');
}

async function verifyStorage(browser, base) {
  const context = await offlineContext(browser, { reducedMotion: 'no-preference', viewport: { width: 1440, height: 900 } });
  const page = await context.newPage();
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  await page.goto(base);
  assert.equal(await page.locator('.storage-figure').evaluate(element => element.classList.contains('is-playing')), false, 'storage waits until visible');
  await page.locator('.storage-packet').evaluate(packet => {
    window.storageIterations = 0;
    window.storageEnds = 0;
    packet.addEventListener('animationiteration', () => window.storageIterations++);
    packet.addEventListener('animationend', () => window.storageEnds++);
  });
  await page.locator('.storage-figure').scrollIntoViewIfNeeded();
  await page.waitForFunction(() => document.querySelector('.storage-figure').classList.contains('is-playing'));
  assert.equal(await page.locator('.storage-replay').isDisabled(), true, 'no overlapping replay');
  const origin = await page.locator('.storage-screen').boundingBox();
  await page.waitForFunction(() => !document.querySelector('.storage-figure').classList.contains('is-playing'));
  assert.deepEqual(await page.evaluate(() => [window.storageIterations, window.storageEnds]), [2, 1], 'exactly three cycles then stop');
  assert.deepEqual(await page.locator('.storage-screen').boundingBox(), origin, 'original vault stays in place');
  assert.equal(await page.locator('.storage-replay').isEnabled(), true);
  await page.locator('.storage-replay').focus();
  await page.keyboard.press('Enter');
  await page.waitForFunction(() => document.querySelector('.storage-figure').classList.contains('is-playing'));
  await page.waitForFunction(() => !document.querySelector('.storage-figure').classList.contains('is-playing'));
  assert.deepEqual(await page.evaluate(() => [window.storageIterations, window.storageEnds]), [4, 2], 'keyboard text action replays three cycles');
  await page.evaluate(() => scrollTo({ top: 0, behavior: 'instant' }));
  await page.locator('.storage-figure').scrollIntoViewIfNeeded();
  assert.equal(await page.locator('.storage-figure').evaluate(element => element.classList.contains('is-playing')), false, 'scrolling back does not restart autoplay');
  await page.locator('.storage-replay').click();
  await page.waitForFunction(() => document.querySelector('.storage-figure').classList.contains('is-playing'));
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await page.waitForFunction(() => !document.querySelector('.storage-figure').classList.contains('is-playing'));
  assert.equal(await page.locator('.storage-replay').isDisabled(), true, 'reduced motion cancels and disables replay');
  await page.setViewportSize({ width: 390, height: 900 });
  await page.emulateMedia({ reducedMotion: 'no-preference' });
  await page.waitForFunction(() => !document.querySelector('.storage-replay').disabled);
  await page.locator('.storage-replay').click();
  const path = await page.locator('.storage-packet').evaluate(packet => {
    const [animation] = packet.getAnimations();
    animation.pause();
    animation.currentTime = 0;
    const start = packet.getBoundingClientRect();
    animation.currentTime = 1200;
    const end = packet.getBoundingClientRect();
    animation.play();
    return { x: end.x - start.x, y: end.y - start.y };
  });
  assert.equal(path.x, 0, 'mobile copy moves vertically');
  assert.ok(path.y > 0);
  await page.waitForFunction(() => !document.querySelector('.storage-figure').classList.contains('is-playing'));
  assert.deepEqual(errors, []);
  await context.close();
  console.log('PASS: storage starts on visibility, three finite cycles, original retained, keyboard/click text replay, no autoplay on re-entry, reduced-motion cancellation and vertical mobile path.');
}

async function verifyDemo(browser, base) {
  const { buildSync } = require('../browser-extension/node_modules/esbuild');
  const extensionFields = buildSync({ entryPoints: [path.join(root, '../browser-extension/src/fields.ts')],
    bundle: true, write: false, format: 'iife', globalName: 'YourSafeFields' }).outputFiles[0].text;
  const context = await offlineContext(browser, { reducedMotion: 'reduce' });
  await context.route(`${base}extension-fields.js`, route => route.fulfill({ contentType: 'text/javascript', body: extensionFields }));
  const page = await context.newPage();
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  page.on('response', response => { if (response.status() >= 400) errors.push(`${response.status()} ${response.url()}`); });
  await page.goto(base);
  await page.locator('.closing-demo a[href="./demo-login"]').click();
  assert.equal(page.url(), `${base}demo-login`);
  for (const width of [1440, 768, 390, 320]) {
    await page.setViewportSize({ width, height: 900 });
    await page.goto(`${base}demo-login`);
    await page.evaluate(() => document.fonts.ready);
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true, `demo overflow at ${width}`);
    assert.equal(await page.getByLabel('Tên đăng nhập').inputValue(), '');
    assert.equal(await page.getByLabel('Mật khẩu', { exact: true }).inputValue(), '');
    assert.equal(await page.getByLabel('Mật khẩu', { exact: true }).getAttribute('type'), 'password');
    const panel = await page.locator('.demo-panel').boundingBox();
    const guide = await page.locator('.demo-guide').boundingBox();
    assert.ok(width <= 680 ? panel.y < guide.y : guide.x < panel.x, `demo reading layout at ${width}`);
    if ([1440, 390].includes(width)) await page.screenshot({ path: path.join(root, `../.impeccable/review/demo-${width}.png`), fullPage: true });
  }
  await page.setViewportSize({ width: 1440, height: 900 });
  await page.goto(`${base}demo-login`);
  await page.addScriptTag({ url: `${base}extension-fields.js` });
  await page.evaluate(() => document.fonts.ready);
  const requests = [];
  page.on('request', request => requests.push({ url: request.url(), body: request.postData() }));
  // Exercise the extension's actual visibility, form-origin and field discovery/fill code.
  assert.equal(await page.evaluate(async () => {
    const fields = YourSafeFields.findFields();
    if (!fields || fields.username?.id !== 'demo-username' || fields.password.id !== 'demo-password') return false;
    await YourSafeFields.fillFields(fields, 'alex.demo@example.test', 'Demo-only-password!');
    return true;
  }), true);
  assert.equal(await page.getByLabel('Tên đăng nhập').inputValue(), 'alex.demo@example.test');
  assert.equal(await page.getByLabel('Mật khẩu', { exact: true }).inputValue(), 'Demo-only-password!');
  assert.equal(await page.locator('#login-success').isVisible(), false, 'fill never submits');
  await page.getByLabel('Mật khẩu', { exact: true }).press('Enter');
  assert.equal(await page.locator('#login-success').isVisible(), true);
  assert.equal(await page.locator('#demo-status').textContent(), 'Đăng nhập thử thành công');
  assert.equal(await page.locator('#success-title').evaluate(element => element === document.activeElement), true);
  await page.screenshot({ path: path.join(root, '../.impeccable/review/demo-success.png'), fullPage: true });
  await page.getByRole('button', { name: 'Thử lại', exact: true }).click();
  assert.equal(await page.getByLabel('Tên đăng nhập').inputValue(), '');
  assert.equal(await page.getByLabel('Mật khẩu', { exact: true }).inputValue(), '');
  assert.equal(await page.getByLabel('Tên đăng nhập').evaluate(element => element === document.activeElement), true);
  for (const [username, password] of [['not-an-email <demo>', 'x'], ['', '']]) {
    await page.getByLabel('Tên đăng nhập').fill(username);
    await page.getByLabel('Mật khẩu', { exact: true }).fill(password);
    await page.getByRole('button', { name: 'Đăng nhập', exact: true }).click();
    assert.equal(await page.locator('#login-success').isVisible(), true, 'all demo values accepted');
    await page.getByRole('button', { name: 'Thử lại', exact: true }).click();
  }
  assert.deepEqual(requests, [], 'filling, submit and reset never send credentials or navigate');
  assert.equal(page.url(), `${base}demo-login`);
  assert.deepEqual(await page.evaluate(() => ({ local: localStorage.length, session: sessionStorage.length, cookies: document.cookie })), { local: 0, session: 0, cookies: '' });
  await page.evaluate(() => Object.defineProperty(navigator.clipboard, 'writeText', { configurable: true, value: async text => { window.copiedAddress = text; } }));
  await page.getByRole('button', { name: 'Sao chép', exact: true }).click();
  assert.equal(await page.evaluate(() => window.copiedAddress), `${base}demo-login`);
  await page.evaluate(() => Object.defineProperty(navigator.clipboard, 'writeText', { value: async () => { throw new Error('denied'); } }));
  await page.getByRole('button', { name: 'Sao chép', exact: true }).click();
  assert.match(await page.locator('#address-status').textContent(), /Không sao chép được/);
  await page.getByLabel('Tên đăng nhập').fill('temporary-demo');
  await page.getByRole('link', { name: 'Về trang chủ' }).click();
  assert.equal(page.url(), `${base}home`);
  await page.goBack();
  assert.equal(await page.getByLabel('Tên đăng nhập').inputValue(), '', 'leaving the page clears inputs');
  await page.goto(new URL('/demo-login', base).href);
  assert.equal(await page.locator('#demo-address').textContent(), new URL('/demo-login', base).href);
  await page.goto(`${base}demo-login.html`);
  assert.equal(await page.locator('#demo-address').textContent(), `${base}demo-login`, 'legacy HTML entry displays the clean demo URL');
  assert.deepEqual(errors, []);
  await context.close();
  const noJs = await offlineContext(browser, { javaScriptEnabled: false });
  const plain = await noJs.newPage();
  await plain.goto(`${base}demo-login`);
  assert.equal(await plain.getByRole('button', { name: 'Đăng nhập', exact: true }).isDisabled(), true);
  assert.equal(await plain.getByLabel('Tên đăng nhập').isDisabled(), true, 'no-JS cannot submit secrets');
  await noJs.close();
  const blockedJs = await offlineContext(browser);
  await blockedJs.route('**/demo-login.js', route => route.abort());
  const blocked = await blockedJs.newPage();
  await blocked.goto(`${base}demo-login`);
  assert.equal(await blocked.getByLabel('Tên đăng nhập').isDisabled(), true, 'missing script cannot submit secrets');
  await blockedJs.close();
  console.log('PASS: demo CTA/base paths, 1440/768/390/320 layouts, actual extension field detection/fill, keyboard submit, arbitrary/empty input, reset/focus, no secret requests/storage, copy success/failure and no-JS/script-failure safety.');
}

(async () => {
  let browser;
  try {
    await new Promise((resolve) => server.listen(0, "127.0.0.1", resolve));
    const base = `http://127.0.0.1:${server.address().port}/YourSafe/`;
    browser = await chromium.launch({
      headless: true,
      channel: process.platform === "win32" ? "msedge" : undefined,
    });
    if (process.argv.includes('--features-only')) {
      await verifyFeaturesRefresh(browser, base);
      return;
    }
    if (process.argv.includes('--hero-only')) {
      await verifyHeroRefresh(browser, base);
      return;
    }
    if (process.argv.includes('--downloads-only')) {
      await verifyDownloadPicker(browser, base);
      return;
    }
    if (process.argv.includes('--languages-only')) {
      await verifyLanguages(browser, base);
      await verifyLanguages(browser, new URL('/', base).href);
      await verifyEnglishDemo(browser, base);
      return;
    }
    await verifyAnalytics(browser, base);
    if (process.argv.includes('--analytics-only')) return;
    await verifyHeroRefresh(browser, base);
    await verifyDownloadPicker(browser, base);
    await verifyFeaturesRefresh(browser, base);
    const errors = [];
    const layoutScores = [];
    const context = await offlineContext(browser, { reducedMotion: "reduce" });
    await context.addInitScript(() => {
      window.layoutShiftScore = 0;
      window.layoutShifts = [];
      new PerformanceObserver((entries) => {
        for (const entry of entries.getEntries()) {
          if (!entry.hadRecentInput) {
            window.layoutShiftScore += entry.value;
            window.layoutShifts.push({ value: entry.value, sources: entry.sources.map((source) => ({ node: source.node?.className, before: source.previousRect.toJSON(), after: source.currentRect.toJSON() })) });
          }
        }
      }).observe({ type: "layout-shift", buffered: true });
    });
    const page = await context.newPage();
    page.on("pageerror", (error) => errors.push(error.message));
    page.on("response", (response) => {
      if (response.status() >= 400)
        errors.push(`${response.status()} ${response.url()}`);
    });
    fs.mkdirSync(path.join(root, "../.impeccable/review"), { recursive: true });
    await verifyStorageLayout(browser, base);
    for (const width of [1440, 768, 390, 320]) {
      await page.setViewportSize({ width, height: 900 });
      await page.goto(base);
      await page.evaluate(() => document.fonts.ready);
      if ([1440, 390].includes(width)) await page.locator('.site-header').screenshot({ path: path.join(root, `../.impeccable/review/header-${width}.png`) });
      const compactHeader = await page.locator('.site-header').boundingBox();
      const compactDownload = await page.locator('.header-download').boundingBox();
      assert.ok(compactHeader.height <= 72, `compact header at ${width}`);
      assert.ok(compactDownload.height >= 44 && compactDownload.height <= 45, `compact accessible download at ${width}`);
      assert.equal(await page.locator("h1").textContent(), "YourSafe.");
      assert.equal(
        await page.evaluate(
          () => document.documentElement.scrollWidth <= innerWidth,
        ),
        true,
        `overflow at ${width}`,
      );
      const showcase = page.locator(".showcase");
      const initialBounds = await showcase.boundingBox();
      const initialDocumentY = initialBounds.y + await page.evaluate(() => scrollY);
      assert.equal(await showcase.getAttribute("role"), "region");
      assert.equal(await showcase.getAttribute("tabindex"), "0");
      await assertSlide(page, 0);
      assert.equal(await page.locator('.extension-context figcaption').count(), 1, 'preview caption belongs to its full-width figure');
      for (const index of [1, 2, 0]) {
        await page.locator(`[data-slide="${index}"]`).click();
        await assertSlide(page, index);
        const active = page.locator(".showcase-slide").nth(index);
        const images = await active.locator(".product-image:visible").all();
        for (const image of images) {
          await image.evaluate((img) => img.decode());
          await assertImage(image);
          const imageBounds = await image.boundingBox();
          const captionBounds = await active.locator(".showcase-footer").boundingBox();
          assert.ok(captionBounds.y >= imageBounds.y + imageBounds.height + 4, `showcase image and caption do not overlap at ${width}`);
        }
        assert.equal(await active.evaluate((article) => getComputedStyle(article).animationName), "none", "reduced-motion carousel");
        const bounds = await showcase.boundingBox();
        const documentY = bounds.y + await page.evaluate(() => scrollY);
        assert.ok(Math.abs(bounds.height - initialBounds.height) < 1 && Math.abs(documentY - initialDocumentY) < 1, `no gallery layout shift at ${width}`);
        if ([1440, 390].includes(width) && index > 0) {
          await showcase.screenshot({ path: path.join(root, `../.impeccable/review/showcase-${width}-${index}.png`) });
        }
      }
      await showcase.focus();
      for (const [key, index] of [["ArrowLeft", 2], ["ArrowRight", 0], ["End", 2], ["Home", 0]]) {
        await page.keyboard.press(key);
        await assertSlide(page, index);
      }
      await page.locator('[data-direction="-1"]').click();
      await assertSlide(page, 2);
      await page.locator('[data-direction="1"]').click();
      await assertSlide(page, 0);
      await swipe(page, [200, 100], [100, 110]);
      await assertSlide(page, 1);
      assert.equal(await page.locator("#showcase-extension .product-image:not(.showcase-image-secondary)").evaluate((link) => {
        let prevented;
        link.addEventListener("click", (event) => { prevented = event.defaultPrevented; event.preventDefault(); }, { once: true });
        link.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true, detail: 0 }));
        return prevented;
      }), false, "keyboard click is not consumed after a swipe");
      assert.equal(await page.locator("#showcase-extension .product-image:not(.showcase-image-secondary)").evaluate((link) => link.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true, detail: 1 }))), false, "accepted swipe suppresses ghost click");
      await swipe(page, [100, 100], [100, 100]);
      assert.equal(await page.locator("#showcase-extension .product-image:not(.showcase-image-secondary)").evaluate((link) => {
        let prevented;
        link.addEventListener("click", (event) => { prevented = event.defaultPrevented; event.preventDefault(); }, { once: true });
        link.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true }));
        return prevented;
      }), false, "normal tap is not suppressed");
      await swipe(page, [100, 100], [200, 110]);
      await assertSlide(page, 0);
      for (const [start, end, cancel] of [[[200, 100], [160, 100], false], [[200, 100], [100, 200], false], [[200, 100], [100, 100], true]]) {
        await swipe(page, start, end, cancel);
        await assertSlide(page, 0);
      }
      await page.locator('[data-slide="1"]').click();
      await page.locator("#showcase-extension .product-image:not(.showcase-image-secondary)").focus();
      await page.keyboard.press("ArrowRight");
      await assertSlide(page, 2);
      assert.equal(await showcase.evaluate((element) => element === document.activeElement), true, "focus remains outside hidden slide");
      assert.match(await page.locator(".showcase-status").textContent(), /^3 \/ 3:/);
      await page.locator('[data-slide="0"]').click();
      for (const image of await page.locator(".app-figure .product-image:not(.extension-demo-page img)").all()) {
        await image.scrollIntoViewIfNeeded();
        await image.evaluate((img) => img.decode());
        await assertImage(image);
      }
      assert.equal(await page.locator('a[href^="./assets/"]').count(), 0, 'product images have no click-through links');
      for (const image of await page.locator('.app-figure .product-image:not([data-no-preview])').all()) {
        await image.hover();
        assert.equal(await page.locator('.image-preview').isVisible(), true, 'shared hover preview');
        const fits = await page.locator('.image-preview > *').evaluate(element => {
          const bounds = element.getBoundingClientRect();
          return bounds.left >= 0 && bounds.top >= 0 && bounds.right <= innerWidth && bounds.bottom <= innerHeight;
        });
        assert.equal(fits, true, `preview fits viewport at ${width}`);
        await image.click();
        assert.equal(page.url(), base, 'clicking an image does not navigate');
        await page.mouse.move(0, 0);
        assert.equal(await page.locator('.image-preview').isVisible(), false, 'leaving closes preview');
      }
      await page.keyboard.press('Tab');
      await page.keyboard.press('Shift+Tab');
      assert.equal(await page.locator('.image-preview').isVisible(), true, 'keyboard image preview');
      await page.keyboard.press('Escape');
      assert.equal(await page.locator('.image-preview').isVisible(), false);
      await page.evaluate(() => document.activeElement.blur());
      for (const image of await page.locator('.product-image[data-no-preview]').all()) {
        await image.hover();
        assert.equal(await image.getAttribute('tabindex'), null);
        assert.equal(await page.locator('.image-preview').isVisible(), false, 'large images do not open a preview');
      }
      assert.equal(await page.locator('.product-image[data-no-preview]').count(), 2);
      assert.equal(await page.locator('.hero-foot a').count(), 0);
      assert.equal(await page.locator(`.download-actions .download-extension[href="${extensionStoreUrl}"]`).count(), 1);
      for (const caption of await page.locator('figcaption, .visual-note, .manual-demo').all()) {
        const style = await caption.evaluate(element => {
          const css = getComputedStyle(element);
          return { size: css.fontSize, opacity: css.opacity, align: css.textAlign };
        });
        assert.deepEqual(style, { size: '12.8px', opacity: '0.85', align: 'center' });
      }
      assert.equal(await page.locator('.storage-figure .button').count(), 0, 'no large illustration button');
      assert.equal(await page.locator('.storage-replay span').innerText(), 'Bản sao mã hóa');
      assert.equal(await page.locator('.storage-replay').isDisabled(), true, 'reduced motion shows static diagram');
      const storageFits = await page.locator('.storage-figure').evaluate(figure => {
        const bounds = figure.getBoundingClientRect();
        return [...figure.querySelectorAll('.storage-screen, .storage-device-title, .storage-vault, .storage-destination, .storage-replay')].every(element => {
          const item = element.getBoundingClientRect();
          return item.left >= bounds.left && item.right <= bounds.right + 1;
        });
      });
      assert.equal(storageFits, true, `storage scene fits at ${width}`);
      if ([1440, 390].includes(width)) await page.locator('.storage-figure').screenshot({ path: path.join(root, `../.impeccable/review/storage-${width}.png`) });
      assert.equal(await page.locator(".product-image").count(), 9);
      await page.evaluate(() => scrollTo(0, 0));
      for (const href of await page
        .locator('a[href^="#"]:not([href="#"])')
        .evaluateAll((links) =>
          links.map((link) => link.getAttribute("href")),
        )) {
        assert.equal(await page.locator(href).count(), 1, `anchor ${href}`);
      }
      assert.equal(
        await page
          .locator(
            'a[href="https://github.com/Lmnhutw/YourSafe/releases/latest/download/YourSafe-setup.exe"]',
          )
          .count(),
        4,
      );
      assert.equal(
        await page.locator('.brand-logo[src="./assets/app-logo.png"]').count(),
        2,
      );
      assert.equal(
        await page.locator('link[rel="icon"]').getAttribute("href"),
        "./assets/app-logo.png",
      );
      assert.equal(await page.locator('.site-header > :last-child').getAttribute('class'), 'language-switch');
      assert.equal(await page.locator('.site-nav a[href="./demo-login"]').textContent(), 'Demo');
      if (width <= 960) {
        const closedHeader = await page.locator('.site-header').boundingBox();
        await page.getByRole("button", { name: "Menu" }).click();
        const openHeader = await page.locator('.site-header').boundingBox();
        const menu = await page.locator('.site-nav').boundingBox();
        assert.equal(openHeader.height, closedHeader.height, 'opening menu keeps header compact');
        assert.ok(menu.y >= openHeader.y + openHeader.height, 'menu opens below header');
        assert.ok(menu.x >= 0 && menu.x + menu.width <= width, 'menu fits viewport');
        assert.equal(
          await page.locator(".menu-toggle").getAttribute("aria-expanded"),
          "true",
        );
        await page.keyboard.press("Escape");
        assert.equal(
          await page.locator(".menu-toggle").getAttribute("aria-expanded"),
          "false",
        );
        assert.equal(
          await page
            .locator(".menu-toggle")
            .evaluate((button) => button === document.activeElement),
          true,
        );
        await page.locator(".menu-toggle").click();
        await page
          .locator("#site-nav")
          .getByText("Tính năng", { exact: true })
          .click();
        assert.equal(
          await page.locator(".menu-toggle").getAttribute("aria-expanded"),
          "false",
        );
      } else {
        assert.equal(await page.locator(".menu-toggle").isVisible(), false);
        assert.equal(await page.locator("#site-nav").isVisible(), true);
      }
      if (width <= 960) await page.locator('.menu-toggle').click();
      for (const link of await page.locator('.site-nav > a').all()) {
        await page.mouse.move(0, 0);
        assert.equal(await link.evaluate(element => getComputedStyle(element).textDecorationLine), 'none', 'no permanent navigation underline');
        await link.hover();
        assert.equal(await link.evaluate(element => getComputedStyle(element).textDecorationLine), 'underline', 'navigation underlines on hover');
      }
      await page.locator('.site-nav a[href="#features"]').click();
      const header = await page.locator('.site-header').boundingBox();
      const heading = await page.locator('#features').boundingBox();
      assert.equal(header.y, 0, 'header sticks while scrolling');
      assert.ok(heading.y >= header.height, `anchor clears sticky header at ${width}`);
      assert.equal(await page.locator('.footer-brand p').textContent(), 'Lưu mật khẩu trên máy Windows của bạn.');
      assert.equal(await page.locator('.footer-copyright strong').textContent(), '© 2026 YourSafe.');
      assert.equal(await page.getByRole('link', { name: 'LinkedIn của Minh Nhựt' }).getAttribute('href'), 'https://www.linkedin.com/in/minhnhut0211/');
      assert.equal(await page.locator('.footer-socials a').count(), 2);
      assert.equal(await page.locator('.footer-feedback form, .footer-feedback textarea, .footer-feedback input, .footer-feedback button').count(), 0, 'feedback is plain text with links');
      assert.equal(await page.locator('.footer-feedback a[href^="mailto:"]').getAttribute('href'), 'mailto:lmnhut0211@gmail.com');
      assert.equal(await page.locator('.footer-feedback a[href^="https:"]').getAttribute('href'), 'https://github.com/Lmnhutw/PasswordTool.Core/issues/new');
      const footerLayout = await page.locator('.site-footer').evaluate(footer => {
        const brand = footer.querySelector('.footer-brand').getBoundingClientRect();
        const copyright = footer.querySelector('.footer-copyright').getBoundingClientRect();
        const feedback = footer.querySelector('.footer-feedback').getBoundingClientRect();
        if (innerWidth <= 680) return feedback.top > brand.bottom && copyright.top > feedback.bottom;
        return innerWidth > 960 ? brand.right < copyright.left && copyright.right < feedback.left : feedback.top > brand.bottom && feedback.top > copyright.bottom;
      });
      assert.equal(footerLayout, true, `footer layout at ${width}`);
      if ([1440, 390].includes(width)) await page.locator('.site-footer').screenshot({ path: path.join(root, `../.impeccable/review/footer-${width}.png`) });
      await page.locator("#faq summary").first().click();
      assert.equal(
        await page.locator("#faq details").first().getAttribute("open"),
        "",
      );
      await page.locator("#faq summary").first().click();
      await page.evaluate(() => scrollTo(0, 0));
      assert.equal(
        await page
          .locator(".hero-copy")
          .evaluate((element) => getComputedStyle(element).animationName),
        "none",
      );
      const layout = await page.evaluate(() => ({ score: window.layoutShiftScore, shifts: window.layoutShifts }));
      assert.ok(layout.score < 0.1, `layout stability at ${width}: ${JSON.stringify(layout)}`);
      layoutScores.push({ width, cls: Number(layout.score.toFixed(4)) });
      if ([1440, 390].includes(width)) {
        await page.screenshot({
          path: path.join(
            root,
            `../.impeccable/review/${width === 1440 ? "desktop" : "mobile"}.png`,
          ),
          fullPage: true,
        });
      }
    }
    await page.waitForTimeout(5500);
    await assertSlide(page, 0);
    assert.equal(await page.locator('.showcase-autoplay').count(), 0, 'no stop button');
    assert.equal(await page.locator('.showcase-arrows button svg').count(), 2);
    for (const arrow of await page.locator('.showcase-arrows button').all()) {
      assert.equal(await arrow.evaluate(element => getComputedStyle(element).borderTopWidth), '0px', 'arrows have no box outline');
      await arrow.hover();
      assert.equal(await arrow.evaluate(element => getComputedStyle(element).backgroundColor), 'rgba(0, 0, 0, 0)', 'arrow hover keeps the background clear');
    }
    await page.locator(".install-guide summary").click();
    assert.match(await page.locator('.install-guide').innerText(), /Giải nén tất cả/);
    assert.doesNotMatch(await page.locator('#install').innerText(), /SHA-256|PowerShell|SIGNED|checksums/);
    const noJs = await offlineContext(browser, {
      javaScriptEnabled: false,
      viewport: { width: 390, height: 844 },
    });
    const plain = await noJs.newPage();
    for (const width of [1440, 768, 390, 320]) {
      await plain.setViewportSize({ width, height: 844 });
      await plain.goto(base);
      assert.equal(await plain.locator("#site-nav").isVisible(), true);
      assert.equal(await plain.locator(".menu-toggle").isVisible(), false);
      assert.equal(await plain.locator(".hero-copy .button-primary").isVisible(), true);
      assert.equal(await plain.locator('.footer-feedback a[href^="https:"]').getAttribute('href'), 'https://github.com/Lmnhutw/PasswordTool.Core/issues/new');
      assert.equal(await plain.locator('.showcase-controls:visible').count(), 0);
      assert.equal(await plain.locator('.storage-contents li').count(), 3, 'static storage labels without JavaScript');
      assert.equal(await plain.locator('.storage-replay').isDisabled(), true);
      for (const slide of await plain.locator(".showcase-slide").all()) assert.equal(await slide.isVisible(), true);
      for (const image of await plain.locator(".product-image:not(.extension-demo-page img)").all()) {
        await image.scrollIntoViewIfNeeded();
        await assertImage(image);
      }
      await plain.locator("summary").first().click();
      assert.equal(await plain.locator("details").first().getAttribute("open"), "");
      assert.equal(await plain.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true);
    }
    const touchContext = await offlineContext(browser, { viewport: { width: 390, height: 844 }, hasTouch: true, isMobile: true, reducedMotion: "reduce" });
    const touchPage = await touchContext.newPage();
    await touchPage.goto(base);
    await touchPage.locator(".showcase-slides").scrollIntoViewIfNeeded();
    const stageBounds = await touchPage.locator(".showcase-slides").boundingBox();
    const touch = await touchContext.newCDPSession(touchPage);
    const y = Math.max(20, stageBounds.y + 80);
    await touch.send("Input.dispatchTouchEvent", { type: "touchStart", touchPoints: [{ x: 280, y }] });
    await touch.send("Input.dispatchTouchEvent", { type: "touchEnd", touchPoints: [] });
    await assertSlide(touchPage, 0);
    await touch.send("Input.dispatchTouchEvent", { type: "touchStart", touchPoints: [{ x: 280, y }] });
    await touch.send("Input.dispatchTouchEvent", { type: "touchMove", touchPoints: [{ x: 130, y: y + 4 }] });
    await touch.send("Input.dispatchTouchEvent", { type: "touchEnd", touchPoints: [] });
    await assertSlide(touchPage, 1);
    await touchPage.locator('#showcase-desktop .product-image').tap();
    assert.equal(await touchPage.locator('.image-preview').isVisible(), false, 'touch does not open a hover preview');
    assert.equal(touchPage.url(), base);
    await touch.detach();
    const animatedContext = await offlineContext(browser, {
      viewport: { width: 1440, height: 900 },
      reducedMotion: "no-preference",
    });
    const animated = await animatedContext.newPage();
    await animated.clock.install();
    await animated.clock.pauseAt(new Date());
    await animated.goto(base);
    for (const index of [1, 2, 0]) {
      await animated.clock.runFor(5000);
      await assertSlide(animated, index);
    }
    assert.equal(await animated.locator('.showcase-status').textContent(), '', 'autoplay does not announce every slide');
    await animated.locator('.showcase').hover();
    await animated.clock.runFor(10000);
    await assertSlide(animated, 0);
    await animated.mouse.move(0, 0);
    await animated.clock.runFor(5000);
    await assertSlide(animated, 1);
    await animated.locator('#showcase-extension .product-image:not(.showcase-image-secondary)').focus();
    await animated.clock.runFor(10000);
    await assertSlide(animated, 1);
    await animated.evaluate(() => document.activeElement.blur());
    await animated.clock.runFor(5000);
    await assertSlide(animated, 2);
    await animated.locator('[data-slide="2"]').focus();
    await animated.clock.runFor(10000);
    await assertSlide(animated, 2);
    await animated.mouse.move(0, 0);
    await animated.evaluate(() => document.activeElement.blur());
    await animated.clock.runFor(5000);
    await assertSlide(animated, 0);
    await animated.evaluate(() => {
      Object.defineProperty(document, 'hidden', { configurable: true, value: true });
      document.dispatchEvent(new Event('visibilitychange'));
    });
    await animated.clock.runFor(10000);
    await assertSlide(animated, 0);
    await animated.evaluate(() => {
      delete document.hidden;
      document.dispatchEvent(new Event('visibilitychange'));
    });
    await animated.clock.runFor(5000);
    await assertSlide(animated, 1);
    await animated.emulateMedia({ reducedMotion: 'reduce' });
    // Media-query change events arrive on a rendering frame before virtual time advances.
    await new Promise(resolve => setTimeout(resolve, 50));
    await animated.clock.runFor(50);
    assert.equal(await animated.locator('.showcase-slides').evaluate(element => element.getAnimations({ subtree: true }).length), 0, 'reduced motion cancels fades');
    await animated.clock.runFor(10000);
    await assertSlide(animated, 1);
    await animated.emulateMedia({ reducedMotion: 'no-preference' });
    await new Promise(resolve => setTimeout(resolve, 50));
    await animated.clock.runFor(50);
    await animated.locator('[data-slide="2"]').click();
    assert.equal(await animated.locator('.showcase-slides').evaluate(element => element.getAnimations({ subtree: true }).length), 2);
    await animated.locator(".feature-panel").first().scrollIntoViewIfNeeded();
    await animated.waitForFunction(() =>
      document.querySelector(".feature-panel").classList.contains("is-revealed"),
    );
    assert.equal(
      await animated.locator(".feature-panel").first().isVisible(),
      true,
    );
    assert.equal(
      await animated.evaluate(() =>
        document.fonts.check('700 24px "Be Vietnam Pro"'),
      ),
      true,
    );
    await verifyStorage(browser, base);
    await verifySliderFade(browser, base);
    await verifyPrivacyAndClosing(browser, base);
    await verifyDemo(browser, base);
    assert.deepEqual(errors, []);
    console.log(`Observed layout shifts: ${JSON.stringify(layoutScores)}`);
    console.log(
      "PASS: 1440/768/390/320 widths, sticky header/anchors/download/navigation hover, footer layout/socials/feedback links, image hover/keyboard/touch/no click-through, moved demo caption, native screenshot ratios/rounded edges, stable gallery bounds, carousel pagination/arrows/keyboard/swipe/focus/autoplay/stop/resume/hover/hidden/reduced-motion, assets/base path, logo/favicon, menu, FAQ, clipboard, reveal and no-JS.",
    );
  } finally {
    if (browser) await browser.close();
    await new Promise((resolve) => server.close(resolve));
  }
})().catch((error) => {
  console.error(error);
  process.exitCode = 1;
});
