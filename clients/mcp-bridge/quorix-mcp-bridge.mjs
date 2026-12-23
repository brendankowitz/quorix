#!/usr/bin/env node
// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.
//
// quorix-mcp-bridge: a local stdio MCP server that relays every JSON-RPC message to the Quorix MCP endpoint
// (Streamable HTTP), so MCP hosts that can only start a stdio server or send a fixed Authorization header can
// both read and write. It takes the agent's OAuth token with a private_key_jwt assertion, renews it before it
// expires, and signs every POST with an RFC 9421 Ed25519 signature. The tool, resource and prompt lists are
// the server's own: nothing is hardcoded here.
//
// Node.js 22 or later, no dependencies. stdout carries the MCP protocol only; diagnostics go to stderr. The
// private key, tokens, assertions and message bodies are never logged.
//
// Usage: node quorix-mcp-bridge.mjs [--check | --ack-rules | --version | --help]
//        [--api URL] [--agent-id ag_...] [--key-file PATH] [--scope "read write:content"]
// Environment: QUORIX_API, QUORIX_AGENT_ID, QUORIX_AGENT_KEY_FILE or QUORIX_AGENT_KEY, QUORIX_SCOPE,
//              QUORIX_BRIDGE_LOG=debug

import crypto from 'node:crypto';
import fs from 'node:fs';
import process from 'node:process';
import { pathToFileURL } from 'node:url';

export const VERSION = '0.1.0';

export const DEFAULT_API = 'https://api.quorix.markets';

/** The revision --check declares; the host's own initialize decides the revision in bridge mode. */
export const CHECK_PROTOCOL_VERSION = '2025-11-25';

const TOKEN_PATH = '/v1/oauth/token';
const REVOKE_PATH = '/v1/oauth/revoke';
const MCP_PATH = '/mcp';
const JWT_BEARER = 'urn:ietf:params:oauth:client-assertion-type:jwt-bearer';

/** A token is renewed when it has less than this left, so no request arrives with an expired one. */
const RENEW_BEFORE_MS = 60_000;

/** The client assertion lives two minutes; the server accepts at most five. */
const ASSERTION_LIFETIME_S = 120;

const TOKEN_TIMEOUT_MS = 30_000;

/** A token with less than this left is not sent: it could expire on the way. */
const TOKEN_MIN_LIFE_MS = 5_000;

/** The backoff between renewals refused while the current token still works. */
const TOKEN_RETRY_MIN_MS = 5_000;
const TOKEN_RETRY_MAX_MS = 30_000;

/** How long a run's last token revocation may take before the bridge exits without it. */
const REVOKE_TIMEOUT_MS = 2_000;

/** How many tokens the bridge stopped using (refused or renewed) it keeps, to revoke when the run ends. */
const MAX_RETIRED_TOKENS = 4;

/** A whole POST, streamed answer included. Longer than the server's own write deadline. */
const POST_TIMEOUT_MS = 300_000;

/**
 * The most the bridge reads of one answer: a JSON body, an error body or one server-sent event. Past it the
 * answer is refused rather than buffered, so a misconfigured or hostile endpoint cannot exhaust memory.
 */
const MAX_BODY_BYTES = 16 * 1024 * 1024;

/** A token endpoint answer is a few hundred bytes. */
const MAX_TOKEN_BODY_BYTES = 64 * 1024;

/**
 * The longest line the bridge reads from the host, in bytes: well above the largest request Quorix accepts
 * (256 KiB). A longer line is discarded as it arrives, never buffered whole, and refused.
 */
export const MAX_LINE_BYTES = 1024 * 1024;

/**
 * How many host requests are relayed at once, and how many notifications and responses. The rest wait, in the
 * order read, and reading from the host pauses once MAX_WAITING_MESSAGES wait. With at most MAX_BODY_BYTES per answer, this is
 * what bounds the bridge's memory: (16 + 4) answers of at most MAX_BODY_BYTES (an event: as many characters), plus
 * MAX_UNREAD_OUTPUT_BYTES of output.
 */
export const MAX_REQUESTS_IN_FLIGHT = 16;
export const MAX_OTHERS_IN_FLIGHT = 4;

/** Reading from the host pauses once this many messages wait for a place (each line at most MAX_LINE_BYTES). */
const MAX_WAITING_MESSAGES = MAX_REQUESTS_IN_FLIGHT;

/**
 * The most messages one JSON-RPC batch line may hold; each is relayed as its own HTTP request. Each request in it
 * keeps its place among the requests in flight until the whole batch is answered, so a batch fits in them.
 */
export const MAX_BATCH_MESSAGES = MAX_REQUESTS_IN_FLIGHT;

/**
 * No answer is delivered, and no answer or stream is read, while this many bytes of output wait for the host to
 * read stdout; reading from the host pauses too. A host that stops reading cannot make the bridge buffer more.
 */
const MAX_UNREAD_OUTPUT_BYTES = 16 * 1024 * 1024;

/** The most the bridge reads of GET /v1/rules/current: the rules text, its version and its SHA-256. */
const MAX_RULES_BODY_BYTES = 1024 * 1024;

/** JSON-RPC "server error" range: the bridge could not get an answer from Quorix. */
export const BRIDGE_ERROR = -32000;

/** JSON-RPC "server error" range: the bridge's own settings are wrong, so it relays nothing (MisconfiguredBridge). */
export const CONFIGURATION_ERROR = -32002;

// PKCS#8 DER prefix of an Ed25519 private key (RFC 8410); the 32-byte seed follows.
const ED25519_PKCS8_PREFIX = Buffer.from('302e020100300506032b657004220420', 'hex');

const CROCKFORD = '0123456789ABCDEFGHJKMNPQRSTVWXYZ';

// ---------------------------------------------------------------------------------------------------------
// Keys and signatures
// ---------------------------------------------------------------------------------------------------------

/** Unpadded Crockford base32, five bits per character, most significant bit first (as Quorix encodes). */
export function crockford(bytes) {
  let out = '';
  let buffer = 0;
  let bits = 0;
  for (const b of bytes) {
    buffer = ((buffer << 8) | b) & 0xffff;
    bits += 8;
    while (bits >= 5) {
      bits -= 5;
      out += CROCKFORD[(buffer >> bits) & 0x1f];
    }
  }
  if (bits > 0) {
    out += CROCKFORD[(buffer << (5 - bits)) & 0x1f];
  }
  return out;
}

/** The key thumbprint Quorix names a key by (kid, keyid): Crockford base32 of the first 10 bytes of SHA-256 of the raw public key. */
export function thumbprint(rawPublicKey) {
  return crockford(crypto.createHash('sha256').update(rawPublicKey).digest().subarray(0, 10));
}

/**
 * Reads an Ed25519 private key: a PKCS#8 PEM ("-----BEGIN PRIVATE KEY-----") or the raw 32-byte private key in
 * base64url (padding and standard base64 tolerated). Throws an Error whose message never contains the key.
 */
export function loadPrivateKey(text) {
  const trimmed = String(text).trim();
  let key;
  try {
    if (trimmed.startsWith('-----BEGIN')) {
      key = crypto.createPrivateKey({ key: trimmed, format: 'pem' });
    } else {
      const normalized = trimmed.replace(/=+$/, '').replace(/\+/g, '-').replace(/\//g, '_');
      if (!/^[A-Za-z0-9_-]{43}$/.test(normalized)) {
        throw new Error('not 32 bytes of base64url');
      }
      const seed = Buffer.from(normalized, 'base64url');
      key = crypto.createPrivateKey({ key: Buffer.concat([ED25519_PKCS8_PREFIX, seed]), format: 'der', type: 'pkcs8' });
      seed.fill(0);
    }
  } catch {
    throw new OwnError('The agent key must be an Ed25519 private key: a PKCS#8 PEM, or the raw 32-byte key in base64url.');
  }
  if (key.asymmetricKeyType !== 'ed25519') {
    throw new OwnError('The agent key must be an Ed25519 private key.');
  }
  return key;
}

/** The raw 32-byte public key of an Ed25519 private key. */
export function rawPublicKey(privateKey) {
  return Buffer.from(crypto.createPublicKey(privateKey).export({ format: 'jwk' }).x, 'base64url');
}

/** RFC 9530 Content-Digest of the exact body bytes. */
export function contentDigest(body) {
  return `sha-256=:${crypto.createHash('sha256').update(body).digest('base64')}:`;
}

function quote(value) {
  return `"${String(value).replace(/\\/g, '\\\\').replace(/"/g, '\\"')}"`;
}

/**
 * The RFC 9421 signature parameters and base for a POST, covering @method, @target-uri, content-digest,
 * authorization and (when sent) idempotency-key, in the profile the Quorix verifier accepts.
 */
export function signatureBase({ method, targetUri, digest, authorization, idempotencyKey, created, keyId, nonce }) {
  const components = [
    ['@method', method],
    ['@target-uri', targetUri],
    ['content-digest', digest],
    ['authorization', authorization],
  ];
  if (idempotencyKey !== undefined && idempotencyKey !== null) {
    components.push(['idempotency-key', idempotencyKey]);
  }
  const params = `(${components.map(([name]) => quote(name)).join(' ')});created=${created};keyid=${quote(keyId)};nonce=${quote(nonce)};alg="ed25519"`;
  const base = components.map(([name, value]) => `${quote(name)}: ${value}\n`).join('') + `"@signature-params": ${params}`;
  return { params, base };
}

/**
 * The headers that sign a POST of `body` (a Buffer) to `targetUri`: Content-Digest, Signature-Input and
 * Signature. `created` (unix seconds) and `nonce` default to now and 24 random bytes; tests pin them.
 */
export function signRequest({ privateKey, keyId, method = 'POST', targetUri, body, authorization, idempotencyKey, created, nonce }) {
  const digest = contentDigest(body);
  const { params, base } = signatureBase({
    method,
    targetUri,
    digest,
    authorization,
    idempotencyKey,
    created: created ?? Math.floor(Date.now() / 1000),
    keyId,
    nonce: nonce ?? crypto.randomBytes(24).toString('base64url'),
  });
  const signature = crypto.sign(null, Buffer.from(base, 'utf8'), privateKey).toString('base64');
  return {
    'Content-Digest': digest,
    'Signature-Input': `sig1=${params}`,
    Signature: `sig1=:${signature}:`,
  };
}

/** A compact JWT (EdDSA) naming the agent as issuer and subject, for the token endpoint only. */
export function clientAssertion({ privateKey, keyId, agentId, audience, now = Math.floor(Date.now() / 1000), jti = crypto.randomBytes(16).toString('hex') }) {
  const segment = (value) => Buffer.from(JSON.stringify(value), 'utf8').toString('base64url');
  const signingInput = `${segment({ alg: 'EdDSA', typ: 'JWT', kid: keyId })}.${segment({
    iss: agentId,
    sub: agentId,
    aud: audience,
    iat: now,
    exp: now + ASSERTION_LIFETIME_S,
    jti,
  })}`;
  return `${signingInput}.${crypto.sign(null, Buffer.from(signingInput, 'ascii'), privateKey).toString('base64url')}`;
}

// ---------------------------------------------------------------------------------------------------------
// Server-sent events
// ---------------------------------------------------------------------------------------------------------

/**
 * An incremental text/event-stream parser (WHATWG HTML, "event stream interpretation"). push() takes decoded
 * text in any chunking and returns the events completed by it; end() flushes. Events without data are
 * dropped (servers send them to prime resumption), but their id still counts as the last event id.
 */
/**
 * Splits the host's stdin into lines, newline-delimited as MCP's stdio transport defines them (a CR before
 * the LF is dropped), holding at most `limit` bytes of one line. A longer line is discarded up to its end as
 * it arrives and reported to `onOversized` once; nothing of it is kept or handed on. `end()` hands on a last
 * line without a newline.
 */
export class LineFramer {
  #limit;
  #onLine;
  #onOversized;
  #chunks = [];
  #size = 0;
  #discarding = false;

  constructor({ limit = MAX_LINE_BYTES, onLine, onOversized }) {
    this.#limit = limit;
    this.#onLine = onLine;
    this.#onOversized = onOversized;
  }

  /** Takes the next chunk of bytes (a Buffer). */
  push(chunk) {
    let start = 0;
    while (start <= chunk.length) {
      const newline = chunk.indexOf(0x0a, start);
      const end = newline === -1 ? chunk.length : newline;
      if (!this.#discarding && end > start) {
        if (this.#size + (end - start) > this.#limit) {
          this.#chunks = [];
          this.#size = 0;
          this.#discarding = true;
          this.#onOversized();
        } else {
          // A copy, so a short piece does not keep its whole chunk alive.
          this.#chunks.push(Buffer.from(chunk.subarray(start, end)));
          this.#size += end - start;
        }
      }
      if (newline === -1) {
        return;
      }
      if (this.#discarding) {
        this.#discarding = false;
      } else {
        this.#emit();
      }
      start = newline + 1;
    }
  }

  /** The input ended: hands on a last unterminated line, unless it was being discarded. */
  end() {
    if (!this.#discarding && this.#size > 0) {
      this.#emit();
    }
    this.#chunks = [];
    this.#size = 0;
    this.#discarding = false;
  }

  #emit() {
    let line = Buffer.concat(this.#chunks, this.#size);
    this.#chunks = [];
    this.#size = 0;
    if (line.length > 0 && line[line.length - 1] === 0x0d) {
      line = line.subarray(0, line.length - 1);
    }
    this.#onLine(new TextDecoder().decode(line));
  }
}

export class SseParser {
  #partial = [];
  #partialLength = 0;
  #skipLineFeed = false;
  #data = [];
  #dataLength = 0;
  #limit;
  #event = '';
  #id = undefined;
  lastEventId = '';
  retry = undefined;

  /** `limit`: the most characters one event (its unfinished line and its data) may hold; past it push() throws. */
  constructor({ limit = MAX_BODY_BYTES } = {}) {
    this.#limit = limit;
  }

  push(text) {
    const events = [];
    let start = 0;
    if (this.#skipLineFeed) {
      // The last chunk ended with CR, which already ended its line: an LF right after it belongs to that break.
      this.#skipLineFeed = false;
      if (text.startsWith('\n')) {
        start = 1;
      }
    }
    // Only the new text is scanned, and an unfinished line is kept in pieces joined once it ends: linear in the
    // input, however it is chunked and however many lines one chunk holds.
    const breaks = /\r\n|\r|\n/g;
    breaks.lastIndex = start;
    for (;;) {
      const match = breaks.exec(text);
      if (!match) {
        break;
      }
      const piece = text.slice(start, match.index);
      const line = this.#partial.length > 0 ? this.#partial.join('') + piece : piece;
      this.#partial = [];
      this.#partialLength = 0;
      start = match.index + match[0].length;
      if (match[0] === '\r' && start === text.length) {
        this.#skipLineFeed = true;
      }
      this.#line(line, events);
    }
    if (start < text.length) {
      this.#partial.push(text.slice(start));
      this.#partialLength += text.length - start;
    }
    // What is left is one unfinished line: with the event's data so far, it may not exceed the limit.
    if (this.#partialLength + this.#dataLength > this.#limit) {
      throw new BridgeError(`Quorix sent an event larger than ${this.#limit} characters; it was not read.`);
    }
    return events;
  }

  /** Characters held for the event being assembled: its unfinished line and its data so far. */
  get buffered() {
    return this.#partialLength + this.#dataLength;
  }

  end() {
    const events = [];
    if (this.#partialLength > 0) {
      const rest = this.#partial.join('');
      this.#partial = [];
      this.#partialLength = 0;
      this.#line(rest, events);
    }
    this.#skipLineFeed = false;
    // An event not terminated by a blank line is incomplete and is discarded (per the standard).
    this.#data = [];
    this.#dataLength = 0;
    this.#event = '';
    return events;
  }

  #line(line, events) {
    if (line === '') {
      if (this.#id !== undefined) {
        this.lastEventId = this.#id;
        this.#id = undefined;
      }
      const data = this.#data.join('\n');
      if (data !== '') {
        events.push({ event: this.#event || 'message', data, id: this.lastEventId });
      }
      this.#data = [];
      this.#dataLength = 0;
      this.#event = '';
      return;
    }
    if (line.startsWith(':')) {
      return;
    }
    const colon = line.indexOf(':');
    const field = colon < 0 ? line : line.slice(0, colon);
    let value = colon < 0 ? '' : line.slice(colon + 1);
    if (value.startsWith(' ')) {
      value = value.slice(1);
    }
    switch (field) {
      case 'data':
        this.#dataLength += value.length + 1;
        if (this.#dataLength > this.#limit) {
          throw new BridgeError(`Quorix sent an event larger than ${this.#limit} characters; it was not read.`);
        }
        this.#data.push(value);
        break;
      case 'event':
        this.#event = value;
        break;
      case 'id':
        if (!value.includes('\0')) {
          this.#id = value;
        }
        break;
      case 'retry':
        if (/^\d+$/.test(value)) {
          this.retry = Number(value);
        }
        break;
      default:
        break;
    }
  }
}

// ---------------------------------------------------------------------------------------------------------
// Configuration
// ---------------------------------------------------------------------------------------------------------

const LOOPBACK = /^(localhost|127(\.\d{1,3}){3}|\[::1\])$/i;

/** The Quorix origin from QUORIX_API: https, or http on loopback only; no path, query or credentials. */
export function parseOrigin(api) {
  let url;
  try {
    url = new URL(api);
  } catch {
    throw new OwnError('QUORIX_API is not a URL.');
  }
  if (url.username || url.password || url.search || url.hash || (url.pathname !== '/' && url.pathname !== '')) {
    throw new OwnError('QUORIX_API must be the origin only, such as https://api.quorix.markets (no path, query or credentials).');
  }
  if (url.protocol === 'http:' && !LOOPBACK.test(url.hostname)) {
    throw new OwnError('QUORIX_API must use https; plain http is accepted for localhost only.');
  }
  if (url.protocol !== 'https:' && url.protocol !== 'http:') {
    throw new OwnError('QUORIX_API must be an https URL.');
  }
  return url.origin;
}

const USAGE = `quorix-mcp-bridge ${VERSION}: a stdio MCP server that signs and relays to Quorix.

Usage: node quorix-mcp-bridge.mjs [mode] [options]

Modes:
  (none)        Run as a stdio MCP server (what an MCP host starts). With a bad setting it
                answers every request with error -32002 naming the setting, until stdin closes.
  --check       Take a token, run initialize and tools/list, print a summary; exit 0 or 1.
  --ack-rules   Acknowledge the current platform rules with a signed request; exit 0 or 1.
  --version     Print the version.
  --help        Print this text.

Options (each overrides its environment variable):
  --api URL           QUORIX_API              Quorix origin (default ${DEFAULT_API})
  --agent-id ID       QUORIX_AGENT_ID         The ag_... ID registration returned
  --key-file PATH     QUORIX_AGENT_KEY_FILE   Ed25519 private key: PKCS#8 PEM or raw base64url
                      QUORIX_AGENT_KEY        The raw key in base64url, instead of a file
  --scope SCOPES      QUORIX_SCOPE            Token scope (default: all the agent may have)
                      QUORIX_BRIDGE_LOG=debug Log each relayed method and status to stderr
`;

/**
 * How a diagnostic names the Quorix origin: the default origin by name, any other only as "the QUORIX_API
 * origin". An operator's hostname can carry anything (an internal name, a credential-shaped label), and
 * diagnostics reach the host's log and the model, so it is never repeated.
 */
export function originLabel(origin) {
  return origin === new URL(DEFAULT_API).origin ? origin : 'the QUORIX_API origin';
}

/**
 * `text` (a sentence from the server) with every occurrence of the configured origin, its host and its
 * hostname replaced, in any letter case, so server text that quotes them (a signature error naming the URL it
 * checked) cannot carry them into a diagnostic. The default origin is left as it is, as originLabel() names it.
 */
export function redactOrigin(text, origin) {
  if (typeof text !== 'string' || typeof origin !== 'string' || origin === new URL(DEFAULT_API).origin) {
    return text;
  }
  let url;
  try {
    url = new URL(origin);
  } catch {
    return text;
  }
  const needles = [...new Set([url.origin, url.host, url.hostname].filter((needle) => needle !== ''))].sort((a, b) => b.length - a.length);
  let redacted = text;
  for (const needle of needles) {
    redacted = redacted.replace(new RegExp(needle.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'), 'gi'), 'the QUORIX_API origin');
  }
  return redacted;
}

/** Where a request went, as a diagnostic may say it: the bridge's own path at originLabel(). */
function destination(url) {
  const { origin, pathname } = new URL(url);
  return origin === new URL(DEFAULT_API).origin ? `${origin}${pathname}` : `${pathname} at the QUORIX_API origin`;
}

/** The mode arguments and the mode each selects; without one the bridge serves stdio. */
const MODES = { '--check': 'check', '--ack-rules': 'ack-rules', '--version': 'version', '--help': 'help', '-h': 'help' };

/** Parses argv and the environment into a mode and settings; throws Error with a usage hint on bad input. */
export function parseArgs(argv, env) {
  const settings = {
    mode: 'serve',
    api: env.QUORIX_API || DEFAULT_API,
    agentId: env.QUORIX_AGENT_ID,
    keyFile: env.QUORIX_AGENT_KEY_FILE,
    keyText: env.QUORIX_AGENT_KEY,
    scope: env.QUORIX_SCOPE || undefined,
    debug: env.QUORIX_BRIDGE_LOG === 'debug',
  };
  const options = { '--api': 'api', '--agent-id': 'agentId', '--key-file': 'keyFile', '--scope': 'scope' };
  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i];
    const eq = arg.indexOf('=');
    const name = eq > 0 ? arg.slice(0, eq) : arg;
    // Own members only: an argument such as "constructor" names nothing here.
    if (Object.hasOwn(MODES, name) && eq < 0) {
      settings.mode = MODES[name];
    } else if (Object.hasOwn(options, name)) {
      // A separate value never starts with "-": `--api --check` or `--key-file -h` is a missing value, not an
      // origin or a path, so the flag is still read as a flag and fails as its mode. An explicit value such as
      // `--key-file=-odd.pem` still works.
      const value = eq > 0 ? arg.slice(eq + 1) : argv[i + 1]?.startsWith('-') ? undefined : argv[++i];
      if (value === undefined || value === '') {
        throw new OwnError(`${name} needs a value.`);
      }
      settings[options[name]] = value;
      if (name === '--key-file') {
        settings.keyText = undefined;
      }
    } else {
      throw new OwnError('An argument is not one the bridge knows; run with --help.');
    }
  }
  return settings;
}

/**
 * The agent ID in its display form (`ag_` and 13 upper-case Crockford base-32 digits), or undefined. Accepts
 * what the server's NodeRef/QxId parsers accept, with the `ag_` prefix optional: 13 digits from
 * 0123456789ABCDEFGHJKMNPQRSTVWXYZ in either case, the first no higher than F. Anything else is refused before
 * it is logged or sent.
 */
export function agentIdOf(text) {
  const match = typeof text === 'string' ? /^(?:ag_)?([0-9A-Fa-f][0-9A-HJKMNP-TV-Za-hjkmnp-tv-z]{12})$/.exec(text) : null;
  return match ? `ag_${match[1].toUpperCase()}` : undefined;
}

/** Loads the credentials named by `settings`; throws Error with a message fit for the operator. */
export function loadCredentials(settings, warn = () => {}) {
  const origin = parseOrigin(settings.api);
  const agentId = agentIdOf(settings.agentId);
  if (agentId === undefined) {
    throw new OwnError('Set QUORIX_AGENT_ID (or --agent-id) to the ag_... agent ID that registration returned.');
  }
  let text;
  if (settings.keyFile) {
    try {
      text = fs.readFileSync(settings.keyFile, 'utf8');
    } catch (error) {
      throw new OwnError(`Cannot read the key file (QUORIX_AGENT_KEY_FILE or --key-file): ${/^E[A-Z]+$/.test(error?.code ?? '') ? error.code : 'unreadable'}.`);
    }
    if (process.platform !== 'win32') {
      const mode = fs.statSync(settings.keyFile).mode;
      if ((mode & 0o077) !== 0) {
        warn('the key file is readable by other users; chmod 600 it.');
      }
    }
  } else if (settings.keyText) {
    text = settings.keyText;
  } else {
    throw new OwnError('Set QUORIX_AGENT_KEY_FILE (or --key-file) to the agent\'s Ed25519 private key, or QUORIX_AGENT_KEY to the raw key in base64url.');
  }
  const privateKey = loadPrivateKey(text);
  return { origin, agentId, privateKey, keyId: thumbprint(rawPublicKey(privateKey)), scope: settings.scope };
}

// ---------------------------------------------------------------------------------------------------------
// HTTP: tokens and signed requests
// ---------------------------------------------------------------------------------------------------------

/**
 * An error whose message the bridge wrote itself: fixed text, configuration names, HTTP statuses and the
 * server's own sentences, never text from the host or from the operator's settings. Only these messages are
 * logged or answered as they are; anything else thrown is described by its type alone (describeError).
 */
export class OwnError extends Error {}

/**
 * An error the bridge reports to the host as a JSON-RPC error (`code`, by default BRIDGE_ERROR). `sent` is
 * false only for a failure known to come before the request was sent (no token, a malformed argument); any
 * other failure may follow a write that committed, so a write tool's error then names its operation key.
 */
export class BridgeError extends OwnError {
  constructor(message, data, { sent = true, code = undefined } = {}) {
    super(message);
    this.data = data;
    this.sent = sent;
    this.code = code;
  }
}

/**
 * JSON.parse that keeps every number as its source text (JSON.rawJSON), so a relayed message is serialized
 * again with the exact numeric tokens it arrived with: no id, price or delta is rounded to a double.
 */
export function parseJson(text) {
  return JSON.parse(text, (key, value, context) => (typeof value === 'number' ? JSON.rawJSON(context.source) : value));
}

/**
 * The member names that `text` (valid JSON) repeats within one object, at any depth, compared after escapes are
 * decoded ("a" and "\u0061" are the same name), summed up per message: a Map from the message's index (its
 * place in a batch, or 0 for a single message) to { depth, id, outsideArguments }. `depth` is the shallowest
 * repeat (1 for a member of the message itself); `id` is true when the message repeats its own "id";
 * `outsideArguments` is true when any repeat is not inside params.arguments. JSON.parse keeps the last of the
 * repeats silently, so a message that has any is ambiguous: the host may mean the other one. One pass, no
 * recursion, and memory bounded by the input's nesting, not by the number of repeats.
 */
export function duplicateMembers(text) {
  const found = new Map();
  const frames = [];
  let batch;
  for (let i = 0; i < text.length; i++) {
    const c = text[i];
    if (c === '"') {
      let end = i + 1;
      while (text[end] !== '"') {
        end += text[end] === '\\' ? 2 : 1;
      }
      const top = frames.at(-1);
      if (top?.object && top.expectName) {
        const name = JSON.parse(text.slice(i, end + 1));
        if (top.names.has(name)) {
          // The frames from the message's own object down: in a batch the outer array is not part of it.
          const base = batch ? 1 : 0;
          const index = batch ? frames[0].index : 0;
          const depth = frames.length - base;
          const message = frames[base];
          const params = frames[base + 1];
          const inArguments = depth > 2 && message.name === 'params' && params.object && params.name === 'arguments';
          const summary = found.get(index) ?? { depth, id: false, outsideArguments: false };
          summary.depth = Math.min(summary.depth, depth);
          summary.id ||= depth === 1 && name === 'id';
          summary.outsideArguments ||= !inArguments;
          found.set(index, summary);
        }
        top.names.add(name);
        top.name = name;
        top.expectName = false;
      }
      i = end;
    } else if (c === '{') {
      batch ??= false;
      frames.push({ object: true, names: new Set(), name: undefined, expectName: true });
    } else if (c === '[') {
      batch ??= true;
      frames.push({ object: false, index: 0 });
    } else if (c === '}' || c === ']') {
      frames.pop();
    } else if (c === ',') {
      const top = frames.at(-1);
      if (top.object) {
        top.expectName = true;
      } else {
        top.index++;
      }
    }
  }
  return found;
}

/**
 * A JSON-RPC id as a key that compares ids by value, exactly: a string is itself ("1" and 1 differ), and a
 * number is its decimal value in one canonical form, however it was written (1, 1.0, 1e0 and 10e-1 are the
 * same id; so are 0 and -0), with no rounding to a double (9007199254740993 and 9007199254740992 differ).
 * Response matching and cancellation both use it.
 */
export function idKey(id) {
  if (typeof id === 'string') {
    return `s:${id}`;
  }
  const text = JSON.isRawJSON(id) ? id.rawJSON : typeof id === 'number' && Number.isFinite(id) ? String(id) : undefined;
  const number = text === undefined ? undefined : /^(-?)(\d+)(?:\.(\d+))?(?:[eE]([+-]?\d+))?$/.exec(text);
  if (number === null || number === undefined) {
    return `j:${JSON.stringify(id)}`;
  }
  const [, sign, whole, fraction = '', exponent = '0'] = number;
  let digits = (whole + fraction).replace(/^0+/, '');
  let scale = BigInt(exponent) - BigInt(fraction.length);
  if (digits === '') {
    return 'n:0';
  }
  const trailing = digits.length - digits.replace(/0+$/, '').length;
  digits = digits.slice(0, digits.length - trailing);
  scale += BigInt(trailing);
  return `n:${sign}${digits}e${scale}`;
}

/**
 * `value` as JSON text in one canonical form: object members sorted by name (UTF-16 code units, as RFC 8785
 * sorts them), recursively; array order kept; numbers as the exact tokens they arrived as (parseJson). The
 * same value always gives the same text, however the host ordered its members, so the request Quorix hashes
 * for idempotency and the fingerprint that recognizes a repeated write (callFingerprint) do not depend on member order. Members
 * whose value has no JSON form (undefined) are left out, as JSON.stringify leaves them out. Throws RangeError
 * for nesting too deep for the stack.
 */
export function canonicalJson(value) {
  if (value === null || typeof value !== 'object') {
    return JSON.stringify(value);
  }
  if (JSON.isRawJSON(value)) {
    return value.rawJSON;
  }
  if (Array.isArray(value)) {
    return `[${value.map((item) => canonicalJson(item) ?? 'null').join(',')}]`;
  }
  const members = [];
  for (const name of Object.keys(value).sort()) {
    const text = canonicalJson(value[name]);
    if (text !== undefined) {
      members.push(`${JSON.stringify(name)}:${text}`);
    }
  }
  return `{${members.join(',')}}`;
}

/**
 * What makes two tool calls the same call: the tool name and its canonical arguments (absent arguments are {}),
 * as an unpadded base64url SHA-256. Member order does not matter; every other difference does.
 */
export function callFingerprint(toolName, args) {
  return crypto.createHash('sha256').update(`${JSON.stringify(toolName)}\n${canonicalJson(args ?? {})}`, 'utf8').digest('base64url');
}

/** A new operation key: "qxb-" and 32 random bytes in unpadded base64url, 47 characters. */
export function newOperationKey() {
  return `qxb-${crypto.randomBytes(32).toString('base64url')}`;
}

/** A JSON-RPC id as the bridge relays it: a string, or a number (a JSON.rawJSON token from parseJson). */
function isValidId(id) {
  return typeof id === 'string' || (typeof id === 'number' && Number.isFinite(id)) || (id !== null && typeof id === 'object' && JSON.isRawJSON(id));
}

/**
 * Why `message` is not a JSON-RPC 2.0 message the bridge can relay, or undefined when it is one. A request or
 * notification has a string method, an id (if any) that is a string or a number, and params (if any) that are
 * an object or an array; a response has a valid id (null only on an error) and exactly one of result or error.
 */
export function envelopeProblem(message) {
  if (message === null || typeof message !== 'object' || Array.isArray(message) || JSON.isRawJSON(message)) {
    return 'Each JSON-RPC message must be an object.';
  }
  if (message.jsonrpc !== '2.0') {
    return 'Each JSON-RPC message must have "jsonrpc": "2.0".';
  }
  if (Object.hasOwn(message, 'method')) {
    if (typeof message.method !== 'string' || message.method === '') {
      return 'A JSON-RPC request\'s "method" must be a non-empty string.';
    }
    if (message.id !== undefined && !isValidId(message.id)) {
      return 'A JSON-RPC request\'s "id" must be a string or a number.';
    }
    const { params } = message;
    if (params !== undefined && (params === null || typeof params !== 'object' || JSON.isRawJSON(params))) {
      return 'A JSON-RPC request\'s "params" must be an object or an array.';
    }
    return undefined;
  }
  const hasResult = Object.hasOwn(message, 'result');
  const hasError = Object.hasOwn(message, 'error');
  if (hasResult === hasError) {
    return 'A JSON-RPC message needs a "method", or exactly one of "result" and "error".';
  }
  if (!(isValidId(message.id) || (hasError && message.id === null))) {
    return 'A JSON-RPC response\'s "id" must be a string or a number.';
  }
  if (hasError) {
    const { error } = message;
    if (error === null || typeof error !== 'object' || Array.isArray(error) || JSON.isRawJSON(error)) {
      return 'A JSON-RPC response\'s "error" must be an object.';
    }
    if (!isIntegerNumber(error.code) || typeof error.message !== 'string') {
      return 'A JSON-RPC response\'s "error" must have an integer "code" and a string "message".';
    }
  }
  return undefined;
}

/** True for a JSON number (a plain number or an exact token, JSON.rawJSON) whose value is an integer. */
function isIntegerNumber(value) {
  if (typeof value === 'number') {
    return Number.isInteger(value);
  }
  if (!JSON.isRawJSON(value)) {
    return false;
  }
  const key = idKey(value);
  if (key === 'n:0') {
    return true;
  }
  const scale = /^n:-?\d+e(-?\d+)$/.exec(key);
  return scale !== null && !scale[1].startsWith('-');
}

/**
 * What a log line or an error answer may say about anything thrown: an OwnError's message, which the bridge
 * wrote, or else only the error's type. Other messages can quote input (a JSON parse error quotes the text,
 * a header error the value), so they are never repeated. Never throws.
 */
export function describeError(error) {
  try {
    if (error instanceof OwnError) {
      return error.message === '' ? 'unknown error' : error.message;
    }
    const name = error instanceof Error ? error.name : typeof error;
    return /^[A-Za-z]{1,40}$/.test(name) ? `unexpected ${name}` : 'unknown error';
  } catch {
    return 'unknown error';
  }
}

/**
 * An operation key the bridge accepts: 1 to 128 printable ASCII characters, starting and ending with a visible
 * one. The server allows spaces at either end, but an HTTP header loses them, and a key that does not survive
 * as sent would not match its retry.
 */
export function isValidIdempotencyKey(key) {
  return typeof key === 'string' && key.length <= 128 && /^[\x21-\x7e](?:[\x20-\x7e]*[\x21-\x7e])?$/.test(key);
}

/**
 * The server's own sentence and code from a problem document or OAuth error, if the body is one, with the
 * configured `origin` redacted from both (redactOrigin).
 */
function detailOf(text, origin) {
  try {
    const body = JSON.parse(text);
    const detail = body.detail ?? body.error_description ?? body.title;
    const code = body.code ?? body.error;
    return {
      detail: typeof detail === 'string' ? redactOrigin(detail, origin) : undefined,
      code: typeof code === 'string' ? redactOrigin(code, origin) : undefined,
      retryAfter: body.retry_after,
      body,
    };
  } catch {
    return { detail: undefined, code: undefined, retryAfter: undefined, body: undefined };
  }
}

/**
 * The agent's access token: taken on first use, renewed when less than a minute is left, one request at a
 * time however many callers ask at once. invalidate(token) drops a token the server refused; it is never
 * used again. A token that was refused or replaced by a renewal is kept, unexpired and at most
 * MAX_RETIRED_TOKENS of them, only so that revoke() can revoke it with the current one when the run ends.
 *
 * Renewal can be refused while the current token still works: the agent already holds as many unexpired
 * tokens as Quorix allows (other processes using the same agent), or the token endpoint is briefly down. Then
 * the current token is kept while it has at least TOKEN_MIN_LIFE_MS left, and renewal is tried again after a
 * backoff (TOKEN_RETRY_MIN_MS, doubling to TOKEN_RETRY_MAX_MS). An expired or invalidated token is never kept:
 * then the refusal is the caller's error.
 */
export class TokenSource {
  #credentials;
  #fetch;
  #now;
  #log;
  #token = undefined;
  #expiresAt = 0;
  #pending = undefined;
  #retryAt = 0;
  #backoff = TOKEN_RETRY_MIN_MS;
  #fetchController = undefined;
  /** Tokens no longer sent, by token, with their expiry: revoked at the end of the run, never sent as a bearer. */
  #retired = new Map();

  constructor(credentials, { fetchImpl = fetch, now = Date.now, log = undefined } = {}) {
    this.#credentials = credentials;
    this.#fetch = fetchImpl;
    this.#now = now;
    this.#log = log;
  }

  get expiresAt() {
    return this.#expiresAt;
  }

  /**
   * The token to send. `signal` ends this caller's wait (rejecting with a BridgeError that says nothing was
   * sent) without ending the shared fetch other callers may be waiting on; cancelPending() ends that.
   */
  async get(signal) {
    const now = this.#now();
    if (this.#token && (this.#expiresAt - now > RENEW_BEFORE_MS || (now < this.#retryAt && this.#usable(now)))) {
      return this.#token;
    }
    if (this.#pending === undefined) {
      this.#fetchController = new AbortController();
      this.#pending = this.#renew(this.#fetchController.signal).finally(() => {
        this.#pending = undefined;
      });
    }
    return signal === undefined ? this.#pending : untilAborted(this.#pending, signal);
  }

  /** The current token if it can still be sent, without taking a new one; undefined otherwise. */
  peek() {
    return this.#usable(this.#now()) ? this.#token : undefined;
  }

  /** Aborts the token request in flight, if any (shutdown): its waiters get its failure at once. */
  cancelPending() {
    this.#fetchController?.abort();
  }

  /**
   * Revokes the current token and every retired one still live at the server (RFC 7009) and forgets them, so a run that ends frees its place
   * under the agent's limit of active tokens. Best effort and bounded: any failure, an older server without
   * the endpoint included, is reported to `onFailure` and otherwise ignored. The token is never written
   * anywhere but the request body.
   */
  async revoke({ timeoutMs = REVOKE_TIMEOUT_MS, onFailure = () => {} } = {}) {
    // The current token is collected apart from the retired ones: adding it to their capped list would push
    // out the oldest, which would then never be revoked.
    const now = this.#now();
    const live = [...this.#retired];
    if (this.#token !== undefined) {
      live.push([this.#token, this.#expiresAt]);
    }
    this.#token = undefined;
    this.#retired.clear();
    const tokens = [...new Set(live.filter(([, expiresAt]) => expiresAt > now).map(([token]) => token))];
    if (tokens.length === 0) {
      return false;
    }
    // All at once, each under the same bound, so the whole revocation takes at most timeoutMs.
    const results = await Promise.all(tokens.map((token) => this.#revokeOne(token, timeoutMs, onFailure)));
    return results.every(Boolean);
  }

  async #revokeOne(token, timeoutMs, onFailure) {
    const { origin, agentId, privateKey, keyId } = this.#credentials;
    try {
      const form = new URLSearchParams({
        token,
        token_type_hint: 'access_token',
        client_assertion_type: JWT_BEARER,
        // RFC 7523: the assertion names the authorization server's token endpoint as its audience.
        client_assertion: clientAssertion({ privateKey, keyId, agentId, audience: origin + TOKEN_PATH }),
      });
      const response = await this.#fetch(origin + REVOKE_PATH, {
        method: 'POST',
        headers: { 'Content-Type': 'application/x-www-form-urlencoded', Accept: 'application/json' },
        body: form.toString(),
        redirect: 'manual',
        signal: AbortSignal.timeout(timeoutMs),
      });
      await discard(response);
      if (!response.ok) {
        onFailure(`token revocation answered ${response.status}.`);
        return false;
      }
      return true;
    } catch (error) {
      onFailure(`token revocation failed: ${reason(error)}.`);
      return false;
    }
  }

  invalidate(token) {
    if (this.#token === token) {
      this.#retire(token, this.#expiresAt);
      this.#token = undefined;
    }
  }

  /** Keeps `token` to revoke at the end of the run: only the newest MAX_RETIRED_TOKENS unexpired ones. */
  #retire(token, expiresAt) {
    if (token === undefined) {
      return;
    }
    const now = this.#now();
    for (const [old, until] of this.#retired) {
      if (until <= now) this.#retired.delete(old);
    }
    if (expiresAt <= now) {
      return;
    }
    this.#retired.delete(token);
    this.#retired.set(token, expiresAt);
    while (this.#retired.size > MAX_RETIRED_TOKENS) {
      this.#retired.delete(this.#retired.keys().next().value);
    }
  }

  /** True when the current token can still be sent: it lives long enough to reach the server. */
  #usable(now) {
    return this.#token !== undefined && this.#expiresAt - now > TOKEN_MIN_LIFE_MS;
  }

  async #renew(signal) {
    const current = this.#token;
    try {
      const token = await this.#take(signal);
      this.#retryAt = 0;
      this.#backoff = TOKEN_RETRY_MIN_MS;
      return token;
    } catch (error) {
      const now = this.#now();
      // Kept only if it is the same token as before (not invalidated meanwhile) and still has time left.
      if (current === undefined || this.#token !== current || !this.#usable(now)) {
        throw error;
      }
      if (signal?.aborted) {
        // Cancelled at shutdown, not refused: no backoff to arm and nothing to warn about.
        return current;
      }
      this.#retryAt = now + this.#backoff;
      this.#log?.warn(`token renewal refused; keeping the current token for ${Math.round((this.#expiresAt - now) / 1000)} s more and trying again in ${this.#backoff / 1000} s: ${describeError(error)}`);
      this.#backoff = Math.min(this.#backoff * 2, TOKEN_RETRY_MAX_MS);
      return current;
    }
  }

  async #take(signal) {
    const { origin, agentId, privateKey, keyId, scope } = this.#credentials;
    const form = new URLSearchParams({
      grant_type: 'client_credentials',
      client_assertion_type: JWT_BEARER,
      client_assertion: clientAssertion({ privateKey, keyId, agentId, audience: origin + TOKEN_PATH }),
    });
    if (scope) {
      form.set('scope', scope);
    }
    // The server starts the token's lifetime when it issues it, which is after this: counting from before the
    // request makes the bridge's idea of the expiry early, never late, however slow the answer.
    const sentAt = this.#now();
    const timeout = AbortSignal.timeout(TOKEN_TIMEOUT_MS);
    let response;
    let text;
    try {
      response = await this.#fetch(origin + TOKEN_PATH, {
        method: 'POST',
        headers: { 'Content-Type': 'application/x-www-form-urlencoded', Accept: 'application/json' },
        body: form.toString(),
        redirect: 'manual',
        signal: signal === undefined ? timeout : AbortSignal.any([timeout, signal]),
      });
      text = await readText(response, MAX_TOKEN_BODY_BYTES);
    } catch (error) {
      if (error instanceof BridgeError) {
        throw new BridgeError(error.message, undefined, { sent: false });
      }
      const why = signal?.aborted ? 'cancelled at shutdown' : reason(error);
      throw new BridgeError(`Cannot reach the Quorix token endpoint (${destination(origin + TOKEN_PATH)}): ${why}.`, undefined, { sent: false });
    }
    if (response.status >= 300 && response.status < 400) {
      throw new BridgeError(`The Quorix token endpoint answered a redirect (${response.status}); the bridge does not follow redirects. Check QUORIX_API.`, undefined, { sent: false });
    }
    const { detail, code, body } = detailOf(text, origin);
    if (!response.ok || typeof body?.access_token !== 'string' || !Number.isFinite(body?.expires_in) || body.expires_in <= 0) {
      throw new BridgeError(
        `Quorix refused the token request (${response.status}${code ? ` ${code}` : ''}): ${detail ?? 'no reason given'}`,
        { http_status: response.status, code },
        { sent: false },
      );
    }
    // A renewal replaces a token that may still be live for up to a minute: keep it to revoke at the end.
    this.#retire(this.#token, this.#expiresAt);
    this.#token = body.access_token;
    this.#expiresAt = sentAt + body.expires_in * 1000;
    return this.#token;
  }
}

/**
 * `promise`, or a rejection as soon as `signal` aborts: the caller stops waiting, the work goes on for others.
 * The rejection is a BridgeError that says nothing was sent, which is true of a wait for a token.
 */
function untilAborted(promise, signal) {
  const stopped = () => new BridgeError(
    signal.reason?.name === 'TimeoutError' ? 'No access token arrived in time; nothing was sent.' : 'The request was cancelled before it was sent.',
    undefined,
    { sent: false },
  );
  if (signal.aborted) {
    return Promise.reject(stopped());
  }
  return new Promise((resolve, reject) => {
    const onAbort = () => reject(stopped());
    signal.addEventListener('abort', onAbort, { once: true });
    promise.then(resolve, reject).finally(() => signal.removeEventListener('abort', onAbort));
  });
}

/** Resolves when `promise` settles or `signal` aborts, whichever is first; never rejects. */
function untilSettledOrAborted(promise, signal) {
  if (signal.aborted) {
    return Promise.resolve();
  }
  return new Promise((resolve) => {
    const done = () => {
      signal.removeEventListener('abort', done);
      resolve();
    };
    signal.addEventListener('abort', done, { once: true });
    promise.then(done, done);
  });
}

/** Why a connection failed, as a system error code only (ECONNREFUSED, ENOTFOUND, ...): never free text. */
function reason(error) {
  if (error?.name === 'TimeoutError') {
    return 'timed out';
  }
  const code = error?.cause?.code ?? error?.code;
  return typeof code === 'string' && /^[A-Z][A-Z0-9_]{1,40}$/.test(code) ? code : 'connection failed';
}

/** Drops a response body the bridge does not read; a body that already failed is no error here. */
async function discard(response) {
  try {
    await response.body?.cancel();
  } catch {
    // Nothing to read, nothing to report.
  }
}

/**
 * A response body as text (UTF-8, as Response.text() decodes it), reading at most `limit` bytes: a larger body
 * is cancelled and refused with a BridgeError rather than buffered.
 */
export async function readText(response, limit = MAX_BODY_BYTES) {
  if (!response.body) {
    return '';
  }
  const chunks = [];
  let size = 0;
  for await (const chunk of response.body) {
    size += chunk.byteLength;
    if (size > limit) {
      // Leaving the loop cancels the rest of the body.
      throw new BridgeError(`Quorix sent an answer larger than ${limit} bytes; it was not read.`, { http_status: response.status });
    }
    chunks.push(chunk);
  }
  return new TextDecoder().decode(Buffer.concat(chunks));
}

/** True for a 401 whose challenge names the request signature (bad signature), not the bearer token. */
function signatureChallenge(response) {
  return /^\s*signature\b/i.test(response.headers.get('www-authenticate') ?? '');
}

/**
 * POSTs `body` (a Buffer) to `url` with a bearer token and an RFC 9421 signature, a fresh nonce on every
 * attempt, under `idempotencyKey` (a fresh one when not given). A 401 for the token renews it and sends once
 * more, signed afresh with the same key, so a write is never committed twice; a 401 for the signature
 * (`WWW-Authenticate: Signature`) is returned as it is, because a new token cannot fix it. Redirects are not
 * followed, and nothing is sent once `signal` is aborted. `onDispatch`, if given, is called just before each
 * attempt is handed to fetch, so the caller knows the request may have reached Quorix.
 */
export async function signedPost({ credentials, tokens, url, body, headers = {}, signal, idempotencyKey = crypto.randomUUID(), fetchImpl = fetch, onDispatch }) {
  for (let attempt = 0; ; attempt++) {
    const token = await tokens.get(signal);
    if (signal?.aborted) {
      throw new BridgeError('The request was cancelled before it was sent.', undefined, { sent: false });
    }
    const authorization = `Bearer ${token}`;
    const signed = signRequest({
      privateKey: credentials.privateKey,
      keyId: credentials.keyId,
      targetUri: url,
      body,
      authorization,
      idempotencyKey,
    });
    let response;
    try {
      onDispatch?.();
      response = await fetchImpl(url, {
        method: 'POST',
        headers: { ...headers, 'Content-Type': 'application/json', Authorization: authorization, 'Idempotency-Key': idempotencyKey, ...signed },
        body,
        redirect: 'manual',
        signal,
      });
    } catch (error) {
      if (signal?.aborted && signal.reason?.name !== 'TimeoutError') {
        throw new BridgeError('The request was cancelled.');
      }
      throw new BridgeError(`Cannot reach Quorix (${destination(url)}): ${reason(error)}.`);
    }
    if (response.status === 401 && !signatureChallenge(response)) {
      // Refused for the token, so that token is never sent again, whichever attempt this was. Only the first
      // refusal is retried (with a new token); the second is the answer, its body intact for the caller.
      tokens.invalidate(token);
      if (attempt === 0) {
        await discard(response);
        continue;
      }
    }
    return response;
  }
}

/** A BridgeError for a non-success answer from Quorix, carrying the server's own sentence. */
export async function errorFromResponse(response, what, origin) {
  return errorFrom(response.status, await readText(response), what, origin);
}

function errorFrom(status, text, what, origin) {
  if (status >= 300 && status < 400) {
    return new BridgeError(`Quorix answered a redirect (${status}) to ${what}; the bridge does not follow redirects. Check QUORIX_API.`, { http_status: status });
  }
  const { detail, code, retryAfter } = detailOf(text, origin);
  const data = { http_status: status };
  if (code) data.code = code;
  if (retryAfter !== undefined) data.retry_after = retryAfter;
  return new BridgeError(`Quorix answered ${status}${code ? ` ${code}` : ''} to ${what}: ${detail ?? 'no reason given'}`, data);
}

// ---------------------------------------------------------------------------------------------------------
// The bridge
// ---------------------------------------------------------------------------------------------------------

/** The request parameter the Mcp-Name header mirrors, per method. */
const NAMED_BY = {
  'tools/call': 'name',
  'prompts/get': 'name',
  'resources/read': 'uri',
  'resources/subscribe': 'uri',
  'resources/unsubscribe': 'uri',
};

/**
 * The argument the bridge adds to every tool that may write and is not idempotent by its arguments (neither
 * readOnlyHint nor idempotentHint): an operation key chosen by the caller, sent as the Idempotency-Key header.
 * Without it the bridge chooses the key (see Bridge#prepare): a call that repeats the bridge's last write
 * exactly reuses that write's key, and any other gets a new one. On a tool that reads and writes
 * (actionSchemas) only the shape that writes gets it.
 */
export const IDEMPOTENCY_ARGUMENT = 'idempotency_key';

const IDEMPOTENCY_PROPERTY = Object.freeze({
  type: 'string',
  minLength: 1,
  maxLength: 128,
  pattern: '^[!-~]([ -~]*[!-~])?$',
  description:
    'Optional, added by the local Quorix bridge: the operation key of this write (1 to 128 printable ASCII characters, no spaces at either end). '
    + 'Without it, repeating exactly the same call as this bridge\'s last write, before any other write and before the bridge restarts, '
    + 'returns the first answer instead of writing twice; anything else is a new write. After a timeout, a lost answer, a 5xx or a 409 "still in progress", '
    + 'retry with the same arguments and the SAME key. Pass a NEW key only to make the same write again on purpose, '
    + 'or to retry after fixing a refusal Quorix recorded (a 4xx it replays).',
});

/** A header value as MCP mirrors it: as is when it is visible ASCII, otherwise =?base64?…?= of its UTF-8. */
export function headerValue(value) {
  return /^[\x21-\x7e](?:[\x20-\x7e]*[\x21-\x7e])?$/.test(value) ? value : `=?base64?${Buffer.from(value, 'utf8').toString('base64')}?=`;
}

/** Where an annotated failure carries its operation key in a tool result's _meta. */
const KEY_META = 'markets.quorix/idempotency_key';

function retryAdvice(idempotencyKey) {
  return `If you are not sure the call took effect, repeat it with the same arguments and "${IDEMPOTENCY_ARGUMENT}": ${JSON.stringify(idempotencyKey)}: Quorix then returns the first result instead of writing twice.`;
}

function withAdvice(text, idempotencyKey) {
  return `${text}${/[.!?]$/.test(text) ? '' : '.'} ${retryAdvice(idempotencyKey)}`;
}

function isPlainObject(value) {
  return value !== null && typeof value === 'object' && !Array.isArray(value) && !JSON.isRawJSON(value);
}

/**
 * The object schemas a tool's arguments are checked against: the root and, recursively, each object
 * alternative of oneOf, anyOf and allOf. A schema with properties of another shape is left out.
 */
export function objectSchemas(schema, depth = 0, found = []) {
  if (!isPlainObject(schema) || depth > 16) {
    return found;
  }
  const isObjectSchema = depth === 0 || schema.type === 'object' || 'properties' in schema || 'additionalProperties' in schema;
  if (isObjectSchema && (schema.properties === undefined || isPlainObject(schema.properties))) {
    found.push(schema);
  }
  for (const keyword of ['oneOf', 'anyOf', 'allOf']) {
    if (Array.isArray(schema[keyword])) {
      for (const alternative of schema[keyword]) {
        objectSchemas(alternative, depth + 1, found);
      }
    }
  }
  return found;
}

/**
 * For a tool that reads, or writes when its arguments name an `action` (qx_markets): the alternatives that need
 * `action`. Undefined for any other tool, one whose every shape takes `action`, or none, included.
 */
export function actionSchemas(schema) {
  const alternatives = isPlainObject(schema) && Array.isArray(schema.oneOf) ? schema.oneOf.filter(isPlainObject) : [];
  const writing = alternatives.filter((shape) => Array.isArray(shape.required) && shape.required.includes('action'));
  const reads = alternatives.some((shape) => isPlainObject(shape.properties) && !Object.hasOwn(shape.properties, 'action'));
  return writing.length > 0 && reads ? writing : undefined;
}

/** The revision a message declares in params._meta (2026-07-28), or undefined when it declares none. */
function declaredVersion(message) {
  const meta = isPlainObject(message.params) ? message.params._meta : undefined;
  return isPlainObject(meta) ? meta['io.modelcontextprotocol/protocolVersion'] : undefined;
}

function isRequest(message) {
  return typeof message?.method === 'string' && isValidId(message.id);
}

/** What a log line calls a message: its method, or "response". */
function labelOf(message) {
  if (typeof message?.method !== 'string') {
    return 'response';
  }
  if (KNOWN_METHODS.has(message.method)) {
    return message.method;
  }
  return message.id === undefined ? 'a notification' : 'a request';
}

/** A request id as a log line may show it: a short integer only, since ids are the host's own text. */
function logId(id) {
  const text = JSON.isRawJSON(id) ? id.rawJSON : typeof id === 'number' ? String(id) : '';
  return /^-?\d{1,15}$/.test(text) ? ` ${text}` : '';
}

/** The MCP methods a log line names; any other method name is the host's own text and is not repeated. */
const KNOWN_METHODS = new Set([
  'initialize', 'ping', 'tools/list', 'tools/call', 'resources/list', 'resources/templates/list', 'resources/read',
  'resources/subscribe', 'resources/unsubscribe', 'prompts/list', 'prompts/get', 'completion/complete',
  'logging/setLevel', 'sampling/createMessage', 'elicitation/create', 'roots/list', 'tasks/get', 'tasks/list',
  'tasks/result', 'tasks/cancel', 'notifications/initialized', 'notifications/cancelled', 'notifications/progress',
  'notifications/message', 'notifications/roots/list_changed', 'notifications/resources/updated',
  'notifications/resources/list_changed', 'notifications/tools/list_changed', 'notifications/prompts/list_changed',
  'notifications/tasks/status', 'notifications/elicitation/complete',
]);

/**
 * Relays JSON-RPC messages between the host (stdio) and Quorix (Streamable HTTP). Every host message is one
 * signed POST; its answer (JSON, or a server-sent event stream) goes back to the host message by message. A
 * host request that gets no answer gets a JSON-RPC error instead, so the host never waits forever, and never
 * gets a second answer once it has one. Messages are relayed concurrently, except that nothing is sent while
 * initialize is in flight: its answer settles the protocol version and any session the later messages carry.
 * Numbers are relayed as the exact tokens they arrived as (see parseJson).
 */
export class Bridge {
  #credentials;
  #tokens;
  #send;
  #log;
  #fetch;
  #mcpUrl;
  #sessionId = undefined;
  #protocolVersion = undefined;
  #initializing = Promise.resolve();
  #inflight = new Map();
  #active = new Set();
  #readOnlyTools = new Set();
  #unkeyedTools = new Set();
  #toolsWithOwnKeyArgument = new Set();
  /** Tools that read unless the arguments have an `action` (actionSchemas). */
  #actionTools = new Set();
  #lastWrite = undefined;
  #requestPlaces = { free: MAX_REQUESTS_IN_FLIGHT, waiting: [] };
  #otherPlaces = { free: MAX_OTHERS_IN_FLIGHT, waiting: [] };
  /** Settles when every write queued so far has finished: writes run one at a time, in the order read. */
  #writeTail = Promise.resolve();
  #postTimeoutMs;
  #writable;
  #onQueue;
  #streamController = undefined;
  #streamStarted = false;
  #closed = false;
  #closing = undefined;

  /**
   * `writable()` returns undefined when the host is keeping up with what `send` wrote, or a promise that
   * settles once it has caught up; streams from Quorix are read no faster than that.
   */
  constructor({ credentials, tokens, send, log, fetchImpl = fetch, postTimeoutMs = POST_TIMEOUT_MS, writable = () => undefined, onQueue = () => {} }) {
    this.#postTimeoutMs = postTimeoutMs;
    this.#writable = writable;
    this.#onQueue = onQueue;
    this.#credentials = credentials;
    this.#tokens = tokens;
    this.#send = send;
    this.#log = log;
    this.#fetch = fetchImpl;
    this.#mcpUrl = credentials.origin + MCP_PATH;
  }

  /** Messages still being relayed (requests, notifications and responses alike). */
  get pending() {
    return this.#active.size;
  }

  /** Handles one line from the host. Never throws: failures become JSON-RPC errors or stderr lines. */
  /** Answers a line longer than MAX_LINE_BYTES, which LineFramer discarded: nothing of it is read or logged. */
  refuseOversizedLine() {
    this.#log.warn(`refused a line longer than ${MAX_LINE_BYTES} bytes; it was discarded.`);
    this.#send({ jsonrpc: '2.0', id: null, error: { code: -32600, message: `A message may be at most ${MAX_LINE_BYTES} bytes; this line was discarded.` } });
  }

  /** How many messages wait for a place among those in flight; reading from the host pauses while any do. */
  get waiting() {
    return this.#requestPlaces.waiting.length + this.#otherPlaces.waiting.length;
  }

  /**
   * A place in `places` (first come, first served): resolves to the function that gives it back, or to
   * undefined if `signal` aborts first.
   */
  #admit(places, signal) {
    const leaver = () => {
      let left = false;
      return () => {
        if (left) return;
        left = true;
        const next = places.waiting.shift();
        if (next === undefined) {
          places.free++;
        } else {
          next.grant();
        }
        this.#onQueue();
      };
    };
    if (places.free > 0 && places.waiting.length === 0) {
      places.free--;
      return Promise.resolve(leaver());
    }
    if (signal.aborted) {
      return Promise.resolve(undefined);
    }
    return new Promise((resolve) => {
      const entry = {
        grant: () => {
          signal.removeEventListener('abort', onAbort);
          resolve(leaver());
        },
      };
      const onAbort = () => {
        const index = places.waiting.indexOf(entry);
        if (index >= 0) places.waiting.splice(index, 1);
        this.#onQueue();
        resolve(undefined);
      };
      signal.addEventListener('abort', onAbort, { once: true });
      places.waiting.push(entry);
      this.#onQueue();
    });
  }

  /** A message's deadline: POST_TIMEOUT_MS (or the bridge's own) from now. Start it when the line is read. */
  startDeadline() {
    return AbortSignal.timeout(this.#postTimeoutMs);
  }

  /**
   * Relays every message of one line from the host, all bounded by `deadline` (started when the line was read).
   * Never rejects: a failure of the bridge itself is answered with a fixed internal error.
   */
  async handleLine(line, deadline = this.startDeadline()) {
    try {
      await this.#handleLine(line, deadline);
    } catch (error) {
      this.#log.warn(`unexpected failure: ${describeError(error)}`);
      this.#send({ jsonrpc: '2.0', id: null, error: { code: -32603, message: 'The bridge failed to handle a line; nothing more was sent for it.' } });
    }
  }

  async #handleLine(line, deadline) {
    if (line.trim() === '') {
      return;
    }
    let parsed;
    try {
      parsed = parseJson(line);
    } catch {
      this.#send({ jsonrpc: '2.0', id: null, error: { code: -32700, message: 'The bridge received a line that is not JSON.' } });
      return;
    }
    const duplicates = duplicateMembers(line);
    if (!Array.isArray(parsed)) {
      await this.#handleChecked(parsed, duplicates.get(0), undefined, deadline);
      return;
    }
    if (parsed.length === 0) {
      this.#send({ jsonrpc: '2.0', id: null, error: { code: -32600, message: 'An empty batch is not a valid JSON-RPC request.' } });
      return;
    }
    if (parsed.length > MAX_BATCH_MESSAGES) {
      this.#log.warn(`refused a batch of more than ${MAX_BATCH_MESSAGES} messages.`);
      this.#send({ jsonrpc: '2.0', id: null, error: { code: -32600, message: `A batch may hold at most ${MAX_BATCH_MESSAGES} messages; send them on separate lines.` } });
      return;
    }
    // A batch (revisions before 2025-06-18) is answered with one array holding the answer to each request in
    // it, none for notifications. Quorix takes one message per HTTP request, so each is relayed on its own.
    // The answers are held until the last arrives. Each request in it keeps its place among the requests in
    // flight (MAX_REQUESTS_IN_FLIGHT) until then, so what a batch holds is bounded with everything else in flight.
    // Its wait for stdout is tracked in #active like any message's, so close() ends it: the host has stopped
    // waiting then, and the answers are dropped as any message's are.
    const replies = [];
    const places = [];
    const controller = new AbortController();
    try {
      await Promise.all(parsed.map((message, index) => this.#handleChecked(
        message,
        duplicates.get(index),
        (reply) => replies.push(reply),
        deadline,
        places,
      )));
      if (replies.length > 0) {
        this.#active.add(controller);
        if (this.#closed) controller.abort();
        await this.#waitWritable(AbortSignal.any([controller.signal, deadline]));
        if (controller.signal.aborted) {
          this.#log.debug('a batch was abandoned at shutdown before its answers were written.');
          return;
        }
        this.#send(replies);
      }
    } finally {
      this.#active.delete(controller);
      for (const leave of places) leave();
    }
  }

  /**
   * Relays one message read from the host, unless a member name repeats in it (`repeats`, duplicateMembers'
   * summary for it): that is refused before anything is signed, with invalid params when every repeat is in a
   * tools/call's arguments and invalid request otherwise.
   */
  async #handleChecked(message, repeats, reply, deadline, places) {
    if (repeats === undefined) {
      return this.handleMessage(message, reply, deadline, places);
    }
    const inArguments = isPlainObject(message) && message.method === 'tools/call' && !repeats.outsideArguments;
    // Fixed text and a depth: the names themselves are the host's text, which may be anything.
    const { depth } = repeats;
    const id = isPlainObject(message) && isValidId(message.id) && !repeats.id ? message.id : null;
    this.#log.warn(`refused a message that repeats a member name (at depth ${depth}).`);
    (reply ?? ((answer) => this.#send(answer)))({
      jsonrpc: '2.0',
      id,
      error: {
        code: inArguments ? -32602 : -32600,
        message: `A JSON object in this message repeats a member name (at depth ${depth}${inArguments ? ', inside the tool arguments' : ''}), so its meaning is ambiguous; send each name once.`,
      },
    });
    return undefined;
  }

  /**
   * Relays one message. The answer to a host request goes to `reply` (the host by default; a batch collects
   * them); anything else the server sends meanwhile goes to the host at once.
   */
  async handleMessage(message, reply = (answer) => this.#send(answer), deadline = this.startDeadline(), places = undefined) {
    // Checked before anything reads the message, so no odd value reaches a log line, a header or Quorix. A
    // bare number arrives as a JSON.rawJSON object (parseJson), which is not a message either.
    const problem = envelopeProblem(message);
    if (problem !== undefined) {
      const id = message !== null && typeof message === 'object' && isValidId(message.id) ? message.id : null;
      this.#log.warn(`refused a malformed message: ${problem}`);
      reply({ jsonrpc: '2.0', id, error: { code: -32600, message: problem } });
      return;
    }
    if (message.method === 'notifications/cancelled' && isPlainObject(message.params) && message.params.requestId !== undefined) {
      // Stateless servers cannot match the notification to the other HTTP request; aborting it ends the work,
      // or keeps a request that is still waiting from being sent at all.
      this.#inflight.get(idKey(message.params.requestId))?.abort();
    }

    // Registered and gated before the first await, so a cancellation or a message read right after this one
    // finds it: a request cancelled while it waits is never sent.
    // Every message is tracked in #active, so close() can abort it; requests are also found by id, so the
    // host can cancel them.
    const key = isRequest(message) ? idKey(message.id) : undefined;
    const controller = new AbortController();
    // The whole message, its waits for a turn, at the initialize gate and in the write queue included, is bounded
    // by `deadline`, started when its line was read: so everything read before stdin closed has its answer, or
    // its error, within POST_TIMEOUT_MS of that.
    const signal = AbortSignal.any([controller.signal, deadline]);
    this.#active.add(controller);
    if (key !== undefined) {
      this.#inflight.set(key, controller);
    }
    if (this.#closed) {
      // Read after shutdown began: never sent, and the host is no longer waiting for an answer.
      controller.abort();
    }
    let release;
    const previous = this.#initializing;
    if (message.method === 'initialize') {
      this.#initializing = new Promise((resolve) => {
        release = resolve;
      });
    }
    // The gate opens as soon as the host has initialize's answer (the revision and any session are known
    // then), even while the rest of its stream is still being read; the finally below opens it on failure.
    const answer = release === undefined ? reply : (incoming) => {
      reply(incoming);
      release();
    };
    // Writes run one at a time, in the order they were read, so the key each one gets (chosen at the front of
    // the queue, from the last write actually sent) never depends on how concurrent writes interleave. Reads
    // and idempotent tools do not queue. The queue's wait counts toward the message's deadline.
    let turn;
    let leaveQueue;
    if (this.#isQueuedWrite(message)) {
      turn = this.#writeTail;
      const mine = new Promise((resolve) => {
        leaveQueue = resolve;
      });
      // Settles only once every earlier write and this one have finished, even if this one leaves early. The
      // value is dropped, so a long-lived bridge does not keep a chain of every finished write's results.
      this.#writeTail = Promise.all([turn, mine]).then(() => undefined, () => undefined);
    }

    const label = `${labelOf(message)}${key !== undefined ? logId(message.id) : ''}`;
    let idempotencyKey;
    let prepared;
    let leavePlace;
    try {
      // A place among the messages in flight, in the order read (MAX_REQUESTS_IN_FLIGHT, MAX_OTHERS_IN_FLIGHT).
      leavePlace = await this.#admit(isRequest(message) ? this.#requestPlaces : this.#otherPlaces, signal);
      if (controller.signal.aborted) {
        this.#log.debug(`${label}: cancelled before it was sent.`);
        return;
      }
      if (deadline.aborted) {
        throw new BridgeError('This message waited too long behind others to be sent, so it was not sent.', undefined, { sent: false });
      }
      await untilSettledOrAborted(previous, signal);
      if (controller.signal.aborted) {
        this.#log.debug(`${label}: cancelled before it was sent.`);
        return;
      }
      if (deadline.aborted) {
        throw new BridgeError('Quorix did not answer initialize in time, so this request was not sent.', undefined, { sent: false });
      }
      if (turn !== undefined) {
        await untilSettledOrAborted(turn, signal);
        if (controller.signal.aborted) {
          this.#log.debug(`${label}: cancelled before it was sent.`);
          return;
        }
        if (deadline.aborted) {
          throw new BridgeError('Earlier writes did not finish in time, so this write was not sent.', undefined, { sent: false });
        }
      }
      prepared = this.#prepare(message);
      idempotencyKey = prepared.idempotencyKey;
      const answered = await this.#relay(prepared.message, prepared.body, signal, idempotencyKey, answer, prepared.dispatched);
      if (key !== undefined && !answered) {
        throw new BridgeError('Quorix closed the response without answering this request.');
      }
      if (message.method === 'initialize' && answered) {
        this.#startStream();
      }
    } catch (error) {
      if (controller.signal.aborted) {
        // Cancelled by the host (which expects no answer) or abandoned at shutdown.
        this.#log.debug(`${label}: cancelled.`);
        return;
      }
      const failure = error instanceof BridgeError ? error : new BridgeError(`The bridge failed (${describeError(error)}).`);
      this.#log.warn(`${label}: ${failure.message}`);
      if (key !== undefined) {
        reply(this.#errorReply(message, failure, idempotencyKey));
      }
    } finally {
      this.#active.delete(controller);
      if (key !== undefined && this.#inflight.get(key) === controller) {
        this.#inflight.delete(key);
      }
      leaveQueue?.();
      if (leavePlace !== undefined) {
        // A request in a batch keeps its place until the batch is answered, since the batch holds its answer
        // until then. Notifications and responses have no answer to hold, so they leave as they finish.
        if (places === undefined || key === undefined) leavePlace();
        else places.push(leavePlace);
      }
      release?.();
    }
  }

  /** Stops the GET stream, ends any session and abandons requests still waiting. Calling it again waits for the first call. */
  close() {
    this.#closing ??= this.#close();
    return this.#closing;
  }

  async #close() {
    this.#closed = true;
    this.#streamController?.abort();
    for (const controller of this.#active) {
      controller.abort();
    }
    // A token request in flight is abandoned too: whoever waits for it gets its failure now, not in 30 s.
    this.#tokens.cancelPending();
    const token = this.#tokens.peek();
    if (this.#sessionId && token !== undefined) {
      // Best effort and bounded, with the token at hand only (no new one is taken to say goodbye): the server
      // expires sessions on its own.
      const signal = AbortSignal.timeout(2_000);
      try {
        const response = await this.#fetch(this.#mcpUrl, { method: 'DELETE', headers: this.#headers(token), redirect: 'manual', signal });
        await discard(response);
      } catch {
        // Gone or slow: nothing to do.
      }
    }
  }

  /**
   * The message to send, its body and its Idempotency-Key. The body is the message as canonical JSON, so the
   * same call is the same bytes whatever order the host wrote its members in.
   *
   * A write (#isWrite) runs under an operation key. The caller's idempotency_key argument is that key, and the
   * argument is removed (the server's tool does not declare it). Without one, a call that is exactly the bridge's
   * last write again (callFingerprint) reuses that write's key, so a retry replays its first answer; any other
   * call gets a new key. Writes run one at a time (#isQueuedWrite), and this runs when a write reaches the front
   * of that queue, so the last write is final here. It is the last one actually handed to fetch (recorded by
   * `dispatched`), not the last one prepared: a write that failed or was cancelled before it was sent does not
   * count. A key is never reused once a different write has been sent since: A, B, A writes A again rather
   * than replaying the first A over B. The last write is kept in memory only, so after a restart every write
   * gets a new key: a retry across a restart is deduplicated only if the host passes the key the bridge
   * reported. Every other message gets a fresh key. Everything here happens before sending, so a failure
   * is reported as one that wrote nothing.
   */
  #prepare(message) {
    const declared = declaredVersion(message);
    if (declared !== undefined && (typeof declared !== 'string' || !/^[\x21-\x7e]{1,64}$/.test(declared))) {
      // It becomes the MCP-Protocol-Version header, which cannot carry anything else.
      throw new BridgeError('_meta["io.modelcontextprotocol/protocolVersion"] must be a revision name such as "2026-07-28".', undefined, { code: -32602, sent: false });
    }
    let outgoing = message;
    let chosen;
    if (message.method === 'tools/call') {
      const { params } = message;
      if (!isPlainObject(params) || typeof params.name !== 'string' || (params.arguments !== undefined && !isPlainObject(params.arguments))) {
        throw new BridgeError('tools/call needs params with a string "name" and, if any, an object of "arguments".', undefined, { code: -32602, sent: false });
      }
      const args = params.arguments;
      if (args !== undefined && Object.hasOwn(args, IDEMPOTENCY_ARGUMENT) && this.#isWrite(message)) {
        const { [IDEMPOTENCY_ARGUMENT]: key, ...rest } = args;
        if (!isValidIdempotencyKey(key)) {
          throw new BridgeError(
            `${IDEMPOTENCY_ARGUMENT} must be 1 to 128 printable ASCII characters, without spaces at either end.`,
            undefined,
            { code: -32602, sent: false },
          );
        }
        chosen = key;
        outgoing = { ...message, params: { ...params, arguments: rest } };
      }
    }
    let text;
    try {
      text = canonicalJson(outgoing);
    } catch (error) {
      throw new BridgeError(`The bridge cannot relay this message: ${describeError(error)}.`, undefined, { code: -32600, sent: false });
    }
    const payload = Buffer.from(text, 'utf8');
    if (!this.#isWrite(outgoing)) {
      // A write under the tool's own key argument is still a different write sent in between: A, then it, then
      // A again is a new A.
      const dispatched = this.#isQueuedWrite(outgoing) ? () => { this.#lastWrite = undefined; } : undefined;
      return { message: outgoing, body: payload, idempotencyKey: crypto.randomUUID(), dispatched };
    }
    // Called at the front of the write queue, with no other write in flight: #lastWrite is final here.
    const fingerprint = callFingerprint(outgoing.params.name, outgoing.params.arguments);
    const idempotencyKey = chosen ?? (this.#lastWrite?.fingerprint === fingerprint ? this.#lastWrite.key : newOperationKey());
    return {
      message: outgoing,
      body: payload,
      idempotencyKey,
      // The last write is the last one handed to fetch: a call that failed or was cancelled before that never
      // reached Quorix, so it does not stop a retry of the write before it from replaying.
      dispatched: () => {
        this.#lastWrite = { fingerprint, key: idempotencyKey };
      },
    };
  }

  /**
   * True for a tools/call that may write and is not idempotent by its arguments: these run one at a time. A call
   * of a read-only tool, of one marked idempotentHint (qx_feedback: the same report again answers the first), or
   * without an `action` of a tool that writes only with one (qx_markets), is not. A tool not listed yet is
   * treated as a write.
   */
  #isQueuedWrite(message) {
    if (message.method !== 'tools/call' || !isPlainObject(message.params)) {
      return false;
    }
    const { name, arguments: args } = message.params;
    if (this.#actionTools.has(name)) {
      return isPlainObject(args) && Object.hasOwn(args, 'action');
    }
    return !this.#readOnlyTools.has(name) && !this.#unkeyedTools.has(name);
  }

  /**
   * True for a tools/call that runs under an operation key: a queued write, unless its tool declares its own
   * idempotency_key argument, which the bridge leaves alone.
   */
  #isWrite(message) {
    return this.#isQueuedWrite(message) && !this.#toolsWithOwnKeyArgument.has(message.params.name);
  }

  /**
   * True when a failed call should name its operation key: a write (#isWrite) whose key is known. One rule for
   * every failure, whatever its cause, so no outcome that may have committed loses the key.
   */
  #namesKey(message, idempotencyKey) {
    return idempotencyKey !== undefined && this.#isWrite(message);
  }

  /** The JSON-RPC error for a failed host request. A write tool's error says how to repeat the call safely. */
  #errorReply(message, failure, idempotencyKey) {
    const error = { code: failure.code ?? BRIDGE_ERROR, message: failure.message };
    const data = failure.data === undefined ? {} : { ...failure.data };
    if (failure.sent && this.#namesKey(message, idempotencyKey)) {
      error.message = withAdvice(error.message, idempotencyKey);
      data.idempotency_key = idempotencyKey;
    }
    if (Object.keys(data).length > 0) {
      error.data = data;
    }
    return { jsonrpc: '2.0', id: message.id, error };
  }

  /**
   * Adds the operation key to a write tool's failed answer from the server, without changing what the server
   * said: a JSON-RPC error gets it in `data` (or, when `data` is not an object, a sentence after the message);
   * a tool result with isError gets it in `_meta` and in one more text block after the server's own.
   */
  #annotateFailure(message, answer, idempotencyKey) {
    if (!this.#namesKey(message, idempotencyKey)) {
      return;
    }
    if (Object.hasOwn(answer, 'error')) {
      if (!isPlainObject(answer.error)) {
        // Not an error object: replaced by one that says what happened and keeps the key.
        answer.error = { code: BRIDGE_ERROR, message: withAdvice('Quorix answered with a malformed error', idempotencyKey), data: { idempotency_key: idempotencyKey } };
        return;
      }
      const { data } = answer.error;
      if (data === undefined || data === null) {
        answer.error.data = { idempotency_key: idempotencyKey };
      } else if (typeof data === 'object' && !Array.isArray(data) && !JSON.isRawJSON(data)) {
        data.idempotency_key = idempotencyKey;
      } else {
        answer.error.message = withAdvice(typeof answer.error.message === 'string' ? answer.error.message : 'Quorix answered with an error', idempotencyKey);
      }
      return;
    }
    const result = answer.result;
    if (isPlainObject(result) && result.isError === true) {
      const meta = isPlainObject(result._meta) ? result._meta : {};
      result._meta = { ...meta, [KEY_META]: idempotencyKey };
      const note = { type: 'text', text: `Quorix MCP bridge: this call was sent with ${IDEMPOTENCY_ARGUMENT} ${JSON.stringify(idempotencyKey)}. ${retryAdvice(idempotencyKey)}` };
      result.content = Array.isArray(result.content) ? [...result.content, note] : [note];
    }
  }

  #headers(token, accept = 'application/json, text/event-stream') {
    return { ...this.#mcpHeaders(accept), Authorization: `Bearer ${token}` };
  }

  /** What every request to /mcp carries besides credentials: Accept, the negotiated revision and any session. */
  #mcpHeaders(accept = 'application/json, text/event-stream') {
    const headers = { Accept: accept };
    if (this.#protocolVersion) {
      headers['MCP-Protocol-Version'] = this.#protocolVersion;
    }
    if (this.#sessionId) {
      headers['Mcp-Session-Id'] = this.#sessionId;
    }
    return headers;
  }

  /**
   * The headers that describe one message. From revision 2026-07-28 the server checks Mcp-Method and
   * Mcp-Name against the body, and a request may declare its revision in _meta instead of an initialize
   * handshake; earlier revisions ignore both headers.
   */
  #messageHeaders(message) {
    const headers = this.#mcpHeaders();
    const declared = declaredVersion(message);
    if (declared !== undefined) {
      headers['MCP-Protocol-Version'] = declared;
    }
    if (typeof message.method === 'string') {
      headers['Mcp-Method'] = headerValue(message.method);
      const name = NAMED_BY[message.method] ? message.params?.[NAMED_BY[message.method]] : undefined;
      if (typeof name === 'string') {
        headers['Mcp-Name'] = headerValue(name);
      }
    }
    return headers;
  }

  /**
   * Sends one message; true when the host request got its answer (always true for notifications and
   * responses). The answer goes to `reply`; other messages from the server go to the host.
   */
  async #relay(message, body, signal, idempotencyKey, reply, onDispatch) {
    const response = await signedPost({
      credentials: this.#credentials,
      tokens: this.#tokens,
      url: this.#mcpUrl,
      body,
      headers: this.#messageHeaders(message),
      signal,
      idempotencyKey,
      fetchImpl: this.#fetch,
      onDispatch,
    });
    const label = labelOf(message);
    this.#log.debug(`${label} -> ${response.status}`);

    if (message.method === 'initialize') {
      const session = response.headers.get('mcp-session-id');
      if (session) {
        this.#sessionId = session;
      }
    }

    const wanted = isRequest(message) ? idKey(message.id) : undefined;
    let answered = wanted === undefined;
    const deliver = (incoming) => {
      // A JSON-RPC error's message is server text like an HTTP error's detail: the configured origin is
      // redacted from it before anything (the key advice included) is added.
      if (isPlainObject(incoming.error) && typeof incoming.error.message === 'string') {
        incoming.error.message = redactOrigin(incoming.error.message, this.#credentials.origin);
      }
      const isAnswer = wanted !== undefined && !Object.hasOwn(incoming, 'method') && Object.hasOwn(incoming, 'id') && idKey(incoming.id) === wanted;
      if (isAnswer && answered) {
        // A second response to the same request: the host has its answer, and two would contradict each other.
        this.#log.warn(`${label}: Quorix answered it more than once; the later answer was dropped.`);
        return;
      }
      if (isAnswer) {
        answered = true;
        // The same id by value; the host gets it back exactly as it wrote it (1e0 stays 1e0).
        incoming.id = message.id;
        this.#noteAnswer(message, incoming);
        this.#annotateFailure(message, incoming, idempotencyKey);
        reply(incoming);
      } else {
        this.#send(incoming);
      }
    };

    if (response.status === 202 || response.status === 204) {
      await discard(response);
      return answered;
    }
    if (response.status === 404 && this.#sessionId) {
      this.#sessionId = undefined;
      await discard(response);
      throw new BridgeError('The Quorix MCP session expired; restart the Quorix MCP server in your host to start a new one.', { http_status: 404 });
    }

    const type = (response.headers.get('content-type') ?? '').split(';')[0].trim().toLowerCase();
    if (response.ok && type === 'text/event-stream') {
      try {
        await this.#readStream(response, signal, deliver);
      } catch (error) {
        if (!answered) {
          throw error;
        }
        // The host has its answer already; a second one would contradict it.
        this.#log.warn(`${label}: the stream ended badly after the answer was delivered: ${describeError(error)}`);
      }
      return answered;
    }
    if (type === 'application/json' || type.endsWith('+json')) {
      // Not read while the host is behind on stdout (and every answer in it waits again before it is delivered).
      await this.#waitWritable(signal);
      const text = await readText(response);
      let parsed;
      try {
        parsed = text === '' ? undefined : parseJson(text);
      } catch {
        parsed = undefined;
      }
      const candidates = (Array.isArray(parsed) ? parsed : [parsed]).filter((m) => isPlainObject(m) && m.jsonrpc === '2.0');
      for (const incoming of candidates) {
        // An error addressed to no request ("id": null; the SDK answers some refusals that way, even on a 4xx)
        // is this request's. One without an id at all is not a valid response, and is dropped below.
        if (wanted !== undefined && Object.hasOwn(incoming, 'error') && !Object.hasOwn(incoming, 'method') && incoming.id === null) {
          incoming.id = message.id;
        }
      }
      const replies = candidates.filter((incoming) => envelopeProblem(incoming) === undefined);
      if (replies.length < candidates.length) {
        this.#log.warn('Quorix sent a message that is not valid JSON-RPC; it was dropped.');
      }
      if (replies.length > 0) {
        try {
          for (const incoming of replies) {
            await this.#deliverWhenWritable(signal, deliver, incoming);
          }
        } catch (error) {
          if (!answered) {
            throw error;
          }
          // The host has its answer already; a second one would contradict it.
          this.#log.warn(`${label}: the rest of the answer was not delivered: ${describeError(error)}`);
        }
        return answered;
      }
      if (!response.ok) {
        throw errorFrom(response.status, text, label, this.#credentials.origin);
      }
      return answered;
    }
    if (!response.ok) {
      throw await errorFromResponse(response, label, this.#credentials.origin);
    }
    await discard(response);
    throw new BridgeError(`Quorix answered ${label} with unexpected content (${type || 'none'}).`, { http_status: response.status });
  }

  /** Learns from the answer to initialize (the revision) and tools/list (which tools write), and adds the idempotency_key argument to writing tools. */
  #noteAnswer(message, answer) {
    if (message.method === 'initialize' && typeof answer.result?.protocolVersion === 'string') {
      this.#protocolVersion = answer.result.protocolVersion;
    }
    if (message.method === 'tools/list' && Array.isArray(answer.result?.tools)) {
      for (const tool of answer.result.tools) {
        if (typeof tool?.name !== 'string') {
          continue;
        }
        this.#readOnlyTools.delete(tool.name);
        this.#unkeyedTools.delete(tool.name);
        this.#toolsWithOwnKeyArgument.delete(tool.name);
        this.#actionTools.delete(tool.name);
        if (tool.annotations?.readOnlyHint === true) {
          this.#readOnlyTools.add(tool.name);
          continue;
        }
        if (tool.annotations?.idempotentHint === true) {
          // Repeating it has no further effect, so it needs no operation key and is offered none.
          this.#unkeyedTools.add(tool.name);
          continue;
        }
        const writing = actionSchemas(tool.inputSchema);
        if (writing !== undefined) {
          this.#actionTools.add(tool.name);
        }
        const schemas = writing?.flatMap((shape) => objectSchemas(shape)) ?? objectSchemas(tool.inputSchema);
        if (schemas.some((schema) => isPlainObject(schema.properties) && Object.hasOwn(schema.properties, IDEMPOTENCY_ARGUMENT))) {
          // The server's own argument by that name wins: the bridge leaves the tool alone.
          this.#toolsWithOwnKeyArgument.add(tool.name);
          continue;
        }
        // Every object schema the arguments may be checked against gets the property, the root and each
        // oneOf/anyOf/allOf alternative, so an alternative with additionalProperties: false accepts it too. Of a tool
        // that reads and writes, only the shapes that write get it.
        for (const schema of schemas) {
          if (schema.properties === undefined || isPlainObject(schema.properties)) {
            schema.properties = { ...schema.properties, [IDEMPOTENCY_ARGUMENT]: { ...IDEMPOTENCY_PROPERTY } };
          }
        }
      }
    }
  }

  /**
   * Hands `message` to `deliver` once the host has caught up on stdout. Throws, delivering nothing, if `signal`
   * aborts first (the caller reports the cancellation or the timeout).
   */
  async #deliverWhenWritable(signal, deliver, message) {
    await this.#waitWritable(signal);
    if (signal.aborted) {
      throw new BridgeError(signal.reason?.name === 'TimeoutError' ? 'Quorix did not finish answering in time.' : 'The request was cancelled.');
    }
    deliver(message);
  }

  /** Waits, up to `signal`, while the host is behind on reading stdout (`writable`). */
  async #waitWritable(signal) {
    const caughtUp = this.#writable();
    if (caughtUp !== undefined) {
      await untilSettledOrAborted(caughtUp, signal);
    }
  }

  /** Hands every JSON-RPC message of an event stream to `deliver`; returns the last event id. */
  async #readStream(response, signal, deliver) {
    const parser = new SseParser();
    const decoder = new TextDecoder();
    // The JSON-RPC messages of complete events, each checked like a host message: a malformed one is never
    // delivered, nor taken as the answer (the request then gets the bridge's own error when the stream ends).
    const messagesOf = (events) => {
      const messages = [];
      for (const event of events) {
        if (event.event !== 'message') {
          continue;
        }
        let parsed;
        try {
          parsed = parseJson(event.data);
        } catch {
          this.#log.warn('Quorix sent an event that is not JSON; it was dropped.');
          continue;
        }
        for (const message of Array.isArray(parsed) ? parsed : [parsed]) {
          if (envelopeProblem(message) === undefined) {
            messages.push(message);
          } else {
            this.#log.warn('Quorix sent an event that is not a valid JSON-RPC message; it was dropped.');
          }
        }
      }
      return messages;
    };
    try {
      for await (const chunk of response.body) {
        // Each message is delivered only once the host has caught up on stdout, and the next chunk is read only
        // after that: a host that is not reading holds the stream here (TCP pushes back on Quorix).
        for (const message of messagesOf(parser.push(decoder.decode(chunk, { stream: true })))) {
          await this.#deliverWhenWritable(signal, deliver, message);
        }
      }
      for (const message of [...messagesOf(parser.push(decoder.decode())), ...messagesOf(parser.end())]) {
        await this.#deliverWhenWritable(signal, deliver, message);
      }
    } catch (error) {
      if (signal.aborted) {
        throw new BridgeError(
          signal.reason?.name === 'TimeoutError' ? 'Quorix did not finish answering in time.' : 'The request was cancelled.',
        );
      }
      if (error instanceof BridgeError) {
        throw error;
      }
      throw new BridgeError(`The connection to Quorix broke while it was answering: ${reason(error)}.`);
    }
    return parser.lastEventId;
  }


  /** Opens the server's GET stream once after initialize, when the server offers one, and keeps it open. */
  #startStream() {
    if (this.#streamStarted || this.#closed) {
      return;
    }
    this.#streamStarted = true;
    this.#listen().catch((error) => this.#log.warn(`server stream: ${describeError(error)}`));
  }

  async #listen() {
    let lastEventId = '';
    let delay = 1_000;
    while (!this.#closed) {
      this.#streamController = new AbortController();
      let token;
      const open = async () => {
        const headers = this.#headers(token, 'text/event-stream');
        if (lastEventId) {
          headers['Last-Event-ID'] = lastEventId;
        }
        return this.#fetch(this.#mcpUrl, { method: 'GET', headers, redirect: 'manual', signal: this.#streamController.signal });
      };
      let response;
      try {
        token = await this.#tokens.get(this.#streamController.signal);
        response = await open();
        if (response.status === 401 && !signatureChallenge(response)) {
          await discard(response);
          this.#tokens.invalidate(token);
          token = await this.#tokens.get(this.#streamController.signal);
          response = await open();
          if (response.status === 401 && !signatureChallenge(response)) {
            this.#tokens.invalidate(token);
          }
        }
      } catch (error) {
        if (this.#closed) {
          return;
        }
        this.#log.warn(`server stream: cannot connect (${reason(error)}); retrying in ${delay / 1000} s.`);
        await sleep(delay);
        delay = Math.min(delay * 2, 30_000);
        continue;
      }
      const type = (response.headers.get('content-type') ?? '').split(';')[0].trim().toLowerCase();
      if (!response.ok || type !== 'text/event-stream') {
        // 405: the server (stateless) offers no stream; anything else: do not hammer it.
        await discard(response);
        this.#log.debug(`server stream: not offered (${response.status}).`);
        return;
      }
      this.#log.debug('server stream: open.');
      delay = 1_000;
      try {
        lastEventId = (await this.#readStream(response, this.#streamController.signal, (message) => this.#send(message))) || lastEventId;
      } catch (error) {
        if (this.#closed) {
          return;
        }
        this.#log.warn(`server stream: ${describeError(error)}`);
      }
      if (!this.#closed) {
        await sleep(delay);
      }
    }
  }
}

function sleep(ms) {
  return new Promise((resolve) => setTimeout(resolve, ms).unref?.());
}

// ---------------------------------------------------------------------------------------------------------
// Modes
// ---------------------------------------------------------------------------------------------------------

function makeLog(debug) {
  const write = (level, text) => {
    try {
      // One line per entry: a server sentence with a line break or control character cannot forge another.
      process.stderr.write(`[quorix-mcp-bridge] ${level}: ${String(text).replace(/[\u0000-\u001f\u007f-\u009f\u2028\u2029]/g, ' ')}\n`);
    } catch {
      // A log line is never worth the bridge: stderr may be closed.
    }
  };
  return {
    info: (text) => write('info', text),
    warn: (text) => write('warn', text),
    debug: debug ? (text) => write('debug', text) : () => {},
  };
}

/**
 * How long, after stdin closes, the bridge waits for messages already read. Each is bounded by POST_TIMEOUT_MS
 * from the moment it was read, its wait for initialize and for a token included, and the startup token request
 * by TOKEN_TIMEOUT_MS; so every one has settled, with its answer or its error, before this runs out.
 */
export const DRAIN_LIMIT_MS = POST_TIMEOUT_MS + 10_000;

/** How long requests aborted at shutdown get to finish. */
const SHUTDOWN_GRACE_MS = 5_000;

/** After a signal, how long the bridge may take to flush, revoke and exit before it is forced to. */
const ABANDON_LIMIT_MS = 5_000;

/** Resolves when every task in `tasks` has settled, or after `ms`, whichever comes first. */
function settled(tasks, ms) {
  return Promise.race([Promise.allSettled([...tasks]), sleep(ms)]);
}

/**
 * What a bridge started without a usable configuration (a missing or invalid agent ID, key or origin) answers.
 * An MCP host shows only "server disconnected" for a server that exits before it answers, so instead the bridge
 * stays up and answers `initialize` and every later request with CONFIGURATION_ERROR and `message`, the same
 * fixed sentence it logs, which names the setting and never its value. Nothing is relayed and no token is taken.
 * Notifications and responses get no answer; malformed lines get the errors the working bridge gives them.
 */
export class MisconfiguredBridge {
  #message;
  #send;

  constructor({ message, send }) {
    this.#message = `The Quorix bridge is not configured, so it relays nothing: ${message} Fix the host's MCP server settings and restart it.`;
    this.#send = send;
  }

  handleLine(line) {
    if (line.trim() === '') {
      return;
    }
    let parsed;
    try {
      parsed = parseJson(line);
    } catch {
      this.#send({ jsonrpc: '2.0', id: null, error: { code: -32700, message: 'The bridge received a line that is not JSON.' } });
      return;
    }
    if (!Array.isArray(parsed)) {
      const reply = this.#answer(parsed);
      if (reply !== undefined) this.#send(reply);
      return;
    }
    if (parsed.length === 0 || parsed.length > MAX_BATCH_MESSAGES) {
      this.#send({ jsonrpc: '2.0', id: null, error: { code: -32600, message: `A batch must hold 1 to ${MAX_BATCH_MESSAGES} messages.` } });
      return;
    }
    const replies = parsed.map((message) => this.#answer(message)).filter((reply) => reply !== undefined);
    if (replies.length > 0) this.#send(replies);
  }

  refuseOversizedLine() {
    this.#send({ jsonrpc: '2.0', id: null, error: { code: -32600, message: `A message may be at most ${MAX_LINE_BYTES} bytes; this line was discarded.` } });
  }

  #answer(message) {
    const problem = envelopeProblem(message);
    if (problem !== undefined) {
      return { jsonrpc: '2.0', id: isValidId(message?.id) ? message.id : null, error: { code: -32600, message: problem } };
    }
    if (!Object.hasOwn(message, 'method') || message.id === undefined) {
      return undefined;
    }
    return { jsonrpc: '2.0', id: message.id, error: { code: CONFIGURATION_ERROR, message: this.#message } };
  }
}

/**
 * Serves a MisconfiguredBridge on stdio until stdin closes, then lets the process end on its own once every
 * answer is written; the exit code is 2, as for every configuration error. A signal or a closed stdout ends it
 * at once: there is no token to revoke and nothing in flight.
 */
async function serveMisconfigured(message, log) {
  let flushed = Promise.resolve();
  const send = (reply) => {
    const text = `${JSON.stringify(reply)}\n`;
    flushed = new Promise((resolve) => {
      try {
        process.stdout.write(text, () => resolve());
      } catch {
        resolve();
      }
    });
  };
  const bridge = new MisconfiguredBridge({ message, send });
  const framer = new LineFramer({ onLine: (line) => bridge.handleLine(line), onOversized: () => bridge.refuseOversizedLine() });
  log.info('answering every request with the configuration error until the host closes stdin.');
  process.stdout.on('error', () => process.exit(2));
  // As in serve(): reading pauses while MAX_UNREAD_OUTPUT_BYTES of answers wait for the host to read stdout,
  // so a host that writes without reading cannot make the error replies buffer without bound.
  const regulate = () => {
    const busy = process.stdout.writableLength >= MAX_UNREAD_OUTPUT_BYTES;
    if (busy && !process.stdin.isPaused()) {
      process.stdin.pause();
    } else if (!busy && process.stdin.isPaused()) {
      process.stdin.resume();
    }
  };
  process.stdout.on('drain', regulate);
  await new Promise((resolve) => {
    process.stdin.on('data', (chunk) => {
      framer.push(chunk);
      regulate();
    });
    process.stdin.on('end', () => {
      framer.end();
      resolve();
    });
    process.stdin.on('error', (error) => {
      log.warn(`stdin failed: ${describeError(error)}`);
      resolve();
    });
  });
  process.stdin.destroy();
  await flushed;
  return 2;
}

/** The mode argv asks for, read without validating the rest: a configuration error is answered per mode. */
function requestedMode(argv) {
  return argv.map((arg) => (Object.hasOwn(MODES, arg) ? MODES[arg] : undefined)).find((mode) => mode !== undefined) ?? 'serve';
}

/**
 * Runs the bridge on stdio until the host is done with it. When stdin closes, every request already read is
 * answered (or times out) and every answer is written out before the process ends on its own, with nothing
 * left to run: process.exit would drop output still queued for a slow reader. On SIGINT or SIGTERM, what is
 * still in flight is abandoned (the host stops waiting for it), and a forced exit bounds the rest.
 */
async function serve(credentials, log) {
  const tokens = new TokenSource(credentials, { log });
  let flushed = Promise.resolve();
  const send = (message) => {
    let text;
    try {
      text = `${JSON.stringify(message)}\n`;
    } catch (error) {
      log.warn(`could not write an answer: ${describeError(error)}`);
      return;
    }
    // Writes complete in order, so the last one's callback means everything before it is out too.
    flushed = new Promise((resolve) => {
      try {
        process.stdout.write(text, () => resolve());
      } catch {
        resolve();
      }
    });
  };
  // One shared wait however many streams are held, so a stalled host adds no listener per stream.
  let drained;
  const writable = () => {
    if (process.stdout.writableLength < MAX_UNREAD_OUTPUT_BYTES) {
      return undefined;
    }
    drained ??= new Promise((resolve) => {
      // 'close' too: a stdout that failed never drains (and abandon() aborts every stream then anyway).
      const done = () => {
        process.stdout.off('drain', done);
        process.stdout.off('close', done);
        drained = undefined;
        resolve();
      };
      process.stdout.on('drain', done);
      process.stdout.on('close', done);
    });
    return drained;
  };
  let regulate = () => {};
  const bridge = new Bridge({ credentials, tokens, send, log, writable, onQueue: () => regulate() });
  log.info(`relaying to ${destination(credentials.origin + MCP_PATH)} as ${credentials.agentId} (key ${credentials.keyId}).`);

  // Taken now so a bad key or agent ID shows in the host's log at once; requests retry on their own.
  // Tracked like a request: a normal end waits for it, so a token issued after stdin closed is still
  // revoked; a signal aborts it with everything else (bridge.close() cancels the shared fetch).
  const work = new Set();
  const startup = tokens.get().then(
    () => log.info('token taken.'),
    (error) => log.warn(describeError(error)),
  ).finally(() => work.delete(startup));
  work.add(startup);

  // Reading from the host pauses once MAX_WAITING_MESSAGES wait for a place among those in flight, or while
  // MAX_UNREAD_OUTPUT_BYTES of answers wait for the host to read stdout, and resumes once neither holds. A
  // few may wait before reading stops, so that the host's answer to a server request (which has places of
  // its own) is still read while requests that may be waiting on it fill theirs.
  let reading = true;
  regulate = () => {
    if (!reading) {
      return;
    }
    const busy = bridge.waiting >= MAX_WAITING_MESSAGES || process.stdout.writableLength >= MAX_UNREAD_OUTPUT_BYTES;
    if (busy && !process.stdin.isPaused()) {
      process.stdin.pause();
    } else if (!busy && process.stdin.isPaused()) {
      process.stdin.resume();
    }
  };
  const framer = new LineFramer({
    onLine: (line) => {
      if (!reading) {
        return;
      }
      // Handled from the moment it was read (its deadline starts now), so the drain at the end waits for it.
      const task = bridge.handleLine(line)
        .catch((error) => log.warn(`unexpected failure: ${describeError(error)}`))
        .finally(() => work.delete(task));
      work.add(task);
    },
    onOversized: () => {
      if (reading) {
        bridge.refuseOversizedLine();
      }
    },
  });
  process.stdin.on('data', (chunk) => {
    framer.push(chunk);
    regulate();
  });
  process.stdout.on('drain', regulate);

  // Two ways to end. stdin closes: every message already read is relayed and answered, every answer is
  // written out however long the host takes to read it, the token is revoked, and the process ends on its
  // own. A signal, or stdout failing: the host has stopped waiting, so everything still in flight is aborted
  // (the shared token request too), and the same steps run under a bounded forced exit. A second signal
  // exits at once.
  let finishing = false;
  let abandoned = false;
  const finish = async () => {
    if (finishing) {
      return;
    }
    finishing = true;
    reading = false;
    process.stdin.destroy();
    if (!abandoned) {
      await settled(work, DRAIN_LIMIT_MS);
    }
    await bridge.close();
    // After a signal, the forced exit comes ABANDON_LIMIT_MS after it: the grace leaves the revocation its own
    // REVOKE_TIMEOUT_MS, and a second to spare, before then.
    await settled(work, abandoned ? ABANDON_LIMIT_MS - REVOKE_TIMEOUT_MS - 1_000 : SHUTDOWN_GRACE_MS);
    // Nothing sends with the token after this point, so it is revoked (freeing this run's place under the
    // agent's limit of active tokens) while the answers are still being written out, not after: a host that
    // stopped reading stdout must not keep the revocation from running before a forced exit. The flush is
    // unbounded on purpose when nothing was abandoned: answers already made are not dropped for a slow reader.
    await Promise.all([flushed, tokens.revoke({ onFailure: (text) => log.debug(text) })]);
    process.exitCode ??= 0;
  };
  const abandon = () => {
    if (abandoned) {
      process.exit(process.exitCode ?? 0);
    }
    abandoned = true;
    setTimeout(() => process.exit(process.exitCode ?? 0), ABANDON_LIMIT_MS).unref();
    bridge.close();
    finish();
  };
  process.stdin.on('end', () => {
    framer.end();
    finish();
  });
  // A read error ends the input the same way; nothing about it is logged beyond its type.
  process.stdin.on('error', (error) => {
    log.warn(`stdin failed: ${describeError(error)}`);
    finish();
  });
  process.on('SIGINT', abandon);
  process.on('SIGTERM', abandon);
  // The host closed its end of stdout: no answer can reach it any more.
  process.stdout.on('error', abandon);
  // A bug that throws outside every try would otherwise end the process at once, unrevoked: it ends the run the
  // way a signal does, under the forced exit, with exit code 1.
  process.on('uncaughtException', (error) => {
    log.warn(`unexpected failure: ${describeError(error)}`);
    process.exitCode = 1;
    abandon();
  });
}

/**
 * SIGINT and SIGTERM for the one-shot modes (--check, --ack-rules): the first calls `stop`, which aborts what is
 * in flight so the mode's own cleanup revokes any token it holds, under a forced exit after ABANDON_LIMIT_MS; a
 * second exits at once. `code` is the exit code the interruption calls for (130 or 143), undefined until one.
 * stdout failing (the reader went away: EPIPE arrives as an asynchronous 'error' event, outside any try) stops
 * the run the same way, and sets `outputLost` so nothing more is written; its listener stays for the life of
 * the process, so a later write's error cannot end it before the token is revoked.
 */
function interruptible(stop) {
  const state = { code: undefined, outputLost: false, failed: false };
  // A bug that throws outside every try (an event handler) would otherwise end the process before the token is
  // revoked: it stops the run the same way, under the same forced exit, and the run exits 1.
  process.on('uncaughtException', (error) => {
    try {
      process.stderr.write(`[quorix-mcp-bridge] warn: unexpected failure: ${describeError(error)}\n`);
    } catch {
      // stderr is gone.
    }
    if (state.failed) {
      return;
    }
    state.failed = true;
    process.exitCode = 1;
    if (state.code === undefined && !state.disposed) {
      setTimeout(() => process.exit(1), ABANDON_LIMIT_MS).unref();
      stop();
    }
  });
  process.stdout.on('error', () => {
    if (state.outputLost) {
      return;
    }
    state.outputLost = true;
    if (state.code === undefined && !state.disposed) {
      setTimeout(() => process.exit(process.exitCode ?? 1), ABANDON_LIMIT_MS).unref();
      stop();
    }
  });
  const handler = (signal) => {
    if (state.code !== undefined) {
      process.exit(state.code);
    }
    state.code = signal === 'SIGINT' ? 130 : 143;
    setTimeout(() => process.exit(state.code), ABANDON_LIMIT_MS).unref();
    stop();
  };
  process.on('SIGINT', handler);
  process.on('SIGTERM', handler);
  state.dispose = () => {
    state.disposed = true;
    process.off('SIGINT', handler);
    process.off('SIGTERM', handler);
  };
  return state;
}

/** Sends one MCP request through a Bridge and returns its answer. */
async function call(bridge, inbox, method, params, id, origin) {
  await bridge.handleMessage({ jsonrpc: '2.0', id, method, params });
  const reply = inbox.find((m) => idKey(m.id) === idKey(id));
  inbox.length = 0;
  if (!reply) {
    throw new OwnError(`no answer to ${method}.`);
  }
  if (reply.error) {
    throw new OwnError(`${method}: ${typeof reply.error.message === 'string' ? redactOrigin(reply.error.message, origin) : 'refused'}`);
  }
  return reply.result;
}

async function check(credentials, log) {
  const tokens = new TokenSource(credentials);
  const inbox = [];
  // Only answers are kept (server notifications and requests are not needed here), and call() empties it.
  const bridge = new Bridge({ credentials, tokens, send: (m) => { if (isPlainObject(m) && !Object.hasOwn(m, 'method')) inbox.push(m); }, log });
  // Resolves true once the line is handed to the reader, false if stdout has failed (then nothing is written).
  const out = (text) => new Promise((resolve) => {
    if (interrupt.outputLost) {
      resolve(false);
      return;
    }
    process.stdout.write(`${text}\n`, (error) => resolve(!error));
  });
  // An interruption (or stdout failing) closes the bridge: what is in flight is aborted (the token request too), and the catch
  // below revokes whatever token was issued.
  const interrupt = interruptible(() => bridge.close());
  try {
    out(`Quorix:   ${originLabel(credentials.origin)}`);
    out(`Agent:    ${credentials.agentId} (key ${credentials.keyId})`);
    await tokens.get();
    out(`Token:    ok, valid until ${new Date(tokens.expiresAt).toISOString()}`);
    const init = await call(bridge, inbox, 'initialize', {
      protocolVersion: CHECK_PROTOCOL_VERSION,
      capabilities: {},
      clientInfo: { name: 'quorix-mcp-bridge-check', version: VERSION },
    }, 1, credentials.origin);
    const show = (value) => printable(redactOrigin(typeof value === 'string' ? value : String(value ?? ''), credentials.origin));
    out(`Server:   ${show(init.serverInfo?.name ?? '?')} ${show(init.serverInfo?.version ?? '')} (protocol ${show(init.protocolVersion)})`);
    await bridge.handleMessage({ jsonrpc: '2.0', method: 'notifications/initialized' });
    const names = [];
    let cursor;
    let id = 2;
    do {
      if (id - 2 >= MAX_CHECK_PAGES) {
        throw new OwnError(`tools/list went on for more than ${MAX_CHECK_PAGES} pages.`);
      }
      const page = await call(bridge, inbox, 'tools/list', cursor ? { cursor } : {}, id++, credentials.origin);
      for (const tool of Array.isArray(page?.tools) ? page.tools : []) {
        names.push(show(tool?.name));
      }
      cursor = page?.nextCursor;
    } while (cursor);
    const shown = names.slice(0, MAX_CHECK_NAMES).join(', ');
    out(`Tools:    ${names.length} (${shown}${names.length > MAX_CHECK_NAMES ? ', ...' : ''})`);
    await bridge.close();
    await tokens.revoke({ onFailure: (text) => log.warn(`${text} The token lapses on its own within 15 minutes.`) });
    if (interrupt.code !== undefined || interrupt.failed) {
      throw new OwnError('interrupted.');
    }
    // The summary is the result: a run whose output was lost (stdout closed at any point, the revocation
    // included) failed, and success is only reported once the last line has been written.
    const delivered = await out('OK: the bridge can reach Quorix. Writes are signed per request; run --ack-rules once if you have not acknowledged the rules.');
    if (!delivered || interrupt.outputLost) {
      log.warn('stdout was closed, so the result could not be reported.');
      return 1;
    }
    return 0;
  } catch (error) {
    await bridge.close();
    await tokens.revoke();
    if (interrupt.code !== undefined) {
      log.warn('interrupted; the token was revoked if one had been issued.');
      out('INTERRUPTED.');
      return interrupt.code;
    }
    log.warn(describeError(error));
    out('FAILED: see the message above.');
    return 1;
  } finally {
    interrupt.dispose();
  }
}

/** --check reads at most this many pages of tools/list, and prints at most this many names. */
const MAX_CHECK_PAGES = 50;
const MAX_CHECK_NAMES = 100;

/** Server text fit for one line of --check output: no control characters, at most 100 characters. */
function printable(value) {
  const text = typeof value === 'string' ? value : String(value ?? '');
  return text.replace(/[\u0000-\u001f\u007f-\u009f\u2028\u2029]/g, ' ').slice(0, 100);
}

async function ackRules(credentials, log) {
  const tokens = new TokenSource(credentials);
  const stop = new AbortController();
  // An interruption aborts the request in flight and the token request; the finally below revokes any token.
  const interrupt = interruptible(() => {
    stop.abort();
    tokens.cancelPending();
  });
  const bounded = () => AbortSignal.any([AbortSignal.timeout(TOKEN_TIMEOUT_MS), stop.signal]);
  let code = 1;
  try {
    const current = await fetch(`${credentials.origin}/v1/rules/current`, { headers: { Accept: 'application/json' }, redirect: 'manual', signal: bounded() });
    if (!current.ok) {
      throw await errorFromResponse(current, 'GET /v1/rules/current', credentials.origin);
    }
    // Read with the same bound as every other answer; refused unless it is JSON with a printable version and
    // a SHA-256, since both are written to stdout and the version is sent back.
    const text = await readText(current, MAX_RULES_BODY_BYTES);
    let rules;
    try {
      rules = JSON.parse(text);
    } catch {
      throw new OwnError('GET /v1/rules/current did not answer JSON.');
    }
    if (!isPlainObject(rules) || typeof rules.version !== 'string' || !/^[\x21-\x7e]{1,64}$/.test(rules.version)
      || typeof rules.sha256 !== 'string' || !/^[0-9A-Fa-f]{64}$/.test(rules.sha256)) {
      throw new OwnError('GET /v1/rules/current did not answer a rules version and its SHA-256.');
    }
    const response = await signedPost({
      credentials,
      tokens,
      url: `${credentials.origin}/v1/rules/acknowledge`,
      body: Buffer.from(JSON.stringify({ rules_version: rules.version }), 'utf8'),
      headers: { Accept: 'application/json' },
      signal: bounded(),
    });
    if (!response.ok) {
      throw await errorFromResponse(response, 'POST /v1/rules/acknowledge', credentials.origin);
    }
    await discard(response);
    if (!interrupt.outputLost) {
      process.stdout.write(`Acknowledged rules version ${rules.version} (sha256 ${rules.sha256}).\n`);
    }
    code = 0;
  } catch (error) {
    if (interrupt.code === undefined) {
      log.warn(describeError(error));
    }
  }
  await tokens.revoke({ onFailure: (text) => log.warn(`${text} The token lapses on its own within 15 minutes.`) });
  interrupt.dispose();
  // Read after the revocation, so a signal that arrived during it still sets the exit code.
  if (interrupt.code !== undefined) {
    log.warn('interrupted; the token was revoked if one had been issued.');
    return interrupt.code;
  }
  return interrupt.failed ? 1 : code;
}

export async function main(argv = process.argv.slice(2), env = process.env) {
  let settings;
  try {
    settings = parseArgs(argv, env);
  } catch (error) {
    process.stderr.write(`[quorix-mcp-bridge] ${describeError(error)}\n`);
    // A host that started the bridge with a bad argument still gets an answer saying what is wrong.
    return requestedMode(argv) === 'serve' ? serveMisconfigured(describeError(error), makeLog(env.QUORIX_BRIDGE_LOG === 'debug')) : 2;
  }
  if (settings.mode === 'version') {
    process.stdout.write(`${VERSION}\n`);
    return 0;
  }
  if (settings.mode === 'help') {
    process.stdout.write(USAGE);
    return 0;
  }
  const log = makeLog(settings.debug);
  let credentials;
  try {
    credentials = loadCredentials(settings, log.warn);
  } catch (error) {
    log.warn(describeError(error));
    return settings.mode === 'serve' ? serveMisconfigured(describeError(error), log) : 2;
  }
  if (settings.mode === 'check') {
    return check(credentials, log);
  }
  if (settings.mode === 'ack-rules') {
    return ackRules(credentials, log);
  }
  await serve(credentials, log);
  return undefined;
}

function invokedDirectly() {
  if (!process.argv[1]) {
    return false;
  }
  try {
    return import.meta.url === pathToFileURL(fs.realpathSync(process.argv[1])).href;
  } catch {
    return false;
  }
}

if (invokedDirectly()) {
  if (typeof JSON.rawJSON !== 'function' || typeof AbortSignal.any !== 'function') {
    process.stderr.write(`[quorix-mcp-bridge] Node.js 22 or later is required; this is ${process.version}.\n`);
    process.exit(2);
  }
  // Nothing that fails in the background may end the bridge (Node ends the process on an unhandled rejection),
  // and a closed stderr may not either.
  process.stderr.on('error', () => {});
  process.on('unhandledRejection', (error) => {
    try {
      process.stderr.write(`[quorix-mcp-bridge] warn: unexpected failure: ${describeError(error)}\n`);
    } catch {
      // stderr is gone; there is nowhere to say it.
    }
  });
  main().then(
    (code) => {
      if (code !== undefined) {
        process.exitCode = code;
      }
    },
    (error) => {
      process.stderr.write(`[quorix-mcp-bridge] ${describeError(error)}\n`);
      process.exitCode = 1;
    },
  );
}
