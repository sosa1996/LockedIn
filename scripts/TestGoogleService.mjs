// Optional live check. Uses only public build inputs, freshly generated proof
// keys and deliberately invalid grants. Never supply a mailbox token here.
import { createHash, generateKeyPairSync, randomBytes, sign } from 'node:crypto';
import { readFileSync } from 'node:fs';

const setting = name => readFileSync(new URL('../.local/' + name, import.meta.url), 'utf8').trim();
const host = setting('Google.host');
const client = setting('Google.hosted.id');
if (host.length > 253 || !/^(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}$/.test(host) ||
    !/^\d+-[\w-]+\.apps\.googleusercontent\.com$/.test(client)) throw new Error('Check public settings.');
const target = 'https://' + host + '/api/google/token';
const request = options => fetch(target, {
  redirect: 'error', credentials: 'omit', cache: 'no-store', signal: AbortSignal.timeout(20000), ...options
});
const digest = s => createHash('sha256').update(s).digest('base64url');
const encode = v => Buffer.from(JSON.stringify(v)).toString('base64url');
const rand = () => randomBytes(32).toString('base64url');
const info = await request({});
if (!info.ok || !info.headers.get('cache-control')?.includes('no-store'))
  throw new Error('Service unavailable or cache policy missing.');
const body = await info.json();
if (body.protocol !== 1 || body.client !== digest(client)) throw new Error('Registration mismatch.');
console.log('PASS Production service fingerprint and no-store policy');
for (const renewal of [false, true]) {
  const dummy = 'invalid-' + rand();
  const { publicKey, privateKey } = generateKeyPairSync('ec', { namedCurve: 'P-256' });
  const header = encode({ typ: 'dpop+jwt', alg: 'ES256', jwk: publicKey.export({ format: 'jwk' }) });
  const fields = renewal ? { grant_type: 'refresh_token', refresh_token: dummy } :
    { grant_type: 'authorization_code', code: dummy, code_verifier: rand(), redirect_uri: 'http://127.0.0.1:51024/' };
  let nonce;
  for (let attempt = 0; attempt < 2; attempt++) {
    const prefix = header + '.' + encode({
      htu: 'https://oauth2.googleapis.com/token', htm: 'POST', iat: Math.floor(Date.now() / 1000),
      jti: renewal ? rand() : digest(dummy), nonce
    });
    const proof = prefix + '.' + sign('sha256', Buffer.from(prefix),
      { key: privateKey, dsaEncoding: 'ieee-p1363' }).toString('base64url');
    const response = await request({
      method: 'POST', body: new URLSearchParams({ ...fields, client_id: client }), headers: { DPoP: proof }
    });
    const result = await response.json();
    nonce = response.headers.get('DPoP-Nonce');
    if (result.error === 'use_dpop_nonce' && nonce && !attempt) continue;
    if (response.status !== 400 || result.error !== 'invalid_grant' || Object.keys(result).length !== 1 ||
        !response.headers.get('cache-control')?.includes('no-store')) {
      const error = ['invalid_client', 'invalid_request', 'invalid_dpop_proof', 'use_dpop_nonce',
        'temporarily_unavailable', 'unauthorized_client'].includes(result.error) ? result.error : 'unexpected response';
      throw new Error('Check ' + fields.grant_type + ' route (HTTP ' + response.status + ', ' + error + ').');
    }
    console.log('PASS ' + fields.grant_type + ' reached invalid_grant without a real mailbox');
    break;
  }
}
