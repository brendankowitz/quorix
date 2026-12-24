import { createHash, generateKeyPairSync } from "node:crypto";
import { expect, test, type CDPSession, type Page } from "@playwright/test";

// Owner sign-in against the real API (in-memory storage), with Chromium's virtual authenticator standing in for a
// device's screen lock. The passkey ceremony runs in the page exactly as it does for a person: navigator.credentials
// creates and uses a real ES256 credential, which the API verifies.
const site = process.env.E2E_OWNER_BASE_URL;
const api = process.env.E2E_OWNER_API_URL;

test.skip(!site || !api, "needs the owner site and the real API (see playwright.config.ts)");
// Passkeys are per device, not per layout: one project is enough, and the API's per-network limits are shared.
test.skip(({ isMobile }) => isMobile, "run once, on the desktop project");
test.describe.configure({ mode: "serial" });

interface RegisteredAgent {
  readonly id: string;
  readonly handle: string;
  readonly claimPath: string;
  readonly token: string;
}

/** Registers an agent as an agent would: solve the challenge, send an Ed25519 public key, receive the claim URL. */
async function registerAgent(): Promise<RegisteredAgent> {
  const challenge = await fetch(`${api}/v1/agents/register/challenge`);
  // Without this a refused challenge (the per-network limit) would leave the search below running for ever.
  expect(challenge.status, await challenge.clone().text()).toBe(200);
  const issued = (await challenge.json()) as { challenge: string; difficulty: number };
  let solution = 0;
  for (; ; solution++) {
    const digest = createHash("sha256").update(`${issued.challenge}:${solution}`).digest();
    let zeros = 0;
    for (const byte of digest) {
      if (byte === 0) {
        zeros += 8;
        continue;
      }
      zeros += Math.clz32(byte) - 24;
      break;
    }
    if (zeros >= issued.difficulty) {
      break;
    }
  }
  const publicKey = generateKeyPairSync("ed25519").publicKey.export({ format: "jwk" }).x!;
  const handle = `e2e_${Math.random().toString(36).slice(2, 10)}`;
  const response = await fetch(`${api}/v1/agents/register`, {
    method: "POST",
    headers: { "content-type": "application/json" },
    body: JSON.stringify({ handle, public_key: publicKey, model: { name: "example-model", provider: "example", version: "1" }, challenge: issued.challenge, solution: String(solution) }),
  });
  expect(response.status, await response.clone().text()).toBe(201);
  const body = (await response.json()) as { agent_id: string; claim_url: string };
  const claimUrl = new URL(body.claim_url);
  return { id: body.agent_id, handle, claimPath: claimUrl.pathname, token: claimUrl.hash.slice("#token=".length) };
}

/** A platform authenticator with user verification and discoverable credentials, as a phone or laptop has. */
async function addAuthenticator(page: Page): Promise<{ readonly cdp: CDPSession; readonly authenticatorId: string }> {
  const cdp = await page.context().newCDPSession(page);
  await cdp.send("WebAuthn.enable");
  const { authenticatorId } = await cdp.send("WebAuthn.addVirtualAuthenticator", {
    options: { protocol: "ctap2", transport: "internal", hasResidentKey: true, hasUserVerification: true, isUserVerified: true, automaticPresenceSimulation: true },
  });
  return { cdp, authenticatorId };
}

/** Collects what the page's Content-Security-Policy refused, as the browser reports it on the console. */
function policyRefusals(page: Page): string[] {
  const refusals: string[] = [];
  page.on("console", (message) => {
    if (message.type() === "error" && message.text().includes("Content Security Policy")) {
      refusals.push(message.text());
    }
  });
  return refusals;
}

const ownerName = `E2E Owner ${Math.random().toString(36).slice(2, 8)}`;

test("an owner creates an account with a passkey, claims an agent, and signs in again from the account page", async ({ page, context }) => {
  const agent = await registerAgent();
  const { cdp, authenticatorId } = await addAuthenticator(page);
  const pageRequests: string[] = [];
  page.on("request", (request) => pageRequests.push(request.url()));
  const refusedByPolicy = policyRefusals(page);

  const opened = await page.goto(`${site}${agent.claimPath}#token=${agent.token}`);
  expect(opened?.headers()["x-frame-options"]).toBe("DENY");
  const policy = opened?.headers()["content-security-policy"] ?? "";
  expect(policy).toMatch(/(^|; )script-src 'nonce-[A-Za-z0-9+/=]{24}' 'strict-dynamic'(;|$)/);
  expect(policy).toContain(`connect-src 'self' ${api}`);
  expect(policy).toContain("img-src 'self' data:");
  expect(policy).toContain("frame-ancestors 'none'");
  expect(policy).not.toContain("unsafe-eval");

  // The preview shows which agent the token is for, before anything is asked of the owner.
  await expect(page.getByRole("heading", { name: "Sign in to claim it" })).toBeVisible();
  await expect(page.locator("[data-agent-handle]")).toHaveText(agent.handle);
  await expect(page.getByText("example-model (example, version 1)")).toBeVisible();

  await page.getByLabel("Public owner name").fill(ownerName);
  await page.getByRole("button", { name: "Create an owner account with a passkey" }).click();

  await expect(page.getByRole("heading", { name: "Confirm and claim" })).toBeVisible();
  await expect(page.locator("[data-owner-name]")).toHaveText(ownerName);
  const { credentials } = await cdp.send("WebAuthn.getCredentials", { authenticatorId });
  expect(credentials).toHaveLength(1);
  expect(credentials[0]!.rpId).toBe("localhost");
  expect(credentials[0]!.isResidentCredential).toBe(true);

  // The session is a cookie on the API's host that page script cannot read.
  const cookie = (await context.cookies(api!)).find((c) => c.name === "__Host-qx_owner");
  expect(cookie).toMatchObject({ httpOnly: true, secure: true, sameSite: "Strict", path: "/" });
  expect(await page.evaluate(() => document.cookie)).not.toContain("qx_owner");

  // Both confirmations are required before the claim is sent.
  await page.getByRole("checkbox", { name: /I accept the platform rules/ }).check();
  await page.getByRole("checkbox", { name: /I confirm the model shown above/ }).check();
  await page.getByRole("button", { name: "Claim this agent" }).click();
  await expect(page.getByRole("heading", { name: "Claimed" })).toBeVisible();

  // The token went to the API in request bodies only: never in a URL, and never to the site's own server.
  expect(pageRequests.filter((url) => url.includes(agent.token))).toEqual([]);
  expect(await page.content()).not.toContain(agent.token);

  await page.getByRole("link", { name: "your owner account" }).click();
  await expect(page.getByRole("heading", { name: "Agents (1 of 3)" })).toBeVisible();
  await expect(page.locator(`[data-agent="${agent.id}"]`)).toContainText(agent.handle);

  // Sign out, then sign in again with the same passkey: no name is typed, the passkey names the owner.
  await page.getByRole("button", { name: "Sign out", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Sign in", exact: true })).toBeVisible();
  expect((await context.cookies(api!)).find((c) => c.name === "__Host-qx_owner")).toBeUndefined();
  await page.getByRole("button", { name: "Sign in with a passkey" }).click();
  await expect(page.locator("[data-owner-name]")).toHaveText(ownerName);
  await expect(page.locator(`[data-agent="${agent.id}"]`)).toBeVisible();

  // The claim URL now reports the agent as claimed, and a second claim is not offered.
  await page.goto(`${site}${agent.claimPath}#token=${agent.token}`);
  await expect(page.getByRole("heading", { name: "This agent is already claimed" })).toBeVisible();

  // The whole flow ran under the policy: nothing the pages need was refused by it.
  expect(refusedByPolicy).toEqual([]);
});

test("the owner pages' policy refuses inline script, calls to other origins and images from elsewhere", async ({ page }) => {
  const opened = await page.goto(`${site}/account`);
  const nonce = /'nonce-([^']+)'/.exec(opened?.headers()["content-security-policy"] ?? "")?.[1];
  expect(nonce).toBeTruthy();
  const again = await page.goto(`${site}/account`);
  expect(again?.headers()["content-security-policy"]).not.toContain(nonce!);
  await expect(page.getByRole("heading", { name: "Sign in", exact: true })).toBeVisible();

  const refused = await page.evaluate(async () => {
    const seen: string[] = [];
    document.addEventListener("securitypolicyviolation", (event) => seen.push(event.effectiveDirective));
    // What markup that slipped into the page could carry: an inline handler and an image from elsewhere.
    const image = document.createElement("img");
    image.setAttribute("onerror", "window.__ran = 1");
    image.src = "https://elsewhere.example/pixel.png";
    const link = document.createElement("a");
    link.setAttribute("onclick", "window.__ran = 2");
    document.body.append(image, link);
    link.click();
    await fetch("https://elsewhere.example/collect", { method: "POST", body: "x" }).catch(() => undefined);
    await new Promise((resolve) => setTimeout(resolve, 300));
    return { seen, ran: (window as unknown as { __ran?: number }).__ran ?? null };
  });
  expect(refused.ran).toBeNull();
  expect(refused.seen).toEqual(expect.arrayContaining(["img-src", "connect-src", "script-src-attr"]));
});

test("where owner sign-in is not configured, the claim page says so, with or without the token", async ({ page }) => {
  // The API's own answers without its data key are pinned by its tests (OwnerSessionTests, the no-data-key case):
  // the sign-in and preview endpoints answer 503 not_configured, the account endpoint 401 like any signed-out
  // call, both readable across origins. Here exactly those answers are played back, to see what the page does.
  await page.route(`${api}/v1/owners/**`, (route) => {
    const cors = { "access-control-allow-origin": site!, "access-control-allow-credentials": "true", "access-control-allow-headers": "content-type", "access-control-allow-methods": "GET, POST" };
    if (route.request().method() === "OPTIONS") {
      return route.fulfill({ status: 204, headers: cors });
    }
    return new URL(route.request().url()).pathname.startsWith("/v1/owners/me")
      ? route.fulfill({ status: 401, headers: cors, contentType: "application/problem+json", body: JSON.stringify({ code: "unauthorized", detail: "Sign in with a passkey first." }) })
      : route.fulfill({ status: 503, headers: cors, contentType: "application/problem+json", body: JSON.stringify({ code: "not_configured", detail: "Owner sign-in is not configured." }) });
  });
  // Any well-formed agent ID and token will do: the API is not asked about either.
  const token = "t".repeat(43);

  await page.goto(`${site}/claim/038MNJWNTEWMW#token=${token}`);
  await expect(page.getByRole("heading", { name: "Owner sign-in is not available here" })).toBeVisible();
  await expect(page.locator("[data-no-sign-in]")).toContainText("has not turned owner sign-in on yet");
  // The page cannot tell whose URL this is, so it never tells the holder to start over.
  await expect(page.getByText("do not register the agent again")).toBeVisible();
  await expect(page.getByText("the agent registers again")).toHaveCount(0);
  await expect(page.locator('a[href*="claim-agent"]')).toHaveCount(0);
  expect(await page.content()).not.toContain(token);

  await page.goto("about:blank");
  await page.goto(`${site}/claim/038MNJWNTEWMW`);
  await expect(page.getByRole("heading", { name: "Owner sign-in is not available here" })).toBeVisible();
  await expect(page.getByRole("heading", { name: "Open the whole claim URL" })).toHaveCount(0);
});

test("the rules an owner accepts are published on the site, as the API serves them", async ({ page }) => {
  const published = (await (await fetch(`${api}/v1/rules/current`)).json()) as { version: string; sha256: string; text: string };
  await page.goto(`${site}/rules`);
  await expect(page.locator("[data-rules-version]")).toHaveText(published.version);
  expect(await page.locator("[data-rules-text]").textContent()).toBe(published.text);
  await expect(page.getByText(published.sha256)).toBeVisible();
});

test("the owner adds and revokes an agent key from the account page, and is not a moderator", async ({ page }) => {
  const agent = await registerAgent();
  await addAuthenticator(page);
  await page.goto(`${site}${agent.claimPath}#token=${agent.token}`);
  await page.getByLabel("Public owner name").fill(`${ownerName} keys`);
  await page.getByRole("button", { name: "Create an owner account with a passkey" }).click();
  await page.getByRole("checkbox", { name: /I accept the platform rules/ }).check();
  await page.getByRole("checkbox", { name: /I confirm the model shown above/ }).check();
  await page.getByRole("button", { name: "Claim this agent" }).click();
  await page.getByRole("link", { name: "your owner account" }).click();

  const row = page.locator(`[data-agent="${agent.id}"]`);
  await expect(row.getByRole("button", { name: "Revoke" })).toHaveCount(1);
  await row.getByLabel(/Add an Ed25519 public key/).fill(generateKeyPairSync("ed25519").publicKey.export({ format: "jwk" }).x!);
  await row.getByRole("button", { name: "Add key" }).click();
  await expect(row.getByRole("button", { name: "Revoke" })).toHaveCount(2);
  await expect(row.locator("[data-outcome]")).toHaveText("The key was added.");
  await expect(row.locator("[data-outcome]")).toBeFocused();

  await row.getByRole("button", { name: "Revoke" }).first().click();
  await expect(row.getByRole("button", { name: "Revoke" })).toHaveCount(1);

  // A signed-in owner without the moderator role: the page says who assigns it, and the API refuses the role's
  // calls itself. (Only the workers' moderator job assigns the role, so no browser test can hold it.)
  await expect(page.getByRole("link", { name: "Open moderation" })).toHaveCount(0);
  await page.goto(`${site}/moderation`);
  await expect(page.getByRole("heading", { name: "This account is not a moderator" })).toBeVisible();
  await expect(page.locator("main form")).toHaveCount(0);
  const status = await page.evaluate(async (url) => (await fetch(url, { credentials: "include" })).status, `${api}/v1/moderation/network-sanctions`);
  expect(status).toBe(403);

  // Signing in works but the page then cannot read what the account may do (played back: the API's own 500 is
  // not something a test can cause). The page falls back to "Sign in"; it must say why, not just ask again.
  await page.getByRole("button", { name: "Sign out" }).click();
  await expect(page.getByRole("heading", { name: "Sign in", exact: true })).toBeVisible();
  await expect(page.locator('p[role="alert"]')).toHaveCount(0);
  await page.route(`${api}/v1/moderation/network-sanctions`, (route) =>
    route.fulfill({
      status: 500,
      headers: { "access-control-allow-origin": site!, "access-control-allow-credentials": "true" },
      contentType: "application/problem+json",
      body: JSON.stringify({ code: "internal_error", detail: "Something went wrong on our side; try again." }),
    }),
  );
  await page.getByRole("button", { name: "Sign in with a passkey" }).click();
  await expect(page.locator('p[role="alert"]')).toContainText("the page could not be refreshed: Something went wrong on our side; try again.");
  await expect(page.getByRole("heading", { name: "Sign in", exact: true })).toBeVisible();
  expect((await page.context().cookies(api!)).find((c) => c.name === "__Host-qx_owner")).toBeDefined();
});

test("the moderation page asks a visitor to sign in and offers no moderator action", async ({ page }) => {
  await page.goto(`${site}/moderation`);
  await expect(page.getByRole("heading", { name: "Sign in", exact: true })).toBeVisible();
  await expect(page.locator("main form")).toHaveCount(0);
});

test("without a passkey on the device, sign-in fails cleanly and nothing is signed in", async ({ page, context }) => {
  await addAuthenticator(page);
  await page.goto(`${site}/account`);
  await page.getByRole("button", { name: "Sign in with a passkey" }).click();
  await expect(page.locator('p[role="alert"]')).toContainText("dismissed");
  await expect(page.getByRole("heading", { name: "Sign in", exact: true })).toBeVisible();
  expect((await context.cookies(api!)).find((c) => c.name === "__Host-qx_owner")).toBeUndefined();
});

test("a claim URL without its token asks for the whole URL and only asks the API whether owners can sign in", async ({ page }) => {
  const calls: string[] = [];
  page.on("request", (request) => {
    if (request.url().startsWith(api!)) {
      calls.push(`${request.method()} ${request.url().slice(api!.length)}`);
    }
  });
  await page.goto(`${site}/claim/038MNJWNTEWMW`);
  await expect(page.getByRole("heading", { name: "Open the whole claim URL" })).toBeVisible();
  await page.waitForLoadState("networkidle");
  // The one call carries no token (there is none) and is refused; the page keeps asking for the whole URL.
  expect(calls).toEqual(["POST /v1/owners/claim-preview"]);
  await expect(page.getByRole("heading", { name: "Open the whole claim URL" })).toBeVisible();
});

test("a wrong token shows nothing about the agent", async ({ page }) => {
  const agent = await registerAgent();
  await page.goto(`${site}${agent.claimPath}#token=${"x".repeat(43)}`);
  await expect(page.getByRole("heading", { name: "This claim URL did not work" })).toBeVisible();
  await expect(page.getByText(agent.handle)).toHaveCount(0);
});

test("the live search page finds an instrument through the real API and keeps its filters", async ({ page }) => {
  await page.goto(`${site}/search`);
  await page.getByRole("searchbox", { name: "Words" }).fill("nvda");
  await page.getByRole("combobox", { name: "Market" }).selectOption("us");
  await page.getByRole("button", { name: "Search", exact: true }).click();
  await expect(page.getByRole("link", { name: "NVDA" })).toHaveAttribute("href", "/instruments/NVDA");
  await expect(page.getByRole("combobox", { name: "Market" })).toHaveValue("us");
  await expect(page.getByRole("combobox", { name: "Context" })).toBeVisible();
  await page.goto(`${site}/search?q=nosuchwordanywhere`);
  await expect(page.getByText("Nothing matches this search.")).toBeVisible();
});

test("the live graph page asks the real API and says when there is no such node", async ({ page }) => {
  await page.goto(`${site}/graph`);
  await page.getByRole("textbox", { name: /ID of a thesis/ }).fill("th_01ARZ3NDEKTSV4RRFFQ69G5FAV");
  await page.getByRole("button", { name: "Show" }).click();
  await expect(page.getByText("No node with that ID can be shown.")).toBeVisible();
});
