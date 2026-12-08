export type Credential = { id: string; title: string; username: string; hasPassword: boolean; hasTotp: boolean };
export type Discovery = { credentials: Credential[]; truncated: boolean };
export type SiteIcon = { pngBase64: null; hideIcon?: boolean } | { pngBase64: string; hideIcon?: false };
export type Secret = { username: string; password: string };
export type Totp = { code: string; periodSeconds: number; expiresAtUnixMs: number };
export type Status = { integrationEnabled: boolean; unlocked: boolean };
export type Action = 'ping' | 'getStatus' | 'findCredentials' | 'getSiteIcon' | 'getCredentialSecret' | 'getCredentialTotp' | 'copyCredentialTotp' | 'showApp';
export type Request = { version: 3; requestId: string; action: Action; payload: { origin?: string; credentialId?: string } };
export type Response = { version: 3; requestId: string; ok: boolean; result?: unknown; error?: string };
export const maxFrameBytes = 65536;
// ponytail: autofill supports public HTTPS and loopback HTTP only; add other origins only with an explicit trust policy.
const guid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
export function record(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}
function only(value: Record<string, unknown>, keys: string[]): boolean {
  return Object.keys(value).every(key => keys.includes(key));
}
export function canonicalOrigin(value: string): string | undefined {
  if (value.length > 4096 || /[\\\s\p{Cc}]/u.test(value) || !/^https?:\/\//i.test(value)) return;
  try {
    const url = new URL(value);
    const localHttp = url.protocol === 'http:' && ['localhost', '127.0.0.1', '[::1]'].includes(url.hostname);
    if ((url.protocol !== 'https:' && !localHttp) || url.username || url.password || !url.hostname) return;
    if (value.slice(value.indexOf('//') + 2).split(/[/?#]/)[0]?.includes('%')) return;
    // Do not accept shortened/hex/octal numeric IP spellings.
    if (/^\d+\.\d+\.\d+\.\d+$/.test(url.hostname)) {
      const authority = value.slice(value.indexOf('//') + 2).split(/[/?#]/)[0]?.split(':')[0];
      if (authority !== url.hostname) return;
    }
    return url.origin;
  } catch { return; }
}
export function isRequest(value: unknown): value is Request {
  if (!record(value) || !only(value, ['version', 'requestId', 'action', 'payload'])
    || value.version !== 3 || typeof value.requestId !== 'string' || !guid.test(value.requestId)
    || !record(value.payload) || !only(value.payload, ['origin', 'credentialId'])) return false;
  const { origin, credentialId } = value.payload;
  switch (value.action) {
    case 'ping': case 'getStatus': case 'showApp': return origin === undefined && credentialId === undefined;
    case 'findCredentials': case 'getSiteIcon':
      return typeof origin === 'string' && canonicalOrigin(origin) === origin && credentialId === undefined;
    case 'getCredentialSecret': case 'getCredentialTotp': case 'copyCredentialTotp':
      return typeof origin === 'string' && canonicalOrigin(origin) === origin
      && typeof credentialId === 'string' && guid.test(credentialId) && credentialId !== '00000000-0000-0000-0000-000000000000';
    default: return false;
  }
}
export function isCredential(value: unknown): value is Credential {
  return record(value) && only(value, ['id', 'title', 'username', 'hasPassword', 'hasTotp']) && typeof value.id === 'string' && guid.test(value.id)
    && value.id !== '00000000-0000-0000-0000-000000000000'
    && typeof value.title === 'string' && typeof value.username === 'string'
    && typeof value.hasPassword === 'boolean' && typeof value.hasTotp === 'boolean' && (value.hasPassword || value.hasTotp);
}
export function isSecret(value: unknown): value is Secret {
  return record(value) && only(value, ['username', 'password']) && typeof value.username === 'string' && typeof value.password === 'string';
}
export function isDiscovery(value: unknown): value is Discovery {
  return record(value) && only(value, ['credentials', 'truncated']) && Array.isArray(value.credentials)
    && value.credentials.every(isCredential) && typeof value.truncated === 'boolean';
}
export function isSiteIcon(value: unknown): value is SiteIcon {
  if (!record(value) || !only(value, ['pngBase64', 'hideIcon'])
    || ('hideIcon' in value && typeof value.hideIcon !== 'boolean')) return false;
  const png = value.pngBase64;
  if (png === null) return true;
  const maxBytes = 16 * 1024;
  if (value.hideIcon === true || typeof png !== 'string' || png.length > Math.ceil(maxBytes / 3) * 4 || png.length % 4 !== 0
    || !/^[A-Za-z0-9+/]+={0,2}$/.test(png)) return false;
  try {
    const bytes = atob(png);
    return bytes.length >= 45 && bytes.length <= maxBytes
      && bytes.startsWith('\x89PNG\r\n\x1a\n\x00\x00\x00\x0dIHDR\x00\x00\x00\x20\x00\x00\x00\x20')
      && bytes.slice(-12, -4) === '\x00\x00\x00\x00IEND';
  } catch { return false; }
}
export function isStatus(value: unknown): value is Status {
  return record(value) && only(value, ['integrationEnabled', 'unlocked'])
    && typeof value.integrationEnabled === 'boolean' && typeof value.unlocked === 'boolean';
}
export function isTotp(value: unknown): value is Totp {
  return record(value) && only(value, ['code', 'periodSeconds', 'expiresAtUnixMs'])
    && typeof value.code === 'string' && /^(?:[0-9]{6}|[0-9]{8})$/.test(value.code)
    && typeof value.periodSeconds === 'number' && Number.isInteger(value.periodSeconds) && value.periodSeconds > 0 && value.periodSeconds <= 2147483647
    && typeof value.expiresAtUnixMs === 'number' && Number.isSafeInteger(value.expiresAtUnixMs)
    && value.expiresAtUnixMs > 0 && value.expiresAtUnixMs <= 253402300799999;
}
export function isResponse(value: unknown, request: Request): value is Response {
  if (!record(value) || !only(value, ['version', 'requestId', 'ok', 'result', 'error'])
    || value.version !== 3 || value.requestId !== request.requestId || typeof value.ok !== 'boolean') return false;
  if (!value.ok) return value.result === undefined && typeof value.error === 'string'
    && (['locked', 'integrationDisabled', 'protocolMismatch', 'unavailable', 'desktopUnavailable', 'invalidRequest'].includes(value.error)
      || ['approvalDeclined', 'approvalTimedOut'].includes(value.error)
        && ['getCredentialSecret', 'getCredentialTotp', 'copyCredentialTotp'].includes(request.action));
  if (value.error !== undefined) return false;
  switch (request.action) {
    case 'findCredentials': return isDiscovery(value.result);
    case 'getSiteIcon': return isSiteIcon(value.result);
    case 'getCredentialSecret': return isSecret(value.result);
    case 'getCredentialTotp': return isTotp(value.result);
    case 'copyCredentialTotp': return record(value.result) && only(value.result, ['copied']) && value.result.copied === true;
    case 'getStatus': return isStatus(value.result);
    case 'ping': return record(value.result) && only(value.result, ['host']) && value.result.host === 'YourSafe';
    case 'showApp': return record(value.result) && only(value.result, ['shown']) && typeof value.result.shown === 'boolean';
  }
}
