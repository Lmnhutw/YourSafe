import { canonicalOrigin, isCredential, isSiteIcon, isStatus, isTotp, record, type Credential, type Totp } from './protocol';

function diagnosticsEnabled(): boolean {
  try {
    return window.localStorage.getItem('yoursafe.popupDiagnostics') === '1';
  } catch {
    return false;
  }
}

const popupDiagnostics = diagnosticsEnabled();
if (popupDiagnostics) {
  console.info('[YourSafe popup] Script started', { width: window.innerWidth, height: window.innerHeight });

  let viewportWasTooSmall = false;
  function checkViewport(): void {
    const { innerWidth: width, innerHeight: height } = window;
    const tooSmall = width < 100 || height < 100;
    if (tooSmall && !viewportWasTooSmall)
      console.warn('[YourSafe popup] Viewport too small', { width, height });
    viewportWasTooSmall = tooSmall;
  }

  checkViewport();
  window.addEventListener('resize', checkViewport);
  window.addEventListener('error', event => {
    console.error('[YourSafe popup] Uncaught error', { line: event.lineno, column: event.colno });
  });
  window.addEventListener('unhandledrejection', () => {
    console.error('[YourSafe popup] Unhandled promise rejection');
  });
}

function element<T extends HTMLElement>(id: string, kind: { new(): T }): T {
  const found = document.getElementById(id);
  if (!(found instanceof kind)) throw new Error('Invalid popup layout');
  return found;
}

const status = element('status', HTMLParagraphElement);
const connection = element('connection', HTMLElement);
const origin = element('origin', HTMLParagraphElement);
const accounts = element('accounts', HTMLDivElement);
const sectionLabel = element('section-label', HTMLElement);
const card = element('state-card', HTMLElement);
const title = element('state-title', HTMLElement);
const detail = element('state-detail', HTMLParagraphElement);
const summary = element('state-account', HTMLElement);
const showApp = element('show-app', HTMLButtonElement);
const emptyOpen = element('empty-open', HTMLButtonElement);
const integrationOff = element('integration-off', HTMLElement);
const integrationGuide = element('integration-off-guide', HTMLParagraphElement);
const integrationOpen = element('integration-off-open', HTMLButtonElement);
const openFeedback = element('open-app-feedback', HTMLParagraphElement);
const refresh = element('refresh', HTMLButtonElement);
const cancel = element('cancel', HTMLButtonElement);
const retry = element('retry', HTMLButtonElement);
const done = element('done', HTMLButtonElement);
const footer = element('footer', HTMLElement);
const footnote = element('footnote', HTMLParagraphElement);
const panel = element('totp-panel', HTMLElement);
const panelTitle = element('totp-title', HTMLElement);
const panelUsername = element('totp-username', HTMLElement);
const code = element('totp-code', HTMLElement);
const countdown = element('totp-countdown', HTMLElement);
const progress = element('totp-progress', HTMLProgressElement);
const copy = element('totp-copy', HTMLButtonElement);
const back = element('totp-close', HTMLButtonElement);

const errors: Record<string, string> = {
  locked: 'Open YourSafe and unlock your vault. Return to this tab and reopen the popup if it closed.',
  desktopUnavailable: 'Could not connect to YourSafe. Make sure the Windows app is running. If it is running, update both YourSafe and this extension, then try again.',
  integrationDisabled: 'Browser integration is off. Enable it in YourSafe Settings, then click Refresh.',
  integrationLocked: 'Unlock your vault before enabling browser integration.',
  protocolMismatch: 'YourSafe and this extension use different protocol versions. Update both the Windows app and extension, then try again.',
  ambiguousFields: 'YourSafe could not identify a field to fill. Click the username or password field, then reopen this popup and choose the account again.',
  targetChanged: 'The page changed or this request expired. Return to the sign-in page, then reopen this popup or refresh and choose an account again.',
  tabChanged: 'Request canceled because you switched browser tabs or windows. Return to the sign-in page and refresh to choose an account again.',
  approvalDeclined: 'Request canceled in YourSafe on Windows. Refresh to choose an account again.',
  unavailable: "This request wasn't completed. Refresh to try again.",
  unsupportedPage: 'Open an HTTPS sign-in page, then reopen YourSafe.'
};
const failureTitles: Record<string, string> = {
  locked: 'Vault is locked', desktopUnavailable: 'Desktop disconnected', protocolMismatch: 'Update required',
  approvalDeclined: 'Approval declined', ambiguousFields: 'Choose a sign-in field',
  targetChanged: 'Return to the sign-in page', tabChanged: 'Browser tab changed', unsupportedPage: 'Unsupported page'
};
const actions = {
  select: 'Fill password',
  viewTotp: 'View verification code',
  copyTotp: 'Copy verification code'
};
type SecretAction = keyof typeof actions;
type Selection = { action: SecretAction; account: Credential; token: string };
type Screen =
  | { kind: 'loading' }
  | { kind: 'ready'; count: number; truncated: boolean }
  | { kind: 'empty' }
  | { kind: 'error'; reason: string; detail: string }
  | { kind: 'pending' | 'timeout' | 'filled' | 'copied' | 'code'; selection: Selection };
type Request =
  | { action: 'resume' | 'discover' | 'continueAfterUnlock' | 'showApp' | 'connectionStatus' }
  | { action: 'cancel' | 'getSiteIcon'; token: string }
  | { action: SecretAction | 'closeTotp'; token: string; id: string };
type Connection = 'checking' | 'connected' | 'disconnected';
type IconSlot = { element: HTMLElement; fallback: SVGSVGElement; image: HTMLImageElement };
let iconUrl: string | undefined;

const port = chrome.runtime.connect({ name: 'popup-session' });
const pending = new Map<string, { resolve(value: unknown): void; reject(error: Error): void; timeout: ReturnType<typeof setTimeout> }>();
let portOpen = true;
let openingApp = false;
let epoch = 0;
let screen: Screen = { kind: 'loading' };
let displayed: Totp | undefined;
let codeTimer: ReturnType<typeof setInterval> | undefined;
let connectionTimer: ReturnType<typeof setTimeout> | undefined;

function setConnection(value: Connection): void {
  if (connection.dataset.state === value) return;
  connection.dataset.state = value;
  connection.textContent = value === 'connected' ? 'Connected' : value === 'disconnected' ? 'Disconnected' : 'Checking…';
}

function errorFor(value: unknown): Error {
  return new Error(typeof value === 'string' ? errors[value] ?? 'YourSafe could not complete this request. Refresh to try again.'
    : 'YourSafe is unavailable. Refresh to try again.', { cause: value });
}

function errorCode(error: unknown): string {
  return error instanceof Error && typeof error.cause === 'string' ? error.cause : 'unavailable';
}

function request(message: Request): Promise<unknown> {
  if (!portOpen) return Promise.reject(errorFor('desktopUnavailable'));
  const requestId = crypto.randomUUID();
  const optional = message.action === 'connectionStatus' || message.action === 'getSiteIcon';
  return new Promise((resolve, reject) => {
    const timeout = setTimeout(() => {
      pending.delete(requestId);
      reject(errorFor('desktopUnavailable'));
      if (!optional && message.action !== 'showApp') { portOpen = false; port.disconnect(); }
    }, optional ? 4000 : 72000);
    pending.set(requestId, { resolve, reject, timeout });
    try { port.postMessage({ requestId, message }); }
    catch { pending.delete(requestId); clearTimeout(timeout); reject(errorFor('desktopUnavailable')); }
  });
}

function rejectPending(error: Error): void {
  for (const operation of pending.values()) { clearTimeout(operation.timeout); operation.reject(error); }
  pending.clear();
}

function accountIdentity(account: Credential): HTMLElement {
  const label = document.createElement('div');
  label.className = 'account-label';
  const name = document.createElement('strong');
  name.textContent = account.title;
  const username = document.createElement('span');
  username.textContent = account.username || 'No username';
  label.append(name, username);
  return label;
}

function accountIcon(): IconSlot {
  const element = document.createElement('span');
  element.className = 'account-site-icon';
  element.hidden = true;
  element.setAttribute('aria-hidden', 'true');
  const fallback = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  fallback.setAttribute('class', 'icon');
  const use = document.createElementNS(fallback.namespaceURI, 'use');
  use.setAttribute('href', '#i-globe');
  fallback.append(use);
  const image = document.createElement('img');
  image.alt = '';
  image.hidden = true;
  element.append(fallback, image);
  return { element, fallback, image };
}

function releaseSiteIcon(): void {
  if (iconUrl) URL.revokeObjectURL(iconUrl);
  iconUrl = undefined;
}

async function loadSiteIcon(token: string, slots: IconSlot[], currentEpoch: number): Promise<void> {
  let result: unknown;
  try { result = await request({ action: 'getSiteIcon', token }); }
  catch { /* Older desktop versions can leave the setting unknown. */ }
  if (epoch !== currentEpoch || screen.kind !== 'ready') return;
  const icon = isSiteIcon(result) ? result : undefined;
  if (icon?.hideIcon) return;
  for (const { element } of slots) element.hidden = false;
  if (!icon?.pngBase64) return;

  try {
    const png = Uint8Array.from(atob(icon.pngBase64), character => character.charCodeAt(0));
    iconUrl = URL.createObjectURL(new Blob([png], { type: 'image/png' }));
    for (const { fallback, image } of slots) {
      image.addEventListener('load', () => {
        if (epoch !== currentEpoch) return;
        image.hidden = false;
        fallback.setAttribute('display', 'none');
      }, { once: true });
      image.src = iconUrl;
    }
  } catch { /* The placeholder is already visible. */ }
}

function accountRow(account: Credential, token: string, icon: HTMLElement): HTMLElement {
  const row = document.createElement('div');
  row.className = 'account';
  const controls = document.createElement('div');
  controls.className = 'account-actions';
  if (account.hasTotp) {
    const button = document.createElement('button');
    button.type = 'button';
    button.className = account.hasPassword ? 'button-quiet' : 'button-primary';
    button.textContent = 'View code';
    button.dataset.credentialId = account.id;
    button.setAttribute('aria-label', 'View code for ' + account.title + (account.username ? ', ' + account.username : ''));
    button.addEventListener('click', () => { void perform({ action: 'viewTotp', account, token }); });
    controls.append(button);
  }
  if (account.hasPassword) {
    const button = document.createElement('button');
    button.type = 'button';
    button.className = 'button-primary button-fill';
    button.textContent = 'Fill';
    button.setAttribute('aria-label', 'Fill ' + account.title + ', ' + (account.username || 'password only'));
    const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
    svg.setAttribute('class', 'icon');
    svg.setAttribute('aria-hidden', 'true');
    const arrow = document.createElementNS(svg.namespaceURI, 'use');
    arrow.setAttribute('href', '#i-arrow');
    svg.append(arrow);
    button.append(svg);
    button.addEventListener('click', () => { void perform({ action: 'select', account, token }); });
    controls.append(button);
  }
  row.append(icon, accountIdentity(account), controls);
  return row;
}

function clearCode(): void {
  clearInterval(codeTimer);
  codeTimer = undefined;
  displayed = undefined;
  code.textContent = countdown.textContent = '';
  code.removeAttribute('aria-label');
  progress.value = 0;
}

function paintCode(): void {
  if (!displayed || Date.now() < displayed.expiresAtUnixMs - displayed.periodSeconds * 1000 || Date.now() >= displayed.expiresAtUnixMs) {
    clearCode();
    code.textContent = '—';
    countdown.textContent = 'Code expired';
    status.textContent = 'Code expired. Copying requests the current verification code.';
    return;
  }
  const digits = displayed.code;
  const split = digits.length / 2;
  code.textContent = digits.slice(0, split) + ' ' + digits.slice(split);
  code.setAttribute('aria-label', 'Verification code ' + digits.split('').join(' '));
  const remaining = displayed.expiresAtUnixMs - Date.now();
  countdown.textContent = Math.ceil(remaining / 1000) + 's';
  progress.max = displayed.periodSeconds * 1000;
  progress.value = remaining;
}

function present(next: Screen, focus = false): void {
  screen = next;
  if (next.kind !== 'code') clearCode();
  openFeedback.hidden = true;
  openFeedback.textContent = '';
  const kind = next.kind;
  const busy = kind === 'loading' || kind === 'pending';
  const reason = next.kind === 'error' ? next.reason : '';
  const off = reason === 'integrationDisabled' || reason === 'integrationLocked';
  accounts.hidden = kind !== 'ready';
  accounts.setAttribute('aria-busy', String(busy));
  accounts.querySelectorAll('button').forEach(button => { button.disabled = busy; });
  sectionLabel.hidden = kind !== 'ready' && kind !== 'empty';
  sectionLabel.textContent = next.kind === 'ready' ? 'Matching logins (' + next.count + (next.truncated ? '+' : '') + ')' : 'Matching logins (0)';
  if (next.kind === 'ready' && next.truncated) sectionLabel.textContent += ' · Open YourSafe for all';
  refresh.disabled = busy;
  cancel.hidden = kind !== 'pending';
  retry.hidden = kind !== 'timeout';
  done.hidden = kind !== 'filled' && kind !== 'copied';
  back.hidden = kind !== 'timeout' && kind !== 'filled' && kind !== 'code';
  copy.hidden = !(next.kind === 'code' || (next.kind === 'filled' && next.selection.account.hasTotp));
  panel.hidden = kind !== 'code';
  integrationOff.hidden = !off;
  emptyOpen.hidden = kind !== 'empty';
  showApp.hidden = off || kind === 'empty' || kind === 'loading' || kind === 'code' || kind === 'copied';
  showApp.className = kind === 'pending' || reason === 'locked' || reason === 'desktopUnavailable' ? 'button-primary' : '';
  footnote.hidden = kind !== 'ready';
  footer.hidden = off || kind === 'empty' || kind === 'loading';
  card.hidden = kind === 'ready' || kind === 'code' || off;
  card.dataset.kind = kind === 'error' || kind === 'loading' ? 'message' : kind;
  summary.hidden = !('selection' in next) || kind === 'code';
  summary.replaceChildren();
  if ('selection' in next && kind !== 'code') summary.append(accountIdentity(next.selection.account));

  let announcement: string;
  switch (next.kind) {
    case 'loading':
      title.textContent = 'Looking for logins…';
      detail.textContent = '';
      announcement = title.textContent;
      break;
    case 'ready':
      announcement = next.truncated ? 'Only part of your account list is shown. View all accounts in YourSafe on Windows.'
        : 'Choose an action for an account below.';
      break;
    case 'empty':
      title.textContent = 'No logins found for this site';
      detail.textContent = 'In YourSafe, add a login or edit the account and set its URL to this website. Then use Refresh.';
      announcement = title.textContent + '. ' + detail.textContent;
      break;
    case 'error':
      title.textContent = failureTitles[reason] ?? 'Request not completed';
      detail.textContent = next.detail;
      integrationGuide.textContent = reason === 'integrationLocked'
        ? 'Open YourSafe and unlock your vault first. Then enable Browser integration in Settings and reopen this popup.'
        : 'Open YourSafe on Windows, then enable Browser integration in Settings. Refresh here when it is on.';
      announcement = next.detail;
      break;
    case 'pending':
      title.textContent = 'Approve in YourSafe on Windows';
      detail.textContent = actions[next.selection.action] + ' · After approving, reopen this popup.';
      announcement = actions[next.selection.action] + ' for ' + next.selection.account.title + '. ' + title.textContent + ', then reopen this popup.';
      break;
    case 'timeout':
      title.textContent = 'Approval timed out';
      detail.textContent = 'The approval expired. Try again to send a new request to YourSafe.';
      announcement = title.textContent + '. ' + detail.textContent;
      break;
    case 'filled':
      title.textContent = 'Login details filled';
      detail.textContent = 'Check them, then sign in on the website.';
      announcement = title.textContent + '. ' + detail.textContent;
      break;
    case 'copied':
      title.textContent = 'Code copied';
      detail.textContent = 'Paste it into the verification field on the website.';
      announcement = title.textContent + '. ' + detail.textContent;
      break;
    case 'code':
      panelTitle.textContent = next.selection.account.title;
      panelUsername.textContent = next.selection.account.username || 'No username';
      announcement = 'Verification code. Copying requests the current code and a separate approval.';
      break;
  }
  status.dataset.state = kind === 'filled' || kind === 'copied' ? 'success' : kind === 'code' ? 'ready'
    : reason === 'integrationLocked' ? 'off-locked' : off ? 'off' : reason === 'locked' ? 'locked'
      : reason === 'desktopUnavailable' ? 'unavailable' : reason === 'protocolMismatch' ? 'incompatible' : kind;
  status.textContent = announcement;
  if (focus) {
    if (next.kind === 'code') copy.focus();
    else if (off) integrationOpen.focus();
    else if (!card.hidden) title.focus();
  }
}

function failure(error: unknown, focus = false): void {
  epoch++;
  releaseSiteIcon();
  const reason = errorCode(error);
  if (popupDiagnostics && (reason === 'desktopUnavailable' || reason === 'protocolMismatch' || reason === 'unavailable'))
    console.error('[YourSafe popup] Request failed', { reason });
  if (reason === 'desktopUnavailable' || reason === 'protocolMismatch') setConnection('disconnected');
  else if (['locked', 'integrationLocked', 'integrationDisabled', 'approvalDeclined'].includes(reason)) setConnection('connected');
  if (!origin.textContent || reason === 'tabChanged' || reason === 'targetChanged') origin.textContent = 'Website unavailable';
  accounts.replaceChildren();
  present({ kind: 'error', reason, detail: error instanceof Error ? error.message : errors.unavailable ?? 'Refresh to try again.' }, focus);
}

function renderAccounts(value: unknown): { token: string; accounts: Credential[]; truncated: boolean } {
  if (!record(value) || typeof value.token !== 'string' || typeof value.origin !== 'string' || canonicalOrigin(value.origin) !== value.origin
    || !Array.isArray(value.accounts) || !value.accounts.every(isCredential) || typeof value.truncated !== 'boolean')
    throw errorFor('unavailable');
  origin.textContent = value.origin;
  return { token: value.token, accounts: value.accounts, truncated: value.truncated };
}

function showAccounts(data: ReturnType<typeof renderAccounts>, focusAccountId?: string): void {
  releaseSiteIcon();
  const slots: IconSlot[] = [];
  accounts.replaceChildren(...data.accounts.map(account => {
    const slot = accountIcon();
    slots.push(slot);
    return accountRow(account, data.token, slot.element);
  }));
  present(data.accounts.length ? { kind: 'ready', count: data.accounts.length, truncated: data.truncated } : { kind: 'empty' });
  if (slots.length) void loadSiteIcon(data.token, slots, epoch);
  if (focusAccountId) {
    const first = Array.from(accounts.querySelectorAll('button'));
    (first.find(button => button.dataset.credentialId === focusAccountId) ?? first[0] ?? refresh).focus();
  }
}

function outcome(selection: Selection, result: unknown, focus: boolean): void {
  if (record(result) && result.timedOut === true) {
    present({ kind: 'timeout', selection }, focus);
  } else if (selection.action === 'select' && record(result) && result.filled === true) {
    releaseSiteIcon();
    accounts.replaceChildren();
    present({ kind: 'filled', selection }, focus);
  } else if (selection.action === 'copyTotp' && record(result) && result.copied === true) {
    present({ kind: 'copied', selection }, focus);
  } else if (selection.action === 'viewTotp' && (isTotp(result) || result === undefined)) {
    present({ kind: 'code', selection }, focus);
    displayed = result;
    paintCode();
    if (displayed) codeTimer = setInterval(paintCode, 100);
  } else {
    throw errorFor('unavailable');
  }
}

function isSecretAction(value: unknown): value is SecretAction {
  return value === 'select' || value === 'viewTotp' || value === 'copyTotp';
}

function renderSnapshot(value: unknown): void {
  if (!record(value) || typeof value.busy !== 'boolean' || (value.selectedId !== undefined && typeof value.selectedId !== 'string')
    || (value.action !== undefined && !isSecretAction(value.action))
    || (value.filledAccount !== undefined && !isCredential(value.filledAccount))) throw errorFor('unavailable');
  const data = renderAccounts(value);
  const account = data.accounts.find(item => item.id === value.selectedId)
    ?? (isCredential(value.filledAccount) && value.filledAccount.id === value.selectedId ? value.filledAccount : undefined);
  setConnection('connected');
  clearCode();
  if (!account || !isSecretAction(value.action)) {
    if (value.busy || value.result !== undefined) throw errorFor('unavailable');
    showAccounts(data);
    return;
  }
  const selection = { action: value.action, account, token: data.token };
  if (value.busy && value.result === undefined) present({ kind: 'pending', selection });
  else if (!value.busy) outcome(selection, value.result, false);
  else throw errorFor('unavailable');
}

async function perform(selection: Selection): Promise<void> {
  if (screen.kind === 'pending' || screen.kind === 'loading') return;
  const currentEpoch = ++epoch;
  present({ kind: 'pending', selection }, true);
  try {
    const result = await request({ action: selection.action, token: selection.token, id: selection.account.id });
    if (currentEpoch !== epoch) return;
    if (result === undefined) throw errorFor('unavailable');
    outcome(selection, result, true);
  } catch (error) { if (currentEpoch === epoch) failure(error, true); }
}

async function discover(focusAccountId?: string, afterUnlock = false): Promise<void> {
  const currentEpoch = ++epoch;
  releaseSiteIcon();
  origin.textContent = '';
  accounts.replaceChildren();
  present({ kind: 'loading' });
  try {
    const result = await request({ action: afterUnlock ? 'continueAfterUnlock' : 'discover' });
    if (currentEpoch !== epoch) return;
    const data = renderAccounts(result);
    setConnection('connected');
    showAccounts(data, focusAccountId);
  } catch (error) { if (currentEpoch === epoch) failure(error, !!focusAccountId); }
}

async function returnToAccounts(cancelPending: boolean): Promise<void> {
  if (!('selection' in screen)) return;
  const { token, account } = screen.selection;
  const currentEpoch = ++epoch;
  present({ kind: 'loading' });
  rejectPending(errorFor('targetChanged'));
  try {
    await request(cancelPending ? { action: 'cancel', token } : { action: 'closeTotp', token, id: account.id });
    if (epoch === currentEpoch) await discover(account.id);
  } catch (error) { if (epoch === currentEpoch) failure(error, true); }
}

port.onMessage.addListener((message: unknown) => {
  if (!record(message)) { rejectPending(errorFor('unavailable')); failure(errorFor('unavailable')); return; }
  if (message.event === 'origin') {
    if (screen.kind === 'loading' && typeof message.origin === 'string' && canonicalOrigin(message.origin) === message.origin)
      origin.textContent = message.origin;
    return;
  }
  if (message.event === 'invalidated') {
    rejectPending(errorFor(message.error));
    failure(errorFor(message.error));
    return;
  }
  if (message.event === 'updated') {
    epoch++;
    try { renderSnapshot(message.interaction); } catch (error) { failure(error); }
    return;
  }
  if (typeof message.requestId !== 'string') return;
  const operation = pending.get(message.requestId);
  if (!operation) return;
  pending.delete(message.requestId);
  clearTimeout(operation.timeout);
  if (message.ok === true) operation.resolve(message.result);
  else operation.reject(errorFor(message.error));
});
port.onDisconnect.addListener(() => {
  void chrome.runtime.lastError;
  portOpen = false;
  clearTimeout(connectionTimer);
  rejectPending(errorFor('desktopUnavailable'));
  failure(errorFor('desktopUnavailable'));
});

async function probeConnection(): Promise<void> {
  if (!portOpen) return;
  const currentEpoch = epoch;
  try {
    const result = await request({ action: 'connectionStatus' });
    if (portOpen && isStatus(result)) {
      setConnection('connected');
      if (epoch !== currentEpoch || screen.kind !== 'error') return;
      if (result.unlocked && (screen.reason === 'locked' || screen.reason === 'integrationLocked'))
        void discover(undefined, true);
      else if (screen.reason === 'desktopUnavailable')
        void discover();
    }
  } catch (error) {
    if (errorCode(error) === 'desktopUnavailable' || errorCode(error) === 'protocolMismatch') setConnection('disconnected');
  } finally {
    if (portOpen) connectionTimer = setTimeout(() => { void probeConnection(); }, 5000);
  }
}

async function openYourSafe(): Promise<void> {
  if (openingApp) return;
  const currentEpoch = epoch;
  openingApp = true;
  showApp.disabled = integrationOpen.disabled = emptyOpen.disabled = true;
  openFeedback.hidden = false;
  openFeedback.textContent = 'Opening YourSafe…';
  try {
    const result = await request({ action: 'showApp' });
    if (currentEpoch !== epoch) return;
    if (record(result) && typeof result.shown === 'boolean') setConnection('connected');
    openFeedback.textContent = record(result) && result.shown === true
      ? screen.kind === 'pending' ? 'YourSafe is open. Review the pending request on Windows.'
        : screen.kind === 'empty' ? 'Add a login or update its website URL in YourSafe, then use Refresh.'
          : status.dataset.state === 'off-locked' ? 'Unlock your vault first, then enable Browser integration in Settings.'
            : !integrationOff.hidden ? 'Enable Browser integration in Settings, then click Refresh here.'
              : status.dataset.state === 'locked' ? 'Unlock your vault in YourSafe, then return to this tab.'
                : 'YourSafe is open.'
      : 'YourSafe could not open its window. Open it from the taskbar.';
  } catch (error) {
    if (currentEpoch === epoch) openFeedback.textContent = errorCode(error) === 'desktopUnavailable'
      ? 'Could not connect to YourSafe. Open it from the Windows Start menu, then reopen this popup.'
      : error instanceof Error ? error.message : 'YourSafe could not open its window.';
  } finally {
    openingApp = false;
    showApp.disabled = integrationOpen.disabled = emptyOpen.disabled = false;
  }
}

refresh.addEventListener('click', () => { void discover(); });
cancel.addEventListener('click', () => { if (screen.kind === 'pending') void returnToAccounts(true); });
retry.addEventListener('click', () => { if (screen.kind === 'timeout') void perform(screen.selection); });
copy.addEventListener('click', () => {
  if ((screen.kind === 'filled' || screen.kind === 'code') && screen.selection.account.hasTotp)
    void perform({ ...screen.selection, action: 'copyTotp' });
});
back.addEventListener('click', () => {
  if (screen.kind === 'filled' || screen.kind === 'code' || screen.kind === 'timeout') void returnToAccounts(false);
});
done.addEventListener('click', () => { window.close(); });
showApp.addEventListener('click', () => { void openYourSafe(); });
integrationOpen.addEventListener('click', () => { void openYourSafe(); });
emptyOpen.addEventListener('click', () => { void openYourSafe(); });

window.addEventListener('pagehide', () => {
  epoch++;
  releaseSiteIcon();
  clearCode();
  clearTimeout(connectionTimer);
  accounts.replaceChildren();
  rejectPending(errorFor('targetChanged'));
  if (portOpen) { portOpen = false; port.disconnect(); }
});

async function open(): Promise<void> {
  const currentEpoch = epoch;
  setConnection('checking');
  present({ kind: 'loading' });
  try {
    const result = await request({ action: 'resume' });
    if (epoch !== currentEpoch) return;
    if (!record(result) || typeof result.resumed !== 'boolean') throw errorFor('unavailable');
    if (result.resumed) renderSnapshot(result.interaction);
    else if (result.cancellation === 'approvalDeclined' || result.cancellation === 'tabChanged') failure(errorFor(result.cancellation));
    else await discover();
  } catch (error) { if (epoch === currentEpoch) failure(error); }
  finally {
    if (popupDiagnostics) console.info('[YourSafe popup] Startup finished', {
      width: window.innerWidth, height: window.innerHeight,
      state: status.dataset.state, connection: connection.dataset.state
    });
    if (portOpen) connectionTimer = setTimeout(() => { void probeConnection(); }, connection.dataset.state === 'checking' ? 0 : 5000);
  }
}
void open();
