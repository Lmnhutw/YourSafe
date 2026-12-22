import assert from 'node:assert/strict';
import { build } from 'esbuild';
function event() {
  const listeners = [];
  return { addListener: listener => listeners.push(listener), removeListener: listener => { const index = listeners.indexOf(listener); if (index >= 0) listeners.splice(index, 1); }, emit: (...args) => listeners.forEach(listener => listener(...args)) };
}
const messages = event();
const connections = event();
let nativeConnections = 0, nativeDisconnects = 0;
let monotonic = 1000;
const realPerformance = globalThis.performance;
globalThis.performance = { now: () => monotonic };
let delayedAction, delayedReply;
let malformed = false;
let hasPassword = true;
const nav = event();
let currentUrl = 'https://example.com/login';
let documentId = 'document-one';
let changeDuringSecret = false;
let nativeError;
let integrationEnabled = true, unlocked = true, showAppError;
let frameHook;
let nativeHook;
let frameReads = 0;
let contentAvailable = false;
const injections = [];
const nativeActions = [], deliveries = [];
const id = '11111111-1111-1111-1111-111111111111';
globalThis.chrome = {
  runtime: {
    id: 'official', getURL: path => 'chrome-extension://official/' + path, onMessage: messages, onConnect: connections,
    connectNative: () => {
      nativeConnections++;
      const onMessage = event(), onDisconnect = event();
      return {
        onMessage, onDisconnect, disconnect() { nativeDisconnects++; },
        postMessage(request) {
          nativeActions.push(request.action);
          const reply = () => {
            if (request.action === 'getCredentialSecret' && changeDuringSecret) {
              currentUrl += '#changed'; nav.emit({ tabId: 1, frameId: 0 });
            }
            nativeHook?.(request.action);
            const result = request.action === 'getStatus' ? { integrationEnabled, unlocked }
              : request.action === 'findCredentials' ? { credentials: [{ id, title: 'Synthetic', username: 'test', hasPassword, hasTotp: true }], truncated: false }
              : request.action === 'getCredentialSecret' ? { username: 'test', password: 'synthetic' }
              : request.action === 'getCredentialTotp' ? { code: '001234', periodSeconds: 30, expiresAtUnixMs: Math.floor(Date.now() / 30000) * 30000 + 30000 }
              : request.action === 'copyCredentialTotp' ? { copied: true } : { shown: true };
            const error = request.action === 'showApp' ? showAppError : nativeError;
            onMessage.emit(malformed ? { invalid: true } : error
              ? { version: 3, requestId: request.requestId, ok: false, error }
              : { version: 3, requestId: request.requestId, ok: true, result });
          };
          if (request.action === delayedAction) delayedReply = reply;
          else queueMicrotask(reply);
        }
      };
    }
  },
  tabs: {
    query: async () => [{ id: 1, windowId: 1, url: currentUrl }],
    sendMessage: async (tabId, message, options) => {
      if (!contentAvailable) throw new Error('No content receiver');
      deliveries.push({ tabId, message, options }); return { ok: true };
    },
    onActivated: event(), onRemoved: event(), onDetached: event(), onUpdated: event()
  },
  webNavigation: {
    getFrame: async () => {
      const snapshot = { url: currentUrl, documentId, documentLifecycle: 'active' };
      frameHook?.(++frameReads);
      return snapshot;
    },
    onBeforeNavigate: nav, onCommitted: event(), onHistoryStateUpdated: event(), onReferenceFragmentUpdated: event()
  },
  windows: { WINDOW_ID_NONE: -1, onFocusChanged: event(), onRemoved: event() },
  scripting: { executeScript: async options => { injections.push(options); contentAvailable = true; } },
  action: { openPopup: async () => {} }
};
await build({ entryPoints: ['src/worker.ts'], bundle: true, outfile: 'dist/test/worker.js', format: 'esm', platform: 'node', define: { NATIVE_HOST: '"test.host"' } });
await import('../dist/test/worker.js');
const popup = { id: 'official', url: chrome.runtime.getURL('popup.html') };
const content = { id: 'official', frameId: 0, documentId, tab: { id: 1 }, url: currentUrl };
let session;
let requestNumber = 0;
function connect(sender = popup) {
  const onMessage = event(), onDisconnect = event();
  const pending = new Map();
  const port = { name: 'popup-session', sender, onMessage, onDisconnect, disconnected: false,
    postMessage(value) {
      if (value.event === 'invalidated') { for (const done of pending.values()) done({ ok: false, error: value.error }); pending.clear(); }
      if (value.requestId) { const done = pending.get(value.requestId); pending.delete(value.requestId); done?.(value); }
    },
    disconnect() { this.disconnected = true; onDisconnect.emit(); },
    send(message) { return new Promise(resolve => { const requestId = String(++requestNumber); pending.set(requestId, resolve); onMessage.emit({ requestId, message }); }); }
  };
  connections.emit(port);
  return port;
}
session = connect();
const send = (message, sender = popup) => sender === popup ? session.send(message)
  : Promise.resolve({ ok: !connect(sender).disconnected });
assert.equal((await send({ action: 'discover' }, content)).ok, false);
assert.equal((await send({ action: 'select', id }, content)).ok, false);
assert.equal(nativeActions.length, 0, 'content cannot trigger discovery/retrieval');
assert.equal((await send({ action: 'showApp' })).result.shown, true, 'showApp closes its connection after returning a response');
for (const state of [{ integrationEnabled: false, unlocked: false, error: 'integrationLocked' },
  { integrationEnabled: false, unlocked: true, error: 'integrationDisabled' },
  { integrationEnabled: true, unlocked: false, error: 'locked' }]) {
  integrationEnabled = state.integrationEnabled;
  unlocked = state.unlocked;
  const before = nativeActions.length;
  assert.equal((await send({ action: 'discover' })).error, state.error);
  assert.deepEqual(nativeActions.slice(before), ['getStatus'], 'OFF and locked status never request credential metadata');
  assert.equal((await send({ action: 'showApp' })).result.shown, true, 'control requests remain available while OFF or locked');
}
integrationEnabled = unlocked = true;
assert.equal((await send({ action: 'continueAfterUnlock' })).ok, true, 'unlock resumes discovery on the original document');
unlocked = false;
assert.equal((await send({ action: 'discover' })).error, 'locked');
unlocked = true;
const originalDocument = documentId;
documentId = 'replacement-document';
const beforeRejectedResume = nativeActions.length;
assert.equal((await send({ action: 'continueAfterUnlock' })).error, 'targetChanged');
assert.equal(nativeActions.length, beforeRejectedResume, 'a replacement document never triggers vault discovery');
documentId = originalDocument;
const beforeReady = nativeActions.length;
let discovery = await send({ action: 'discover' });
assert.equal(discovery.ok, true);
assert.equal(discovery.result.origin, new URL(currentUrl).origin, 'the displayed origin is derived from the active tab URL');
assert.deepEqual(nativeActions.slice(beforeReady), ['getStatus', 'findCredentials'], 'status precedes account discovery');
assert.equal((await send({ action: 'select', token: discovery.result.token, id })).ok, true);
assert.deepEqual(nativeActions.slice(-2), ['findCredentials', 'getCredentialSecret']);
assert.equal(deliveries.at(-1).options.documentId, documentId);
assert.equal(deliveries.at(-1).options.frameId, 0);
assert.deepEqual(injections, [{ target: { tabId: 1, documentIds: [documentId] }, files: ['content.js'] }],
  'explicit password selection injects only into the bound top document');
const filled = (await send({ action: 'resume' })).result.interaction;
assert.deepEqual(filled.accounts, [], 'the password fill result clears the candidate list');
assert.equal(filled.filledAccount.id, id, 'the fill result retains only the selected account metadata');
assert.equal((await send({ action: 'copyTotp', token: filled.token, id })).result.copied, true);
assert.equal(nativeActions.at(-1), 'copyCredentialTotp', 'post-fill copy makes a separate native approval');
assert.equal((await send({ action: 'select', token: discovery.result.token, id })).ok, false, 'consent cannot be replayed');
discovery = await send({ action: 'discover' });
const timeoutToken = discovery.result.token;
const fillsAtTimeout = deliveries.filter(item => item.message.action === 'fill').length;
delayedAction = 'getCredentialSecret';
const waitingForApproval = send({ action: 'select', token: timeoutToken, id });
await new Promise(resolve => setImmediate(resolve));
assert.deepEqual((await send({ action: 'connectionStatus' })).result, { integrationEnabled: true, unlocked: true },
  'desktop status can update while a secret request waits for approval');
nativeError = 'approvalTimedOut';
delayedReply();
nativeError = delayedAction = undefined;
assert.deepEqual((await waitingForApproval).result, { timedOut: true });
session.disconnect();
session = connect();
const requestsAtTimeout = nativeActions.length;
assert.deepEqual((await send({ action: 'resume' })).result.interaction.result, { timedOut: true });
assert.equal(nativeActions.length, requestsAtTimeout, 'reopening a timed-out approval does not send another request');
assert.equal(deliveries.filter(item => item.message.action === 'fill').length, fillsAtTimeout);
assert.equal((await send({ action: 'select', token: timeoutToken, id })).result.filled, true);
assert.equal(nativeActions.at(-1), 'getCredentialSecret', 'explicit retry requests a fresh approval on the same target');
discovery = await send({ action: 'discover' });
changeDuringSecret = true;
const fillsBefore = deliveries.filter(item => item.message.action === 'fill').length;
assert.equal((await send({ action: 'select', token: discovery.result.token, id })).error, 'targetChanged');
assert.equal(deliveries.filter(item => item.message.action === 'fill').length, fillsBefore, 'navigation discards the secret');
changeDuringSecret = false;
for (const reason of ['approvalDeclined', 'tabChanged']) {
  discovery = await send({ action: 'discover' });
  const fills = deliveries.filter(item => item.message.action === 'fill').length;
  delayedAction = 'getCredentialSecret';
  const selecting = send({ action: 'select', token: discovery.result.token, id });
  await new Promise(resolve => setImmediate(resolve));
  if (reason === 'approvalDeclined') nativeError = reason;
  else chrome.tabs.onActivated.emit({ tabId: 2, windowId: 1 });
  delayedReply();
  nativeError = delayedAction = undefined;
  assert.equal((await selecting).error, reason);
  session.disconnect();
  session = connect();
  const calls = nativeActions.length;
  assert.deepEqual((await send({ action: 'resume' })).result, { resumed: false, cancellation: reason });
  assert.equal(nativeActions.length, calls, 'a cancellation notice cannot replay or discover credentials');
  assert.equal(deliveries.filter(item => item.message.action === 'fill').length, fills, 'canceled requests never fill');
  monotonic += 30001;
  assert.deepEqual((await send({ action: 'resume' })).result, { resumed: false }, 'cancellation notice expires');
}
discovery = await send({ action: 'discover' });
documentId = 'document-two';
const secretsBefore = nativeActions.filter(action => action === 'getCredentialSecret').length;
assert.equal((await send({ action: 'select', token: discovery.result.token, id })).error, 'targetChanged');
assert.equal(nativeActions.filter(action => action === 'getCredentialSecret').length, secretsBefore);
discovery = await send({ action: 'discover' });
nativeError = 'locked';
assert.equal((await send({ action: 'select', token: discovery.result.token, id })).error, 'locked');
assert.equal(nativeActions.filter(action => action === 'getCredentialSecret').length, secretsBefore + 1, 'secret retrieval has no automatic retry');
nativeError = undefined;
for (const checkAt of [1, 2, 3]) {
  discovery = await send({ action: 'discover' });
  const beforeSecrets = nativeActions.filter(action => action === 'getCredentialSecret').length;
  const beforeFills = deliveries.filter(item => item.message.action === 'fill').length;
  frameReads = 0;
  frameHook = read => { if (read === checkAt) nav.emit({ tabId: 1, frameId: 0 }); };
  assert.equal((await send({ action: 'select', token: discovery.result.token, id })).error, 'targetChanged');
  assert.equal(nativeActions.filter(action => action === 'getCredentialSecret').length, beforeSecrets + (checkAt === 3 ? 1 : 0));
  assert.equal(deliveries.filter(item => item.message.action === 'fill').length, beforeFills, 'stale target API cannot bypass invalidation');
  frameHook = undefined;
}
for (const checkAt of [1, 2]) {
  const before = nativeActions.length;
  frameReads = 0;
  frameHook = read => { if (read === checkAt) nav.emit({ tabId: 1, frameId: 0 }); };
  assert.equal((await send({ action: 'discover' })).error, 'targetChanged');
  assert.equal(nativeActions.length, before + (checkAt === 2 ? 2 : 0));
  frameHook = undefined;
}
const realNow = Date.now;
let now = realNow();
Date.now = () => now;
try {
  discovery = await send({ action: 'discover' });
  const before = nativeActions.length;
  frameHook = () => { now += 60001; };
  assert.equal((await send({ action: 'select', token: discovery.result.token, id })).error, 'targetChanged');
  assert.equal(nativeActions.length, before, 'expiry during await prevents secret retrieval');
} finally { Date.now = realNow; frameHook = undefined; }
const backgroundChanges = () => {
  for (const navigation of [nav, chrome.webNavigation.onCommitted, chrome.webNavigation.onHistoryStateUpdated, chrome.webNavigation.onReferenceFragmentUpdated])
    navigation.emit({ tabId: 2, frameId: 0 });
  chrome.tabs.onUpdated.emit(2, { status: 'loading', url: 'https://other.example' });
  chrome.tabs.onRemoved.emit(2);
  chrome.tabs.onActivated.emit({ tabId: 2, windowId: 2 });
};
nativeHook = backgroundChanges;
discovery = await send({ action: 'discover' });
assert.equal(discovery.ok, true, 'background tabs do not cancel pending discovery');
backgroundChanges();
assert.equal((await send({ action: 'select', token: discovery.result.token, id })).ok, true, 'background tabs do not cancel consent');
nativeHook = undefined;
for (const cancel of [() => chrome.tabs.onUpdated.emit(1, { status: 'loading' }), () => chrome.tabs.onRemoved.emit(1),
  () => chrome.tabs.onActivated.emit({ tabId: 2, windowId: 1 }), () => chrome.windows.onFocusChanged.emit(2)]) {
  discovery = await send({ action: 'discover' });
  cancel();
  assert.equal((await send({ action: 'select', token: discovery.result.token, id })).error, 'targetChanged');
}
// TOTP consent is popup-only, capability-gated and bound to discovered accounts.
for (const action of ['viewTotp', 'refreshTotp', 'copyTotp']) assert.equal((await send({ action, id }, content)).ok, false);
const unofficial = connect({ id: 'official', url: chrome.runtime.getURL('other.html') });
assert(unofficial.disconnected);
discovery = await send({ action: 'discover' });
assert.equal(nativeActions.at(-1), 'findCredentials', 'discovery never retrieves OTP');
assert.equal((await send({ action: 'viewTotp', token: discovery.result.token, id: '22222222-2222-2222-2222-222222222222' })).ok, false);
discovery = await send({ action: 'discover' });
hasPassword = false;
discovery = await send({ action: 'discover' });
const beforePasswordOnly = nativeActions.length;
assert.equal((await send({ action: 'select', token: discovery.result.token, id })).ok, false);
assert.equal(nativeActions.length, beforePasswordOnly, 'TOTP-only account cannot fill a password');
discovery = await send({ action: 'discover' });
const connectionBeforeTicks = nativeConnections;
let value = await send({ action: 'viewTotp', token: discovery.result.token, id });
assert.equal(value.result.code, '001234');
assert.equal(deliveries.filter(item => item.message.action === 'fill').length >= 1, true);
assert.equal((await send({ action: 'copyTotp', token: discovery.result.token, id })).result.copied, true);
assert.equal(nativeConnections, connectionBeforeTicks, 'discovery, explicit read and copy reuse one native connection');
// Copy is independent of the displayed code's time window and survives popup closure while approval is pending.
discovery = await send({ action: 'discover' });
await send({ action: 'viewTotp', token: discovery.result.token, id });
Date.now = () => realNow() + 30001;
let copiedResume = await send({ action: 'resume' });
assert.equal(copiedResume.result.interaction.result, undefined, 'expired display code is removed from recovery');
delayedAction = 'copyCredentialTotp';
let finishTargetCheck;
const queryTabs = chrome.tabs.query;
chrome.tabs.query = () => {
  chrome.tabs.query = queryTabs;
  return new Promise(resolve => { finishTargetCheck = async () => resolve(await queryTabs()); });
};
const actionsBeforeTargetCheck = nativeActions.length;
void send({ action: 'copyTotp', token: discovery.result.token, id });
session.disconnect();
session = connect();
copiedResume = await send({ action: 'resume' });
assert.equal(copiedResume.result.interaction.busy, true);
assert.equal(copiedResume.result.interaction.selectedId, id, 'reopening during validation identifies the pending account');
assert.equal(copiedResume.result.interaction.action, 'copyTotp');
assert.equal(copiedResume.result.interaction.result, undefined);
assert.equal(nativeActions.length, actionsBeforeTargetCheck, 'resuming does not bypass the original tab check or request a code');
await finishTargetCheck();
await new Promise(resolve => setImmediate(resolve));
const actionsBeforeCopyRecovery = nativeActions.length;
delayedReply();
await new Promise(resolve => setImmediate(resolve));
copiedResume = await send({ action: 'resume' });
assert.deepEqual(copiedResume.result.interaction.result, { copied: true });
assert.equal(nativeActions.length, actionsBeforeCopyRecovery, 'Copy recovery neither replays Copy nor reads another code');
delayedAction = undefined;
Date.now = realNow;
const beforeFastTick = nativeActions.length;
assert.equal((await send({ action: 'refreshTotp', token: discovery.result.token, id })).error, 'invalidRequest');
assert.equal(nativeActions.length, beforeFastTick, 'automatic refresh has no native authority');

// Navigation during a get discards its result; failures never trigger retries.
discovery = await send({ action: 'discover' });
delayedAction = 'getCredentialTotp';
const navigationRead = send({ action: 'viewTotp', token: discovery.result.token, id });
await new Promise(resolve => setImmediate(resolve));
nav.emit({ tabId: 1, frameId: 0 });
delayedReply();
assert.equal((await navigationRead).ok, false);
delayedAction = undefined;
for (const failure of ['locked', 'desktopUnavailable', 'malformed']) {
  discovery = await send({ action: 'discover' });
  const before = nativeActions.length;
  nativeError = failure === 'malformed' ? undefined : failure;
  malformed = failure === 'malformed';
  assert.equal((await send({ action: 'viewTotp', token: discovery.result.token, id })).ok, false);
  assert.equal((await send({ action: 'refreshTotp', token: discovery.result.token, id })).ok, false);
  assert.equal(nativeActions.length, before + 1, 'failure clears access without automatic retries');
  nativeError = undefined; malformed = false;
}
// Explicit cancellation invalidates an outstanding approval and discards its late response.
discovery = await send({ action: 'discover' });
delayedAction = 'getCredentialTotp';
void send({ action: 'viewTotp', token: discovery.result.token, id });
await new Promise(resolve => setImmediate(resolve));
assert.equal((await send({ action: 'closeTotp', token: discovery.result.token, id })).result.closed, true,
  'local close cancels a pending native read immediately');
const cancelledReply = delayedReply;
delayedAction = undefined;
discovery = await send({ action: 'discover' });
cancelledReply();
await new Promise(resolve => setImmediate(resolve));
assert.equal((await send({ action: 'viewTotp', token: discovery.result.token, id })).ok, true,
  'late cancellation cannot revoke a new explicit discovery');
discovery = await send({ action: 'discover' });
delayedAction = 'getCredentialTotp';
void send({ action: 'viewTotp', token: discovery.result.token, id });
await new Promise(resolve => setImmediate(resolve));
const beforeClose = nativeDisconnects;
const beforeDuplicate = nativeActions.length;
assert.equal((await send({ action: 'copyTotp', token: discovery.result.token, id })).error, 'invalidRequest');
assert.equal(nativeActions.length, beforeDuplicate, 'only one desktop approval can be pending');
const oldSession = session;
session.disconnect();
chrome.windows.onFocusChanged.emit(chrome.windows.WINDOW_ID_NONE ?? -1);
assert.equal(nativeDisconnects, beforeClose, 'desktop focus and popup closure preserve the explicit approval');
session = connect();
oldSession.onMessage.emit({ malformed: true });
let resumed = await send({ action: 'resume' });
assert.equal(resumed.result.resumed, true);
assert.equal(resumed.result.interaction.busy, true);
const actionsBeforeResume = nativeActions.length;
delayedReply();
await new Promise(resolve => setImmediate(resolve));
resumed = await send({ action: 'resume' });
assert.equal(resumed.result.interaction.result.code, '001234');
assert.equal(nativeActions.length, actionsBeforeResume, 'reopening never replays the approved read');
delayedAction = undefined;
await send({ action: 'cancel', token: discovery.result.token });
hasPassword = true;
discovery = await send({ action: 'discover' });
delayedAction = 'getCredentialSecret';
void send({ action: 'select', token: discovery.result.token, id });
await new Promise(resolve => setImmediate(resolve));
session.disconnect();
chrome.windows.onFocusChanged.emit(-1);
const fillsBeforeApproval = deliveries.filter(item => item.message.action === 'fill').length;
delayedReply();
await new Promise(resolve => setImmediate(resolve));
assert.equal(deliveries.filter(item => item.message.action === 'fill').length, fillsBeforeApproval + 1,
  'approved password fills the exact document once after the popup closes');
session = connect();
resumed = await send({ action: 'resume' });
assert.equal(resumed.result.interaction.result.filled, true);
assert.equal(JSON.stringify(resumed).includes('synthetic'), false, 'password is not retained for recovery');
assert.equal((await send({ action: 'select', token: discovery.result.token, id })).ok, false, 'recovery cannot replay a password');
delayedAction = undefined;
discovery = await send({ action: 'discover' });
delayedAction = 'getCredentialSecret';
void send({ action: 'select', token: discovery.result.token, id });
await new Promise(resolve => setImmediate(resolve));
session.disconnect();
nav.emit({ tabId: 1, frameId: 0 });
const fillsBeforeDetachedNavigation = deliveries.filter(item => item.message.action === 'fill').length;
delayedReply();
await new Promise(resolve => setImmediate(resolve));
assert.equal(deliveries.filter(item => item.message.action === 'fill').length, fillsBeforeDetachedNavigation,
  'navigation cancels even without a popup');
delayedAction = undefined;
session = connect();
// Opening the desktop has its own connection and never touches a pending approval's authority or deadline.
for (const action of ['select', 'viewTotp', 'copyTotp']) {
  hasPassword = true;
  discovery = await send({ action: 'discover' });
  delayedAction = action === 'select' ? 'getCredentialSecret' : action === 'viewTotp' ? 'getCredentialTotp' : 'copyCredentialTotp';
  const approval = send({ action, token: discovery.result.token, id });
  await new Promise(resolve => setImmediate(resolve));
  const beforeOpen = nativeConnections;
  const beforeDisconnect = nativeDisconnects;
  const beforeCancel = deliveries.filter(item => item.message.action === 'cancel').length;
  const beforeSnapshot = (await send({ action: 'resume' })).result.interaction;
  assert.equal((await send({ action: 'showApp' })).result.shown, true, 'Open YourSafe does not queue behind a pending secret');
  assert.equal(nativeConnections, beforeOpen + 1);
  assert.equal(nativeDisconnects, beforeDisconnect + 1, 'only the control connection closes');
  showAppError = 'desktopUnavailable';
  assert.equal((await send({ action: 'showApp' })).error, 'desktopUnavailable');
  showAppError = undefined;
  assert.deepEqual((await send({ action: 'resume' })).result.interaction, beforeSnapshot,
    'failed Open YourSafe preserves token, target, selected action and pending approval');
  assert.equal(deliveries.filter(item => item.message.action === 'cancel').length, beforeCancel);
  delayedReply();
  assert.equal((await approval).ok, true, 'approval still completes after the control failure');
  delayedAction = undefined;
}
discovery = await send({ action: 'discover' });
delayedAction = 'getCredentialTotp';
void send({ action: 'viewTotp', token: discovery.result.token, id });
await new Promise(resolve => setImmediate(resolve));
await send({ action: 'showApp' });
assert.equal((await send({ action: 'cancel', token: discovery.result.token })).result.closed, true,
  'Cancel remains available after opening YourSafe');
delayedReply();
await new Promise(resolve => setImmediate(resolve));
assert.equal((await send({ action: 'resume' })).result.resumed, false);
delayedAction = undefined;
discovery = await send({ action: 'discover' });
delayedAction = 'getCredentialSecret';
const expiredApproval = send({ action: 'select', token: discovery.result.token, id });
await new Promise(resolve => setImmediate(resolve));
const beforeExpiredApproval = deliveries.filter(item => item.message.action === 'fill').length;
monotonic += 69000;
await send({ action: 'showApp' });
monotonic += 1001;
delayedReply();
assert.equal((await expiredApproval).error, 'targetChanged');
assert.equal(deliveries.filter(item => item.message.action === 'fill').length, beforeExpiredApproval,
  'a late desktop approval cannot outlive the monotonic deadline');
delayedAction = undefined;
session.disconnect();
globalThis.performance = realPerformance;
console.log('Passed worker authorization, one-shot OTP, approval focus/reconnect, cancellation, target/expiry races and no retries.');
