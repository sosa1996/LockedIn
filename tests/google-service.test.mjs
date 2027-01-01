// Run with node --test tests/google-service.test.mjs. Synthetic requests only.
import test from 'node:test';
import assert from 'node:assert/strict';
import { generateKeyPairSync, sign, createHash, randomBytes } from 'node:crypto';
import { exchange } from '../signin/api/google/token.js';

const endpoint = 'https://oauth2.googleapis.com/token';
const host = 'lockedin.example.invalid';
const client = '123-example.apps.googleusercontent.com';
const env = {
  VERCEL_ENV: 'production', LOCKEDIN_HOST: host,
  GOOGLE_CLIENT_ID: client, GOOGLE_CLIENT_SECRET: 'GOCSPX-' + 'x'.repeat(20)
};
const url = 'https://' + host + '/api/google/token';
const { publicKey, privateKey } = generateKeyPairSync('ec', { namedCurve: 'P-256' });
const jwk = publicKey.export({ format: 'jwk' });
const b64 = v => Buffer.from(JSON.stringify(v)).toString('base64url');
const digest = value => createHash('sha256').update(value).digest('base64url');
const authorization = {
  grant_type: 'authorization_code', client_id: client, code: '4/fake+code',
  code_verifier: 'a'.repeat(64), redirect_uri: 'http://127.0.0.1:51123/'
};
const refresh = { grant_type: 'refresh_token', client_id: client, refresh_token: 'fake/refresh' };
const success = { token_type: 'Bearer', access_token: 'fake/access', expires_in: 3600 };
const fresh = (extra = {}, status = 200, headers) => Response.json({ ...success, ...extra }, { status, headers });
function proof(code, override = {}, head = {}) {
  const input = b64({ alg: 'ES256', typ: 'dpop+jwt', jwk, ...head }) + '.' + b64({
    htu: endpoint, htm: 'POST', iat: Math.floor(Date.now() / 1000),
    jti: code ? digest(code) : randomBytes(32).toString('base64url'), ...override
  });
  return input + '.' + sign('sha256', Buffer.from(input),
    { key: privateKey, dsaEncoding: 'ieee-p1363' }).toString('base64url');
}
function post(fields = authorization, headers = {}, options = {}) {
  return new Request(options.url || url, {
    method: 'POST', body: new URLSearchParams(fields), headers: {
      'DPoP': proof(fields.code), 'content-type': 'application/x-www-form-urlencoded', ...headers
    }, ...options
  });
}

test('only a configured production hostname reports the client fingerprint', async () => {
  const probe = await exchange(new Request(url), env);
  assert.equal(probe.status, 200);
  assert.deepEqual(await probe.json(), { protocol: 1, client: digest(client) });
  assert.match(probe.headers.get('cache-control'), /no-store/);
  for (const config of [{ VERCEL_ENV: 'preview' }, { LOCKEDIN_HOST: 'other.invalid' },
    { GOOGLE_CLIENT_ID: '' }, { GOOGLE_CLIENT_SECRET: '' }, { GOOGLE_CLIENT_SECRET: 'unusable' }]) {
    assert.equal((await exchange(post(), { ...env, ...config })).status, 503);
  }
});

test('exchanges a native PKCE code with only the expected fields and no cookies or redirects', async () => {
  const request = post();
  const grant = { ...success, refresh_token: 'new-token', scope: 'https://www.googleapis.com/auth/gmail.modify' };
  let captured;
  const response = await exchange(request, env, async (target, options) => {
    captured = { target, options };
    return fresh({ ...grant, id_token: 'unused', diagnostic: 'private' }, 200,
      { 'DPoP-Nonce': 'later', 'set-cookie': 'not-used' });
  });
  assert.equal(captured.target, endpoint);
  const options = captured.options;
  assert.equal(options.method, 'POST');
  assert.equal(options.redirect, 'error');
  assert.equal(options.cache, 'no-store');
  assert.equal(options.credentials, 'omit');
  assert.equal(options.headers.DPoP, request.headers.get('DPoP'));
  assert.deepEqual(Object.fromEntries(options.body), { ...authorization, client_secret: env.GOOGLE_CLIENT_SECRET });
  assert.equal(response.status, 200);
  assert.equal(response.headers.get('DPoP-Nonce'), 'later');
  assert.equal(response.headers.has('set-cookie'), false);
  assert.equal(response.headers.has('access-control-allow-origin'), false);
  assert.deepEqual(await response.json(), grant);
});

test('renewal accepts a rotating nonce and a response without a new refresh token', async () => {
  const request = post(refresh, { DPoP: proof(undefined, { nonce: 'earlier' }) });
  let captured;
  const response = await exchange(request, env, async (_, { body }) => {
    captured = Object.fromEntries(body);
    return fresh();
  });
  assert.deepEqual(captured, { ...refresh, client_secret: env.GOOGLE_CLIENT_SECRET });
  assert.deepEqual(await response.json(), success);
});

test('no upstream call for another origin, client, redirect, extra field, browser or malformed grant', async () => {
  let sent = 0;
  const deny = async request => {
    const response = await exchange(request, env, async () => { sent++; return fresh(); });
    assert.ok([400, 405, 503].includes(response.status));
    assert.match(response.headers.get('cache-control'), /no-store/);
  };
  for (const redirect_uri of ['https://example.invalid/', 'http://127.0.0.1:443/', 'http://127.0.0.1:65536/',
    'http://localhost:50000/', 'http://127.0.0.1:50000/extra', authorization.redirect_uri + '\n'])
    await deny(post({ ...authorization, redirect_uri }));
  for (const extra of [{ code_verifier: 'x' }, { code: '' }, { client_secret: 'injected' },
    { scope: 'openid' }, { client_id: 'x' }, { grant_type: 'password' }, { code: 'x'.repeat(16400) }])
    await deny(post({ ...authorization, ...extra }));
  for (const headers of [{ Origin: 'null' }, { Authorization: 'Bearer demo' }, { Cookie: 'x' },
    { 'content-type': 'text/plain' }, { 'sec-fetch-site': 'same-origin' }, { 'content-encoding': 'gzip' }])
    await deny(post(refresh, headers));
  await deny(post(refresh, {}, { body: new URLSearchParams(refresh) + '&client_id=' + client }));
  await deny(post(refresh, {}, { url: url + '?scope=mail' }));
  await deny(post(refresh, {}, { url: 'https://preview.example.invalid/api/google/token' }));
  await deny(new Request(url, { method: 'OPTIONS' }));
  await deny(post({ ...refresh, refresh_token: 'x\u000ay' }));
  await deny(post(refresh, {}, { body: 'x'.repeat(16385) }));
  assert.equal(sent, 0);
});

test('invalid proof, incorrect code digest, signature, nonce, method, URI or clock fails locally', async () => {
  const code = authorization.code;
  const signed = proof(code);
  let sent = 0;
  for (const dpop of ['', 'not.a.proof', proof('different'), proof(code, { htu: url }), proof(code, { htm: 'GET' }),
    proof(code, { iat: 1 }), proof(code, { nonce: 'bad\n' }), proof(code, {}, { alg: 'none' }),
    proof(code, {}, { jwk: { ...jwk, d: 'private' } }), signed.slice(0, -86) + 'z'.repeat(86)]) {
    const response = await exchange(post(authorization, { dpop }), env, async () => { sent++; return fresh(); });
    assert.equal(response.status, 400);
  }
  assert.equal(sent, 0);
});

test('provider errors and retry nonces are whitelisted, never relayed verbatim', async () => {
  const call = async fn => exchange(post(refresh), env, fn);
  const result = await call(() => Response.json({ error: 'use_dpop_nonce', error_description: 'private' },
    { status: 400, headers: { 'DPoP-Nonce': 'challenge' } }));
  assert.equal(result.status, 400);
  assert.equal(result.headers.get('DPoP-Nonce'), 'challenge');
  assert.deepEqual(await result.json(), { error: 'use_dpop_nonce' });
  for (const fn of [
    () => { throw new Error('private'); }, () => new Response('private'),
    () => Response.redirect('https://example.invalid'), () => fresh({ diagnostic: 'x'.repeat(66000) }),
    () => fresh({ access_token: 'a b' }), () => fresh({ expires_in: -1 }), () => fresh({ token_type: 'other' }),
    () => fresh({ error: 'private' }, 400), () => fresh({ error: 'use_dpop_nonce' }, 400),
    () => fresh({ error: 'private' }, 500), () => fresh({}, 429)
  ]) {
    const response = await call(fn);
    assert.ok(response.status === 429 || response.status >= 500);
    assert.deepEqual(await response.json(), { error: 'temporarily_unavailable' });
  }
  assert.equal((await exchange(post(), env, () => fresh())).status, 502);
  assert.deepEqual(await (await call(() => fresh({ scope: 'unexpected' }))).json(), { error: 'invalid_scope' });
});
