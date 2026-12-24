// Reuse an installed Playwright package; this repository does not ship or download a browser runtime.
import { createRequire } from 'node:module';
import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { createServer as createHttpsServer } from 'node:https';
import { readFile } from 'node:fs/promises';
import { resolve } from 'node:path';
const packagePath = process.env.YOURSAFE_PLAYWRIGHT_PACKAGE;
if (!packagePath) throw new Error('Set YOURSAFE_PLAYWRIGHT_PACKAGE to an installed playwright package directory.');
const { chromium } = createRequire(import.meta.url)(packagePath);
const files = new Map([['/test/browser-smoke.html', ['test/browser-smoke.html', 'text/html']],
  ['/dist/test/browser-smoke.js', ['dist/test/browser-smoke.js', 'text/javascript']],
  ['/popup.html', ['static/popup.html', 'text/html']], ['/popup.css', ['static/popup.css', 'text/css']],
  ['/popup.js', ['dist/development/popup.js', 'text/javascript']],
  ['/icons/app-logo.png', ['dist/development/icons/app-logo.png', 'image/png']],
  ['/icons/refresh.png', ['dist/development/icons/refresh.png', 'image/png']]]);
const keyPath = process.env.YOURSAFE_TEST_TLS_KEY;
const certPath = process.env.YOURSAFE_TEST_TLS_CERT;
if (!!keyPath !== !!certPath) throw new Error('Set both YOURSAFE_TEST_TLS_KEY and YOURSAFE_TEST_TLS_CERT for the isolated HTTPS fixture.');
const serve = (request, response) => {
  const file = files.get(request.url?.split('?')[0]);
  if (!file) { response.writeHead(404).end(); return; }
  void readFile(resolve(file[0])).then(data => { response.writeHead(200, { 'Content-Type': file[1] }).end(data); },
    () => { response.writeHead(500).end(); });
};
const server = keyPath ? createHttpsServer({ key: await readFile(keyPath), cert: await readFile(certPath) }, serve) : createServer(serve);
await new Promise((resolveReady, reject) => { server.once('error', reject); server.listen(0, '127.0.0.1', resolveReady); });
let browser;
try {
  browser = await chromium.launch({ headless: true, ...(process.env.YOURSAFE_BROWSER_EXECUTABLE ? { executablePath: process.env.YOURSAFE_BROWSER_EXECUTABLE } : {}) });
  const page = await browser.newPage({ ignoreHTTPSErrors: !!keyPath });
  const errors = [];
  page.on('pageerror', error => errors.push(error.stack ?? error.message));
  const address = server.address();
  if (!address || typeof address === 'string') throw new Error('Missing smoke-test server port');
  await page.goto(`${keyPath ? 'https' : 'http'}://127.0.0.1:${address.port}/test/browser-smoke.html`);
  await page.waitForFunction(() => /^(PASS:|FAIL:)/.test(document.getElementById('results')?.textContent ?? ''), undefined, { timeout: 15000 });
  const result = await page.locator('#results').innerText();
  if (!result.startsWith('PASS:') || errors.length) {
    // Diagnose only the isolated fixture. Never collect input values or page markup.
    const context = await page.evaluate(() => ({
      visibility: document.visibilityState,
      visibilityTracking: 'trackVisibility' in IntersectionObserver.prototype,
      inputs: Array.from(document.querySelectorAll('#fixture input'), field => ({
        type: field.type,
        connected: field.isConnected,
        inViewport: field.getBoundingClientRect().bottom <= innerHeight,
      })),
    }));
    throw new Error([result, browser.version(), JSON.stringify(context), ...errors].join('\n'));
  }
  console.log(result);
  // The actual popup markup, bundle and styles run against a synthetic worker; no vault or native host is involved.
  await page.addInitScript(() => {
    const listeners = [];
    window.popupRequests = [];
    window.desktopReachable = true;
    const account = { id: '11111111-1111-1111-1111-111111111111', title: 'Example account', username: 'test-user', hasPassword: true, hasTotp: true };
    const other = { ...account, id: '22222222-2222-2222-2222-222222222222', title: 'Example account 2', hasTotp: false };
    const data = { token: 'synthetic-token', origin: 'https://example.test', accounts: [account, other], truncated: false };
    const state = location.search.slice(1);
    let attempts = 0;
    window.chrome ??= {};
    window.chrome.runtime = { connect: () => ({
      onMessage: { addListener: listener => listeners.push(listener) }, onDisconnect: { addListener() {} }, disconnect() {},
      postMessage({ requestId, message }) {
        window.popupRequests.push(message);
        let response;
        switch (message.action) {
          case 'resume':
            response = { ok: true, result: state === 'pending'
              ? { resumed: true, interaction: { ...data, busy: true, selectedId: account.id, action: 'select' } } : { resumed: false } };
            break;
          case 'discover':
            response = state === 'locked' ? { ok: false, error: 'locked' } : !state ? { ok: false, error: 'integrationDisabled' }
              : { ok: true, result: state === 'empty' ? { ...data, accounts: [] } : data };
            break;
          case 'select': response = { ok: true, result: state === 'timeout' && attempts++ === 0 ? { timedOut: true } : { filled: true } }; break;
          case 'viewTotp': response = { ok: true, result: { code: '001234', periodSeconds: 30, expiresAtUnixMs: Date.now() + 24000 } }; break;
          case 'copyTotp': response = { ok: true, result: { copied: true } }; break;
          case 'connectionStatus': response = window.desktopReachable
            ? { ok: true, result: { integrationEnabled: true, unlocked: true } } : { ok: false, error: 'desktopUnavailable' }; break;
          default: response = { ok: false, error: 'desktopUnavailable' };
        }
        queueMicrotask(() => listeners.forEach(listener => listener({ requestId, ...response })));
      }
    }) };
  });
  const base = `${keyPath ? 'https' : 'http'}://127.0.0.1:${address.port}`;
  for (const theme of [{ colorScheme: 'light', forcedColors: 'none' }, { colorScheme: 'dark', forcedColors: 'none' },
    { colorScheme: 'light', forcedColors: 'active' }]) {
    await page.emulateMedia(theme);
    await page.setViewportSize({ width: 400, height: 560 });
    await page.goto(base + '/popup.html');
    await page.getByRole('heading', { name: 'Browser integration is off' }).waitFor();
    assert.equal(await page.locator('#status').getAttribute('data-state'), 'off');
    assert.equal(await page.locator('.account').count(), 0);
    await page.keyboard.press('Tab');
    assert.equal(await page.locator('#refresh').evaluate(button => button === document.activeElement), true);
    await page.keyboard.press('Tab');
    assert.equal(await page.locator('#integration-off-open').evaluate(button => button === document.activeElement), true,
      'OFF card action is keyboard reachable');
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true, 'popup has no horizontal overflow');
    await page.keyboard.press('Enter');
    await page.getByText(/Could not connect to YourSafe/).waitFor();
    assert.equal(await page.locator('#status').getAttribute('data-state'), 'off');
    await page.goto(base + '/popup.html?locked');
    await page.getByRole('heading', { name: 'Vault is locked' }).waitFor();
    await page.keyboard.press('Tab');
    await page.keyboard.press('Tab');
    assert.equal(await page.locator('#show-app').evaluate(button => button === document.activeElement), true,
      'Open YourSafe is keyboard reachable while locked');
    assert.equal(await page.locator('#connection').innerText(), 'Connected', 'vault lock is separate from desktop connectivity');
    assert.equal(await page.locator('#refresh').isEnabled(), true);
    await page.goto(base + '/popup.html?pending');
    await page.waitForFunction(() => document.getElementById('status')?.dataset.state === 'pending');
    assert.match(await page.locator('#status').innerText(), /Fill password for Example account.*Approve in YourSafe on Windows/);
    assert.equal(await page.locator('#show-app').isEnabled(), true);
    assert.equal(await page.locator('#cancel').isEnabled(), true);
    assert.equal(await page.locator('#cancel').isVisible(), true);
    await page.locator('#show-app').click();
    await page.getByText(/Could not connect to YourSafe/).waitFor();
    assert.equal(await page.locator('#status').getAttribute('data-state'), 'pending');
    assert.equal(await page.locator('#cancel').isVisible(), true);
    assert.deepEqual(await page.evaluate(() => window.popupRequests.map(message => message.action)), ['resume', 'showApp']);
    await page.goto(base + '/popup.html?ready');
    await page.getByRole('heading', { name: 'Matching logins (2)' }).waitFor();
    const fills = page.getByRole('button', { name: /^Fill Example account/ });
    assert.equal(await fills.count(), 2);
    assert.equal((await fills.first().boundingBox()).x, (await fills.last().boundingBox()).x, 'Fill actions align at the right edge');
    assert.equal(await page.locator('.account-actions button').count(), 3, 'only Fill and the supported View code action appear');
    assert.equal(await page.locator('.mark').evaluate(img => img.complete && img.naturalWidth > 0), true);
    await fills.first().click();
    await page.getByRole('heading', { name: 'Login details filled' }).waitFor();
    assert.equal(await page.locator('#totp-copy').isVisible(), true);
    assert.equal(await page.locator('#totp-code').innerText(), '');
    await page.getByRole('button', { name: 'Copy verification code' }).click();
    await page.getByRole('heading', { name: 'Code copied' }).waitFor();
    assert.equal(await page.getByRole('button', { name: 'Done', exact: true }).isVisible(), true);
    assert.deepEqual(await page.evaluate(() => window.popupRequests.slice(-2).map(message => message.action)), ['select', 'copyTotp']);
    await page.goto(base + '/popup.html?empty');
    await page.getByRole('heading', { name: 'No logins found for this site' }).waitFor();
    assert.equal(await page.getByRole('button', { name: 'Open YourSafe' }).count(), 1, 'the empty state has one action to open the vault');
    await page.setViewportSize({ width: 400, height: 560 });
    await page.goto(base + '/popup.html?timeout');
    await page.getByRole('button', { name: /^Fill Example account/ }).first().click();
    await page.getByRole('heading', { name: 'Approval timed out' }).waitFor();
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true);
    await page.getByRole('button', { name: 'Retry approval' }).click();
    await page.getByRole('heading', { name: 'Login details filled' }).waitFor();
    await page.goto(base + '/popup.html?ready');
    await page.getByRole('button', { name: /View code for Example account/ }).click();
    await page.getByRole('heading', { name: 'Verification code', exact: true }).waitFor();
    assert.equal(await page.locator('#totp-code').innerText(), '001 234');
    assert.match(await page.locator('#totp-countdown').innerText(), /^\d+s$/);
  }
  await page.evaluate(() => { window.desktopReachable = false; });
  await page.waitForFunction(() => document.getElementById('connection')?.textContent === 'Disconnected');
  await page.evaluate(() => { window.desktopReachable = true; });
  await page.waitForFunction(() => document.getElementById('connection')?.textContent === 'Connected');
  assert.deepEqual(errors, []);
  console.log('PASS: popup layout, keyboard, connection changes, approvals, retry, empty and OTP paths in Light/Dark/forced-colors (synthetic worker)');
} finally { await browser?.close(); await new Promise(resolveClosed => server.close(resolveClosed)); }
