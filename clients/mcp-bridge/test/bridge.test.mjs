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
import { afterEach, beforeEach, describe, it } from 'node:test';
import { fileURLToPath } from 'node:url';
import {
  Bridge,
  BRIDGE_ERROR,
  BridgeError,
  CONFIGURATION_ERROR,
  IDEMPOTENCY_ARGUMENT,
  MisconfiguredBridge,
  SseParser,
  LineFramer,
  MAX_LINE_BYTES,
  MAX_BATCH_MESSAGES,
  MAX_REQUESTS_IN_FLIGHT,
  agentIdOf,
  TokenSource,
  clientAssertion,
  canonicalJson,
  contentDigest,
  OwnError,
  describeError,
  duplicateMembers,
  envelopeProblem,
  headerValue,
  loadPrivateKey,
  callFingerprint,
  readText,
  idKey,
  originLabel,
  redactOrigin,
  DRAIN_LIMIT_MS,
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

/** `promise`, or a failure naming `message` if it has not settled within `ms`: a regression fails, never hangs. */
function within(promise, ms, message) {
  let timer;
  const late = new Promise((_, reject) => { timer = setTimeout(() => reject(new Error(`${message} did not finish within ${ms} ms`)), ms); });
  return Promise.race([promise, late]).finally(() => clearTimeout(timer));
}

/** A fixed pause, for tests that need time to pass (not to wait for something to happen). */
const delay = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

/**
 * Waits until predicate() is true, checking every few milliseconds; past the timeout it throws, naming what
 * it waited for, so a regression fails fast with a reason instead of hanging the test run.
 */
async function waitFor(predicate, { timeout = 5_000, message }) {
  const started = Date.now();
  while (!predicate()) {
    const waited = Date.now() - started;
    if (waited >= timeout) {
      throw new Error(`timed out waiting for ${message} (waited ${waited} ms)`);
    }
    await delay(waited < 50 ? 0 : 10);
  }
}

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
  const bridge = new Bridge({ credentials: creds, tokens, send: (m) => sent.push(JSON.parse(JSON.stringify(m))), log: options.log ?? silent, fetchImpl: fake.fetchImpl, postTimeoutMs: options.postTimeoutMs, writable: options.writable });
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

describe('SseParser bounds', () => {
  it('parses a long unterminated line in linear time, however finely it is chunked', () => {
    const parser = new SseParser();
    const chunk = 'x'.repeat(4096);
    const started = Date.now();
    parser.push('data: ');
    for (let i = 0; i < 2048; i++) parser.push(chunk); // 8 MiB in 4 KiB chunks
    const events = parser.push('\n\n');
    assert.equal(events[0].data.length, 8 * 1024 * 1024);
    assert.ok(Date.now() - started < 2_000, `took ${Date.now() - started} ms`);
    assert.equal(parser.buffered, 0);
  });
});

describe('LineFramer', () => {
  function frame(chunks, limit) {
    const out = [];
    const framer = new LineFramer({ limit, onLine: (line) => out.push(line), onOversized: () => out.push('<oversized>') });
    for (const chunk of chunks) framer.push(Buffer.from(chunk));
    framer.end();
    return out;
  }

  it('splits lines however the input is chunked, drops the CR of a CRLF, and hands on a last unterminated line', () => {
    const text = 'one\r\ntwo\n\nthree';
    const expected = ['one', 'two', '', 'three'];
    assert.deepEqual(frame([text], 100), expected);
    for (let i = 0; i <= text.length; i++) {
      assert.deepEqual(frame([text.slice(0, i), text.slice(i)], 100), expected, `split at ${i}`);
    }
    assert.deepEqual(frame([...text], 100), expected, 'one byte at a time');
    assert.deepEqual(frame(['é', '\n'], 100), ['é'], 'UTF-8 split across chunks');
  });

  it('discards a line longer than its limit to its end, reports it once, and reads the next line normally', () => {
    assert.deepEqual(frame(['12345\nabcdefghij\nxyz\n'], 5), ['12345', '<oversized>', 'xyz']);
    assert.deepEqual(frame(['abc', 'def', 'ghi', 'jkl\nok\n'], 5), ['<oversized>', 'ok'], 'over the limit across chunks');
    assert.deepEqual(frame(['abcdefgh'], 5), ['<oversized>'], 'an oversized last line is not handed on');
    assert.deepEqual(frame(['abcdefgh', '\n'], 5), ['<oversized>']);
  });

  it('never holds more than its limit of one line', () => {
    let held = 0;
    const framer = new LineFramer({ limit: 1024, onLine: () => assert.fail(), onOversized: () => { held++; } });
    const megabyte = Buffer.alloc(1024 * 1024, 0x61);
    for (let i = 0; i < 64; i++) framer.push(megabyte);
    assert.equal(held, 1);
    assert.equal(MAX_LINE_BYTES, 1024 * 1024);
  });
});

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
    // Never echoed: an unknown argument may be a key pasted in the wrong place.
    for (const arg of ['--agent-key=SECRETVALUE', 'SECRETVALUE', '--bogus']) {
      assert.throws(() => parseArgs([arg], {}), (error) => error.message === 'An argument is not one the bridge knows; run with --help.');
    }
    assert.throws(() => parseOrigin('not a url SECRETVALUE'), (error) => !error.message.includes('SECRETVALUE'));
    assert.throws(() => parseArgs(['--api'], {}), /needs a value/);
    // A mode flag after an option is a missing value, never the option's value, so the mode still fails fast.
    for (const [option, mode] of [['--api', '--check'], ['--key-file', '--ack-rules'], ['--agent-id', '--help'], ['--scope', '--version'], ['--api', '-h'], ['--key-file', '-h'], ['--agent-id', '-h'], ['--scope', '-x']]) {
      assert.throws(() => parseArgs([option, mode], {}), new RegExp(`^Error: ${option} needs a value\\.$`), `${option} ${mode}`);
    }
    assert.equal(parseArgs(['--key-file=--odd.pem'], {}).keyFile, '--odd.pem');
    assert.equal(parseArgs(['--key-file=-h'], {}).keyFile, '-h');
    for (const inherited of ['constructor', '__proto__', 'toString', 'hasOwnProperty']) {
      assert.throws(() => parseArgs([inherited], {}), /not one the bridge knows/, inherited);
    }
  });

  it('accepts exactly the agent IDs the server parses, ag_ optional, and gives them in display form', () => {
    assert.equal(agentIdOf('ag_01J9Z3K4M5N6P'), 'ag_01J9Z3K4M5N6P');
    assert.equal(agentIdOf('01J9Z3K4M5N6P'), 'ag_01J9Z3K4M5N6P', 'the prefix is optional');
    assert.equal(agentIdOf('ag_01j9z3k4m5n6p'), 'ag_01J9Z3K4M5N6P', 'digits in either case');
    assert.equal(agentIdOf('ag_FZZZZZZZZZZZZ'), 'ag_FZZZZZZZZZZZZ', 'the largest 64-bit ID');
    for (const bad of [
      undefined, '', 'ag_', 'ag_A', 'ag_01J9Z3K4M5N6', 'ag_01J9Z3K4M5N6PQ', 'ag_' + '0'.repeat(10_000),
      'ag_G000000000000', 'ag_01J9Z3K4M5N6I', 'ag_01J9Z3K4M5N6L', 'ag_01J9Z3K4M5N6O', 'ag_01J9Z3K4M5N6U',
      'AG_01J9Z3K4M5N6P', 'th_01J9Z3K4M5N6P', 'ag-01J9Z3K4M5N6P', ' ag_01J9Z3K4M5N6P', 'ag_01J9Z3K4M5N6P\n', 'ag_01J9Z3K4M5N6P\u2028',
    ]) {
      assert.equal(agentIdOf(bad), undefined, JSON.stringify(bad));
    }
  });
});

describe('MisconfiguredBridge', () => {
  const setting = 'Set QUORIX_AGENT_ID (or --agent-id) to the ag_... agent ID that registration returned.';
  const misconfigured = () => {
    const sent = [];
    return { sent, bridge: new MisconfiguredBridge({ message: setting, send: (message) => sent.push(JSON.parse(JSON.stringify(message))) }) };
  };

  it('answers initialize and every later request with the configuration error naming the setting', () => {
    const { sent, bridge } = misconfigured();
    bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'initialize', params: { protocolVersion: '2025-11-25', capabilities: {}, clientInfo: { name: 'host', version: '1' } } }));
    bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', method: 'notifications/initialized' }));
    bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 'two', method: 'tools/list' }));
    bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 3, method: 'tools/call', params: { name: 'qx_whoami', arguments: { secret: 'SECRETVALUE' } } }));
    bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 7, result: {} }));
    bridge.handleLine('   ');
    assert.deepEqual(sent.map((m) => m.id), [1, 'two', 3], 'requests only: no answer to a notification, a response or a blank line');
    for (const answer of sent) {
      assert.equal(answer.jsonrpc, '2.0');
      assert.equal(answer.error.code, CONFIGURATION_ERROR);
      assert.equal(answer.error.code, -32002);
      assert.ok(answer.error.message.includes(setting), answer.error.message);
      assert.ok(!JSON.stringify(answer).includes('SECRETVALUE'), 'nothing the host sent is echoed');
      assert.equal(answer.result, undefined);
    }
  });

  it('keeps ids exact and answers batches, parse errors, malformed and oversized messages as the working bridge does', () => {
    const { sent, bridge } = misconfigured();
    bridge.handleLine('{"jsonrpc":"2.0","id":10000000000000000001,"method":"ping"}');
    bridge.handleLine('not json SECRETVALUE');
    bridge.handleLine(JSON.stringify([{ jsonrpc: '2.0', id: 1, method: 'ping' }, { jsonrpc: '2.0', method: 'notifications/x' }, { jsonrpc: '1.0', id: 2, method: 'ping' }]));
    bridge.handleLine('[]');
    bridge.handleLine(JSON.stringify([{ jsonrpc: '2.0', method: 'notifications/only' }]));
    bridge.refuseOversizedLine();
    assert.equal(sent.length, 5);
    assert.equal(sent[0].error.code, CONFIGURATION_ERROR);
    assert.equal(sent[1].error.code, -32700);
    assert.ok(!JSON.stringify(sent[1]).includes('SECRETVALUE'));
    assert.deepEqual(sent[2].map((m) => [m.id, m.error.code]), [[1, CONFIGURATION_ERROR], [2, -32600]]);
    assert.deepEqual([sent[3].id, sent[3].error.code], [null, -32600]);
    assert.deepEqual([sent[4].id, sent[4].error.code], [null, -32600]);
  });

  it('writes the exact id token back, not a rounded double', () => {
    const lines = [];
    const bridge = new MisconfiguredBridge({ message: setting, send: (message) => lines.push(JSON.stringify(message)) });
    bridge.handleLine('{"jsonrpc":"2.0","id":10000000000000000001,"method":"ping"}');
    assert.match(lines[0], /"id":10000000000000000001,/);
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

  const limit = () => json({ error: 'invalid_request', error_description: 'This agent already holds 20 unexpired tokens; reuse one until it expires.' }, 400);

  it('keeps a still-valid token when renewal is refused, and retries renewal with a bounded backoff', async () => {
    let now = 0;
    const warnings = [];
    const answers = [undefined, limit(), limit(), limit(), limit(), limit()];
    const { fetchImpl, calls } = fakeFetch(() => assert.fail(), { tokenAnswers: answers });
    const tokens = new TokenSource(credentials(), { fetchImpl, now: () => now, log: { warn: (text) => warnings.push(text) } });
    assert.equal(await tokens.get(), 'qxat.token-1');
    const renewals = () => calls.length - 1;
    now = 900_000 - 59_000; // inside the renewal minute
    assert.equal(await tokens.get(), 'qxat.token-1', 'refused: the current token is kept');
    assert.equal(renewals(), 1);
    now += 4_000;
    assert.equal(await tokens.get(), 'qxat.token-1');
    assert.equal(renewals(), 1, 'no renewal during the 5 s backoff');
    now += 1_000;
    await tokens.get();
    assert.equal(renewals(), 2, 'tried again after 5 s');
    now += 9_999;
    await tokens.get();
    assert.equal(renewals(), 2, 'then after 10 s');
    now += 1;
    await tokens.get();
    assert.equal(renewals(), 3);
    now += 20_000;
    await tokens.get();
    assert.equal(renewals(), 4);
    assert.equal(now, 900_000 - 24_000);
    now += 20_000; // still inside the 30 s backoff, but 4 s left is too little to send: renew, and fail
    await assert.rejects(tokens.get(), /400 invalid_request\): This agent already holds 20 unexpired tokens/);
    assert.equal(renewals(), 5);
    assert.match(warnings[0], /keeping the current token for 59 s more and trying again in 5 s/);
    assert.ok(!warnings.join('').includes('qxat.'), 'the token itself is never logged');
  });

  it('renews normally again once a renewal succeeds', async () => {
    let now = 0;
    const { fetchImpl } = fakeFetch(() => assert.fail(), { tokenAnswers: [undefined, limit()] });
    const tokens = new TokenSource(credentials(), { fetchImpl, now: () => now });
    await tokens.get();
    now = 900_000 - 30_000;
    assert.equal(await tokens.get(), 'qxat.token-1');
    now += 5_000;
    assert.equal(await tokens.get(), 'qxat.token-2');
  });

  it('never reuses an invalidated token, even when renewal is refused', async () => {
    let now = 0;
    const { fetchImpl } = fakeFetch(() => assert.fail(), { tokenAnswers: [undefined, limit()] });
    const tokens = new TokenSource(credentials(), { fetchImpl, now: () => now });
    const first = await tokens.get();
    tokens.invalidate(first);
    await assert.rejects(tokens.get(), /unexpired tokens/);
  });

  it('counts the token\'s lifetime from before its request was sent, however slow the answer', async () => {
    let now = 1_000;
    const { fetchImpl } = fakeFetch(() => assert.fail(), {
      tokenAnswers: [() => { now += 20_000; return json({ access_token: 'qxat.slow', expires_in: 900 }); }],
    });
    const tokens = new TokenSource(credentials(), { fetchImpl, now: () => now });
    await tokens.get();
    assert.equal(tokens.expiresAt, 1_000 + 900_000);
  });

  it('stops a caller\'s wait when its signal aborts, without ending the shared request; cancelPending ends that', async () => {
    let tokenSignal;
    const { fetchImpl } = fakeFetch(() => assert.fail(), { tokenAnswers: [(call) => { tokenSignal = call.signal; return never(call); }] });
    const tokens = new TokenSource(credentials(), { fetchImpl });
    const cancelled = new AbortController();
    const mine = tokens.get(cancelled.signal);
    const theirs = tokens.get();
    await waitFor(() => tokenSignal, { message: 'the token request' });
    cancelled.abort();
    await assert.rejects(mine, (error) => error instanceof BridgeError && error.sent === false && /cancelled before it was sent/.test(error.message));
    assert.equal(tokenSignal.aborted, false, 'the other caller still waits for it');
    tokens.cancelPending();
    await assert.rejects(theirs, /cancelled at shutdown/);
    assert.ok(tokenSignal.aborted);
  });

  it('revokes its token with a fresh client assertion, best effort, and forgets it', async () => {
    const failures = [];
    const { fetchImpl, calls } = fakeFetch(() => assert.fail());
    const revoking = async (url, init) => (url === `${ORIGIN}/v1/oauth/revoke` ? (calls.push({ url, body: init.body, signal: init.signal }), new Response(null, { status: 200 })) : fetchImpl(url, init));
    const tokens = new TokenSource(credentials(), { fetchImpl: revoking });
    assert.equal(await tokens.revoke(), false, 'no token, no request');
    assert.equal(calls.length, 0);
    await tokens.get();
    assert.equal(await tokens.revoke({ onFailure: (text) => failures.push(text) }), true);
    const form = new URLSearchParams(calls.at(-1).body);
    assert.equal(form.get('token'), 'qxat.token-1');
    assert.equal(form.get('token_type_hint'), 'access_token');
    const claims = JSON.parse(Buffer.from(form.get('client_assertion').split('.')[1], 'base64url'));
    assert.equal(claims.aud, `${ORIGIN}/v1/oauth/token`);
    assert.equal(tokens.peek(), undefined, 'a revoked token is never used again');
    assert.deepEqual(failures, []);

    const old = new TokenSource(credentials(), { fetchImpl: async (url, init) => (url.endsWith('/revoke') ? new Response('{"title":"qxat.leak"}', { status: 404 }) : fetchImpl(url, init)) });
    await old.get();
    assert.equal(await old.revoke({ onFailure: (text) => failures.push(text) }), false);
    assert.deepEqual(failures, ['token revocation answered 404.'], 'an older server without the endpoint is no error, and its body is not repeated');
  });

  it('revokes, at the end, the tokens it stopped using too: refused or renewed, unexpired, the newest few', async () => {
    let now = 0;
    const revoked = [];
    const { fetchImpl } = fakeFetch(() => assert.fail());
    const revoking = async (url, init) => {
      if (url === `${ORIGIN}/v1/oauth/revoke`) {
        revoked.push(new URLSearchParams(init.body).get('token'));
        return new Response(null, { status: 200 });
      }
      return fetchImpl(url, init);
    };
    const tokens = new TokenSource(credentials(), { fetchImpl: revoking, now: () => now });
    const first = await tokens.get();
    tokens.invalidate(first);
    const second = await tokens.get();
    assert.notEqual(second, first, 'a refused token is never sent again');
    assert.equal(tokens.peek(), second);
    now = 900_000 - 30_000; // within a minute of expiry: renewed, and token-2 is still live
    const third = await tokens.get();
    assert.notEqual(third, second);
    assert.equal(await tokens.revoke(), true);
    assert.deepEqual(revoked.sort(), [first, second, third].sort(), 'the refused and the renewed tokens are revoked with the current one');
    assert.equal(await tokens.revoke(), false, 'and forgotten');

    // Only unexpired ones, and only the newest MAX_RETIRED_TOKENS (4).
    revoked.length = 0;
    now = 0;
    const many = new TokenSource(credentials(), { fetchImpl: revoking, now: () => now });
    const issued = [];
    for (let i = 0; i < 7; i++) {
      const token = await many.get();
      issued.push(token);
      many.invalidate(token);
    }
    await many.revoke();
    assert.deepEqual(revoked.sort(), issued.slice(3).sort(), 'the four newest of seven refused tokens');
    revoked.length = 0;
    // Four retired and a current one: all five are revoked (the current one does not push out a retired one).
    const full = new TokenSource(credentials(), { fetchImpl: revoking, now: () => now });
    const five = [];
    for (let i = 0; i < 4; i++) {
      const token = await full.get();
      five.push(token);
      full.invalidate(token);
    }
    five.push(await full.get());
    assert.equal(await full.revoke(), true);
    assert.deepEqual(revoked.sort(), five.sort(), 'the current token and the four retired ones');
    revoked.length = 0;
    const late = await many.get();
    many.invalidate(late);
    now = 2_000_000;
    assert.equal(await many.revoke(), false, 'an expired token is not revoked');
    assert.deepEqual(revoked, []);
  });

  it('never reuses a token invalidated while its renewal was being refused', async () => {
    let now = 0;
    let refuse;
    const { fetchImpl } = fakeFetch(() => assert.fail(), { tokenAnswers: [undefined, () => new Promise((resolve) => { refuse = () => resolve(limit()); })] });
    const tokens = new TokenSource(credentials(), { fetchImpl, now: () => now });
    const first = await tokens.get();
    now = 900_000 - 30_000;
    const renewing = tokens.get();
    await waitFor(() => refuse, { message: 'the renewal request' });
    tokens.invalidate(first);
    refuse();
    await assert.rejects(renewing, /unexpired tokens/);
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
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 3, method: 'tools/call', params: { name: 'qx_whoami' } }));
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

  it('drops a server error without an id rather than taking it as the answer', async () => {
    const { bridge, sent } = bridgeWith(() => json({ jsonrpc: '2.0', error: { code: -32600, message: 'Bad request' } }, 400));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 8, method: 'nope' }));
    assert.equal(sent.length, 1);
    assert.equal(sent[0].id, 8);
    assert.notEqual(sent[0].error.message, 'Bad request', 'the bridge\'s own error, not the invalid message');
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
    const slow = bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 'slow', method: 'tools/call', params: { name: 'qx_whoami' } }));
    await waitFor(() => signal, { message: 'the slow call to be sent' });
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
    await waitFor(() => releaseInit, { message: 'initialize to be sent' });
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
    await waitFor(() => gets >= 2, { message: 'the stream to be reopened' });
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
    await waitFor(() => releaseInit, { message: 'initialize to be sent' });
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
    await waitFor(() => releaseToken, { message: 'the token request' });
    const cancel = bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', method: 'notifications/cancelled', params: { requestId: 3 } }));
    releaseToken();
    await Promise.all([call, cancel]);
    assert.deepEqual(mcpCalls().map((c) => JSON.parse(c.body).method), ['notifications/cancelled']);
    assert.deepEqual(sent, []);
  });
});

describe('Bridge shutdown and the initialize gate', () => {
  it('aborts every message in flight on close, notifications and responses included, and sends nothing read after it', async () => {
    const signals = [];
    const { bridge, sent, mcpCalls } = bridgeWith((call) => {
      signals.push(call.signal);
      return never(call);
    });
    const running = [
      bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', method: 'notifications/progress', params: { progressToken: 1, progress: 1 } })),
      bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 'srv-1', result: {} })),
      bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 9, method: 'tools/list' })),
    ];
    await waitFor(() => signals.length === 3, { message: 'all three messages to be sent' });
    assert.equal(bridge.pending, 3);
    await bridge.close();
    await Promise.all(running);
    assert.ok(signals.every((signal) => signal.aborted));
    assert.equal(bridge.pending, 0, 'each is removed once it finishes');
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 10, method: 'tools/list' }));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', method: 'notifications/initialized' }));
    assert.equal(mcpCalls().length, 3, 'nothing read after close is sent');
    assert.deepEqual(sent, [], 'abandoned requests get no answer');
  });

  it('opens the gate as soon as initialize is answered, while its stream is still open', async () => {
    let endInitStream;
    const order = [];
    const { bridge, sent } = bridgeWith((call) => {
      if (call.method === 'GET') return new Response(null, { status: 405 });
      const message = JSON.parse(call.body);
      order.push(message.method);
      if (message.method === 'initialize') {
        const body = new ReadableStream({
          start(controller) {
            controller.enqueue(new TextEncoder().encode(`data: ${JSON.stringify(initResult)}\n\n`));
            endInitStream = () => controller.close();
          },
        });
        return new Response(body, { status: 200, headers: { 'content-type': 'text/event-stream' } });
      }
      return json({ jsonrpc: '2.0', id: message.id, result: {} });
    });
    const first = bridge.handleLine(JSON.stringify(init));
    const second = bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 2, method: 'tools/list' }));
    await second;
    assert.deepEqual(order, ['initialize', 'tools/list'], 'tools/list went out before the initialize stream ended');
    assert.deepEqual(sent.map((m) => m.id), [1, 2]);
    endInitStream();
    await first;
    await bridge.close();
  });

  it('opens the gate when initialize fails, so later messages are answered too', async () => {
    const { bridge, sent } = bridgeWith((call) => {
      const message = JSON.parse(call.body);
      return message.method === 'initialize' ? Promise.reject(new TypeError('fetch failed', { cause: { code: 'ECONNREFUSED' } })) : json({ jsonrpc: '2.0', id: message.id, result: {} });
    });
    await Promise.all([bridge.handleLine(JSON.stringify(init)), bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 2, method: 'tools/list' }))]);
    assert.equal(sent.find((m) => m.id === 1).error.code, BRIDGE_ERROR);
    assert.deepEqual(sent.find((m) => m.id === 2).result, {});
  });
});

describe('Bridge answers', () => {
  it('reads a stream from Quorix no faster than the host reads its answers', async () => {
    let release;
    const caughtUp = new Promise((resolve) => { release = resolve; });
    let blocked = true;
    let pulls = 0;
    const encoder = new TextEncoder();
    const { bridge, sent } = bridgeWith(() => new Response(new ReadableStream({
      pull(controller) {
        pulls++;
        if (pulls <= 5) {
          controller.enqueue(encoder.encode(`data: ${JSON.stringify({ jsonrpc: '2.0', method: 'notifications/progress', params: { n: pulls } })}\n\n`));
        } else {
          controller.enqueue(encoder.encode(`data: ${JSON.stringify({ jsonrpc: '2.0', id: 1, result: {} })}\n\n`));
          controller.close();
        }
      },
    }, { highWaterMark: 0 }), { headers: { 'content-type': 'text/event-stream' } }), {
      writable: () => (blocked ? caughtUp : undefined),
    });
    const answered = bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' }));
    await waitFor(() => pulls >= 1, { message: 'the first chunk' });
    await delay(100);
    assert.equal(sent.length, 0, 'nothing is delivered while the host is behind');
    assert.ok(pulls <= 2, `and the stream is not read on: ${pulls} chunks read`);
    blocked = false;
    release();
    await within(answered, 5_000, 'the answer');
    assert.equal(sent.length, 6);
    assert.deepEqual(sent.at(-1), { jsonrpc: '2.0', id: 1, result: {} });
  });

  it('relays at most 16 requests at once, in the order read, while notifications go on in their own places', async () => {
    const held = new Map();
    const { bridge, sent, mcpCalls } = bridgeWith((call) => {
      const message = JSON.parse(call.body);
      if (message.method === 'notifications/progress') return new Response(null, { status: 202 });
      return new Promise((resolve) => held.set(message.id, () => resolve(json({ jsonrpc: '2.0', id: message.id, result: {} }))));
    });
    const requests = Array.from({ length: MAX_REQUESTS_IN_FLIGHT + 2 }, (_, i) => bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: i + 1, method: 'tools/list' })));
    await within(waitFor(() => held.size === MAX_REQUESTS_IN_FLIGHT, { message: '16 requests' }), 5_000, '16 sent');
    await delay(50);
    assert.equal(held.size, MAX_REQUESTS_IN_FLIGHT);
    assert.equal(bridge.waiting, 2);
    await within(bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', method: 'notifications/progress', params: {} })), 5_000, 'a notification is not held behind requests');
    held.get(1)();
    await within(waitFor(() => held.has(MAX_REQUESTS_IN_FLIGHT + 1), { message: 'the 17th' }), 5_000, 'the 17th is sent');
    assert.ok(!held.has(MAX_REQUESTS_IN_FLIGHT + 2), 'in the order read');
    for (const [id, answer] of held) if (id !== 1) answer();
    await within(waitFor(() => held.has(MAX_REQUESTS_IN_FLIGHT + 2), { message: 'the 18th' }), 5_000, 'the 18th');
    held.get(MAX_REQUESTS_IN_FLIGHT + 2)();
    await within(Promise.all(requests), 5_000, 'all answered');
    assert.equal(sent.length, MAX_REQUESTS_IN_FLIGHT + 2);
    assert.equal(mcpCalls().length, MAX_REQUESTS_IN_FLIGHT + 3);
    assert.equal(bridge.waiting, 0);
  });

  it('keeps a batch\'s places until the whole batch is answered, so its held answers count as in flight', async () => {
    let releaseLast;
    const { bridge, sent, mcpCalls } = bridgeWith((call) => {
      const { id } = JSON.parse(call.body);
      if (id === MAX_BATCH_MESSAGES) return new Promise((resolve) => { releaseLast = () => resolve(json({ jsonrpc: '2.0', id, result: {} })); });
      return json({ jsonrpc: '2.0', id, result: {} });
    });
    const batch = bridge.handleLine(JSON.stringify(Array.from({ length: MAX_BATCH_MESSAGES }, (_, i) => ({ jsonrpc: '2.0', id: i + 1, method: 'tools/list' }))));
    await within(waitFor(() => releaseLast, { message: 'the batch' }), 5_000, 'the batch is sent');
    const single = bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 100, method: 'tools/list' }));
    await delay(100);
    assert.equal(mcpCalls().length, MAX_BATCH_MESSAGES, 'the single request waits: 15 answered members still hold their places');
    releaseLast();
    await within(Promise.all([batch, single]), 5_000, 'both answered');
    assert.equal(sent[0].length, MAX_BATCH_MESSAGES);
    assert.equal(sent[1].id, 100);
  });

  it('lets a batch\'s notifications leave their places as they finish; only its requests wait for the batch', async () => {
    let releaseRequest;
    const notified = [];
    const { bridge, sent } = bridgeWith((call) => {
      const message = JSON.parse(call.body);
      if (message.id === undefined) {
        notified.push(message.params.n);
        return new Response(null, { status: 202 });
      }
      return new Promise((resolve) => { releaseRequest = () => resolve(json({ jsonrpc: '2.0', id: message.id, result: {} })); });
    });
    const members = [
      ...Array.from({ length: 6 }, (_, n) => ({ jsonrpc: '2.0', method: 'notifications/progress', params: { n } })),
      { jsonrpc: '2.0', id: 1, method: 'tools/list' },
    ];
    const batch = bridge.handleLine(JSON.stringify(members));
    await within(waitFor(() => notified.length === 6 && releaseRequest, { message: 'six notifications and the request' }), 5_000, 'more notifications than their 4 places all go through');
    // While the request is still held, a notification on its own line still finds a place.
    await within(bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', method: 'notifications/progress', params: { n: 6 } })), 5_000, 'a later notification is not stuck behind the batch');
    assert.equal(notified.length, 7);
    releaseRequest();
    await within(batch, 5_000, 'the batch is answered');
    assert.deepEqual(sent, [[{ jsonrpc: '2.0', id: 1, result: {} }]]);
  });

  it('ends a batch that waits for stdout when the bridge closes, so shutdown is not held up', async () => {
    const never = new Promise(() => {});
    let answered = 0;
    // stdout keeps up until both members are answered (each waits for it before reading its body and before
    // delivering its answer to the batch), then stops: only the batch's own wait for stdout is left.
    const { bridge, sent } = bridgeWith((call) => json({ jsonrpc: '2.0', id: JSON.parse(call.body).id, result: {} }), {
      writable: () => (++answered > 4 ? never : undefined),
    });
    const batch = bridge.handleLine(JSON.stringify([{ jsonrpc: '2.0', id: 1, method: 'tools/list' }, { jsonrpc: '2.0', id: 2, method: 'tools/list' }]));
    await within(waitFor(() => bridge.pending === 1, { message: 'the batch waiting for stdout' }), 5_000, 'the batch waits');
    await bridge.close();
    await within(batch, 1_000, 'close() ends the batch\'s wait');
    assert.deepEqual(sent, []);
    assert.equal(bridge.pending, 0);
  });

  it('delivers one answer per request: a repeated answer, in a stream or a JSON array, is dropped; other messages go through', async () => {
    for (const mode of ['sse', 'json']) {
      const answer = { jsonrpc: '2.0', id: 1, result: { n: 1 } };
      const again = { jsonrpc: '2.0', id: 1, result: { n: 2 } };
      const note = { jsonrpc: '2.0', method: 'notifications/progress', params: {} };
      const ask = { jsonrpc: '2.0', id: 'srv-1', method: 'roots/list' };
      const { bridge, sent } = bridgeWith(() => (mode === 'sse'
        ? sse([answer, again, note, ask].map((m) => `data: ${JSON.stringify(m)}\n\n`).join(''))
        : json([answer, again, note, ask])));
      await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' }));
      assert.deepEqual(sent, [answer, note, ask], mode);
    }
  });

  it('reads a JSON answer only once the host has caught up on stdout', async () => {
    let release;
    const caughtUp = new Promise((resolve) => { release = resolve; });
    let blocked = true;
    let pulls = 0;
    const { bridge, sent } = bridgeWith(() => new Response(new ReadableStream({
      pull(controller) {
        pulls++;
        controller.enqueue(new TextEncoder().encode(JSON.stringify({ jsonrpc: '2.0', id: 1, result: {} })));
        controller.close();
      },
    }, { highWaterMark: 0 }), { headers: { 'content-type': 'application/json' } }), { writable: () => (blocked ? caughtUp : undefined) });
    const answered = bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' }));
    await delay(100);
    assert.equal(pulls, 0, 'the body is not read while the host is behind');
    assert.equal(sent.length, 0);
    blocked = false;
    release();
    await within(answered, 5_000, 'the answer');
    assert.deepEqual(sent, [{ jsonrpc: '2.0', id: 1, result: {} }]);
  });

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

  it('drops every token refused with a bearer 401, the resend\'s too, and answers with the final response intact', async () => {
    let posts = 0;
    const { bridge, sent, mcpCalls } = bridgeWith((call) => {
      posts++;
      if (posts <= 2) {
        return new Response(JSON.stringify({ status: 401, detail: `refused ${posts}` }), { status: 401, headers: { 'www-authenticate': 'Bearer error="invalid_token"', 'content-type': 'application/problem+json' } });
      }
      return json({ jsonrpc: '2.0', id: JSON.parse(call.body).id, result: {} });
    });
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' }));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 2, method: 'tools/list' }));
    assert.deepEqual(mcpCalls().map((c) => c.headers.Authorization), ['Bearer qxat.token-1', 'Bearer qxat.token-2', 'Bearer qxat.token-3']);
    assert.match(sent[0].error.message, /401.*refused 2/, 'the second refusal is the answer, body and all');
    assert.deepEqual(sent[1].result, {});
  });

  it('drops both tokens the GET stream is refused with', async () => {
    let gets = 0;
    const { bridge, calls } = bridgeWith((call) => {
      if (call.method === 'GET') {
        gets++;
        return new Response(null, { status: 401, headers: { 'www-authenticate': 'Bearer' } });
      }
      return JSON.parse(call.body).method === 'initialize' ? json(initResult) : json({ jsonrpc: '2.0', id: JSON.parse(call.body).id, result: {} });
    });
    await bridge.handleLine(JSON.stringify(init));
    await waitFor(() => gets >= 2, { message: 'the second stream request' });
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 2, method: 'tools/list' }));
    await bridge.close();
    const tokenOf = (c) => c.headers?.Authorization;
    assert.deepEqual(calls.filter((c) => c.method === 'GET').map(tokenOf), ['Bearer qxat.token-1', 'Bearer qxat.token-2']);
    assert.equal(tokenOf(calls.filter((c) => c.url.endsWith('/mcp') && c.method === 'POST').at(-1)), 'Bearer qxat.token-3');
  });

  it('gets a cancelled request out of a stalled token wait at once, and close() ends the shared token request', async () => {
    let tokenSignal;
    const { bridge, sent } = bridgeWith((call) => (JSON.parse(call.body).method === 'notifications/cancelled' ? new Response(null, { status: 202 }) : assert.fail('nothing else is sent')), {
      tokenAnswers: [(call) => { tokenSignal = call.signal; return never(call); }],
    });
    const waiting = bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' }));
    const other = bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 2, method: 'tools/list' }));
    await waitFor(() => tokenSignal, { message: 'the token request' });
    bridge.handleMessage({ jsonrpc: '2.0', method: 'notifications/cancelled', params: { requestId: 1 } });
    await waiting;
    assert.equal(tokenSignal.aborted, false);
    await bridge.close();
    await other;
    assert.ok(tokenSignal.aborted, 'shutdown aborts the token request itself');
    assert.deepEqual(sent, [], 'cancelled and abandoned requests get no answer');
  });

  it('never repeats the host\'s own text in a log line or an error message', async () => {
    const secret = 'SECRETqxatVALUE';
    const logged = [];
    const sent = [];
    const fake = fakeFetch((call) => {
      const message = JSON.parse(call.body);
      return new Response(JSON.stringify({ status: 400, detail: 'Invalid arguments.' }), { status: 400, headers: { 'content-type': 'application/problem+json' } });
    });
    const creds = credentials();
    const log = { info: (t) => logged.push(t), warn: (t) => logged.push(t), debug: (t) => logged.push(t) };
    const bridge = new Bridge({ credentials: creds, tokens: new TokenSource(creds, { fetchImpl: fake.fetchImpl, log }), send: (m) => sent.push(JSON.parse(JSON.stringify(m))), log, fetchImpl: fake.fetchImpl });
    const lines = [
      `{"jsonrpc":"2.0","id":"${secret}","method":"${secret}/x"}`,
      `{"jsonrpc":"2.0","method":"${secret}"}`,
      `{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"${secret}","arguments":{"${secret}":1,"${secret}":2}}}`,
      `{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"t","arguments":{"idempotency_key":" ${secret}"}}}`,
      `{"jsonrpc":"2.0","id":5,"method":"tools/list","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"${secret} x"}}}`,
      `{"jsonrpc":"2.0","id":6,"method":5,"params":"${secret}"}`,
      `{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"${secret}","arguments":[]}}`,
      `{"jsonrpc":"2.0","id":8,"method":"tools/call","params":{"name":"${secret}","arguments":{"a":1}}}`,
    ];
    for (const line of lines) await bridge.handleLine(line);
    assert.ok(logged.length > 0);
    assert.ok(!logged.join('\n').includes(secret), logged.join('\n'));
    for (const reply of sent) {
      assert.ok(!JSON.stringify(reply.error ?? {}).includes(secret), JSON.stringify(reply));
    }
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

  it('refuses a batch of more than MAX_BATCH_MESSAGES messages without sending any of them', async () => {
    const { bridge, sent, calls } = bridgeWith(() => assert.fail('nothing is sent'));
    const batch = Array.from({ length: MAX_BATCH_MESSAGES + 1 }, (_, id) => ({ jsonrpc: '2.0', id, method: 'tools/list' }));
    await bridge.handleLine(JSON.stringify(batch));
    assert.equal(calls.length, 0);
    assert.equal(sent.length, 1);
    assert.equal(sent[0].id, null);
    assert.equal(sent[0].error.code, -32600);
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
        { name: 'qx_feedback', annotations: { readOnlyHint: false, idempotentHint: true }, inputSchema: { type: 'object', properties: { summary: { type: 'string' } }, additionalProperties: false } },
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

  it('names the key it chose, and none for a read-only tool or a failure before sending', async () => {
    const { bridge, sent, mcpCalls } = server(() => Promise.reject(new TypeError('fetch failed', { cause: { code: 'ECONNRESET' } })));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' }));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 2, method: 'tools/call', params: { name: 'qx_propose_strategy', arguments: { name: 'x' } } }));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 3, method: 'tools/call', params: { name: 'qx_whoami', arguments: {} } }));
    const [write, read] = sent.slice(1);
    const derived = mcpCalls()[1].headers['Idempotency-Key'];
    assert.match(derived, /^qxb-[A-Za-z0-9_-]{43}$/);
    assert.ok(write.error.message.includes(`"idempotency_key": "${derived}"`), write.error.message);
    assert.equal(write.error.data.idempotency_key, derived);
    assert.ok(!JSON.stringify(read).includes('idempotency_key'));

    const noToken = bridgeWith(() => assert.fail('nothing is sent'), { tokenAnswers: [json({ error: 'invalid_client', error_description: 'no' }, 401)] });
    await noToken.bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 4, method: 'tools/call', params: { name: 'qx_propose_strategy', arguments: {} } }));
    assert.ok(!JSON.stringify(noToken.sent).includes('idempotency_key'), 'a call never sent did not commit');
  });

  it('reuses its last write\'s key for exactly the same call again, members in any order, and a new key for anything else', async () => {
    const { bridge, mcpCalls } = server((call, message) => json({ jsonrpc: '2.0', id: message.id, result: {} }));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' }));
    const lines = [
      '{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"qx_propose_strategy","arguments":{"name":"x","legs":[{"qty":1.50,"side":"buy"},{"side":"sell","qty":2}]}}}',
      '{"params":{"arguments":{"legs":[{"side":"buy","qty":1.50},{"qty":2,"side":"sell"}],"name":"x"},"name":"qx_propose_strategy"},"method":"tools/call","id":3,"jsonrpc":"2.0"}',
      '{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"qx_propose_strategy","arguments":{"name":"x","legs":[{"side":"sell","qty":2},{"side":"buy","qty":1.50}]}}}',
      '{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"qx_propose_strategy","arguments":{"name":"x","legs":[{"qty":1.5,"side":"buy"},{"side":"sell","qty":2}]}}}',
      '{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"qx_propose_strategy","arguments":{"name":"x","legs":[{"qty":1.50,"side":"buy"},{"side":"sell","qty":2}],"idempotency_key":"again"}}}',
      '{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"qx_whoami","arguments":{"b":1,"a":2}}}',
    ];
    for (const line of lines) await bridge.handleLine(line);
    const [first, reordered, legsSwapped, otherNumber, chosen, read] = mcpCalls().slice(1);
    const argumentsText = (call) => /"arguments":(\{.*\}),"name"/.exec(call.body.toString())[1];
    const key = first.headers['Idempotency-Key'];
    assert.match(key, /^qxb-[A-Za-z0-9_-]{43}$/);
    assert.equal(key.length, 47);
    assert.equal(reordered.headers['Idempotency-Key'], key, 'the same call again: member order does not matter');
    assert.equal(argumentsText(reordered), argumentsText(first), 'and the arguments sent are the same bytes');
    assert.equal(argumentsText(first), '{"legs":[{"qty":1.50,"side":"buy"},{"qty":2,"side":"sell"}],"name":"x"}');
    assert.notEqual(legsSwapped.headers['Idempotency-Key'], key, 'array order matters');
    assert.notEqual(otherNumber.headers['Idempotency-Key'], key, 'numbers are compared as written');
    assert.notEqual(otherNumber.headers['Idempotency-Key'], legsSwapped.headers['Idempotency-Key']);
    assert.equal(chosen.headers['Idempotency-Key'], 'again', 'a key of the caller\'s own makes it a new operation');
    assert.equal(argumentsText(chosen), argumentsText(first));
    assert.match(read.headers['Idempotency-Key'], /^[0-9a-f-]{36}$/, 'a read-only tool gets a fresh key');
    assert.equal(argumentsText(read), '{"a":2,"b":1}');
    for (const call of mcpCalls().slice(1)) assertSigned(call);
  });

  it('never replays an earlier write over a later one: A, B, A writes A again, and a retry of A replays it', async () => {
    const { bridge, mcpCalls } = server((call, message) => json({ jsonrpc: '2.0', id: message.id, result: {} }));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' }));
    const write = (id, name) => bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id, method: 'tools/call', params: { name: 'qx_propose_strategy', arguments: { name } } }));
    await write(2, 'A');
    await write(3, 'A');
    await write(4, 'B');
    await write(5, 'A');
    await write(6, 'A');
    const [a1, a1retry, b, a2, a2retry] = mcpCalls().slice(1).map((c) => c.headers['Idempotency-Key']);
    assert.equal(a1retry, a1, 'a retry of A, with nothing in between, replays the first A');
    assert.notEqual(b, a1);
    assert.notEqual(a2, a1, 'A after B is a new write: replaying the first A would leave B in place');
    assert.notEqual(a2, b);
    assert.equal(a2retry, a2, 'and its own retry replays it');
  });

  it('counts only a write that was handed to fetch: A lost, then B cancelled before sending, then a retry of A replays A', async () => {
    let releaseToken;
    let lostA = false;
    const { bridge, sent, mcpCalls, tokens } = bridgeWith((call) => {
      const message = JSON.parse(call.body);
      if (message.method === 'notifications/cancelled') return new Response(null, { status: 202 });
      const { name } = message.params.arguments;
      if (name === 'B') return assert.fail('B was cancelled before it was sent');
      if (!lostA) {
        lostA = true;
        // Committed by Quorix, but the answer never reaches the bridge.
        return Promise.reject(new TypeError('fetch failed', { cause: { code: 'ECONNRESET' } }));
      }
      return json({ jsonrpc: '2.0', id: message.id, result: {} });
    }, { tokenAnswers: [undefined, () => new Promise((resolve) => { releaseToken = () => resolve(json({ access_token: 'qxat.later', expires_in: 900 })); })] });
    const write = (id, name) => bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id, method: 'tools/call', params: { name: 'qx_propose_strategy', arguments: { name } } }));
    await write(2, 'A');
    const lost = mcpCalls()[0].headers['Idempotency-Key'];
    assert.equal(sent[0].error.data.idempotency_key, lost);
    tokens.invalidate('qxat.token-1');
    const b = write(3, 'B');
    await within(waitFor(() => releaseToken, { message: 'B\'s token request' }), 5_000, 'B waits for its token');
    const cancel = bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', method: 'notifications/cancelled', params: { requestId: 3 } }));
    releaseToken();
    await within(Promise.all([b, cancel]), 5_000, 'B is cancelled');
    await write(4, 'A');
    const writes = mcpCalls().filter((c) => JSON.parse(c.body).method === 'tools/call');
    assert.deepEqual(writes.map((c) => JSON.parse(c.body).params.arguments.name), ['A', 'A'], 'B was never sent');
    assert.equal(writes[1].headers['Idempotency-Key'], lost, 'the retry of A replays the A that may have committed');
    assert.deepEqual(sent.map((m) => m.id), [2, 4]);
  });

  it('counts a write that was sent, even if it failed: A, then B lost, then A is a new write', async () => {
    const { bridge, mcpCalls } = bridgeWith((call) => {
      const message = JSON.parse(call.body);
      if (message.params.arguments.name === 'B') return Promise.reject(new TypeError('fetch failed', { cause: { code: 'ECONNRESET' } }));
      return json({ jsonrpc: '2.0', id: message.id, result: {} });
    });
    const write = (id, name) => bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id, method: 'tools/call', params: { name: 'qx_propose_strategy', arguments: { name } } }));
    await write(2, 'A');
    await write(3, 'B');
    await write(4, 'A');
    const [a1, b, a2] = mcpCalls().map((c) => c.headers['Idempotency-Key']);
    assert.notEqual(b, a1);
    assert.notEqual(a2, a1, 'B may have committed, so replaying the first A could leave B in place');
    assert.notEqual(a2, b);
  });

  it('runs writes one at a time, in the order read, while reads and idempotent tools go at once', async () => {
    const held = new Map();
    let inFlight = 0;
    let most = 0;
    const { bridge, sent, mcpCalls } = server((call, message) => {
      const { name } = message.params;
      if (name !== 'qx_propose_strategy' && name !== 'qx_own_key') return json({ jsonrpc: '2.0', id: message.id, result: {} });
      inFlight++;
      most = Math.max(most, inFlight);
      return new Promise((resolve) => held.set(message.id, () => { inFlight--; resolve(json({ jsonrpc: '2.0', id: message.id, result: {} })); }));
    });
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' }));
    const line = (id, name, args = {}) => JSON.stringify({ jsonrpc: '2.0', id, method: 'tools/call', params: { name, arguments: args } });
    const all = [
      bridge.handleLine(line(2, 'qx_propose_strategy', { name: 'A' })),
      bridge.handleLine(line(3, 'qx_own_key', { idempotency_key: 1 })),
      bridge.handleLine(line(4, 'qx_propose_strategy', { name: 'B' })),
      bridge.handleLine(line(5, 'qx_whoami')),
      bridge.handleLine(line(6, 'qx_feedback', { summary: 's' })),
    ];
    await within(waitFor(() => sent.some((m) => m.id === 5) && sent.some((m) => m.id === 6), { message: 'the read and the idempotent call' }), 5_000, 'reads do not wait for writes');
    for (const id of [2, 3, 4]) {
      await within(waitFor(() => held.has(id), { message: `write ${id} to be sent` }), 5_000, `write ${id}`);
      await delay(20);
      assert.equal(inFlight, 1, 'only one write in flight');
      held.get(id)();
    }
    await within(Promise.all(all), 5_000, 'everything answered');
    assert.equal(most, 1);
    const writes = mcpCalls().filter((c) => ['qx_propose_strategy', 'qx_own_key'].includes(JSON.parse(c.body).params?.name));
    assert.deepEqual(writes.map((c) => JSON.parse(c.body).id), [2, 3, 4], 'in the order read');
  });

  it('keeps the queue in order when a queued write is cancelled: the one behind it still waits for the write in flight', async () => {
    let finishA;
    const { bridge, mcpCalls } = bridgeWith((call) => {
      const message = JSON.parse(call.body);
      if (message.method === 'notifications/cancelled') return new Response(null, { status: 202 });
      if (message.id === 2) return new Promise((resolve) => { finishA = () => resolve(json({ jsonrpc: '2.0', id: 2, result: {} })); });
      return json({ jsonrpc: '2.0', id: message.id, result: {} });
    });
    const write = (id, name) => bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id, method: 'tools/call', params: { name: 'qx_propose_strategy', arguments: { name } } }));
    const a = write(2, 'A');
    await within(waitFor(() => finishA, { message: 'A to be sent' }), 5_000, 'A sent');
    const b = write(3, 'B');
    const c = write(4, 'C');
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', method: 'notifications/cancelled', params: { requestId: 3 } }));
    await within(b, 5_000, 'B leaves the queue');
    await delay(50);
    const toolCalls = () => mcpCalls().filter((m) => JSON.parse(m.body).method === 'tools/call').map((m) => JSON.parse(m.body).id);
    assert.deepEqual(toolCalls(), [2], 'C still waits for A');
    finishA();
    await within(Promise.all([a, c]), 5_000, 'A and C answered');
    assert.deepEqual(toolCalls(), [2, 4], 'B was never sent');
  });

  it('gives an unkeyed write next to an identical caller-keyed one the caller\'s key, whichever was read first', async () => {
    for (const order of [['keyed', 'plain'], ['plain', 'keyed']]) {
      const { bridge, mcpCalls } = server((call, message) => json({ jsonrpc: '2.0', id: message.id, result: {} }));
      await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' }));
      const args = { keyed: { name: 'A', idempotency_key: 'mine' }, plain: { name: 'A' } };
      await Promise.all(order.map((kind, index) => bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 2 + index, method: 'tools/call', params: { name: 'qx_propose_strategy', arguments: args[kind] } }))));
      const [first, second] = mcpCalls().slice(1).map((c) => c.headers['Idempotency-Key']);
      if (order[0] === 'keyed') {
        assert.equal(first, 'mine');
        assert.equal(second, 'mine', 'the caller\'s key was the last write sent, so the same call replays it');
      } else {
        assert.match(first, /^qxb-/);
        assert.equal(second, 'mine', 'a caller\'s key is used as given');
      }
    }
  });

  it('chooses a queued write\'s key only once the write before it has finished: A, then B and A read while A\'s stream is open', async () => {
    let finishA;
    let firstA = true;
    const { bridge, sent, mcpCalls } = server((call, message) => {
      const { name } = message.params.arguments ?? {};
      if (name === 'A' && firstA) {
        firstA = false;
        // The answer comes first; the stream stays open until the test closes it.
        const body = new ReadableStream({
          start(controller) {
            controller.enqueue(new TextEncoder().encode(`data: ${JSON.stringify({ jsonrpc: '2.0', id: message.id, result: {} })}\n\n`));
            finishA = () => controller.close();
          },
        });
        return new Response(body, { headers: { 'content-type': 'text/event-stream' } });
      }
      return json({ jsonrpc: '2.0', id: message.id, result: {} });
    });
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' }));
    const write = (id, name) => bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id, method: 'tools/call', params: { name: 'qx_propose_strategy', arguments: { name } } }));
    const a1 = write(2, 'A');
    await within(waitFor(() => sent.some((m) => m.id === 2), { message: 'A\'s answer' }), 5_000, 'A answered');
    const b = write(3, 'B');
    const a2 = write(4, 'A');
    await delay(50);
    assert.equal(mcpCalls().length, 2, 'B and the second A wait while A\'s stream is open');
    finishA();
    await within(Promise.all([a1, b, a2]), 5_000, 'all answered');
    const [keyA1, keyB, keyA2] = mcpCalls().slice(1).map((c) => c.headers['Idempotency-Key']);
    assert.notEqual(keyB, keyA1);
    assert.notEqual(keyA2, keyA1, 'B was sent in between, so the second A is a new write');
    assert.notEqual(keyA2, keyB);
  });

  it('answers a write whose deadline passes in the queue as not sent, and sends it never', async () => {
    const keepAlive = setInterval(() => {}, 1_000);
    try {
      let release;
      const { bridge, sent, mcpCalls } = bridgeWith((call) => {
        const message = JSON.parse(call.body);
        if (message.id === 2) return new Promise((resolve) => { release = () => resolve(json({ jsonrpc: '2.0', id: 2, result: {} })); });
        return assert.fail('the queued write is never sent');
      }, { postTimeoutMs: 300 });
      const write = (id, name) => bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id, method: 'tools/call', params: { name: 'qx_propose_strategy', arguments: { name } } }));
      const first = write(2, 'A');
      const second = write(3, 'B');
      await within(second, 2_000, 'the queued write');
      const answer = sent.find((m) => m.id === 3);
      assert.match(answer.error.message, /Earlier writes did not finish in time, so this write was not sent\./);
      assert.equal(answer.error.data?.idempotency_key, undefined, 'nothing was sent, so no key to repeat');
      release?.();
      await within(first, 2_000, 'the first write');
      assert.equal(mcpCalls().length, 1);
    } finally {
      clearInterval(keepAlive);
    }
  });

  it('keeps a derived key on the 401 resend, and the next identical write replays it', async () => {
    let refused = false;
    const { bridge, mcpCalls } = bridgeWith((call) => {
      const message = JSON.parse(call.body);
      if (!refused) {
        refused = true;
        return new Response(null, { status: 401, headers: { 'www-authenticate': 'Bearer' } });
      }
      return json({ jsonrpc: '2.0', id: message.id, result: {} });
    });
    const write = (id) => bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id, method: 'tools/call', params: { name: 'qx_propose_strategy', arguments: { name: 'A' } } }));
    await write(2);
    await write(3);
    const keys = mcpCalls().map((c) => c.headers['Idempotency-Key']);
    assert.equal(keys.length, 3);
    assert.equal(new Set(keys).size, 1, 'the resend and the repeat use the first key');
    assert.notEqual(mcpCalls()[0].headers.Authorization, mcpCalls()[1].headers.Authorization);
  });

  it('counts a write under the caller\'s key as the last write, in both directions', async () => {
    const { bridge, mcpCalls } = server((call, message) => json({ jsonrpc: '2.0', id: message.id, result: {} }));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' }));
    const write = (id, args) => bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id, method: 'tools/call', params: { name: 'qx_propose_strategy', arguments: args } }));
    await write(2, { name: 'A' });
    await write(3, { name: 'B', idempotency_key: 'mine' });
    await write(4, { name: 'A' });
    await write(5, { name: 'A', idempotency_key: 'chosen' });
    await write(6, { name: 'A' });
    const [a1, b, a2, chosen, again] = mcpCalls().slice(1).map((c) => c.headers['Idempotency-Key']);
    assert.equal(b, 'mine');
    assert.notEqual(a2, a1, 'B under its own key came in between');
    assert.equal(chosen, 'chosen');
    assert.equal(again, 'chosen', 'the same call again without the key repeats the keyed one');
  });

  it('forgets its last write with the process: a new bridge gives the same call a new key', async () => {
    const answer = (call, message) => json({ jsonrpc: '2.0', id: message.id, result: {} });
    const keys = [];
    for (let run = 0; run < 2; run++) {
      const { bridge, mcpCalls } = server(answer);
      await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 2, method: 'tools/call', params: { name: 'qx_propose_strategy', arguments: { name: 'A' } } }));
      keys.push(mcpCalls()[0].headers['Idempotency-Key']);
    }
    assert.notEqual(keys[0], keys[1], 'a key from before a restart could replay over writes made since');
  });

  it('gives a tool marked idempotentHint no operation key: no argument offered, a fresh key, no key in its errors', async () => {
    const { bridge, sent, mcpCalls } = server((call, message) => (message.params.arguments.summary === 'down'
      ? Promise.reject(new TypeError('fetch failed', { cause: { code: 'ECONNRESET' } }))
      : json({ jsonrpc: '2.0', id: message.id, result: {} })));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' }));
    const feedback = sent[0].result.tools.find((t) => t.name === 'qx_feedback');
    assert.equal(feedback.inputSchema.properties[IDEMPOTENCY_ARGUMENT], undefined);
    for (const id of [2, 3]) {
      await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id, method: 'tools/call', params: { name: 'qx_feedback', arguments: { summary: 'same' } } }));
    }
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 4, method: 'tools/call', params: { name: 'qx_feedback', arguments: { summary: 'down' } } }));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 5, method: 'tools/call', params: { name: 'qx_feedback', arguments: { summary: 's', idempotency_key: 'k' } } }));
    const [first, second, , keyed] = mcpCalls().slice(1);
    assert.match(first.headers['Idempotency-Key'], /^[0-9a-f-]{36}$/);
    assert.notEqual(second.headers['Idempotency-Key'], first.headers['Idempotency-Key'], 'the server ignores it; nothing is promised by it');
    const failed = sent.find((m) => m.id === 4);
    assert.ok(!JSON.stringify(failed).includes('idempotency_key'), 'no key is named where none is honoured');
    assert.deepEqual(JSON.parse(keyed.body).params.arguments, { summary: 's', idempotency_key: 'k' }, 'an argument it was never offered goes to the server, which refuses it');
    assert.notEqual(keyed.headers['Idempotency-Key'], 'k');
  });

  it('gives a tool that reads and writes a key only when a call has an action: its retry replays, reads stay unkeyed and unqueued', async () => {
    const shape = (properties, required) => ({ type: 'object', properties, required, additionalProperties: false });
    const markets = {
      name: 'qx_markets',
      annotations: { readOnlyHint: false, idempotentHint: false },
      inputSchema: {
        type: 'object',
        oneOf: [shape({ market: { type: 'string' } }, []), shape({ action: { enum: ['propose_instrument'] }, instrument: shape({ symbol: { type: 'string' } }, ['symbol']) }, ['action', 'instrument'])],
      },
    };
    // Every call takes an action, so the tool is an ordinary write.
    const update = { name: 'qx_update_thesis', annotations: { readOnlyHint: false }, inputSchema: { type: 'object', properties: { action: { type: 'string' } }, required: ['action'] } };
    const before = structuredClone(markets.inputSchema);
    let finishWrite;
    const { bridge, sent, mcpCalls } = bridgeWith((call) => {
      const message = JSON.parse(call.body);
      if (message.method === 'tools/list') return json({ jsonrpc: '2.0', id: message.id, result: { tools: [markets, update] } });
      if (message.id === 2) return Promise.reject(new TypeError('fetch failed', { cause: { code: 'ECONNRESET' } }));
      if (message.id === 7) return new Promise((resolve) => { finishWrite = () => resolve(json({ jsonrpc: '2.0', id: 7, result: {} })); });
      return json({ jsonrpc: '2.0', id: message.id, result: {} });
    });
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' }));
    const call = (id, args) => bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id, method: 'tools/call', params: { name: 'qx_markets', arguments: args } }));
    const propose = (symbol, key) => ({ action: 'propose_instrument', instrument: { symbol }, ...key });

    const [read, write] = sent[0].result.tools[0].inputSchema.oneOf;
    assert.deepEqual(read, before.oneOf[0], 'the shape that reads is as the server sent it');
    assert.equal(sent[0].result.tools[0].inputSchema.properties, undefined);
    assert.equal(write.properties[IDEMPOTENCY_ARGUMENT].type, 'string');
    assert.equal(write.properties.instrument.properties[IDEMPOTENCY_ARGUMENT], undefined);
    assert.equal(sent[0].result.tools[1].inputSchema.properties[IDEMPOTENCY_ARGUMENT].type, 'string');

    await call(2, propose('BHP'));
    await call(3, { market: 'ASX' });
    await call(4, propose('BHP'));
    await call(5, propose('CSL', { idempotency_key: 'mine' }));
    await call(6, { market: 'ASX' });
    const calls = mcpCalls().slice(1);
    const keys = calls.map((c) => c.headers['Idempotency-Key']);
    assert.match(keys[0], /^qxb-/);
    assert.equal(keys[2], keys[0], 'the retry reuses the key, whatever was read in between');
    assert.ok(sent.find((m) => m.id === 2).error.message.includes(keys[0]), 'the lost answer names its key');
    assert.equal(keys[3], 'mine');
    assert.deepEqual(JSON.parse(calls[3].body).params.arguments, propose('CSL'));
    for (const index of [1, 4]) {
      assert.match(keys[index], /^[0-9a-f-]{36}$/, 'a read gets a fresh key, which the server ignores');
    }

    const pending = call(7, propose('WES'));
    await within(waitFor(() => finishWrite, { message: 'the write to be sent' }), 5_000, 'the write');
    await within(call(8, { market: 'ASX' }), 5_000, 'a read does not wait for the write');
    finishWrite();
    await within(pending, 5_000, 'the write to finish');
  });

  it('treats a tool not listed yet as one that may write', async () => {
    const { bridge, mcpCalls } = server((call, message) => json({ jsonrpc: '2.0', id: message.id, result: {} }));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 2, method: 'tools/call', params: { name: 'qx_whoami' } }));
    assert.match(mcpCalls()[0].headers['Idempotency-Key'], /^qxb-[A-Za-z0-9_-]{43}$/);
  });

  it('quotes the key in its advice as JSON, whatever characters it holds', async () => {
    const key = 'say "hi" \\ ok';
    const { bridge, sent } = server((call, message) => (message.params.arguments.name === 'tool'
      ? json({ jsonrpc: '2.0', id: message.id, result: { content: [], isError: true } })
      : Promise.reject(new TypeError('fetch failed', { cause: { code: 'ECONNRESET' } }))));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' }));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 2, method: 'tools/call', params: { name: 'qx_propose_strategy', arguments: { name: 'net', idempotency_key: key } } }));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 3, method: 'tools/call', params: { name: 'qx_propose_strategy', arguments: { name: 'tool', idempotency_key: key } } }));
    const quoted = `"idempotency_key": ${JSON.stringify(key)}`;
    assert.ok(sent[1].error.message.includes(quoted), sent[1].error.message);
    assert.ok(sent[2].result.content[0].text.includes(quoted), sent[2].result.content[0].text);
    assert.equal(sent[2].result._meta['markets.quorix/idempotency_key'], key);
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
// Canonical JSON and malformed input
// ------------------------------------------------------------------------------------------------------

describe('canonicalJson', () => {
  it('sorts members recursively, keeps array order and every number token as written', () => {
    const value = parseJson('{"b":[{"z":1,"y":[3,1]},2],"a":{"d":12345678901234567890,"c":1.10e2},"\u00e9":-0,"10":true,"2":null,"__proto__":"kept"}');
    assert.equal(canonicalJson(value), '{"10":true,"2":null,"__proto__":"kept","a":{"c":1.10e2,"d":12345678901234567890},"b":[{"y":[3,1],"z":1},2],"\u00e9":-0}');
    assert.equal(canonicalJson(parseJson('"x\\u2028"')), JSON.stringify('x\u2028'));
    assert.equal(canonicalJson({ a: undefined, b: [undefined, 1] }), '{"b":[null,1]}');
  });

  it('fingerprints the same call the same however it is written, and other arguments otherwise', () => {
    assert.equal(callFingerprint('t', parseJson('{"a":1,"b":{"c":2,"d":3}}')), callFingerprint('t', parseJson('{"b":{"d":3,"c":2},"a":1}')));
    assert.notEqual(callFingerprint('t', { a: 1 }), callFingerprint('u', { a: 1 }));
    assert.notEqual(callFingerprint('t', parseJson('{"a":1}')), callFingerprint('t', parseJson('{"a":1.0}')));
    assert.equal(callFingerprint('t', undefined), callFingerprint('t', {}), 'absent arguments are {} to the server');
  });
});

describe('Bridge malformed input', () => {
  const malformed = [
    ['{"jsonrpc":"2.0","id":1,"method":5}', 1],
    ['{"jsonrpc":"2.0","id":1,"method":""}', 1],
    ['{"jsonrpc":"2.0","id":1,"method":{"toString":"x"}}', 1],
    ['{"jsonrpc":"2.0","id":null,"method":"tools/list"}', null],
    ['{"jsonrpc":"2.0","id":{"a":1},"method":"tools/list"}', null],
    ['{"jsonrpc":"2.0","id":true,"method":"tools/list"}', null],
    ['{"jsonrpc":"2.0","id":[1],"method":"tools/list"}', null],
    ['{"jsonrpc":"2.0","id":"p","method":"tools/list","params":"x"}', 'p'],
    ['{"jsonrpc":"2.0","id":"p","method":"tools/list","params":5}', 'p'],
    ['{"jsonrpc":"2.0","id":"p","method":"tools/list","params":null}', 'p'],
    ['{"id":2,"method":"tools/list"}', 2],
    ['{"jsonrpc":"1.0","id":2,"method":"tools/list"}', 2],
    ['{"jsonrpc":"2.0","id":3,"result":{},"error":{"code":1,"message":"m"}}', 3],
    ['{"jsonrpc":"2.0","id":3}', 3],
    ['{"jsonrpc":"2.0","id":{},"result":{}}', null],
    ['{"jsonrpc":"2.0","id":null,"result":{}}', null],
    ['{"jsonrpc":"2.0","id":4,"error":"bad"}', 4],
    ['{"jsonrpc":"2.0","id":4,"error":{}}', 4],
    ['{"jsonrpc":"2.0","id":4,"error":{"code":"1","message":"m"}}', 4],
    ['{"jsonrpc":"2.0","id":4,"error":{"code":1.5,"message":"m"}}', 4],
    ['{"jsonrpc":"2.0","id":4,"error":{"code":15e-1,"message":"m"}}', 4],
    ['{"jsonrpc":"2.0","id":4,"error":{"code":null,"message":"m"}}', 4],
    ['{"jsonrpc":"2.0","id":4,"error":{"code":1}}', 4],
    ['{"jsonrpc":"2.0","id":4,"error":{"code":1,"message":7}}', 4],
    ['{"jsonrpc":"2.0","id":4,"error":{"code":1,"message":null}}', 4],
    ['"text"', null],
    ['7', null],
    ['null', null],
  ];

  it('refuses a malformed envelope with -32600 before logging it as a request or sending anything', async () => {
    const logged = [];
    const sent = [];
    const fake = fakeFetch(() => assert.fail('nothing is sent'));
    const creds = credentials();
    const log = { info() {}, warn: (text) => logged.push(text), debug: (text) => logged.push(text) };
    const bridge = new Bridge({ credentials: creds, tokens: new TokenSource(creds, { fetchImpl: fake.fetchImpl }), send: (m) => sent.push(JSON.parse(JSON.stringify(m))), log, fetchImpl: fake.fetchImpl });
    for (const [line] of malformed) await bridge.handleLine(line);
    assert.equal(fake.calls.length, 0, 'no token is taken and nothing is sent');
    assert.deepEqual(sent.map((m) => m.error.code), malformed.map(() => -32600));
    assert.deepEqual(sent.map((m) => m.id), malformed.map(([, id]) => id), 'the id is echoed only when it is a valid one');
    for (const reply of sent) assert.equal(reply.jsonrpc, '2.0');
    assert.ok(logged.every((text) => text.startsWith('refused a malformed message')), logged.join('\n'));
    assert.equal(envelopeProblem({ jsonrpc: '2.0', id: 1, method: 'tools/list', params: [] }), undefined, 'params may be an array');
    assert.equal(envelopeProblem({ jsonrpc: '2.0', id: null, error: { code: -32700, message: 'x' } }), undefined, 'an error may answer an unknown id');
    for (const code of ['-32700', '-32700.0', '-3.27e4', '0', '0.0', '-0', '1E2']) {
      const line = `{"jsonrpc":"2.0","id":4,"error":{"code":${code},"message":""}}`;
      assert.equal(envelopeProblem(parseJson(line)), undefined, `${code} is an integer`);
      assert.equal(envelopeProblem(JSON.parse(line)), undefined, `${code} is an integer, as a plain number too`);
    }
    for (const code of ['1.5', '15e-1', '-0.1', '1e-400']) {
      assert.match(envelopeProblem(parseJson(`{"jsonrpc":"2.0","id":4,"error":{"code":${code},"message":""}}`)), /integer "code"/, code);
    }
  });

  it('refuses a tools/call without a string name or with arguments that are not an object, before sending', async () => {
    const { bridge, sent, calls } = bridgeWith(() => assert.fail('nothing is sent'));
    const params = [[], { name: 5 }, { arguments: {} }, { name: 't', arguments: [] }, { name: 't', arguments: 'x' }, { name: 't', arguments: null }];
    for (const [index, p] of params.entries()) {
      await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: index, method: 'tools/call', params: p }));
    }
    assert.equal(calls.length, 0);
    assert.deepEqual(sent.map((m) => m.error.code), params.map(() => -32602));
    assert.ok(!JSON.stringify(sent).includes('idempotency_key'), 'nothing was sent, so no key is named');
  });

  it('refuses a message nested too deeply to read, without sending it or failing', async () => {
    const { bridge, sent, calls } = bridgeWith(() => assert.fail('nothing is sent'));
    const depth = 200_000;
    await bridge.handleLine(`{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{"a":${'['.repeat(depth)}${']'.repeat(depth)}}}`);
    assert.equal(calls.length, 0);
    assert.deepEqual(sent.map((m) => [m.id, m.error.code]), [[null, -32700]]);
  });

  it('refuses a repeated member name before signing: -32602 inside tool arguments, -32600 elsewhere', async () => {
    const { bridge, sent, calls, mcpCalls } = bridgeWith((call) => json({ jsonrpc: '2.0', id: JSON.parse(call.body).id, result: {} }));
    const lines = [
      '{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"qx_propose_strategy","arguments":{"qty":1,"qty":100}}}',
      '{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"qx_propose_strategy","arguments":{"legs":[{"side":"buy","s\\u0069de":"sell"}]}}}',
      '{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"qx_whoami","name":"qx_propose_strategy","arguments":{}}}',
      '{"jsonrpc":"2.0","id":4,"method":"tools/list","method":"tools/call","params":{}}',
      '{"jsonrpc":"2.0","id":5,"id":6,"method":"tools/list"}',
    ];
    for (const line of lines) await bridge.handleLine(line);
    assert.equal(calls.length, 0, 'no token is taken and nothing is signed');
    assert.deepEqual(sent.map((m) => [m.id, m.error.code]), [[1, -32602], [2, -32602], [3, -32600], [4, -32600], [null, -32600]]);
    assert.match(sent[0].error.message, /repeats a member name \(at depth 3, inside the tool arguments\)/);
    assert.match(sent[1].error.message, /at depth 5/, 'names compare after escapes are decoded');

    // In a batch only the message with the repeat is refused.
    await bridge.handleLine('[{"jsonrpc":"2.0","id":7,"method":"tools/list"},{"jsonrpc":"2.0","id":8,"method":"tools/list","params":{"a":1,"a":2}}]');
    assert.equal(mcpCalls().length, 1);
    assert.deepEqual(sent.at(-1).map((m) => [m.id, m.error?.code]).sort(), [[7, undefined], [8, -32600]]);
    assert.equal(duplicateMembers('{"a":{"x":1},"b":{"x":[{"x":1}]},"s":"\\"a\\":"}').size, 0, 'the same name in different objects is fine');
    const summary = duplicateMembers('[{"id":1},{"id":1,"id":2,"params":{"arguments":{"a":1,"a":2},"b":[{"c":1,"c":2}]}},{"params":{"arguments":{"x":{"y":1,"y":2}}}}]');
    assert.deepEqual([...summary], [
      [1, { depth: 1, id: true, outsideArguments: true }],
      [2, { depth: 4, id: false, outsideArguments: false }],
    ]);
  });

  it('refuses a message with very many repeated names in bounded memory, and answers it', async () => {
    const { bridge, sent, calls } = bridgeWith(() => assert.fail('nothing is sent'));
    // About 200,000 repeats, each 200 levels deep: far more than a spread into Math.min accepts.
    const open = '{"a":'.repeat(200);
    const close = '}'.repeat(200);
    const repeats = Array.from({ length: 200_000 }, () => '"k":1').join(',');
    const line = `{"jsonrpc":"2.0","id":9,"method":"tools/call","params":{"name":"t","arguments":${open}{${repeats}}${close}}}`;
    assert.ok(Buffer.byteLength(line) < MAX_LINE_BYTES * 1.5);
    const summary = duplicateMembers(line);
    assert.deepEqual([...summary], [[0, { depth: 203, id: false, outsideArguments: false }]]);
    await within(bridge.handleLine(line), 10_000, 'the refusal');
    assert.equal(calls.length, 0);
    assert.deepEqual(sent.map((m) => [m.id, m.error.code]), [[9, -32602]]);
  });

  it('answers a line it fails to handle with a fixed internal error instead of leaving it unanswered', async () => {
    const logged = [];
    const sent = [];
    const fake = fakeFetch(() => assert.fail('nothing is sent'));
    const creds = credentials();
    let first = true;
    const send = (m) => {
      if (first) {
        first = false;
        throw new Error('SECRETVALUE');
      }
      sent.push(m);
    };
    const bridge = new Bridge({ credentials: creds, tokens: new TokenSource(creds, { fetchImpl: fake.fetchImpl }), send, log: { ...silent, warn: (t) => logged.push(t) }, fetchImpl: fake.fetchImpl });
    await bridge.handleLine('not json');
    assert.deepEqual(sent, [{ jsonrpc: '2.0', id: null, error: { code: -32603, message: 'The bridge failed to handle a line; nothing more was sent for it.' } }]);
    assert.ok(!logged.join('\n').includes('SECRETVALUE'));
  });

  it('refuses a _meta revision that cannot be a header value, before sending', async () => {
    const { bridge, sent, calls } = bridgeWith(() => assert.fail('nothing is sent'));
    for (const version of ['2026-07-28\r\nX-Injected: 1', '', 5, 'a b']) {
      await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list', params: { _meta: { 'io.modelcontextprotocol/protocolVersion': version } } }));
    }
    assert.equal(calls.length, 0);
    assert.deepEqual(sent.map((m) => m.error.code), [-32602, -32602, -32602, -32602]);
  });

  it('drops server events that are not messages, and still delivers the answer', async () => {
    const answer = { jsonrpc: '2.0', id: 5, result: { ok: true } };
    const { bridge, sent } = bridgeWith(() => sse(`data: "text"\n\ndata: 7\n\ndata: null\n\ndata: ${JSON.stringify(answer)}\n\n`));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 5, method: 'tools/list' }));
    assert.deepEqual(sent, [answer]);
  });

  it('keeps the key on a write tool\'s answer whose error is not an object', async () => {
    const { bridge, sent } = bridgeWith((call) => json({ jsonrpc: '2.0', id: JSON.parse(call.body).id, error: 'broken' }));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 6, method: 'tools/call', params: { name: 'qx_propose_strategy', arguments: { idempotency_key: 'op-6' } } }));
    assert.equal(sent[0].error.data.idempotency_key, 'op-6');
    assert.match(sent[0].error.message, /"idempotency_key": "op-6"/);
  });

  it('describes anything thrown without throwing itself', () => {
    const hostile = { get message() { throw new Error('no'); }, toString() { throw new Error('no'); } };
    assert.equal(describeError(new OwnError('boom')), 'boom', 'the bridge\'s own text is repeated');
    assert.equal(describeError(new Error('Unexpected token, "qxat.secret" is not valid JSON')), 'unexpected Error', 'any other text is not');
    assert.equal(describeError(new TypeError('Headers.append: "a\\r\\nb" is an invalid header value.')), 'unexpected TypeError');
    assert.equal(describeError(undefined), 'unexpected undefined');
    assert.equal(describeError(Object.create(null)), 'unexpected object');
    assert.equal(describeError(hostile), 'unexpected object');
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

/** A local Quorix for the script: a token, 405 on GET, and `answer(message)` for every POST to /mcp. */
async function localQuorix(answer, { stallToken = false, tokenDelayMs = 0, route = undefined } = {}) {
  const seen = [];
  const revoked = [];
  const server = http.createServer((req, res) => {
    let body = '';
    req.on('data', (d) => { body += d; });
    req.on('end', () => {
      seen.push({ method: req.method, url: req.url, headers: req.headers });
      if (route?.(req, body, res)) {
        return;
      }
      if (req.url === '/v1/oauth/token') {
        if (stallToken) return; // never answers
        setTimeout(() => {
          res.writeHead(200, { 'content-type': 'application/json' });
          res.end(JSON.stringify({ access_token: 'qxat.secret-token', token_type: 'Bearer', expires_in: 900 }));
        }, tokenDelayMs);
      } else if (req.url === '/v1/oauth/revoke') {
        revoked.push(new URLSearchParams(body));
        res.writeHead(200).end();
      } else if (req.method === 'GET') {
        res.writeHead(405).end();
      } else {
        answer(JSON.parse(body), res);
      }
    });
  });
  await new Promise((resolve) => server.listen(0, '127.0.0.1', resolve));
  const env = { QUORIX_API: `http://127.0.0.1:${server.address().port}`, QUORIX_AGENT_ID: 'ag_0000000000000', QUORIX_AGENT_KEY: vector.private_key };
  return { seen, revoked, env, close: () => new Promise((resolve) => { server.closeAllConnections(); server.close(resolve); }) };
}

describe('the script', () => {
  it('prints its version', async () => {
    const { code, stdout } = await run(['--version'], {});
    assert.equal(code, 0);
    assert.match(stdout, /^\d+\.\d+\.\d+\n$/);
  });

  it('refuses a missing key or plain http to a remote host before contacting anything, and exits 2 when stdin closes', async () => {
    const missing = await run([], { QUORIX_AGENT_ID: 'ag_0000000000000' }, '');
    assert.equal(missing.code, 2);
    assert.equal(missing.stdout, '', 'no request was read, so nothing is answered');
    assert.match(missing.stderr, /QUORIX_AGENT_KEY_FILE/);
    const insecure = await run([], { QUORIX_API: 'http://example.com', QUORIX_AGENT_ID: 'ag_0000000000000', QUORIX_AGENT_KEY: vector.private_key }, '');
    assert.equal(insecure.code, 2);
    assert.match(insecure.stderr, /https/);
    assert.ok(!insecure.stderr.includes(vector.private_key));
    for (const agentId of ['ag_SECRETVALUE', 'ag_0000000000000SECRETVALUE', '0000000000000\nSECRETVALUE']) {
      const bad = await run([], { QUORIX_AGENT_ID: agentId, QUORIX_AGENT_KEY: vector.private_key }, '');
      assert.equal(bad.code, 2);
      assert.equal(bad.stdout, '');
      assert.match(bad.stderr, /Set QUORIX_AGENT_ID \(or --agent-id\) to the ag_\.\.\. agent ID that registration returned\./);
      assert.ok(!bad.stderr.includes('SECRETVALUE'), 'the rejected value is never echoed');
    }
  });

  it('answers a host that started it misconfigured with the configuration error until stdin closes, never echoing a value', async () => {
    const lines = [
      { jsonrpc: '2.0', id: 1, method: 'initialize', params: { protocolVersion: '2025-11-25', capabilities: {}, clientInfo: { name: 'host', version: '1' } } },
      { jsonrpc: '2.0', method: 'notifications/initialized' },
      { jsonrpc: '2.0', id: 2, method: 'tools/list' },
    ].map((m) => `${JSON.stringify(m)}\n`).join('');
    const cases = [
      { args: [], env: { QUORIX_AGENT_KEY: vector.private_key }, setting: /Set QUORIX_AGENT_ID \(or --agent-id\)/ },
      { args: [], env: { QUORIX_AGENT_ID: 'ag_SECRETVALUE', QUORIX_AGENT_KEY: vector.private_key }, setting: /Set QUORIX_AGENT_ID \(or --agent-id\)/ },
      { args: [], env: { QUORIX_AGENT_ID: 'ag_0000000000000' }, setting: /Set QUORIX_AGENT_KEY_FILE \(or --key-file\)/ },
      { args: [], env: { QUORIX_AGENT_ID: 'ag_0000000000000', QUORIX_AGENT_KEY: 'SECRETVALUE' }, setting: /The agent key must be an Ed25519 private key/ },
      { args: [], env: { QUORIX_API: 'http://SECRETVALUE.example', QUORIX_AGENT_ID: 'ag_0000000000000', QUORIX_AGENT_KEY: vector.private_key }, setting: /QUORIX_API must use https/ },
      { args: ['--key-file', '/nonexistent/SECRETVALUE.pem'], env: { QUORIX_AGENT_ID: 'ag_0000000000000' }, setting: /Cannot read the key file \(QUORIX_AGENT_KEY_FILE or --key-file\): ENOENT/ },
      { args: ['--agent-key=SECRETVALUE'], env: {}, setting: /An argument is not one the bridge knows/ },
    ];
    for (const { args, env, setting } of cases) {
      const { code, stdout, stderr } = await run(args, env, lines);
      assert.equal(code, 2, stderr);
      const answers = stdout.trim().split('\n').map((line) => JSON.parse(line));
      assert.deepEqual(answers.map((m) => m.id), [1, 2], stdout);
      for (const answer of answers) {
        assert.equal(answer.error.code, CONFIGURATION_ERROR);
        assert.match(answer.error.message, setting);
      }
      assert.match(stderr, setting);
      assert.ok(!stdout.includes('SECRETVALUE') && !stderr.includes('SECRETVALUE'), 'the rejected value is never echoed');
      assert.ok(!stdout.includes(vector.private_key) && !stderr.includes(vector.private_key));
    }
  });

  it('keeps --check and --ack-rules failing fast on a configuration error, with nothing on stdout', async () => {
    for (const mode of ['--check', '--ack-rules']) {
      const { code, stdout, stderr } = await run([mode], { QUORIX_AGENT_ID: 'ag_0000000000000' }, '{"jsonrpc":"2.0","id":1,"method":"ping"}\n');
      assert.equal(code, 2, mode);
      assert.equal(stdout, '', mode);
      assert.match(stderr, /QUORIX_AGENT_KEY_FILE/);
    }
    const unknown = await run(['--check', '--bogus'], {}, '');
    assert.equal(unknown.code, 2);
    assert.equal(unknown.stdout, '');
    // A mode after an option that lacks its value is still that mode: it fails at once rather than serving stdin.
    for (const args of [['--api', '--check'], ['--key-file', '--ack-rules'], ['--api', '-h'], ['--key-file', '-h'], ['--agent-id', '-h']]) {
      const swallowed = await run(args, { QUORIX_AGENT_ID: 'ag_0000000000000' }, '{"jsonrpc":"2.0","id":1,"method":"ping"}\n');
      assert.equal(swallowed.code, 2, args.join(' '));
      assert.equal(swallowed.stdout, '', args.join(' '));
      assert.match(swallowed.stderr, /needs a value/, args.join(' '));
    }
  });

  it('stops reading a host that does not read its configuration errors, and answers everything once it does', async () => {
    // Each answer is a few hundred bytes, so 100,000 of them are well past the 16 MiB the bridge lets queue. Where
    // Node writes stdout pipes synchronously (Linux) the bridge blocks on its own; the bound is what holds it where
    // they are asynchronous (macOS). Either way the host's input waits and every answer arrives in the end.
    const count = 100_000;
    const child = spawn(process.execPath, [script], { env: { PATH: process.env.PATH }, stdio: ['pipe', 'pipe', 'pipe'] });
    child.stderr.resume();
    child.stdout.pause();
    const exited = new Promise((resolve) => child.on('close', (code) => resolve(code)));
    const input = Array.from({ length: count }, (_, id) => `{"jsonrpc":"2.0","id":${id},"method":"ping"}\n`).join('');
    child.stdin.write(input);
    // Wait until the bridge has stopped taking input: what we wrote stays queued on our side.
    let unread = 0;
    for (let i = 0; i < 100; i++) {
      await new Promise((resolve) => setTimeout(resolve, 50));
      const now = child.stdin.writableLength;
      if (now > 0 && now === unread) {
        break;
      }
      unread = now;
    }
    assert.ok(child.stdin.writableLength > 0, 'the bridge stopped reading while its answers were not read');
    let answers = 0;
    let tail = '';
    child.stdout.on('data', (chunk) => {
      const text = tail + chunk;
      const parts = text.split('\n');
      tail = parts.pop();
      answers += parts.length;
    });
    child.stdout.resume();
    child.stdin.end();
    assert.equal(await exited, 2);
    assert.equal(answers, count);
  });

  it('answers every request read before stdin closed, and writes every answer out before it exits', async () => {
    // 48 answers of 8 KiB each are far more than a pipe holds: they are still queued when the last arrives.
    const quorix = await localQuorix((message, res) => setTimeout(() => {
      res.writeHead(200, { 'content-type': 'application/json' });
      res.end(JSON.stringify({ jsonrpc: '2.0', id: message.id, result: { content: [{ type: 'text', text: 'x'.repeat(8192) }] } }));
    }, 100));
    try {
      const child = spawn(process.execPath, [script], { env: { PATH: process.env.PATH, ...quorix.env }, stdio: ['pipe', 'pipe', 'pipe'] });
      let stdout = '';
      let stderr = '';
      child.stderr.on('data', (d) => { stderr += d; });
      child.stdout.on('data', (d) => { stdout += d; });
      child.stdout.pause();
      const exited = new Promise((resolve) => child.on('close', (code) => resolve(code)));
      const requests = Array.from({ length: 48 }, (_, id) => JSON.stringify({ jsonrpc: '2.0', id, method: 'tools/call', params: { name: 'qx_whoami', arguments: {} } }));
      child.stdin.end(`${requests.join('\n')}\n`);
      // The host reads nothing until well after every answer has arrived.
      await delay(1_000);
      child.stdout.resume();
      assert.equal(await exited, 0, stderr);
      const answers = stdout.trimEnd().split('\n').map((line) => JSON.parse(line));
      assert.deepEqual(answers.map((a) => a.id).sort((a, b) => a - b), Array.from({ length: 48 }, (_, id) => id));
      for (const answer of answers) assert.equal(answer.result.content[0].text.length, 8192);
    } finally {
      await quorix.close();
    }
  });

  it('refuses a line longer than MAX_LINE_BYTES with -32600, logs nothing of it, and answers the next line', async () => {
    const quorix = await localQuorix((message, res) => {
      res.writeHead(200, { 'content-type': 'application/json' });
      res.end(JSON.stringify({ jsonrpc: '2.0', id: message.id, result: { tools: [] } }));
    });
    try {
      const huge = JSON.stringify({ jsonrpc: '2.0', id: 'SECRETVALUE', method: 'tools/call', params: { name: 'qx_whoami', arguments: { pad: 'S'.repeat(MAX_LINE_BYTES) } } });
      const valid = JSON.stringify({ jsonrpc: '2.0', id: 7, method: 'tools/list' });
      const result = await run([], quorix.env, `${huge}\n${valid}\n`);
      assert.equal(result.code, 0, result.stderr);
      const answers = result.stdout.trimEnd().split('\n').map((line) => JSON.parse(line));
      assert.deepEqual(answers.map((a) => a.id), [null, 7]);
      assert.equal(answers[0].error.code, -32600);
      assert.match(answers[0].error.message, /at most 1048576 bytes; this line was discarded/);
      assert.deepEqual(answers[1].result, { tools: [] });
      assert.ok(!result.stdout.includes('SECRETVALUE') && !result.stderr.includes('SECRETVALUE'), 'nothing of the line is repeated');
      assert.equal(quorix.seen.filter((s) => s.url === '/mcp').length, 1, 'only the valid line was relayed');
    } finally {
      await quorix.close();
    }
  });

  it('relays at most 16 requests at once, reading stdin on as they finish', async () => {
    const held = [];
    const quorix = await localQuorix((message, res) => held.push(() => {
      res.writeHead(200, { 'content-type': 'application/json' });
      res.end(JSON.stringify({ jsonrpc: '2.0', id: message.id, result: {} }));
    }));
    try {
      const child = spawn(process.execPath, [script], { env: { PATH: process.env.PATH, ...quorix.env }, stdio: ['pipe', 'pipe', 'pipe'] });
      let stdout = '';
      child.stdout.on('data', (d) => { stdout += d; });
      const exited = new Promise((resolve) => child.on('close', (code) => resolve(code)));
      const requests = Array.from({ length: 40 }, (_, id) => JSON.stringify({ jsonrpc: '2.0', id, method: 'tools/list' }));
      child.stdin.end(`${requests.join('\n')}\n`);
      const relayed = () => quorix.seen.filter((s) => s.url === '/mcp').length;
      await waitFor(() => relayed() >= MAX_REQUESTS_IN_FLIGHT, { timeout: 10_000, message: '16 requests to reach Quorix' });
      await delay(300);
      assert.equal(relayed(), MAX_REQUESTS_IN_FLIGHT, 'no more than 16 requests in flight');
      held.shift()();
      await waitFor(() => relayed() === MAX_REQUESTS_IN_FLIGHT + 1, { message: 'the next request once one finished' });
      await delay(100);
      assert.equal(relayed(), MAX_REQUESTS_IN_FLIGHT + 1);
      while (relayed() < 40 || held.length > 0) {
        held.splice(0).forEach((answer) => answer());
        await delay(20);
      }
      assert.equal(await within(exited, 10_000, 'the bridge to exit'), 0);
      assert.equal(stdout.trimEnd().split('\n').length, 40, 'every request answered');
    } finally {
      await quorix.close();
    }
  });

  it('still reads and relays the host\'s answer to a server request while requests wait for places', async () => {
    const held = [];
    const quorix = await localQuorix((message, res) => {
      if (!Object.hasOwn(message, 'method')) {
        res.writeHead(202).end();
        return;
      }
      held.push(() => {
        res.writeHead(200, { 'content-type': 'application/json' });
        res.end(JSON.stringify({ jsonrpc: '2.0', id: message.id, result: {} }));
      });
    });
    let child;
    try {
      child = spawn(process.execPath, [script], { env: { PATH: process.env.PATH, ...quorix.env }, stdio: ['pipe', 'pipe', 'pipe'] });
      child.stdout.on('data', () => {});
      const exited = new Promise((resolve) => child.on('close', (code) => resolve(code)));
      const posts = () => quorix.seen.filter((s) => s.url === '/mcp');
      child.stdin.write(`${Array.from({ length: MAX_REQUESTS_IN_FLIGHT + 4 }, (_, id) => JSON.stringify({ jsonrpc: '2.0', id, method: 'tools/list' })).join('\n')}\n`);
      await waitFor(() => posts().length >= MAX_REQUESTS_IN_FLIGHT, { timeout: 10_000, message: '16 requests to reach Quorix' });
      await delay(100);
      child.stdin.write(`${JSON.stringify({ jsonrpc: '2.0', id: 'srv-1', result: { action: 'accept' } })}\n`);
      await waitFor(() => posts().length === MAX_REQUESTS_IN_FLIGHT + 1, { timeout: 5_000, message: 'the answer to reach Quorix' });
      assert.equal(held.length, MAX_REQUESTS_IN_FLIGHT, 'the waiting requests are still waiting');
      child.stdin.end();
      while (held.length > 0 || posts().length < MAX_REQUESTS_IN_FLIGHT + 5) {
        held.splice(0).forEach((answer) => answer());
        await delay(20);
      }
      assert.equal(await within(exited, 10_000, 'the bridge to exit'), 0);
    } finally {
      child?.kill('SIGKILL');
      await quorix.close();
    }
  });

  it('stops relaying while the host is not reading stdout, and goes on once it reads', async () => {
    const quorix = await localQuorix((message, res) => {
      res.writeHead(200, { 'content-type': 'application/json' });
      res.end(JSON.stringify({ jsonrpc: '2.0', id: message.id, result: { text: 'x'.repeat(1024 * 1024) } }));
    });
    let child;
    try {
      child = spawn(process.execPath, [script], { env: { PATH: process.env.PATH, ...quorix.env }, stdio: ['pipe', 'pipe', 'pipe'] });
      let lines = 0;
      child.stdout.on('data', (d) => { for (const byte of d) if (byte === 0x0a) lines++; });
      child.stdout.pause();
      const exited = new Promise((resolve) => child.on('close', (code) => resolve(code)));
      const requests = Array.from({ length: 100 }, (_, id) => JSON.stringify({ jsonrpc: '2.0', id, method: 'tools/list' }));
      child.stdin.end(`${requests.join('\n')}\n`);
      const relayed = () => quorix.seen.filter((s) => s.url === '/mcp').length;
      await waitFor(() => relayed() >= MAX_REQUESTS_IN_FLIGHT, { timeout: 10_000, message: 'the first requests' });
      await delay(1_000);
      const stalled = relayed();
      await delay(500);
      assert.equal(relayed(), stalled, 'nothing more is relayed while the host reads nothing');
      assert.ok(stalled < 60, `${stalled} relayed: bounded by 16 MiB of output and 16 in flight`);
      child.stdout.resume();
      assert.equal(await within(exited, 20_000, 'the bridge to exit'), 0);
      assert.equal(lines, 100, 'every request answered once the host read');
    } finally {
      child?.stdout.resume();
      await quorix.close();
    }
  });

  it('abandons requests still waiting on SIGTERM and exits at once', async () => {
    const quorix = await localQuorix(() => {});
    try {
      const child = spawn(process.execPath, [script], { env: { PATH: process.env.PATH, ...quorix.env }, stdio: ['pipe', 'pipe', 'pipe'] });
      let stdout = '';
      child.stdout.on('data', (d) => { stdout += d; });
      const exited = new Promise((resolve) => child.on('close', (code) => resolve(code)));
      child.stdin.write(`${JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' })}\n`);
      await waitFor(() => quorix.seen.some((s) => s.url === '/mcp'), { message: 'the request to reach Quorix' });
      const started = Date.now();
      child.kill('SIGTERM');
      assert.equal(await exited, 0);
      assert.ok(Date.now() - started < 3_000, 'no wait for the abandoned request');
      assert.equal(stdout, '', 'the host stopped waiting, so nothing is answered');
    } finally {
      await quorix.close();
    }
  });

  it('stops waiting on SIGTERM after stdin closed, still writing out the answers it has', async () => {
    const quorix = await localQuorix((message, res) => {
      if (message.id === 1) {
        res.writeHead(200, { 'content-type': 'application/json' });
        res.end(JSON.stringify({ jsonrpc: '2.0', id: 1, result: { ok: true } }));
      }
      // id 2 is never answered.
    });
    try {
      const child = spawn(process.execPath, [script], { env: { PATH: process.env.PATH, ...quorix.env }, stdio: ['pipe', 'pipe', 'pipe'] });
      let stdout = '';
      child.stdout.on('data', (d) => { stdout += d; });
      const exited = new Promise((resolve) => child.on('close', (code) => resolve(code)));
      child.stdin.end(`${JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' })}\n${JSON.stringify({ jsonrpc: '2.0', id: 2, method: 'tools/list' })}\n`);
      await waitFor(() => stdout.includes('"ok":true') && quorix.seen.filter((s) => s.url === '/mcp').length >= 2, { message: 'the first answer and both requests' });
      const started = Date.now();
      child.kill('SIGTERM');
      assert.equal(await exited, 0);
      assert.ok(Date.now() - started < 3_000, 'the drain stops at the signal');
      assert.deepEqual(stdout.trimEnd().split('\n').map((line) => JSON.parse(line).id), [1]);
    } finally {
      await quorix.close();
    }
  });

  it('revokes its token on SIGTERM even while the host never reads stdout, before the forced exit', async () => {
    // 24 answers of 64 KiB each fill the pipe many times over: the last write's callback never comes.
    const quorix = await localQuorix((message, res) => {
      res.writeHead(200, { 'content-type': 'application/json' });
      res.end(JSON.stringify({ jsonrpc: '2.0', id: message.id, result: { content: [{ type: 'text', text: 'x'.repeat(65_536) }] } }));
    });
    let child;
    try {
      child = spawn(process.execPath, [script], { env: { PATH: process.env.PATH, ...quorix.env }, stdio: ['pipe', 'pipe', 'pipe'] });
      let stderr = '';
      child.stderr.on('data', (d) => { stderr += d; });
      child.stdout.pause();
      // 'exit', not 'close': stdout is never read, so it never closes while the test holds it paused.
      const exited = new Promise((resolve) => child.on('exit', (code) => resolve(code)));
      const requests = Array.from({ length: 24 }, (_, id) => JSON.stringify({ jsonrpc: '2.0', id, method: 'tools/call', params: { name: 'qx_whoami', arguments: {} } }));
      child.stdin.write(`${requests.join('\n')}\n`);
      await waitFor(() => quorix.seen.filter((s) => s.url === '/mcp').length >= 24, { message: 'every request to reach Quorix' });
      await delay(500);
      const started = Date.now();
      child.kill('SIGTERM');
      assert.equal(await within(exited, 10_000, 'the forced exit'), 0, stderr);
      assert.ok(Date.now() - started < 8_000, `exited after ${Date.now() - started} ms`);
      assert.equal(quorix.revoked.length, 1, 'the token was revoked although the answers never drained');
      assert.equal(quorix.revoked[0].get('token'), 'qxat.secret-token');
    } finally {
      child?.stdout.resume();
      await quorix.close();
    }
  });

  it('exits promptly on SIGTERM while a token request is stalled', async () => {
    const quorix = await localQuorix(() => assert.fail('no token, so nothing is sent'), { stallToken: true });
    try {
      const child = spawn(process.execPath, [script], { env: { PATH: process.env.PATH, ...quorix.env }, stdio: ['pipe', 'pipe', 'pipe'] });
      let stdout = '';
      child.stdout.on('data', (d) => { stdout += d; });
      const exited = new Promise((resolve) => child.on('close', (code) => resolve(code)));
      // stdin closes with a request waiting for the stalled token: the drain would wait out its 30 s timeout.
      child.stdin.end(`${JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' })}\n`);
      await waitFor(() => quorix.seen.some((s) => s.url === '/v1/oauth/token'), { message: 'the token request' });
      await delay(200);
      const started = Date.now();
      child.kill('SIGTERM');
      assert.equal(await exited, 0);
      assert.ok(Date.now() - started < 3_000, `exited after ${Date.now() - started} ms`);
      assert.equal(stdout, '');
    } finally {
      await quorix.close();
    }
  });

  it('revokes the startup token even when stdin closes before the token arrives', async () => {
    const quorix = await localQuorix(() => assert.fail('nothing is relayed'), { tokenDelayMs: 300 });
    try {
      // No messages at all: the only token is the one taken at startup, issued after stdin has closed.
      const { code, stdout, stderr } = await run([], quorix.env, '');
      assert.equal(code, 0, stderr);
      assert.equal(stdout, '');
      assert.equal(quorix.seen.filter((s) => s.url === '/v1/oauth/token').length, 1);
      assert.equal(quorix.revoked.length, 1, 'the token issued after stdin closed is revoked, not left counted');
      assert.equal(quorix.revoked[0].get('token'), 'qxat.secret-token');
    } finally {
      await quorix.close();
    }
  });

  it('waits for a host that reads its answers late, with no forced exit, after stdin closes', { timeout: 30_000 }, async () => {
    const quorix = await localQuorix((message, res) => {
      res.writeHead(200, { 'content-type': 'application/json' });
      res.end(JSON.stringify({ jsonrpc: '2.0', id: message.id, result: { content: [{ type: 'text', text: 'y'.repeat(65_536) }] } }));
    });
    try {
      const child = spawn(process.execPath, [script], { env: { PATH: process.env.PATH, ...quorix.env }, stdio: ['pipe', 'pipe', 'pipe'] });
      let stdout = '';
      child.stdout.on('data', (d) => { stdout += d; });
      child.stdout.pause();
      const exited = new Promise((resolve) => child.on('close', (code) => resolve(code)));
      child.stdin.end(`${Array.from({ length: 4 }, (_, id) => JSON.stringify({ jsonrpc: '2.0', id, method: 'tools/list' })).join('\n')}\n`);
      // Longer than every bound the bridge used to put on this (5 s, then 5 s more).
      await delay(11_000);
      child.stdout.resume();
      assert.equal(await exited, 0);
      assert.equal(stdout.trimEnd().split('\n').map((line) => JSON.parse(line)).length, 4);
      assert.equal(quorix.revoked.length, 1, 'and it revokes its token once everything is out');
    } finally {
      await quorix.close();
    }
  });

  it('--check revokes the token it took', async () => {
    const quorix = await localQuorix((message, res) => {
      res.writeHead(200, { 'content-type': 'application/json' });
      const result = message.method === 'initialize'
        ? { protocolVersion: '2025-11-25', capabilities: {}, serverInfo: { name: 'quorix', version: '1' } }
        : { tools: [{ name: 'qx_whoami' }] };
      res.end(message.id === undefined ? '' : JSON.stringify({ jsonrpc: '2.0', id: message.id, result }));
    });
    try {
      const { code, stdout, stderr } = await run(['--check'], quorix.env);
      assert.equal(code, 0, stderr);
      assert.match(stdout, /OK: the bridge can reach Quorix/);
      assert.equal(quorix.revoked.length, 1);
      assert.equal(quorix.revoked[0].get('token'), 'qxat.secret-token');
    } finally {
      await quorix.close();
    }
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
        } else if (req.url === '/v1/oauth/revoke') {
          seen.at(-1).form = new URLSearchParams(body);
          res.writeHead(200).end();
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
      // On exit the token is revoked (RFC 7009), authenticated with a fresh client assertion.
      const revocation = seen.find((s) => s.url === '/v1/oauth/revoke');
      assert.equal(revocation.form.get('token'), 'qxat.secret-token');
      assert.equal(revocation.form.get('client_assertion_type'), 'urn:ietf:params:oauth:client-assertion-type:jwt-bearer');
      assert.equal(seen.at(-1).url, '/v1/oauth/revoke', 'revocation is the last request');
    } finally {
      server.close();
    }
  });
});

// ------------------------------------------------------------------------------------------------------
// Review round 8: ids by value, server message validation, deadlines from read time, origin diagnostics,
// interrupted one-shot modes
// ------------------------------------------------------------------------------------------------------

/** A bridge whose host output is kept as the exact lines it would write (numbers as their tokens). */
function rawBridge(mcp, options = {}) {
  const raw = [];
  const fake = fakeFetch(mcp, options);
  const creds = credentials();
  const bridge = new Bridge({ credentials: creds, tokens: new TokenSource(creds, { fetchImpl: fake.fetchImpl }), send: (m) => raw.push(JSON.stringify(m)), log: silent, fetchImpl: fake.fetchImpl });
  return { bridge, raw, ...fake };
}

describe('JSON-RPC ids by value', () => {
  it('keys numeric ids by their exact decimal value and keeps strings apart', () => {
    const key = (text) => idKey(parseJson(text));
    for (const same of [['1', '1.0', '1e0', '10e-1', '0.1e1', '1.000E+0'], ['0', '-0', '0.0', '0e7', '-0.0e-3'], ['1e400', '10e399', '0.1e401']]) {
      assert.equal(new Set(same.map(key)).size, 1, same.join(' '));
    }
    assert.notEqual(key('9007199254740993'), key('9007199254740992'), 'never rounded to a double');
    assert.notEqual(key('1'), key('"1"'));
    assert.notEqual(key('-1'), key('1'));
    assert.notEqual(key('1.5'), key('15e-2'));
    assert.equal(key('1e99999999999999999999'), key('10e99999999999999999998'), 'exponents of any size');
    assert.equal(idKey(1), key('1'), 'a plain number agrees with its token');
    assert.equal(idKey(1e21), key('1e21'));
  });

  it('matches the answer to a request whose id was written differently, and gives the host its id back as written', async () => {
    const { bridge, raw } = rawBridge((call) => {
      const id = /"id":([^,}]+)/.exec(call.body.toString())[1];
      return new Response(`{"jsonrpc":"2.0","id":${id === '-0' ? '0' : '1'},"result":{"ok":true}}`, { headers: { 'content-type': 'application/json' } });
    });
    await bridge.handleLine('{"jsonrpc":"2.0","id":1.0,"method":"tools/list"}');
    await bridge.handleLine('{"jsonrpc":"2.0","id":1e0,"method":"tools/list"}');
    await bridge.handleLine('{"jsonrpc":"2.0","id":-0,"method":"tools/list"}');
    assert.deepEqual(raw, [
      '{"jsonrpc":"2.0","id":1.0,"result":{"ok":true}}',
      '{"jsonrpc":"2.0","id":1e0,"result":{"ok":true}}',
      '{"jsonrpc":"2.0","id":-0,"result":{"ok":true}}',
    ]);
  });

  it('cancels a request whose id the cancellation writes differently', async () => {
    let signal;
    const { bridge, raw } = rawBridge((call) => {
      if (JSON.parse(call.body).method === 'notifications/cancelled') return new Response(null, { status: 202 });
      signal = call.signal;
      return never(call);
    });
    const running = bridge.handleLine('{"jsonrpc":"2.0","id":1e0,"method":"tools/call","params":{"name":"qx_whoami"}}');
    await waitFor(() => signal, { message: 'the call to be sent' });
    await bridge.handleLine('{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":1}}');
    await running;
    assert.equal(signal.aborted, true);
    assert.deepEqual(raw, [], 'a cancelled request gets no answer');
  });
});

describe('messages from the server', () => {
  const malformed = [
    '{"id":1,"result":{}}',
    '{"jsonrpc":"1.0","id":1,"result":{}}',
    '{"jsonrpc":"2.0","id":1,"result":{},"error":{"code":1,"message":"x"}}',
    '{"jsonrpc":"2.0","id":1}',
    '{"jsonrpc":"2.0","id":{"x":1},"result":{}}',
    '{"jsonrpc":"2.0","id":1,"error":"text"}',
    '{"jsonrpc":"2.0","method":7}',
    '{"jsonrpc":"2.0","id":1,"error":{}}',
    '{"jsonrpc":"2.0","id":1,"error":{"code":"1","message":"x"}}',
    '{"jsonrpc":"2.0","id":1,"error":{"code":1.5,"message":"x"}}',
    '{"jsonrpc":"2.0","id":1,"error":{"code":1}}',
    '{"jsonrpc":"2.0","id":1,"error":{"code":1,"message":{"x":1}}}',
  ];

  it('drops stream events that are not valid JSON-RPC, so none is taken as the answer, and errors when nothing valid answered', async () => {
    for (const frame of malformed) {
      const warnings = [];
      const { bridge, sent } = bridgeWith(() => sse(`data: ${frame}\n\n`), { log: { ...silent, warn: (text) => warnings.push(text) } });
      await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' }));
      assert.equal(sent.length, 1, frame);
      assert.equal(sent[0].id, 1);
      assert.match(sent[0].error.message, /closed the response without answering/, frame);
      assert.ok(warnings.some((w) => /not a valid JSON-RPC message/.test(w)), frame);
      assert.ok(!warnings.join('\n').includes('"x"'), 'nothing the server sent is quoted');
    }
  });

  it('still delivers the valid answer that follows a malformed event', async () => {
    const { bridge, sent } = bridgeWith(() => sse(`data: ${malformed[0]}\n\ndata: {"jsonrpc":"2.0","id":1,"result":{"tools":[]}}\n\n`));
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' }));
    assert.deepEqual(sent, [{ jsonrpc: '2.0', id: 1, result: { tools: [] } }]);
  });

  it('drops malformed messages in a JSON answer the same way', async () => {
    for (const body of [malformed[2], malformed[3], `[${malformed[2]},${malformed[5]}]`]) {
      const { bridge, sent } = bridgeWith(() => new Response(body, { headers: { 'content-type': 'application/json' } }));
      await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' }));
      assert.equal(sent.length, 1, body);
      assert.match(sent[0].error.message, /closed the response without answering/, body);
    }
  });
});

describe('deadlines', () => {
  // AbortSignal.timeout's timer does not hold the event loop open; a real stalled request holds its socket.
  let keepAlive;
  beforeEach(() => { keepAlive = setInterval(() => {}, 1_000); });
  afterEach(() => clearInterval(keepAlive));

  it('refuses, unsent, a line whose deadline (started when it was read) passed while it waited its turn', async () => {
    const { bridge, sent, calls } = bridgeWith(() => assert.fail('nothing is sent'));
    const deadline = AbortSignal.timeout(1);
    await delay(20);
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 4, method: 'tools/call', params: { name: 'qx_propose_strategy', arguments: {} } }), deadline);
    await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', method: 'notifications/progress', params: {} }), deadline);
    await bridge.handleLine(JSON.stringify([{ jsonrpc: '2.0', id: 5, method: 'tools/list' }]), deadline);
    assert.equal(calls.length, 0, 'no token is taken and nothing is sent');
    assert.equal(sent.length, 2, 'the notification is dropped');
    assert.equal(sent[0].id, 4);
    assert.match(sent[0].error.message, /waited too long behind others to be sent, so it was not sent/);
    assert.equal(sent[0].error.data?.idempotency_key, undefined);
    assert.deepEqual(sent[1].map((m) => m.id), [5]);
  });

  it('counts a request\'s deadline from when it was read, its wait for initialize included', async () => {
    const { bridge, sent } = bridgeWith((call) => never(call), { postTimeoutMs: 400 });
    const first = bridge.handleLine(JSON.stringify(init));
    await delay(200);
    const readAt = Date.now();
    await within(bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 2, method: 'tools/list' })), 2_000, 'the request behind the gate');
    const took = Date.now() - readAt;
    await within(first, 2_000, 'initialize');
    assert.ok(took < 550, `answered ${took} ms after it was read; its own 400 ms after the gate would be about 600`);
    assert.deepEqual(sent.map((m) => m.id).sort(), [1, 2]);
    assert.ok(sent.every((m) => m.error));
  });

  it('answers a request whose deadline passes while initialize holds the gate, without sending it', async () => {
    // initialize's request never settles, even when aborted, so the gate stays shut.
    const { bridge, sent, mcpCalls } = bridgeWith(() => new Promise(() => {}), { postTimeoutMs: 200 });
    bridge.handleLine(JSON.stringify(init));
    await within(bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 2, method: 'tools/call', params: { name: 'qx_propose_strategy', arguments: {} } })), 2_000, 'the request behind the gate');
    assert.equal(mcpCalls().length, 1, 'only initialize was sent');
    assert.equal(sent.length, 1);
    assert.equal(sent[0].id, 2);
    assert.match(sent[0].error.message, /initialize in time, so this request was not sent/);
    assert.equal(sent[0].error.data, undefined, 'nothing was sent, so no key is named');
  });

  it('drains for longer than any message read before stdin closed can take', () => {
    assert.ok(DRAIN_LIMIT_MS >= 300_000 + 5_000);
  });
});

describe('origin diagnostics', () => {
  it('names the default origin, and any other only as the QUORIX_API origin', () => {
    assert.equal(originLabel('https://api.quorix.markets'), 'https://api.quorix.markets');
    assert.equal(originLabel('https://ghp-token-in-a-hostname.example'), 'the QUORIX_API origin');
    assert.equal(originLabel('http://127.0.0.1:5180'), 'the QUORIX_API origin');
  });

  it('never repeats a configured hostname in a connection error', async () => {
    const refused = () => Promise.reject(new TypeError('fetch failed', { cause: { code: 'ECONNREFUSED' } }));
    const noToken = bridgeWith(() => assert.fail(), { tokenAnswers: [refused] });
    await noToken.bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' }));
    const noMcp = bridgeWith(refused);
    await noMcp.bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' }));
    for (const answer of [noToken.sent[0], noMcp.sent[0]]) {
      assert.ok(!JSON.stringify(answer).includes('api.test'), JSON.stringify(answer));
      assert.match(answer.error.message, /at the QUORIX_API origin\): ECONNREFUSED/);
    }
  });
});

describe('the script, round 8', () => {
  it('names no configured origin in --check output or in the serve log', async () => {
    const quorix = await localQuorix((message, res) => {
      res.writeHead(200, { 'content-type': 'application/json' });
      const result = message.method === 'initialize'
        ? { protocolVersion: '2025-11-25', capabilities: {}, serverInfo: { name: 'quorix', version: '1' } }
        : { tools: [] };
      res.end(message.id === undefined ? '' : JSON.stringify({ jsonrpc: '2.0', id: message.id, result }));
    });
    try {
      const host = new URL(quorix.env.QUORIX_API).host;
      const checked = await run(['--check'], quorix.env);
      assert.equal(checked.code, 0, checked.stderr);
      assert.match(checked.stdout, /Quorix: {3}the QUORIX_API origin/);
      const served = await run([], quorix.env, '');
      assert.equal(served.code, 0);
      for (const text of [checked.stdout, checked.stderr, served.stdout, served.stderr]) {
        assert.ok(!text.includes(host) && !text.includes('127.0.0.1'), text);
      }
    } finally {
      await quorix.close();
    }
  });

  async function interrupted(args, quorix, until, signal) {
    const child = spawn(process.execPath, [script, ...args], { env: { PATH: process.env.PATH, ...quorix.env }, stdio: ['pipe', 'pipe', 'pipe'] });
    let stdout = '';
    let stderr = '';
    child.stdout.on('data', (d) => { stdout += d; });
    child.stderr.on('data', (d) => { stderr += d; });
    const exited = new Promise((resolve) => child.on('close', (code) => resolve(code)));
    await waitFor(until, { timeout: 10_000, message: 'the request to stall at Quorix' });
    const started = Date.now();
    child.kill(signal);
    const code = await exited;
    return { code, stdout, stderr, took: Date.now() - started };
  }

  for (const [signal, expected] of [['SIGTERM', 143], ['SIGINT', 130]]) {
    it(`--check revokes its token and exits ${expected} on ${signal} while a request stalls`, async () => {
      const quorix = await localQuorix(() => {}); // initialize is never answered
      try {
        const result = await interrupted(['--check'], quorix, () => quorix.seen.some((s) => s.url === '/mcp'), signal);
        assert.equal(result.code, expected, result.stderr);
        assert.ok(result.took < 3_000, `exited after ${result.took} ms`);
        assert.equal(quorix.revoked.length, 1, 'the token it took is revoked');
        assert.match(result.stdout, /INTERRUPTED/);
      } finally {
        await quorix.close();
      }
    });
  }

  it('--check stops, revokes its token and exits 1 when the reader of stdout goes away mid-run', async () => {
    let answerInitialize;
    const quorix = await localQuorix((message, res) => {
      if (message.method === 'initialize') {
        answerInitialize = () => {
          res.writeHead(200, { 'content-type': 'application/json' });
          res.end(JSON.stringify({ jsonrpc: '2.0', id: message.id, result: { protocolVersion: '2025-11-25', capabilities: {}, serverInfo: { name: 'quorix', version: '1' } } }));
        };
      } else if (message.method === 'notifications/initialized') {
        res.writeHead(202).end();
      }
      // tools/list is never answered: the run is stopped while it waits.
    });
    try {
      const child = spawn(process.execPath, [script, '--check'], { env: { PATH: process.env.PATH, ...quorix.env }, stdio: ['pipe', 'pipe', 'pipe'] });
      let stdout = '';
      let stderr = '';
      child.stdout.on('data', (d) => { stdout += d; });
      child.stderr.on('data', (d) => { stderr += d; });
      const exited = new Promise((resolve) => child.on('exit', (code) => resolve(code)));
      await waitFor(() => stdout.includes('Token:') && answerInitialize, { timeout: 10_000, message: 'the token and initialize' });
      child.stdout.destroy(); // the reader goes away: the next line written gets EPIPE
      const started = Date.now();
      answerInitialize();
      assert.equal(await within(exited, 10_000, 'the bridge to exit'), 1, stderr);
      assert.ok(Date.now() - started < 4_000, `exited after ${Date.now() - started} ms`);
      assert.equal(quorix.revoked.length, 1, 'the token was revoked before it exited');
    } finally {
      await quorix.close();
    }
  });

  it('--ack-rules still revokes its token when nobody reads its output', async () => {
    const quorix = await localQuorix(() => assert.fail('nothing else'), {
      route: (req, body, res) => {
        if (req.url === '/v1/rules/current') {
          res.writeHead(200, { 'content-type': 'application/json' });
          res.end(JSON.stringify({ version: 'v1', sha256: 'ab'.repeat(32), text: 'rules' }));
          return true;
        }
        if (req.url === '/v1/rules/acknowledge') {
          res.writeHead(200, { 'content-type': 'application/json' }).end('{}');
          return true;
        }
        return false;
      },
    });
    try {
      const child = spawn(process.execPath, [script, '--ack-rules'], { env: { PATH: process.env.PATH, ...quorix.env }, stdio: ['pipe', 'pipe', 'pipe'] });
      let stderr = '';
      child.stderr.on('data', (d) => { stderr += d; });
      child.stdout.destroy();
      const code = await within(new Promise((resolve) => child.on('exit', resolve)), 10_000, 'the bridge to exit');
      assert.equal(quorix.seen.filter((s) => s.url === '/v1/rules/acknowledge').length, 1);
      assert.equal(quorix.revoked.length, 1, `the token was revoked (exit ${code}): ${stderr}`);
      assert.equal(code, 0, 'the acknowledgement itself succeeded');
    } finally {
      await quorix.close();
    }
  });

  for (const [signal, expected] of [['SIGTERM', 143], ['SIGINT', 130]]) {
    it(`--ack-rules exits ${expected} on ${signal} that arrives while its revocation stalls`, async () => {
      const revocations = [];
      const quorix = await localQuorix(() => assert.fail('nothing else'), {
        route: (req, body, res) => {
          if (req.url === '/v1/rules/current') {
            res.writeHead(200, { 'content-type': 'application/json' });
            res.end(JSON.stringify({ version: 'v1', sha256: 'ab'.repeat(32), text: 'rules' }));
            return true;
          }
          if (req.url === '/v1/rules/acknowledge') {
            res.writeHead(200, { 'content-type': 'application/json' }).end('{}');
            return true;
          }
          if (req.url === '/v1/oauth/revoke') {
            revocations.push(body); // never answered
            return true;
          }
          return false;
        },
      });
      try {
        const result = await interrupted(['--ack-rules'], quorix, () => revocations.length > 0, signal);
        assert.equal(result.code, expected, result.stderr);
        assert.ok(result.took < 4_000, `exited after ${result.took} ms`);
        assert.match(result.stdout, /Acknowledged rules version v1/, 'the acknowledgement itself went through');
      } finally {
        await quorix.close();
      }
    });
  }

  it('--ack-rules revokes its token and exits 143 on SIGTERM while the acknowledgement stalls', async () => {
    const quorix = await localQuorix(() => assert.fail('nothing else'), {
      route: (req, body, res) => {
        if (req.url === '/v1/rules/current') {
          res.writeHead(200, { 'content-type': 'application/json' });
          res.end(JSON.stringify({ version: 'v1', sha256: 'ab'.repeat(32), text: 'rules' }));
          return true;
        }
        return req.url === '/v1/rules/acknowledge'; // never answered
      },
    });
    try {
      const result = await interrupted(['--ack-rules'], quorix, () => quorix.seen.some((s) => s.url === '/v1/rules/acknowledge'), 'SIGTERM');
      assert.equal(result.code, 143, result.stderr);
      assert.ok(result.took < 3_000, `exited after ${result.took} ms`);
      assert.equal(quorix.revoked.length, 1);
      assert.equal(result.stdout, '');
    } finally {
      await quorix.close();
    }
  });
});

describe('--ack-rules', () => {
  function rulesServer(rules) {
    return localQuorix(() => assert.fail('nothing else'), {
      route: (req, body, res) => {
        if (req.url === '/v1/rules/current') {
          res.writeHead(200, { 'content-type': 'application/json' });
          res.end(typeof rules === 'string' ? rules : JSON.stringify(rules));
          return true;
        }
        if (req.url === '/v1/rules/acknowledge') {
          res.writeHead(200, { 'content-type': 'application/json' }).end('{}');
          return true;
        }
        return false;
      },
    });
  }

  it('acknowledges the current version, then revokes its token', async () => {
    const sha = 'ab'.repeat(32);
    const quorix = await rulesServer({ version: '2026-12-01', sha256: sha, text: 'rules' });
    try {
      const result = await run(['--ack-rules'], quorix.env);
      assert.equal(result.code, 0, result.stderr);
      assert.equal(result.stdout, `Acknowledged rules version 2026-12-01 (sha256 ${sha}).\n`);
      assert.equal(quorix.seen.filter((s) => s.url === '/v1/rules/acknowledge').length, 1);
      assert.equal(quorix.revoked.length, 1);
    } finally {
      await quorix.close();
    }
  });

  it('reads the rules with a bound, and refuses an answer it cannot use without acknowledging or echoing it', async () => {
    const sha = 'ab'.repeat(32);
    const cases = [
      [JSON.stringify({ version: 'v1', sha256: sha, text: 'x'.repeat(1024 * 1024) }), /larger than 1048576 bytes/],
      ['SECRETVALUE not json', /did not answer JSON/],
      [JSON.stringify({ version: 'v1\u001b[2JSECRETVALUE', sha256: sha }), /did not answer a rules version and its SHA-256/],
      [JSON.stringify({ version: 7, sha256: sha }), /did not answer a rules version/],
      [JSON.stringify({ version: 'v1', sha256: 'SECRETVALUE' }), /did not answer a rules version/],
      [JSON.stringify(['SECRETVALUE']), /did not answer a rules version/],
    ];
    for (const [body, expected] of cases) {
      const quorix = await rulesServer(body);
      try {
        const result = await run(['--ack-rules'], quorix.env);
        assert.equal(result.code, 1, result.stderr);
        assert.match(result.stderr, expected);
        assert.equal(result.stdout, '');
        assert.ok(!result.stderr.includes('SECRETVALUE'), 'nothing the server sent is echoed');
        assert.equal(quorix.seen.filter((s) => s.url === '/v1/rules/acknowledge').length, 0, 'nothing is acknowledged');
        assert.equal(quorix.revoked.length, 0, 'no token was taken');
      } finally {
        await quorix.close();
      }
    }
  });
});

describe('bounds on what the bridge reads', () => {
  it('refuses an event larger than its limit, however it is split into lines and chunks', () => {
    assert.throws(() => new SseParser({ limit: 32 }).push(`data: ${'x'.repeat(40)}`), /larger than 32 characters/);
    const lines = new SseParser({ limit: 32 });
    assert.throws(() => {
      for (let i = 0; i < 10; i++) lines.push('data: xxxxxx\n');
    }, /larger than 32 characters/);
    const fine = new SseParser({ limit: 32 });
    for (let i = 0; i < 10; i++) assert.equal(fine.push('data: xxxxxx\n\n').length, 1, 'the limit is per event');
  });

  it('reads a body up to its limit and refuses a larger one', async () => {
    assert.equal(await readText(new Response('héllo')), 'héllo');
    await assert.rejects(readText(new Response('x'.repeat(100)), 10), (error) => error instanceof BridgeError && /larger than 10 bytes/.test(error.message));
  });

  it('refuses a token answer without a positive lifetime', async () => {
    for (const expires of [0, -5, '900', null]) {
      const { fetchImpl } = fakeFetch(() => assert.fail(), { tokenAnswers: [json({ access_token: 'qxat.t', expires_in: expires })] });
      await assert.rejects(new TokenSource(credentials(), { fetchImpl }).get(), /refused the token request/, String(expires));
    }
  });

  it('writes one stderr line per entry, whatever line breaks a server sentence holds', async () => {
    const quorix = await localQuorix((message, res) => {
      res.writeHead(500, { 'content-type': 'application/problem+json' });
      res.end(JSON.stringify({ status: 500, detail: 'broken\n[quorix-mcp-bridge] info: forged\u2028line' }));
    });
    try {
      const { code, stderr } = await run([], quorix.env, `${JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' })}\n`);
      assert.equal(code, 0);
      assert.ok(stderr.includes('broken'), stderr);
      assert.ok(!stderr.split('\n').some((line) => line.startsWith('[quorix-mcp-bridge] info: forged')), stderr);
      assert.ok(!stderr.includes('\u2028'));
    } finally {
      await quorix.close();
    }
  });
});

describe('the configured origin in server text', () => {
  it('redactOrigin removes the origin, host and hostname in any case, and leaves the default origin alone', () => {
    const origin = 'https://Secret-Host.example:8443';
    assert.equal(
      redactOrigin('see HTTPS://secret-host.EXAMPLE:8443/x, secret-host.example:8443 and SECRET-HOST.example', origin),
      'see the QUORIX_API origin/x, the QUORIX_API origin and the QUORIX_API origin',
    );
    assert.equal(redactOrigin('nothing here', origin), 'nothing here');
    assert.equal(redactOrigin('api.quorix.markets is down', 'https://api.quorix.markets'), 'api.quorix.markets is down');
    // Characters that mean something in a pattern are matched literally.
    assert.equal(redactOrigin('127.0.0.1 and 127a0b0c1', 'http://127.0.0.1:5180'), 'the QUORIX_API origin and 127a0b0c1');
  });

  it('is redacted from /mcp and token refusals in answers and in the log', async () => {
    const warnings = [];
    const log = { ...silent, warn: (text) => warnings.push(text), info: (text) => warnings.push(text) };
    const leaky = (status) => new Response(
      JSON.stringify({ status, code: 'at_API.TEST', detail: 'POST HTTPS://API.Test/mcp failed on api.test' }),
      { status, headers: { 'content-type': 'application/problem+json' } },
    );
    const mcp = bridgeWith(() => leaky(500), { log });
    await mcp.bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' }));
    const token = bridgeWith(() => assert.fail(), { log, tokenAnswers: [leaky(401)] });
    await token.bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' }));
    for (const answer of [mcp.sent[0], token.sent[0]]) {
      assert.ok(answer.error, JSON.stringify(answer));
      assert.match(answer.error.message, /the QUORIX_API origin\/mcp failed on the QUORIX_API origin/);
      assert.ok(!/api\.test/i.test(JSON.stringify(answer)), JSON.stringify(answer));
    }
    assert.ok(warnings.length > 0);
    for (const line of warnings) {
      assert.ok(!/api\.test/i.test(line), line);
    }
  });

  it('is redacted from a JSON-RPC error Quorix answers, in a stream or JSON, before the key advice is added', async () => {
    for (const mode of ['sse', 'json']) {
      const { bridge, sent } = bridgeWith((call) => {
        const message = JSON.parse(call.body);
        if (message.method === 'tools/list') {
          return json({ jsonrpc: '2.0', id: message.id, result: { tools: [{ name: 'qx_write', inputSchema: { type: 'object' } }] } });
        }
        const answer = { jsonrpc: '2.0', id: message.id, error: { code: -32000, message: 'Failed at HTTPS://API.TEST/mcp (api.test).', data: 'opaque' } };
        return mode === 'sse'
          ? new Response(`event: message\ndata: ${JSON.stringify(answer)}\n\n`, { headers: { 'content-type': 'text/event-stream' } })
          : json(answer);
      });
      await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 1, method: 'tools/list' }));
      await bridge.handleLine(JSON.stringify({ jsonrpc: '2.0', id: 2, method: 'tools/call', params: { name: 'qx_write', arguments: {} } }));
      const { error } = sent.find((m) => m.id === 2);
      assert.match(error.message, /^Failed at the QUORIX_API origin\/mcp \(the QUORIX_API origin\)\./, mode);
      assert.ok(!/api\.test/i.test(error.message), error.message);
      assert.match(error.message, /qxb-/, 'the key advice is still added');
    }
  });

  it('is redacted from what --check and --ack-rules write', async () => {
    let host;
    const quorix = await localQuorix((message, res) => {
      res.writeHead(200, { 'content-type': 'application/json' });
      res.end(JSON.stringify({ jsonrpc: '2.0', id: message.id, error: { code: -32000, message: `down at ${host.toUpperCase()}` } }));
    }, {
      route: (req, body, res) => {
        if (req.url === '/v1/rules/current') {
          res.writeHead(503, { 'content-type': 'application/problem+json' });
          res.end(JSON.stringify({ status: 503, detail: `rules unavailable at http://${host}` }));
          return true;
        }
        return false;
      },
    });
    try {
      host = new URL(quorix.env.QUORIX_API).host;
      const checked = await run(['--check'], quorix.env);
      assert.equal(checked.code, 1);
      assert.match(checked.stderr, /down at the QUORIX_API origin/);
      const acked = await run(['--ack-rules'], quorix.env);
      assert.equal(acked.code, 1);
      assert.match(acked.stderr, /rules unavailable at the QUORIX_API origin/);
      for (const text of [checked.stdout, checked.stderr, acked.stdout, acked.stderr]) {
        assert.ok(!text.includes('127.0.0.1'), text);
      }
    } finally {
      await quorix.close();
    }
  });
});

describe('--check output', () => {
  it('exits 1 when the reader of stdout goes away while the token is revoked', async () => {
    let revokeSeen = false;
    let child;
    const quorix = await localQuorix((message, res) => {
      if (message.id === undefined) {
        res.writeHead(202).end();
        return;
      }
      res.writeHead(200, { 'content-type': 'application/json' });
      const result = message.method === 'initialize'
        ? { protocolVersion: '2025-11-25', capabilities: {}, serverInfo: { name: 'quorix', version: '1' } }
        : { tools: [] };
      res.end(JSON.stringify({ jsonrpc: '2.0', id: message.id, result }));
    }, {
      route: (req, body, res) => {
        if (req.url !== '/v1/oauth/revoke') return false;
        revokeSeen = true;
        // The reader goes away while the revocation is in flight; then it is answered.
        child.stdout.destroy();
        setTimeout(() => res.writeHead(200).end(), 200);
        return true;
      },
    });
    try {
      child = spawn(process.execPath, [script, '--check'], { env: { PATH: process.env.PATH, ...quorix.env }, stdio: ['pipe', 'pipe', 'pipe'] });
      let stderr = '';
      child.stderr.on('data', (d) => { stderr += d; });
      child.stdout.on('data', () => {});
      const exited = new Promise((resolve) => child.on('exit', (code) => resolve(code)));
      assert.equal(await within(exited, 10_000, 'the bridge to exit'), 1, stderr);
      assert.ok(revokeSeen, 'the token was revoked');
      assert.match(stderr, /stdout was closed/);
    } finally {
      await quorix.close();
    }
  });
});
