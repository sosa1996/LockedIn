import { createHash, createPublicKey, verify } from 'node:crypto';

const google = 'https://oauth2.googleapis.com/token';
const scopes = new Set(['gmail.modify', 'calendar.events.owned', 'gmail.settings.basic']
  .map(name => 'https://www.googleapis.com/auth/' + name));
const errors = new Set(['invalid_grant', 'invalid_request', 'invalid_scope', 'invalid_client',
  'unauthorized_client', 'access_denied', 'admin_policy_enforced', 'org_internal',
  'consent_required', 'login_required', 'interaction_required', 'redirect_uri_mismatch',
  'invalid_dpop_proof', 'use_dpop_nonce', 'client_user_mismatch']);
const noncePattern = /^[A-Za-z0-9._~+\/=-]{1,1024}$/;
const opaque = value => typeof value === 'string' && /^[\x21-\x7e]{1,8192}$/.test(value);
const hash = value => createHash('sha256').update(value).digest('base64url');
const fail = (status, error, nonce) => reply(status, { error }, nonce);

function reply(status, body, nonce) {
  const headers = new Headers({
    'Cache-Control': 'private, no-store, max-age=0',
    'CDN-Cache-Control': 'no-store',
    'Referrer-Policy': 'no-referrer',
    'Content-Security-Policy': "default-src 'none'; frame-ancestors 'none'",
    'X-Content-Type-Options': 'nosniff'
  });
  if (nonce && noncePattern.test(nonce)) headers.set('DPoP-Nonce', nonce);
  if (status === 405) headers.set('Allow', 'GET, POST');
  return Response.json(body, { status, headers });
}

async function limited(message, max) {
  if (Number(message.headers.get('content-length')) > max || !message.body) throw new Error();
  const reader = message.body.getReader();
  const chunks = [];
  let count = 0;
  try {
    for (;;) {
      const { done, value } = await reader.read();
      if (done) break;
      count += value.byteLength;
      if (count > max) {
        await reader.cancel();
        throw new Error();
      }
      chunks.push(value);
    }
    return new TextDecoder('utf-8', { fatal: true }).decode(Buffer.concat(chunks));
  } finally {
    reader.releaseLock();
  }
}

// Reject non-desktop requests before sending anything upstream. Google verifies
// proof-of-possession against the refresh token and maintains the nonce state.
function validProof(proof, code) {
  if (!proof || proof.length > 4096 || !/^[\w-]+\.[\w-]+\.[\w-]{86}$/.test(proof)) return false;
  const [h, p, signature] = proof.split('.');
  const decode = value => JSON.parse(Buffer.from(value, 'base64url').toString('utf8'));
  const { typ, alg, jwk } = decode(h);
  const { htu, htm, iat, jti, nonce } = decode(p);
  if (typ !== 'dpop+jwt' || alg !== 'ES256' || jwk?.kty !== 'EC' || jwk.crv !== 'P-256' ||
      !/^[\w-]{43}$/.test(jwk.x) || !/^[\w-]{43}$/.test(jwk.y) || 'd' in jwk ||
      htu !== google || htm !== 'POST' || !Number.isSafeInteger(iat) ||
      Math.abs(Date.now() / 1000 - iat) > 300 || typeof jti !== 'string' ||
      (code ? jti !== hash(code) : !/^[\w-]{22,128}$/.test(jti)) ||
      (nonce !== undefined && (typeof nonce !== 'string' || !noncePattern.test(nonce)))) return false;
  const key = createPublicKey({ format: 'jwk', key: { kty: 'EC', crv: 'P-256', x: jwk.x, y: jwk.y } });
  return verify('sha256', Buffer.from(h + '.' + p), { key, dsaEncoding: 'ieee-p1363' },
    Buffer.from(signature, 'base64url'));
}

function grant(text, clientId, proof) {
  const fields = new URLSearchParams(text);
  const entries = Array.from(fields.keys());
  const get = key => fields.get(key);
  if (get('client_id') !== clientId || entries.length !== new Set(entries).size) return;
  const body = new URLSearchParams({ client_id: clientId });
  if (get('grant_type') === 'authorization_code') {
    const code = get('code');
    const verifier = get('code_verifier');
    const redirect = get('redirect_uri');
    const port = /^http:\/\/127\.0\.0\.1:([1-9][0-9]{3,4})\/$/.exec(redirect)?.[1];
    if (entries.length !== 5 || !opaque(code) || !/^[a-zA-Z0-9._~-]{43,128}$/.test(verifier) ||
        !(Number(port) >= 1024 && Number(port) <= 65535) || !validProof(proof, code)) return;
    body.set('grant_type', 'authorization_code');
    body.set('code', code);
    body.set('code_verifier', verifier);
    body.set('redirect_uri', redirect);
  } else if (get('grant_type') === 'refresh_token') {
    const token = get('refresh_token');
    if (entries.length !== 3 || !opaque(token) || !validProof(proof)) return;
    body.set('grant_type', 'refresh_token');
    body.set('refresh_token', token);
  } else return;
  return body;
}

// No account database, redirects, analytics, body logging or arbitrary upstreams.
// A deployment URL or a preview must never accept tokens for the stable hostname.
export async function exchange(request, env, send) {
  const { GOOGLE_CLIENT_ID: client, GOOGLE_CLIENT_SECRET: secret, LOCKEDIN_HOST: host } = env;
  const url = new URL(request.url);
  if (url.search || url.pathname !== '/api/google/token') return fail(400, 'invalid_request');
  if (request.method !== 'GET' && request.method !== 'POST') return fail(405, 'invalid_request');
  if (env.VERCEL_ENV !== 'production' || !host || url.origin !== 'https://' + host ||
      !/^\d+-[A-Za-z0-9_-]+\.apps\.googleusercontent\.com$/.test(client) ||
      !/^GOCSPX-[\w-]{13,505}$/.test(secret))
    return fail(503, 'temporarily_unavailable');
  if (request.method === 'GET') return reply(200, { protocol: 1, client: hash(client) });
  const headers = request.headers;
  if (['origin', 'cookie', 'authorization', 'content-encoding', 'sec-fetch-site'].some(h => headers.has(h)) ||
      !/^application\/x-www-form-urlencoded(?:\s*;\s*charset=utf-8)?$/i.test(headers.get('content-type')))
    return fail(400, 'invalid_request');

  const proof = headers.get('DPoP');
  let body;
  try {
    body = grant(await limited(request, 16384), client, proof);
  } catch { /* Send only fixed error codes below. */ }
  if (!body) return fail(400, 'invalid_request');
  body.set('client_secret', secret);
  try {
    const response = await send(google, {
      method: 'POST', headers: { 'DPoP': proof, 'Accept': 'application/json' }, body,
      signal: AbortSignal.any([request.signal, AbortSignal.timeout(12000)]),
      redirect: 'error', cache: 'no-store', credentials: 'omit'
    });
    if (response.status === 429) return fail(429, 'temporarily_unavailable');
    if (response.status >= 500 || response.status >= 300 && response.status < 400)
      return fail(503, 'temporarily_unavailable');
    const nonce = response.headers.get('DPoP-Nonce');
    const data = JSON.parse(await limited(response, 65536));
    if (!response.ok) {
      if (!errors.has(data.error)) return fail(502, 'temporarily_unavailable');
      if (data.error === 'use_dpop_nonce' && (!nonce || !noncePattern.test(nonce)))
        return fail(502, 'temporarily_unavailable');
      return fail(400, data.error, nonce);
    }
    const { access_token, expires_in, refresh_token, scope, token_type } = data;
    if (token_type !== 'Bearer' || !opaque(access_token) || !Number.isInteger(expires_in) ||
        expires_in < 1 || expires_in > 86400 || (refresh_token !== undefined && !opaque(refresh_token)) ||
        (body.get('grant_type') === 'authorization_code' && !refresh_token))
      return fail(502, 'temporarily_unavailable');
    if (scope !== undefined && (typeof scope !== 'string' ||
        !scope.split(' ').every(s => scopes.has(s)))) return fail(400, 'invalid_scope');
    return reply(200, { access_token, expires_in, refresh_token, scope, token_type }, nonce);
  } catch {
    return fail(503, 'temporarily_unavailable');
  }
}

export default {
  async fetch(request) {
    try { return await exchange(request, process.env, fetch); }
    catch { return fail(503, 'temporarily_unavailable'); }
  }
};
