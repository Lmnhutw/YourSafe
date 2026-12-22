import assert from 'node:assert/strict';
import { build } from 'esbuild';
import { runInNewContext } from 'node:vm';
import { readFile } from 'node:fs/promises';

// The real popup script runs against a minimal DOM and deterministic clock.
class Element {
  children = []; dataset = {}; listeners = {}; attributes = {}; textContent = ''; disabled = false; hidden = true; value = 0; max = 1;
  append(...items) { this.children.push(...items); }
  replaceChildren(...items) { this.children = items; }
  setAttribute(name, value) { this.attributes[name] = value; }
  removeAttribute(name) { delete this.attributes[name]; }
  addEventListener(name, fn) { this.listeners[name] = fn; }
  querySelectorAll() { return this.children.flatMap(child => child.tag === 'button' ? [child] : child.querySelectorAll()); }
  click() { if (!this.disabled) this.listeners.click?.(); }
  focus() { this.focused = true; }
}
function event() {
  const listeners = [];
  return { addListener: listener => listeners.push(listener), emit: (...args) => listeners.forEach(listener => listener(...args)) };
}
const compiled = await build({ entryPoints: ['src/popup.ts'], bundle: true, write: false, format: 'iife' });
const settle = () => new Promise(resolve => setImmediate(resolve));
const account = { id: '11111111-1111-1111-1111-111111111111', title: '<Account>', username: 'synthetic', hasPassword: true, hasTotp: true };
const discovery = (accounts, origin = 'https://example.com') => ({ ok: true, result: { token: 'consent', origin, accounts, truncated: false } });
async function scenario(result, resumed = { resumed: false }, iconReply = { ok: true, result: { pngBase64: null } }) {
  const elements = Object.fromEntries(['status', 'origin', 'accounts', 'show-app', 'refresh', 'totp-panel', 'totp-title', 'totp-username',
    'totp-code', 'totp-countdown', 'totp-progress', 'totp-copy', 'totp-close', 'cancel', 'integration-off', 'integration-off-guide',
    'integration-off-open', 'open-app-feedback', 'connection', 'section-label', 'state-card', 'state-title', 'state-detail', 'state-account',
    'empty-open', 'retry', 'done', 'footer', 'footnote'].map(id => [id, new Element()]));
  const requests = [], callbacks = new Map(), timeouts = new Map(), windowEvents = {};
  let timerId = 0, now = 1900000010000, monotonic = 1000, replyHook, disconnected = false;
  const onMessage = event(), onDisconnect = event();
  const port = {
    onMessage, onDisconnect,
    postMessage(envelope) {
      requests.push(envelope.message);
      const reply = replyHook?.(envelope.message) ?? (envelope.message.action === 'resume' ? { ok: true, result: resumed }
        : envelope.message.action === 'discover' ? result
        : envelope.message.action === 'getSiteIcon' ? iconReply
        : envelope.message.action === 'copyTotp' ? { ok: true, result: { copied: true } }
        : envelope.message.action === 'viewTotp' ? { ok: true, result: { code: '001234', periodSeconds: 30, expiresAtUnixMs: Math.floor(now / 30000) * 30000 + 30000 } }
        : { ok: true, result: { shown: true } });
      if (reply instanceof Promise) void reply.then(value => onMessage.emit({ requestId: envelope.requestId, ...value }));
      else queueMicrotask(() => onMessage.emit({ requestId: envelope.requestId, ...reply }));
    },
    disconnect() { disconnected = true; onDisconnect.emit(); }
  };
  runInNewContext(compiled.outputFiles[0].text, {
    HTMLElement: Element, HTMLParagraphElement: Element, HTMLDivElement: Element, HTMLButtonElement: Element, HTMLProgressElement: Element,
    document: { getElementById: id => elements[id], createElement: tag => { const element = new Element(); element.tag = tag; element.hidden = false; return element; },
      createElementNS: namespaceURI => Object.assign(new Element(), { namespaceURI }) },
    window: { addEventListener: (name, callback) => { windowEvents[name] = callback; } },
    URL, Blob, atob, Date: { now: () => now }, performance: { now: () => monotonic }, crypto: { randomUUID: () => String(++timerId) },
    setTimeout: (callback, delay) => { const id = ++timerId; timeouts.set(id, { callback, delay }); return id; }, clearTimeout: id => timeouts.delete(id),
    setInterval: callback => { const id = ++timerId; callbacks.set(id, callback); return id; }, clearInterval: id => callbacks.delete(id),
    chrome: { runtime: { connect: () => port } }
  });
  await settle();
  return { elements, requests, callbacks, windowEvents, port,
    setReply: value => { replyHook = value; },
    pulseConnection: async () => {
      const pulse = [...timeouts].find(([, item]) => [0, 5000].includes(item.delay));
      assert(pulse, 'connection check is scheduled while the popup is open');
      timeouts.delete(pulse[0]); pulse[1].callback(); await settle();
    },
    tick: async (wallDelta, monoDelta = wallDelta) => { now += wallDelta; monotonic += monoDelta; [...callbacks.values()].forEach(callback => callback()); await settle(); },
    get disconnected() { return disconnected; }
  };
}
const ready = await scenario(discovery([account]));
assert.equal(ready.elements.status.dataset.state, 'ready');
assert.equal(ready.elements.accounts.children.length, 1);
assert.deepEqual(ready.requests.map(request => request.action), ['resume', 'discover', 'getSiteIcon'], 'the popup requests optional decoration after discovering the accounts');
assert.equal(ready.elements.accounts.children[0].children[0].hidden, false, 'a cache miss keeps the default icon');
const iconsOff = await scenario(discovery([account]), undefined, { ok: true, result: { pngBase64: null, hideIcon: true } });
assert.equal(iconsOff.elements.accounts.children[0].children[0].hidden, true, 'a disabled setting collapses the icon slot');
assert.equal(iconsOff.elements.status.dataset.state, 'ready', 'the accounts remain available with icons disabled');
iconsOff.setReply(message => message.action === 'getSiteIcon' ? { ok: true, result: { pngBase64: null } } : undefined);
iconsOff.elements.refresh.click();
await settle();
assert.equal(iconsOff.elements.accounts.children[0].children[0].hidden, false, 'refresh reads the setting again');
const { responses } = JSON.parse(await readFile(new URL('contract-fixtures.json', import.meta.url), 'utf8'));
const { result: siteIcon } = responses.find(item => item.valid && item.request.action === 'getSiteIcon' && item.value.result.pngBase64).value;
const withIcon = await scenario(discovery([account, { ...account, id: '22222222-2222-2222-2222-222222222222' }]), undefined,
  { ok: true, result: siteIcon });
const iconSlots = withIcon.elements.accounts.children.map(row => row.children[0]);
const [firstImage, secondImage] = iconSlots.map(slot => slot.children[1]);
assert.match(firstImage.src, /^blob:/);
assert.equal(secondImage.src, firstImage.src, 'account rows share a single local PNG');
firstImage.listeners.load();
assert.equal(firstImage.hidden, false);
assert.equal(iconSlots[0].children[0].attributes.display, 'none');
withIcon.port.onMessage.emit({ event: 'invalidated', error: 'targetChanged' });
assert.equal(withIcon.elements.accounts.children.length, 0);
const switched = await scenario(discovery([account]));
assert.equal(switched.elements.origin.textContent, 'https://example.com');
let finishDiscovery;
switched.setReply(message => message.action === 'discover' ? new Promise(resolve => { finishDiscovery = resolve; }) : undefined);
switched.elements.refresh.click();
assert.equal(switched.elements.origin.textContent, '', 'Refresh clears the previous website while checking the current tab');
const newOrigin = 'https://login.other.example:8443';
switched.port.onMessage.emit({ event: 'origin', origin: newOrigin });
assert.equal(switched.elements.origin.textContent, newOrigin, 'show the current target before the desktop responds');
finishDiscovery(discovery([account], newOrigin));
await settle();
assert.equal(switched.elements.origin.textContent, newOrigin, 'show the same origin returned with matching accounts');
const buttons = ready.elements.accounts.querySelectorAll();
assert.deepEqual(buttons.map(button => button.textContent), ['View code', 'Fill'], 'Fill is rightmost and no copy credential icons are present');
let finishFill;
ready.setReply(message => message.action === 'select' ? new Promise(resolve => { finishFill = resolve; }) : undefined);
buttons[1].click();
assert.match(ready.elements.status.textContent, /Fill password for <Account>.*Approve in YourSafe on Windows/);
assert.equal(buttons[1].disabled, true);
assert.equal(ready.elements.refresh.disabled, true);
buttons[1].click();
assert.equal(ready.requests.filter(request => request.action === 'select').length, 1, 'pending Fill cannot be submitted twice');
finishFill({ ok: true, result: { filled: true } });
await settle();
assert.equal(ready.elements.status.dataset.state, 'success');
assert.equal(ready.elements.accounts.children.length, 0);
assert.equal(ready.requests[3].action, 'select');
assert.equal(ready.elements.refresh.disabled, false);
assert.equal(ready.elements['totp-copy'].hidden, false, 'post-fill copy is available for the selected TOTP account');
assert.equal(ready.elements['totp-code'].textContent, '');
ready.elements['totp-copy'].click();
await settle();
assert.deepEqual(ready.requests.slice(-2).map(request => request.action), ['select', 'copyTotp'], 'post-fill copy asks the desktop without reading a code first');
assert.equal(ready.elements['state-title'].textContent, 'Code copied');
assert.equal(ready.elements['totp-code'].textContent, '');
const passwordOnly = await scenario(discovery([{ ...account, hasTotp: false }]));
passwordOnly.setReply(message => message.action === 'select' ? { ok: true, result: { filled: true } } : undefined);
passwordOnly.elements.accounts.querySelectorAll()[0].click();
await settle();
assert.equal(passwordOnly.elements['totp-copy'].hidden, true, 'password-only fill never offers copy OTP');

const heartbeat = await scenario(discovery([account]));
assert.equal(heartbeat.elements.connection.textContent, 'Connected');
heartbeat.setReply(message => message.action === 'connectionStatus' ? { ok: false, error: 'desktopUnavailable' } : undefined);
await heartbeat.pulseConnection();
assert.equal(heartbeat.elements.connection.textContent, 'Disconnected');
heartbeat.setReply(message => message.action === 'connectionStatus' ? { ok: true, result: { unlocked: false, integrationEnabled: true } } : undefined);
await heartbeat.pulseConnection();
assert.equal(heartbeat.elements.connection.textContent, 'Connected', 'a reachable locked desktop is connected');
assert.deepEqual(heartbeat.requests.slice(-2).map(request => request.action), ['connectionStatus', 'connectionStatus']);

const timedOut = await scenario(discovery([account]));
timedOut.setReply(message => message.action === 'select' ? { ok: true, result: { timedOut: true } } : undefined);
timedOut.elements.accounts.querySelectorAll()[1].click();
await settle();
assert.equal(timedOut.elements['state-title'].textContent, 'Approval timed out');
assert.equal(timedOut.elements.retry.hidden, false);
assert.equal(timedOut.requests.filter(request => request.action === 'select').length, 1);
timedOut.setReply(message => message.action === 'select' ? { ok: true, result: { filled: true } } : undefined);
timedOut.elements.retry.click();
await settle();
assert.equal(timedOut.elements['state-title'].textContent, 'Login details filled');
assert.equal(timedOut.requests.filter(request => request.action === 'select').length, 2, 'Retry creates a new explicit request');
const locked = await scenario({ ok: false, error: 'locked' });
assert.equal(locked.elements.status.dataset.state, 'locked');
assert.match(locked.elements.status.textContent, /unlock your vault.*return to this tab/i);
locked.elements['show-app'].click();
await settle();
assert.equal(locked.elements.status.dataset.state, 'locked', 'Opening the app alone does not change vault status');
assert.deepEqual(locked.requests.map(request => request.action), ['resume', 'discover', 'showApp']);
const waiting = await scenario({ ok: false, error: 'locked' });
waiting.setReply(message => message.action === 'connectionStatus'
  ? { ok: true, result: { unlocked: true, integrationEnabled: true } }
  : message.action === 'continueAfterUnlock' ? discovery([account]) : undefined);
await waiting.pulseConnection();
assert.equal(waiting.elements.status.dataset.state, 'ready');
await waiting.pulseConnection();
assert.equal(waiting.requests.filter(request => request.action === 'continueAfterUnlock').length, 1);
assert.equal(waiting.requests.some(request => request.action === 'select'), false);
const reopenedAfterUnlock = await scenario(discovery([account]));
assert.deepEqual(reopenedAfterUnlock.requests.map(request => request.action), ['resume', 'discover', 'getSiteIcon'], 'reopening after unlock discovers without Refresh');
assert.equal(reopenedAfterUnlock.elements.status.dataset.state, 'ready');
locked.setReply(message => message.action === 'discover' ? discovery([account]) : undefined);
locked.elements.refresh.click();
await settle();
assert.equal(locked.elements.status.dataset.state, 'ready', 'Refresh works when the popup stays open during unlock');
const empty = await scenario(discovery([]));
assert.equal(empty.elements.status.dataset.state, 'empty');
assert.match(empty.elements.status.textContent, /edit the account and set its URL/);
for (const [reason, guidance] of [
  ['ambiguousFields', /Click the username or password field.*choose the account again/],
  ['targetChanged', /Return to the sign-in page.*choose an account again/]
]) {
  const failure = await scenario(discovery([account]));
  failure.setReply(message => message.action === 'select' ? { ok: false, error: reason } : undefined);
  failure.elements.accounts.querySelectorAll()[1].click();
  await settle();
  assert.match(failure.elements.status.textContent, guidance);
  assert.equal(failure.requests.filter(request => request.action === 'select').length, 1);
}
const unavailable = await scenario({ ok: false, error: 'desktopUnavailable' });
assert.match(unavailable.elements.status.textContent, /Windows app is running.*update both YourSafe and this extension/);
assert.equal(unavailable.elements.status.dataset.state, 'unavailable');
assert.equal(unavailable.elements['show-app'].disabled, false);
const off = await scenario({ ok: false, error: 'integrationDisabled' });
assert.equal(off.elements.status.dataset.state, 'off');
assert.equal(off.elements['integration-off'].hidden, false);
assert.equal(off.elements['show-app'].hidden, true);
assert.equal(off.elements['integration-off-open'].disabled, false);
assert.equal(off.elements.accounts.children.length, 0);
off.elements['integration-off-open'].click();
await settle();
assert.equal(off.elements.status.dataset.state, 'off');
assert.match(off.elements['open-app-feedback'].textContent, /Settings.*Refresh/);
const offAndLocked = await scenario({ ok: false, error: 'integrationLocked' });
assert.equal(offAndLocked.elements.status.dataset.state, 'off-locked');
assert.match(offAndLocked.elements['integration-off-guide'].textContent, /unlock your vault first.*Then enable Browser integration/);
offAndLocked.elements['integration-off-open'].click();
await settle();
assert.match(offAndLocked.elements['open-app-feedback'].textContent, /Unlock your vault first, then enable/);
for (const [reason, message] of [
  ['approvalDeclined', /Request canceled in YourSafe on Windows/],
  ['tabChanged', /Request canceled because you switched browser tabs or windows/]
]) {
  const reopened = await scenario(discovery([account]), { resumed: false, cancellation: reason });
  assert.match(reopened.elements.status.textContent, message);
  assert.deepEqual(reopened.requests.map(request => request.action), ['resume']);
  assert.equal(reopened.elements.accounts.children.length, 0);
  reopened.elements.refresh.click();
  await settle();
  assert.equal(reopened.elements.status.dataset.state, 'ready');
}
const incompatible = await scenario({ ok: false, error: 'protocolMismatch' });
assert.equal(incompatible.elements.status.dataset.state, 'incompatible');
assert.match(incompatible.elements.status.textContent, /Update both the Windows app and extension/);

const otp = await scenario(discovery([{ ...account, hasPassword: false }]));
assert.equal(otp.elements.accounts.querySelectorAll().length, 1, 'TOTP-only accounts have no Fill action');
otp.elements.accounts.querySelectorAll()[0].click();
await settle();
assert.equal(otp.elements['totp-panel'].hidden, false);
assert.equal(otp.elements.accounts.hidden, true);
assert.equal(otp.elements['totp-code'].textContent, '001 234', 'leading zeros survive grouping');
assert.equal(otp.elements['totp-countdown'].textContent, '10s');
assert.equal(otp.callbacks.size, 1);
await otp.tick(900);
assert.equal(otp.requests.filter(request => request.action === 'refreshTotp').length, 0);
await otp.tick(100);
assert.equal(otp.requests.filter(request => request.action === 'refreshTotp').length, 0, 'countdown never requests another desktop approval');
// Expired codes and accessible text disappear without starting a new read.
const beforeExpiration = otp.requests.length;
await otp.tick(9000);
assert.equal(otp.elements['totp-code'].textContent, '—');
assert.equal(otp.elements['totp-code'].attributes['aria-label'], undefined);
assert.equal(otp.requests.length, beforeExpiration, 'expiry never refreshes or replays a code request');
await otp.tick(-70000, 100);
assert.equal(otp.elements['totp-code'].textContent, '—', 'backward clock changes clear the previous time-window code');
otp.elements['totp-copy'].click();
await settle();
assert.equal(otp.requests.at(-1).action, 'copyTotp', 'copy after expiry requests a fresh desktop code');
assert.equal('code' in otp.requests.at(-1), false);
assert.equal(otp.elements['state-title'].textContent, 'Code copied');
assert.equal(otp.elements['totp-code'].textContent, '');
otp.port.onMessage.emit({ event: 'invalidated', error: 'targetChanged' });
assert.equal(otp.elements['totp-panel'].hidden, true);
assert.equal(otp.elements['totp-code'].textContent, '');
assert.equal(otp.callbacks.size, 0);
const requestsBefore = otp.requests.length;
await otp.tick(5000);
assert.equal(otp.requests.length, requestsBefore, 'invalidated sessions never retry');

const failed = await scenario(discovery([account]));
failed.setReply(message => message.action === 'viewTotp' ? { ok: false, error: 'locked' } : undefined);
failed.elements.accounts.querySelectorAll()[0].click();
await settle();
assert.equal(failed.elements['totp-panel'].hidden, true);
assert.equal(failed.callbacks.size, 0);
await failed.tick(5000);
assert.deepEqual(failed.requests.map(request => request.action), ['resume', 'discover', 'getSiteIcon', 'viewTotp'],
  'failed initial code read does not retry');
const closed = await scenario(discovery([account]));
let afterClose;
closed.setReply(message => message.action === 'viewTotp' ? new Promise(resolve => { afterClose = resolve; }) : undefined);
closed.elements.accounts.querySelectorAll()[0].click();
await settle();
closed.windowEvents.pagehide();
afterClose({ ok: true, result: { code: '654321', periodSeconds: 30, expiresAtUnixMs: 1900000020000 } });
await settle();
assert.equal(closed.disconnected, true);
assert.equal(closed.elements['totp-code'].textContent, '');
assert.equal(closed.callbacks.size, 0, 'popup closure clears the timer and late reads');
const canceled = await scenario(discovery([account]));
let afterCancel;
canceled.setReply(message => message.action === 'viewTotp' ? new Promise(resolve => { afterCancel = resolve; }) : undefined);
canceled.elements.accounts.querySelectorAll()[0].click();
await settle();
assert.equal(canceled.elements.cancel.hidden, false, 'cancel remains available during a pending read');
canceled.elements.cancel.click();
assert.equal(canceled.elements['totp-code'].textContent, '');
assert.equal(canceled.callbacks.size, 0);
await settle();
afterCancel({ ok: true, result: { code: '654321', periodSeconds: 30, expiresAtUnixMs: 1900000020000 } });
await settle();
assert.equal(canceled.elements['totp-panel'].hidden, true, 'late result cannot reopen a locally closed panel');
assert.equal(canceled.elements.accounts.hidden, false);
assert.equal(canceled.elements.accounts.querySelectorAll()[0].focused, true, 'focus returns to the selected account');
const state = { token: 'consent', origin: 'https://example.com', accounts: [account], truncated: false,
  busy: true, selectedId: account.id, action: 'viewTotp' };
const recovered = await scenario(discovery([account]), { resumed: true, interaction: state });
assert.deepEqual(recovered.requests.map(request => request.action), ['resume'], 'reopening does not trigger discovery or native replay');
assert.equal(recovered.elements.cancel.hidden, false);
assert.equal(recovered.elements.refresh.disabled, true);
assert.equal(recovered.elements.status.dataset.state, 'pending');
assert.match(recovered.elements.status.textContent, /View verification code for <Account>.*Approve in YourSafe on Windows/);
assert.equal(recovered.elements['show-app'].disabled, false, 'Open YourSafe remains available during approval');
recovered.setReply(message => message.action === 'showApp' ? { ok: false, error: 'desktopUnavailable' } : undefined);
recovered.elements['show-app'].click();
await settle();
assert.equal(recovered.elements.status.dataset.state, 'pending', 'opening failure preserves the approval UI');
assert.equal(recovered.elements.cancel.hidden, false);
assert.equal(recovered.elements.cancel.disabled, false);
assert.equal(recovered.elements['totp-panel'].hidden, true, 'pending approval does not show a verification code before approval');
assert.match(recovered.elements['open-app-feedback'].textContent, /Could not connect/);
assert.match(recovered.elements['open-app-feedback'].textContent, /Windows Start menu/);
assert.deepEqual(recovered.requests.map(request => request.action), ['resume', 'showApp'], 'Open does not rediscover, cancel or repeat the secret request');
recovered.port.onMessage.emit({ event: 'updated', interaction: { ...state, busy: false,
  result: { code: '00001234', periodSeconds: 60, expiresAtUnixMs: 1900000070000 } } });
assert.equal(recovered.elements['totp-code'].textContent, '0000 1234');
assert.equal(recovered.elements.refresh.disabled, false);
assert.equal(recovered.elements.cancel.hidden, true);
await recovered.tick(70000);
assert.equal(recovered.elements['totp-code'].textContent, '—');
assert.equal(recovered.requests.length, 2);
const recoverFill = await scenario(discovery([account]), { resumed: true,
  interaction: { ...state, action: 'select', accounts: [], filledAccount: account, busy: false, result: { filled: true } } });
assert.match(recoverFill.elements.status.textContent, /Login details filled/);
assert.equal(recoverFill.elements['totp-copy'].hidden, false, 'the selected account enables copy when fill success is reopened');
assert.equal(recoverFill.requests.length, 1);
const recoverCopy = await scenario(discovery([account]), { resumed: true,
  interaction: { ...state, action: 'copyTotp', busy: false, result: { copied: true } } });
assert.match(recoverCopy.elements.status.textContent, /Code copied/);
assert.equal(recoverCopy.elements['totp-code'].textContent, '', 'Copy recovery does not retain or recover the copied secret');
await recoverCopy.tick(1000);
assert.match(recoverCopy.elements.status.textContent, /Code copied/);
assert.deepEqual(recoverCopy.requests.map(request => request.action), ['resume'], 'Copy recovery never requests a code again');
const cancelFill = await scenario(discovery([account]), { resumed: true, interaction: { ...state, action: 'select' } });
assert.match(cancelFill.elements.status.textContent, /Fill password for <Account>.*Approve in YourSafe on Windows/);
cancelFill.elements.cancel.click();
await settle();
assert.equal(cancelFill.requests[1].action, 'cancel', 'reopened password approval can be explicitly cancelled');
console.log('Passed popup one-shot codes, grouping, countdown/clock expiry, explicit copy, pending recovery and cancellation checks.');
