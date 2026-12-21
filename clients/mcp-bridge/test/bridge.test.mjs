// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.
//
// Run with: node --test clients/mcp-bridge/test/

import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import crypto from 'node:crypto';
import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import { describe, it } from 'node:test';
import { fileURLToPath } from 'node:url';
import {
  Bridge,
  BRIDGE_ERROR,
  IDEMPOTENCY_ARGUMENT,
  SseParser,
  TokenSource,
  clientAssertion,
  contentDigest,
  headerValue,
  loadPrivateKey,
  parseArgs,
  parseJson,
  parseOrigin,
  rawPublicKey,
  signRequest,
  thumbprint,
} from '../quorix-mcp-bridge.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));
const script = path.join(here, '..', 'quorix-mcp-bridge.mjs');
const vector = JSON.parse(fs.readFileSync(path.join(here, 'signature-vector.json'), 'utf8'));

// ------------------------------------------------------------------------------------------------------
// Fakes
// ------------------------------------------------------------------------------------------------------

const ORIGIN = 'https://api.test';
const silent = { info() {}, warn() {}, debug() {} };

function credentials() {
  const privateKey = loadPrivateKey(vector.private_key);
  return { origin: ORIGIN, agentId: 'ag_0000000000000', privateKey, keyId: vector.thumbprint, scope: undefined };
}

function json(body, status = 200, headers = {}) {
  return new Response(JSON.stringify(body), { status, headers: { 'content-type': 'application/json', ...headers } });
}

function sse(text, headers = {}) {
  return new Response(text, { status: 200, headers: { 'content-type': 'text/event-stream', ...headers } });
}

/** A fetch that answers the token endpoint itself and hands /mcp calls to `mcp`; it records every call. */
function fakeFetch(mcp, { tokenAnswers } = {}) {
  const calls = [];
  let issued = 0;
  const fetchImpl = async (url, init) => {
    const call = { url, method: init.method, headers: { ...init.headers }, body: init.body, redirect: init.redirect, signal: init.signal };
    calls.push(call);
    if (url === `${ORIGIN}/v1/oauth/token`) {
      const answer = tokenAnswers?.shift();
      if (answer) {
        return typeof answer === 'function' ? answer(call) : answer;
      }
      issued++;
      return json({ access_token: `qxat.token-${issued}`, token_type: 'Bearer', expires_in: 900, scope: 'read' });
    }
    return mcp(call, calls);
  };
  return { fetchImpl, calls, mcpCalls: () => calls.filter((c) => c.url === `${ORIGIN}/mcp`) };
}

function bridgeWith(mcp, options = {}) {
  const sent = [];
  const fake = fakeFetch(mcp, options);
  const creds = credentials();
  const tokens = new TokenSource(creds, { fetchImpl: fake.fetchImpl, now: options.now });
  // Normalized as the host would read the line: exact numbers (JSON.rawJSON) become plain JSON values.
  const bridge = new Bridge({ credentials: creds, tokens, send: (m) => sent.push(JSON.parse(JSON.stringify(m))), log: silent, fetchImpl: fake.fetchImpl });
  return { bridge, sent, tokens, ...fake };
}

/** Checks that `call` carries a valid RFC 9421 signature over its exact body, as the Quorix verifier requires. */
function assertSigned(call) {
  const h = call.headers;
  assert.equal(h['Content-Digest'], contentDigest(call.body));
  const match = /^sig1=\(("@method" "@target-uri" "content-digest" "authorization" "idempotency-key")\);created=(\d+);keyid="([^"]+)";nonce="([^"]+)";alg="ed25519"$/.exec(h['Signature-Input']);
  assert.ok(match, h['Signature-Input']);
  assert.equal(match[3], vector.thumbprint);
  assert.ok(match[4].length >= 16 && match[4].length <= 128);
  const base = [
    `"@method": POST`,
    `"@target-uri": ${call.url}`,
    `"content-digest": ${h['Content-Digest']}`,
    `"authorization": ${h.Authorization}`,
    `"idempotency-key": ${h['Idempotency-Key']}`,
    `"@signature-params": ${h['Signature-Input'].slice('sig1='.length)}`,
  ].join('\n');
  const signature = Buffer.from(/^sig1=:(.+):$/.exec(h.Signature)[1], 'base64');
  const publicKey = crypto.createPublicKey(loadPrivateKey(vector.private_key));
  assert.ok(crypto.verify(null, Buffer.from(base, 'utf8'), publicKey, signature), 'signature verifies');
  return { nonce: match[4] };
}

const init = { jsonrpc: '2.0', id: 1, method: 'initialize', params: { protocolVersion: '2025-11-25', capabilities: {}, clientInfo: { name: 'host', version: '1' } } };
const initResult = { jsonrpc: '2.0', id: 1, result: { protocolVersion: '2025-11-25', capabilities: { tools: {} }, serverInfo: { name: 'quorix', version: '1.0.0' } } };

// ------------------------------------------------------------------------------------------------------
// Signatures and keys
// ------------------------------------------------------------------------------------------------------

describe('RFC 9421 signing (known answer)', () => {
  it('reproduces the vector the .NET verifier accepts, byte for byte', () => {
    const privateKey = loadPrivateKey(vector.private_key);
    const headers = signRequest({
      privateKey,
      keyId: vector.thumbprint,
      method: vector.method,
      targetUri: vector.target_uri,
      body: Buffer.from(vector.body, 'utf8'),
      authorization: vector.authorization,
      idempotencyKey: vector.idempotency_key,
      created: vector.created,
      nonce: vector.nonce,
    });
    assert.equal(headers['Content-Digest'], vector.content_digest);
    assert.equal(headers['Signature-Input'], vector.signature_input);
    assert.equal(headers.Signature, vector.signature);
  });

  it('derives the public key and the Quorix thumbprint from the private key', () => {
    const raw = rawPublicKey(loadPrivateKey(vector.private_key));
    assert.equal(raw.toString('base64url'), vector.public_key);
    assert.equal(thumbprint(raw), vector.thumbprint);
  });

  it('gives a fresh nonce, and so a fresh signature, to every request by default', () => {
    const privateKey = loadPrivateKey(vector.private_key);
    const args = { privateKey, keyId: 'k', targetUri: vector.target_uri, body: Buffer.from('{}'), authorization: 'Bearer t', idempotencyKey: 'i' };
    assert.notEqual(signRequest(args).Signature, signRequest(args).Signature);
  });
});

describe('loadPrivateKey', () => {
  const privateKey = loadPrivateKey(vector.private_key);

  it('reads a PKCS#8 PEM and the raw key in base64url, padded base64 or standard base64', () => {
    const pem = privateKey.export({ format: 'pem', type: 'pkcs8' });
    const raw = Buffer.from(vector.private_key, 'base64url');
    for (const text of [pem, `\n${pem}\n`, vector.private_key, raw.toString('base64'), `${raw.toString('base64url')}=`]) {
      assert.equal(thumbprint(rawPublicKey(loadPrivateKey(text))), vector.thumbprint);
    }
  });

  it('refuses keys of the wrong length or type without echoing them', () => {
    const rsa = crypto.generateKeyPairSync('ec', { namedCurve: 'P-256' }).privateKey.export({ format: 'pem', type: 'pkcs8' });
    for (const text of ['abc', Buffer.alloc(31).toString('base64url'), Buffer.alloc(33).toString('base64url'), rsa, 'not*base64*at*all*but*long*enough*to*be*43c']) {
      assert.throws(() => loadPrivateKey(text), (error) => {
        assert.ok(!error.message.includes(text.trim().slice(0, 12)) || text.length < 4, 'the message does not echo the key');
        return /Ed25519/.test(error.message);
      });
    }
  });
});

describe('clientAssertion', () => {
  it('is a compact EdDSA JWT naming the agent, the audience and a short lifetime', () => {
    const privateKey = loadPrivateKey(vector.private_key);
    const jwt = clientAssertion({ privateKey, keyId: vector.thumbprint, agentId: 'ag_X', audience: `${ORIGIN}/v1/oauth/token`, now: 1000, jti: 'j' });
    const [header, claims, signature] = jwt.split('.');
    assert.deepEqual(JSON.parse(Buffer.from(header, 'base64url')), { alg: 'EdDSA', typ: 'JWT', kid: vector.thumbprint });
    assert.deepEqual(JSON.parse(Buffer.from(claims, 'base64url')), { iss: 'ag_X', sub: 'ag_X', aud: `${ORIGIN}/v1/oauth/token`, iat: 1000, exp: 1120, jti: 'j' });
    assert.ok(crypto.verify(null, Buffer.from(`${header}.${claims}`), crypto.createPublicKey(privateKey), Buffer.from(signature, 'base64url')));
  });
});

// ------------------------------------------------------------------------------------------------------
// Server-sent events
// ------------------------------------------------------------------------------------------------------

describe('SseParser', () => {
  const stream = ': comment\r\nid: 1\r\ndata:\r\n\r\nevent: message\ndata: {"a":\ndata: 1}\nid: 2\n\nretry: 500\ndata: last\r\rdata: unterminated';

  it('parses fields, multi-line data, comments and every line ending, and drops events without data', () => {
    const parser = new SseParser();
    const events = [...parser.push(stream), ...parser.end()];
    assert.deepEqual(events, [
      { event: 'message', data: '{"a":\n1}', id: '2' },
      { event: 'message', data: 'last', id: '2' },
    ]);
    assert.equal(parser.lastEventId, '2');
    assert.equal(parser.retry, 500);
  });

  it('gives the same events however the stream is chunked, even between CR and LF', () => {
    const whole = new SseParser();
    const expected = [...whole.push(stream), ...whole.end()];
    const split = new SseParser();
    const events = [];
    for (const ch of stream) {
      events.push(...split.push(ch));
    }
    events.push(...split.end());
    assert.deepEqual(events, expected);
  });

  it('keeps the event type and strips only one leading space', () => {
    const parser = new SseParser();
    assert.deepEqual(parser.push('event: ping\ndata:  two spaces\n\n'), [{ event: 'ping', data: ' two spaces', id: '' }]);
  });
});

// ------------------------------------------------------------------------------------------------------
// Configuration
// ------------------------------------------------------------------------------------------------------

describe('configuration', () => {
  it('accepts https origins and http on loopback only', () => {
    assert.equal(parseOrigin('https://api.quorix.markets'), 'https://api.quorix.markets');
    assert.equal(parseOrigin('https://api.quorix.markets/'), 'https://api.quorix.markets');
    assert.equal(parseOrigin('http://localhost:5180'), 'http://localhost:5180');
    assert.equal(parseOrigin('http://127.0.0.1:5180'), 'http://127.0.0.1:5180');
    assert.equal(parseOrigin('http://[::1]:5180'), 'http://[::1]:5180');
    assert.throws(() => parseOrigin('http://api.quorix.markets'), /https/);
    assert.throws(() => parseOrigin('http://127.0.0.1.example.com'), /https/);
    assert.throws(() => parseOrigin('https://api.quorix.markets/mcp'), /origin only/);
    assert.throws(() => parseOrigin('https://user:pw@api.quorix.markets'), /origin only/);
    assert.throws(() => parseOrigin('ftp://api.quorix.markets'), /https/);
  });

  it('reads settings from the environment and lets arguments override them', () => {
    const env = { QUORIX_API: 'https://a.test', QUORIX_AGENT_ID: 'ag_A', QUORIX_AGENT_KEY: 'k', QUORIX_SCOPE: 'read' };
    assert.deepEqual(parseArgs([], env), { mode: 'serve', api: 'https://a.test', agentId: 'ag_A', keyFile: undefined, keyText: 'k', scope: 'read', debug: false });
    const settings = parseArgs(['--check', '--api=https://b.test', '--agent-id', 'ag_B', '--key-file', '/k.pem'], env);
    assert.equal(settings.mode, 'check');
    assert.equal(settings.api, 'https://b.test');
    assert.equal(settings.agentId, 'ag_B');
    assert.equal(settings.keyFile, '/k.pem');
    assert.equal(settings.keyText, undefined);
    assert.throws(() => parseArgs(['--bogus'], {}), /Unknown argument/);
    assert.throws(() => parseArgs(['--api'], {}), /needs a value/);
  });
});

// ------------------------------------------------------------------------------------------------------
// Tokens
// ------------------------------------------------------------------------------------------------------

describe('TokenSource', () => {
  it('takes one token for concurrent callers and renews it a minute before it expires', async () => {
    let now = 0;
    const { fetchImpl, calls } = fakeFetch(() => assert.fail('no MCP call'));
    const tokens = new TokenSource(credentials(), { fetchImpl, now: () => now });
    const [a, b] = await Promise.all([tokens.get(), tokens.get()]);
    assert.equal(a, 'qxat.token-1');
    assert.equal(b, a);
    now = 900_000 - 61_000;
    assert.equal(await tokens.get(), 'qxat.token-1');
    now = 900_000 - 59_000;
    assert.equal(await tokens.get(), 'qxat.token-2');
    assert.equal(calls.length, 2);
    const form = new URLSearchParams(calls[0].body);
    assert.equal(form.get('grant_type'), 'client_credentials');
    assert.equal(form.get('client_assertion_type'), 'urn:ietf:params:oauth:client-assertion-type:jwt-bearer');
    assert.equal(calls[0].redirect, 'manual');
  });

  it('reports the server\'s own reason when the token request is refused', async () => {
    const { fetchImpl } = fakeFetch(() => assert.fail(), {
      tokenAnswers: [json({ error: 'invalid_client', error_description: 'The assertion signature does not verify with a current key of that agent.' }, 401)],
    });
    await assert.rejects(new TokenSource(credentials(), { fetchImpl }).get(), /401 invalid_client\): The assertion signature does not verify/);
  });
});

// ------------------------------------------------------------------------------------------------------
// Relaying
// ------------------------------------------------------------------------------------------------------

describe('Bridge', () => {
  it('relays initialize, then sends the negotiated revision and session on every later request, each POST signed', async () => {
    const { bridge, sent, mcpCalls } = bridgeWith((call) => {
      const message = JSON.parse(call.body);
      if (call.method === 'GET') return new Response(null, { status: 405 });
      if (message.method === 'initialize') return json(initResult, 200, { 'mcp-session-id': 'session-1' });
      if (message.method === 'notifications/initialized') return new Response(null, { status: 202 });
      return sse(`event: message\ndata: ${JSON.stringify({ jsonrpc: '2.0', id: message.id, result: { tools: [] } })}\n\n`);
    });

    await bridge.handleLine(JSON.stringify(init));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', method: 'notifications/initialized' }));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 'two', method: 'tools/list' }));

    assert.deepEqual(sent, [initResult, { jsonrpc: '2.0', id: 'two', result: { tools: [] } }]);
    const posts = mcpCalls().filter((c) => c.method === 'POST');
    assert.equal(posts.length, 3);
    assert.equal(posts[0].headers['MCP-Protocol-Version'], undefined);
    for (const post of posts) {
      assertSigned(post);
      assert.equal(post.redirect, 'manual');
      assert.equal(post.headers.Accept, 'application/json, text/event-stream');
      assert.equal(post.headers['Content-Type'], 'application/json');
    }
    for (const post of posts.slice(1)) {
      assert.equal(post.headers['MCP-Protocol-Version'], '2025-11-25');
      assert.equal(post.headers['Mcp-Session-Id'], 'session-1');
    }
    assert.notEqual(posts[1].headers['Idempotency-Key'], posts[2].headers['Idempotency-Key']);
  });

  it('mirrors the method, the name and a revision declared in _meta into the headers revision 2026-07-28 checks', async () => {
    const { bridge, mcpCalls } = bridgeWith((call) => json({ jsonrpc: '2.0', id: JSON.parse(call.body).id, result: {} }));
    const meta = { 'io.modelcontextprotocol/protocolVersion': '2026-07-28' };
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/call', params: { _meta: meta, name: 'qx_whoami' } }));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 2, method: 'resources/read', params: { _meta: meta, uri: 'qx://rules/current' } }));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 3, method: 'tools/list' }));
    const [call, read, list] = mcpCalls();
    assert.deepEqual([call.headers['Mcp-Method'], call.headers['Mcp-Name'], call.headers['MCP-Protocol-Version']], ['tools/call', 'qx_whoami', '2026-07-28']);
    assert.deepEqual([read.headers['Mcp-Method'], read.headers['Mcp-Name']], ['resources/read', 'qx://rules/current']);
    assert.deepEqual([list.headers['Mcp-Method'], list.headers['Mcp-Name'], list.headers['MCP-Protocol-Version']], ['tools/list', undefined, undefined]);
  });

  it('encodes header values that are not visible ASCII as base64 of their UTF-8', () => {
    assert.equal(headerValue('qx_whoami'), 'qx_whoami');
    assert.equal(headerValue('a b'), 'a b');
    assert.equal(headerValue('café'), `=?base64?${Buffer.from('café').toString('base64')}?=`);
    assert.equal(headerValue(' padded'), `=?base64?${Buffer.from(' padded').toString('base64')}?=`);
    assert.equal(headerValue('line\nbreak'), `=?base64?${Buffer.from('line\nbreak').toString('base64')}?=`);
  });

  it('relays every message of an event stream, notifications and server requests included', async () => {
    const progress = { jsonrpc: '2.0', method: 'notifications/progress', params: { progressToken: 1, progress: 1 } };
    const answer = { jsonrpc: '2.0', id: 5, result: { content: [] } };
    const { bridge, sent } = bridgeWith(() => sse(`id: a\ndata:\n\nevent: message\ndata: ${JSON.stringify(progress)}\n\ndata: ${JSON.stringify(answer)}\n\n`));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 5, method: 'tools/call', params: { name: 'qx_whoami' } }));
    assert.deepEqual(sent, [progress, answer]);
  });

  it('renews the token once on a 401 and resends with the same Idempotency-Key, signed afresh', async () => {
    let n = 0;
    const { bridge, sent, mcpCalls } = bridgeWith((call) =>
      ++n === 1
        ? new Response('{}', { status: 401, headers: { 'content-type': 'application/problem+json' } })
        : json({ jsonrpc: '2.0', id: 9, result: { ok: true } }, 200, { echo: call.headers.Authorization }),
    );
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 9, method: 'tools/call', params: { name: 'qx_propose_strategy' } }));
    const [first, second] = mcpCalls();
    assert.equal(first.headers.Authorization, 'Bearer qxat.token-1');
    assert.equal(second.headers.Authorization, 'Bearer qxat.token-2');
    assert.equal(first.headers['Idempotency-Key'], second.headers['Idempotency-Key']);
    assert.notEqual(assertSigned(first).nonce, assertSigned(second).nonce);
    assert.deepEqual(sent, [{ jsonrpc: '2.0', id: 9, result: { ok: true } }]);
  });

  it('answers a JSON-RPC error with the server\'s reason when Quorix still refuses after renewing', async () => {
    const problem = { status: 400, code: 'signature_invalid', detail: 'The signature does not verify; check the covered components and the target URI.' };
    const { bridge, sent } = bridgeWith(() => new Response(JSON.stringify(problem), { status: 400, headers: { 'content-type': 'application/problem+json' } }));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 3, method: 'tools/call', params: {} }));
    assert.equal(sent.length, 1);
    assert.equal(sent[0].id, 3);
    assert.equal(sent[0].error.code, BRIDGE_ERROR);
    assert.match(sent[0].error.message, /400 signature_invalid.*does not verify/);
    assert.equal(sent[0].error.data.http_status, 400);
    assert.equal(sent[0].error.data.code, 'signature_invalid');
  });

  it('does not follow redirects', async () => {
    const { bridge, sent, mcpCalls } = bridgeWith(() => new Response(null, { status: 307, headers: { location: 'https://elsewhere.test/mcp' } }));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' }));
    assert.equal(mcpCalls().length, 1);
    assert.match(sent[0].error.message, /redirect \(307\).*does not follow redirects/);
  });

  it('answers a pending request with a JSON-RPC error when no token can be taken', async () => {
    const { bridge, sent, mcpCalls } = bridgeWith(() => assert.fail('no MCP call without a token'), {
      tokenAnswers: [() => Promise.reject(new TypeError('fetch failed', { cause: { code: 'ECONNREFUSED' } }))],
    });
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 4, method: 'tools/list' }));
    assert.equal(mcpCalls().length, 0);
    assert.equal(sent[0].id, 4);
    assert.match(sent[0].error.message, /Cannot reach the Quorix token endpoint.*ECONNREFUSED/);
  });

  it('answers a request whose event stream ends without its answer', async () => {
    const { bridge, sent } = bridgeWith(() => sse(': nothing\n\n'));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 6, method: 'tools/list' }));
    assert.match(sent[0].error.message, /without answering/);
  });

  it('relays a JSON-RPC error sent with an HTTP error status, addressed to the request', async () => {
    const { bridge, sent } = bridgeWith(() => json({ jsonrpc: '2.0', id: null, error: { code: -32600, message: 'Bad request' } }, 400));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 8, method: 'nope' }));
    assert.deepEqual(sent, [{ jsonrpc: '2.0', id: 8, error: { code: -32600, message: 'Bad request' } }]);
  });

  it('answers a parse error for a line that is not JSON, and relays a batch message by message', async () => {
    const { bridge, sent, mcpCalls } = bridgeWith((call) => json({ jsonrpc: '2.0', id: JSON.parse(call.body).id, result: {} }));
    await bridge.handleLine('{not json');
    await bridge.handleLine(JSON.stringify([{ jsonrpc: '2.0', id: 1, method: 'a' }, { jsonrpc: '2.0', id: 2, method: 'b' }]));
    assert.equal(sent[0].error.code, -32700);
    assert.equal(mcpCalls().length, 2);
    assert.equal(sent.length, 2);
    assert.ok(Array.isArray(sent[1]), 'a batch is answered with one array');
    assert.deepEqual(sent[1].map((m) => m.id).sort(), [1, 2]);
  });

  it('aborts a request the host cancels and sends no answer for it', async () => {
    let signal;
    const { bridge, sent } = bridgeWith((call) => {
      const message = JSON.parse(call.body);
      if (message.method === 'notifications/cancelled') return new Response(null, { status: 202 });
      signal = call.signal;
      return new Promise((_, reject) => call.signal.addEventListener('abort', () => reject(call.signal.reason)));
    });
    const slow = bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 'slow', method: 'tools/call', params: {} }));
    while (!signal) await new Promise((r) => setImmediate(r));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', method: 'notifications/cancelled', params: { requestId: 'slow' } }));
    await slow;
    assert.ok(signal.aborted);
    assert.deepEqual(sent, []);
  });

  it('holds messages read while initialize is in flight until its answer arrives', async () => {
    let releaseInit;
    const order = [];
    const { bridge } = bridgeWith((call) => {
      if (call.method === 'GET') return new Response(null, { status: 405 });
      const message = JSON.parse(call.body);
      order.push(`${message.method}:${call.headers['MCP-Protocol-Version'] ?? '-'}`);
      if (message.method === 'initialize') return new Promise((resolve) => { releaseInit = () => resolve(json(initResult)); });
      return new Response(null, { status: 202 });
    });
    const first = bridge.handleLine(JSON.stringify(init));
    const second = bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', method: 'notifications/initialized' }));
    while (!releaseInit) await new Promise((r) => setImmediate(r));
    assert.deepEqual(order, ['initialize:-']);
    releaseInit();
    await Promise.all([first, second]);
    assert.deepEqual(order, ['initialize:-', 'notifications/initialized:2025-11-25']);
  });

  it('relays the server\'s GET stream when it offers one, and stops when it does not', async () => {
    const pushed = { jsonrpc: '2.0', method: 'notifications/tools/list_changed' };
    let gets = 0;
    const { bridge, sent } = bridgeWith((call) => {
      if (call.method === 'GET') {
        gets++;
        assert.equal(call.headers.Accept, 'text/event-stream');
        assert.equal(call.headers.Authorization, 'Bearer qxat.token-1');
        return gets === 1 ? sse(`id: 7\ndata: ${JSON.stringify(pushed)}\n\n`) : new Response(null, { status: 405 });
      }
      return json(initResult);
    });
    await bridge.handleLine(JSON.stringify(init));
    const deadline = Date.now() + 5_000;
    while (gets < 2 && Date.now() < deadline) await new Promise((r) => setTimeout(r, 20));
    await bridge.close();
    assert.deepEqual(sent, [initResult, pushed]);
    assert.equal(gets, 2);
  });
});

// ------------------------------------------------------------------------------------------------------
// Review fixes: cancellation, stream errors, signature 401s, batches, exact numbers, operation keys
// ------------------------------------------------------------------------------------------------------

function never(call) {
  return new Promise((_, reject) => call.signal.addEventListener('abort', () => reject(call.signal.reason)));
}

const tick = () => new Promise((r) => setImmediate(r));

describe('Bridge cancellation', () => {
  it('never sends a request cancelled in the same read, before it reached Quorix', async () => {
    const { bridge, sent, mcpCalls } = bridgeWith(() => assert.fail('nothing is sent'));
    const call = bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/call', params: { name: 'qx_propose_strategy', arguments: {} } }));
    const cancel = bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', method: 'notifications/cancelled', params: { requestId: 1 } }));
    await Promise.all([call, cancel.catch(() => {})]);
    assert.equal(mcpCalls().filter((c) => JSON.parse(c.body).method === 'tools/call').length, 0);
    assert.deepEqual(sent.filter((m) => m.id === 1), []);
  });

  it('never sends a request cancelled while it waits for initialize', async () => {
    let releaseInit;
    const { bridge, sent, mcpCalls } = bridgeWith((call) => {
      if (call.method === 'GET') return new Response(null, { status: 405 });
      const message = JSON.parse(call.body);
      if (message.method === 'initialize') return new Promise((resolve) => { releaseInit = () => resolve(json(initResult)); });
      if (message.method === 'notifications/cancelled') return new Response(null, { status: 202 });
      return assert.fail(`${message.method} must not be sent`);
    });
    const first = bridge.handleLine(JSON.stringify(init));
    const call = bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 2, method: 'tools/call', params: { name: 'qx_propose_strategy' } }));
    while (!releaseInit) await tick();
    const cancel = bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', method: 'notifications/cancelled', params: { requestId: 2 } }));
    releaseInit();
    await Promise.all([first, call, cancel]);
    await bridge.close();
    assert.deepEqual(mcpCalls().filter((c) => c.method === 'POST').map((c) => JSON.parse(c.body).method), ['initialize', 'notifications/cancelled']);
    assert.deepEqual(sent.map((m) => m.id), [1]);
  });

  it('never sends a request cancelled while its token is being taken', async () => {
    let releaseToken;
    const { bridge, sent, mcpCalls } = bridgeWith((call) => {
      if (JSON.parse(call.body).method === 'notifications/cancelled') return new Response(null, { status: 202 });
      return assert.fail('the cancelled call must not be sent');
    }, { tokenAnswers: [() => new Promise((resolve) => { releaseToken = () => resolve(json({ access_token: 'qxat.t', expires_in: 900 })); })] });
    const call = bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 3, method: 'tools/call', params: { name: 'qx_propose_strategy' } }));
    while (!releaseToken) await tick();
    const cancel = bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', method: 'notifications/cancelled', params: { requestId: 3 } }));
    releaseToken();
    await Promise.all([call, cancel]);
    assert.deepEqual(mcpCalls().map((c) => JSON.parse(c.body).method), ['notifications/cancelled']);
    assert.deepEqual(sent, []);
  });
});

describe('Bridge answers', () => {
  it('logs a stream that breaks after the answer was delivered, and sends no second answer', async () => {
    const answer = { jsonrpc: '2.0', id: 4, result: { ok: true } };
    const { bridge, sent } = bridgeWith(() => {
      // The answer arrives, then the connection breaks (error() would drop chunks still queued, so pull them).
      let pulls = 0;
      const body = new ReadableStream({
        pull(controller) {
          if (pulls++ === 0) {
            controller.enqueue(new TextEncoder().encode(`data: ${JSON.stringify(answer)}\n\n`));
          } else {
            controller.error(new TypeError('terminated'));
          }
        },
      });
      return new Response(body, { status: 200, headers: { 'content-type': 'text/event-stream' } });
    });
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 4, method: 'tools/call', params: { name: 'qx_propose_strategy' } }));
    assert.deepEqual(sent, [answer]);
  });

  it('does not renew the token for a 401 that challenges the signature', async () => {
    const problem = { status: 401, code: 'signature_invalid', detail: 'The signature does not verify; check the covered components and the target URI.' };
    const { bridge, sent, calls, mcpCalls } = bridgeWith(() =>
      new Response(JSON.stringify(problem), { status: 401, headers: { 'content-type': 'application/problem+json', 'www-authenticate': 'Signature' } }));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 5, method: 'tools/call', params: { name: 'qx_propose_strategy' } }));
    assert.equal(mcpCalls().length, 1);
    assert.equal(calls.filter((c) => c.url.endsWith('/v1/oauth/token')).length, 1);
    assert.match(sent[0].error.message, /401 signature_invalid/);
  });

  it('answers a batch with one array of the requests\' answers, none for notifications, and refuses an empty batch', async () => {
    const { bridge, sent } = bridgeWith((call) => {
      const message = JSON.parse(call.body);
      if (!('id' in message)) return new Response(null, { status: 202 });
      if (message.id === 2) return new Response(JSON.stringify({ status: 500, detail: 'boom' }), { status: 500, headers: { 'content-type': 'application/problem+json' } });
      return json({ jsonrpc: '2.0', id: message.id, result: {} });
    });
    await bridge.handleLine(JSON.stringify([
      { jsonrpc: '2.0', id: 1, method: 'a' },
      { jsonrpc: '2.0', method: 'notifications/x' },
      { jsonrpc: '2.0', id: 2, method: 'b' },
      42,
    ]));
    await bridge.handleLine('[]');
    await bridge.handleLine(JSON.stringify([{ jsonrpc: '2.0', method: 'notifications/only' }]));
    assert.equal(sent.length, 2, 'one array for the batch, one error for the empty batch, nothing for notifications only');
    const [batch, empty] = sent;
    assert.ok(Array.isArray(batch));
    assert.deepEqual(batch.map((m) => m.id).sort(), [1, 2, null].sort());
    assert.equal(batch.find((m) => m.id === 2).error.code, BRIDGE_ERROR);
    assert.equal(batch.find((m) => m.id === null).error.code, -32600);
    assert.deepEqual(empty, { jsonrpc: '2.0', id: null, error: { code: -32600, message: 'An empty batch is not a valid JSON-RPC request.' } });
  });

  it('relays numbers exactly as written, in ids, arguments and results, both ways', async () => {
    const raw = [];
    const fake = fakeFetch((call) => {
      const text = call.body.toString('utf8');
      assert.ok(text.includes('"id":12345678901234567890'), text);
      assert.ok(text.includes('"delta":0.1000000000000000055511151231257827'), text);
      return new Response('{"jsonrpc":"2.0","id":12345678901234567890,"result":{"delta":9007199254740.123456,"big":1e400}}', { headers: { 'content-type': 'application/json' } });
    });
    const creds = credentials();
    const bridge = new Bridge({ credentials: creds, tokens: new TokenSource(creds, { fetchImpl: fake.fetchImpl }), send: (m) => raw.push(JSON.stringify(m)), log: silent, fetchImpl: fake.fetchImpl });
    await bridge.handleLine('{"jsonrpc":"2.0","id":12345678901234567890,"method":"tools/call","params":{"name":"qx_propose_learning","arguments":{"delta":0.1000000000000000055511151231257827}}}');
    assert.deepEqual(raw, ['{"jsonrpc":"2.0","id":12345678901234567890,"result":{"delta":9007199254740.123456,"big":1e400}}']);
    assert.equal(JSON.stringify(parseJson('[1.10, -0e0, 2E+5]')), '[1.10,-0e0,2E+5]');
  });
});

describe('Bridge operation keys', () => {
  const tools = {
    jsonrpc: '2.0', id: 1, result: {
      tools: [
        { name: 'qx_propose_strategy', annotations: { readOnlyHint: false }, inputSchema: { type: 'object', properties: { name: { type: 'string' } }, additionalProperties: false } },
        { name: 'qx_whoami', annotations: { readOnlyHint: true }, inputSchema: { type: 'object', properties: {} } },
        { name: 'qx_own_key', inputSchema: { type: 'object', properties: { idempotency_key: { type: 'integer' } } } },
      ],
    },
  };

  function server(answerCall) {
    return bridgeWith((call) => {
      const message = JSON.parse(call.body);
      return message.method === 'tools/list' ? json({ ...tools, id: message.id }) : answerCall(call, message);
    });
  }

  it('offers idempotency_key on writing tools only, and leaves a server argument of that name alone', async () => {
    const { bridge, sent } = server(() => assert.fail());
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' }));
    const [write, read, own] = sent[0].result.tools;
    assert.equal(write.inputSchema.properties[IDEMPOTENCY_ARGUMENT].type, 'string');
    assert.equal(write.inputSchema.properties[IDEMPOTENCY_ARGUMENT].maxLength, 128);
    assert.deepEqual(write.inputSchema.properties.name, { type: 'string' });
    assert.equal(read.inputSchema.properties[IDEMPOTENCY_ARGUMENT], undefined);
    assert.deepEqual(own.inputSchema.properties.idempotency_key, { type: 'integer' });
  });

  it('sends a chosen key as the Idempotency-Key, without the argument, so a host retry replays instead of writing twice', async () => {
    const { bridge, mcpCalls } = server((call, message) => json({ jsonrpc: '2.0', id: message.id, result: {} }));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' }));
    for (const id of [2, 3]) {
      await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id, method: 'tools/call', params: { name: 'qx_propose_strategy', arguments: { name: 'x', idempotency_key: 'op-42' } } }));
    }
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 4, method: 'tools/call', params: { name: 'qx_own_key', arguments: { idempotency_key: 7 } } }));
    const [first, second, own] = mcpCalls().slice(1);
    for (const call of [first, second]) {
      assert.equal(call.headers['Idempotency-Key'], 'op-42');
      assert.deepEqual(JSON.parse(call.body).params.arguments, { name: 'x' });
      assertSigned(call);
    }
    assert.deepEqual(JSON.parse(own.body).params.arguments, { idempotency_key: 7 }, 'the server\'s own argument is passed through');
    assert.notEqual(own.headers['Idempotency-Key'], 7);
  });

  it('refuses a malformed key without sending anything', async () => {
    const { bridge, sent, mcpCalls } = server(() => assert.fail('nothing is sent'));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 2, method: 'tools/call', params: { name: 'qx_propose_strategy', arguments: { idempotency_key: '' } } }));
    assert.equal(mcpCalls().length, 0);
    assert.equal(sent[0].error.code, -32602);
  });

  it('names the operation key on every failure of a write tool that may have been sent, and keeps the server\'s content', async () => {
    const problem = (status) => new Response(JSON.stringify({ status, detail: `failed ${status}` }), { status, headers: { 'content-type': 'application/problem+json' } });
    const toolError = { content: [{ type: 'text', text: '{"status":409}' }], structuredContent: { status: 409 }, isError: true };
    let retried = 0;
    const answers = {
      reset: () => Promise.reject(new TypeError('fetch failed', { cause: { code: 'ECONNRESET' } })),
      unavailable: () => problem(503),
      refused: () => problem(400),
      tool_error: (id) => json({ jsonrpc: '2.0', id, result: toolError }),
      stream_error: (id) => sse(`data: ${JSON.stringify({ jsonrpc: '2.0', id, error: { code: -32603, message: 'Internal error' } })}\n\n`),
      odd_data: (id) => json({ jsonrpc: '2.0', id, error: { code: -32603, message: 'Internal error', data: 'text' } }),
      body_lost: () => new Response(new ReadableStream({ pull(c) { c.error(new TypeError('terminated')); } }), { status: 500, headers: { 'content-type': 'application/problem+json' } }),
      after_renewal: () => (retried++ === 0 ? new Response(null, { status: 401, headers: { 'www-authenticate': 'Bearer' } }) : problem(500)),
    };
    const { bridge, sent, mcpCalls } = server((call, message) => answers[message.params.arguments.name](message.id));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' }));
    const names = Object.keys(answers);
    for (const [index, name] of names.entries()) {
      await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 10 + index, method: 'tools/call', params: { name: 'qx_propose_strategy', arguments: { name, idempotency_key: `op-${name}` } } }));
    }
    for (const [index, name] of names.entries()) {
      const answer = sent.find((m) => m.id === 10 + index);
      const key = `op-${name}`;
      const carried = JSON.stringify(answer);
      assert.ok(carried.includes(key), `${name}: ${carried}`);
    }
    const byName = (name) => sent.find((m) => m.id === 10 + names.indexOf(name));
    assert.match(byName('reset').error.message, /Cannot reach Quorix.*repeat it with the same arguments and "idempotency_key": "op-reset"/);
    assert.equal(byName('unavailable').error.data.idempotency_key, 'op-unavailable', 'a 5xx may follow a commit');
    assert.equal(byName('refused').error.data.idempotency_key, 'op-refused', 'harmless on a 4xx, and one rule for all');
    const toolResult = byName('tool_error').result;
    assert.deepEqual(toolResult.content[0], toolError.content[0], 'the server\'s own block is unchanged');
    assert.deepEqual(toolResult.structuredContent, toolError.structuredContent);
    assert.match(toolResult.content[1].text, /idempotency_key "op-tool_error"/);
    assert.equal(byName('stream_error').error.data.idempotency_key, 'op-stream_error');
    assert.equal(byName('stream_error').error.message, 'Internal error');
    assert.equal(byName('odd_data').error.data, 'text');
    assert.match(byName('odd_data').error.message, /^Internal error\. If you are not sure.*"op-odd_data"/);
    assert.equal(byName('body_lost').error.data.idempotency_key, 'op-body_lost');
    assert.equal(byName('after_renewal').error.data.idempotency_key, 'op-after_renewal');
    const renewed = mcpCalls().filter((c) => JSON.parse(c.body).params?.arguments?.name === 'after_renewal');
    assert.deepEqual(renewed.map((c) => c.headers['Idempotency-Key']), ['op-after_renewal', 'op-after_renewal']);
  });

  it('names a key it chose itself, and none for a read-only tool or a failure before sending', async () => {
    const { bridge, sent } = server(() => Promise.reject(new TypeError('fetch failed', { cause: { code: 'ECONNRESET' } })));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' }));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 2, method: 'tools/call', params: { name: 'qx_propose_strategy', arguments: { name: 'x' } } }));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 3, method: 'tools/call', params: { name: 'qx_whoami', arguments: {} } }));
    const [write, read] = sent.slice(1);
    assert.match(write.error.message, /"idempotency_key": "[0-9a-f-]{36}"/);
    assert.match(write.error.data.idempotency_key, /^[0-9a-f-]{36}$/);
    assert.ok(!JSON.stringify(read).includes('idempotency_key'));

    const noToken = bridgeWith(() => assert.fail('nothing is sent'), { tokenAnswers: [json({ error: 'invalid_client', error_description: 'no' }, 401)] });
    await noToken.bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 4, method: 'tools/call', params: { name: 'qx_propose_strategy', arguments: {} } }));
    assert.ok(!JSON.stringify(noToken.sent).includes('idempotency_key'), 'a call never sent did not commit');
  });

  it('refuses empty, blank and space-padded keys before signing anything', async () => {
    const { bridge, sent, calls } = bridgeWith(() => assert.fail('nothing is sent'));
    const keys = ['', ' ', '   ', ' op', 'op ', '\top', 'x'.repeat(129), 'café', 7];
    for (const [index, key] of keys.entries()) {
      await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: index, method: 'tools/call', params: { name: 'qx_propose_strategy', arguments: { idempotency_key: key } } }));
    }
    assert.equal(calls.length, 0, 'no token is taken and nothing is signed');
    assert.deepEqual(sent.map((m) => m.error.code), keys.map(() => -32602));
    assert.ok(!JSON.stringify(sent).includes('"data"'), 'a refusal before sending names no key');
  });

  it('accepts keys with inner spaces and every visible ASCII character', async () => {
    const { bridge, mcpCalls } = bridgeWith((call) => json({ jsonrpc: '2.0', id: JSON.parse(call.body).id, result: {} }));
    for (const key of ['a', 'op 1', '!~', 'x'.repeat(128)]) {
      await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: key, method: 'tools/call', params: { name: 'qx_propose_strategy', arguments: { idempotency_key: key } } }));
    }
    assert.deepEqual(mcpCalls().map((c) => c.headers['Idempotency-Key']), ['a', 'op 1', '!~', 'x'.repeat(128)]);
  });

  it('offers the key in every alternative of the real qx_propose_learning schema, which forbids other properties', async () => {
    const tool = JSON.parse(fs.readFileSync(path.join(here, 'propose-learning-tool.json'), 'utf8'));
    const { bridge, sent } = bridgeWith((call) => json({ jsonrpc: '2.0', id: JSON.parse(call.body).id, result: { tools: [tool] } }));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' }));
    const schema = sent[0].result.tools[0].inputSchema;
    assert.equal(schema.oneOf.length, 2);
    for (const alternative of schema.oneOf) {
      assert.equal(alternative.additionalProperties, false);
      assert.equal(alternative.properties[IDEMPOTENCY_ARGUMENT].type, 'string');
      assert.ok(!alternative.required.includes(IDEMPOTENCY_ARGUMENT));
    }
    assert.equal(schema.properties[IDEMPOTENCY_ARGUMENT].type, 'string');
    assert.equal(schema.oneOf[0].properties.adjustment.properties[IDEMPOTENCY_ARGUMENT], undefined, 'nested argument objects are not touched');
    const pattern = new RegExp(schema.oneOf[0].properties[IDEMPOTENCY_ARGUMENT].pattern);
    assert.ok(pattern.test('op 1') && !pattern.test(' op') && !pattern.test('op '));
  });
});

// ------------------------------------------------------------------------------------------------------
// The script as a host runs it
// ------------------------------------------------------------------------------------------------------

function run(args, env, stdin) {
  return new Promise((resolve) => {
    const child = spawn(process.execPath, [script, ...args], { env: { PATH: process.env.PATH, ...env }, stdio: ['pipe', 'pipe', 'pipe'] });
    let stdout = '';
    let stderr = '';
    child.stdout.on('data', (d) => { stdout += d; });
    child.stderr.on('data', (d) => { stderr += d; });
    child.on('close', (code) => resolve({ code, stdout, stderr }));
    if (stdin !== undefined) child.stdin.end(stdin);
  });
}

describe('the script', () => {
  it('prints its version', async () => {
    const { code, stdout } = await run(['--version'], {});
    assert.equal(code, 0);
    assert.match(stdout, /^\d+\.\d+\.\d+\n$/);
  });

  it('refuses a missing key or plain http to a remote host before reading stdin, with nothing on stdout', async () => {
    const missing = await run([], { QUORIX_AGENT_ID: 'ag_0000000000000' }, '');
    assert.equal(missing.code, 2);
    assert.equal(missing.stdout, '');
    assert.match(missing.stderr, /QUORIX_AGENT_KEY_FILE/);
    const insecure = await run([], { QUORIX_API: 'http://example.com', QUORIX_AGENT_ID: 'ag_0000000000000', QUORIX_AGENT_KEY: vector.private_key }, '');
    assert.equal(insecure.code, 2);
    assert.match(insecure.stderr, /https/);
    assert.ok(!insecure.stderr.includes(vector.private_key));
  });

  it('serves stdio against a local server: protocol on stdout only, and no secret in the log', async () => {
    const seen = [];
    const server = http.createServer((req, res) => {
      let body = '';
      req.on('data', (d) => { body += d; });
      req.on('end', () => {
        seen.push({ method: req.method, url: req.url, headers: req.headers });
        if (req.url === '/v1/oauth/token') {
          res.writeHead(200, { 'content-type': 'application/json' });
          res.end(JSON.stringify({ access_token: 'qxat.secret-token', token_type: 'Bearer', expires_in: 900 }));
        } else if (req.method === 'GET') {
          res.writeHead(405).end();
        } else {
          const message = JSON.parse(body);
          res.writeHead(200, { 'content-type': 'text/event-stream' });
          res.end(`data: ${JSON.stringify({ jsonrpc: '2.0', id: message.id, result: { echoed: message.method } })}\n\n`);
        }
      });
    });
    await new Promise((resolve) => server.listen(0, '127.0.0.1', resolve));
    try {
      const { port } = server.address();
      const input = `${JSON.stringify(init)}\n${JSON.stringify({ jsonrpc: '2.0', id: 2, method: 'tools/list' })}\n`;
      const { code, stdout, stderr } = await run([], {
        QUORIX_API: `http://127.0.0.1:${port}`,
        QUORIX_AGENT_ID: 'ag_0000000000000',
        QUORIX_AGENT_KEY: vector.private_key,
        QUORIX_BRIDGE_LOG: 'debug',
      }, input);
      assert.equal(code, 0, stderr);
      const lines = stdout.trimEnd().split('\n').map((l) => JSON.parse(l));
      assert.deepEqual(lines.map((l) => l.result.echoed).sort(), ['initialize', 'tools/list']);
      for (const secret of [vector.private_key, 'qxat.secret-token', 'client_assertion', 'eyJ']) {
        assert.ok(!stderr.includes(secret), `stderr must not contain ${secret}`);
      }
      const posts = seen.filter((s) => s.url === '/mcp' && s.method === 'POST');
      assert.equal(posts.length, 2);
      for (const post of posts) {
        assert.ok(post.headers.signature && post.headers['signature-input'] && post.headers['content-digest'] && post.headers['idempotency-key']);
      }
    } finally {
      server.close();
    }
  });
});
