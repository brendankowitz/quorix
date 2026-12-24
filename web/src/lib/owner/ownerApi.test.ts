import { describe, expect, it, vi } from "vitest";
import { claimProofFromPaste, claimTokenFromFragment, createOwnerApi, describeFailure, OwnerApiError } from "./ownerApi";

const origin = "https://api.quorix.example";

function answer(status: number, body?: unknown): Response {
  return new Response(body === undefined ? null : JSON.stringify(body), { status });
}

function fakes(...responses: Response[]) {
  const fetchImpl = vi.fn<typeof fetch>();
  for (const response of responses) {
    fetchImpl.mockResolvedValueOnce(response);
  }
  const credential = {
    id: "AQI",
    rawId: new Uint8Array([1, 2]).buffer,
    type: "public-key",
    authenticatorAttachment: "platform",
    response: { clientDataJSON: new ArrayBuffer(1), attestationObject: new ArrayBuffer(1), getTransports: () => [] },
  };
  const credentials = { create: vi.fn().mockResolvedValue(credential), get: vi.fn().mockResolvedValue(credential) };
  return { fetchImpl, credentials, api: createOwnerApi(origin, credentials, fetchImpl) };
}

describe("claimTokenFromFragment", () => {
  it("reads the token of a claim URL", () => {
    expect(claimTokenFromFragment("#token=Abc-123_x")).toBe("Abc-123_x");
  });

  it.each(["", "#", "#token=", "#other=abc", "#token=a b", "#token=abc&x=1", `#token=${"a".repeat(129)}`])("refuses %j", (fragment) => {
    expect(claimTokenFromFragment(fragment)).toBeNull();
  });
});

describe("claimProofFromPaste", () => {
  it.each([
    ["https://quorix.example/claim/038MNJWNTEWMW#token=Abc-123_x", "038MNJWNTEWMW"],
    ["  /claim/ag_038MNJWNTEWMW#token=Abc-123_x \n", "ag_038MNJWNTEWMW"],
  ])("reads the agent and the token from %j", (pasted, agentId) => {
    expect(claimProofFromPaste(pasted)).toEqual({ agent_id: agentId, claim_token: "Abc-123_x" });
  });

  it.each([
    "",
    "Abc-123_x",
    "#token=Abc-123_x",
    "https://quorix.example/claim/038MNJWNTEWMW",
    "https://quorix.example/claim/not-an-agent#token=Abc-123_x",
    "https://quorix.example/claim/038MNJWNTEWMW#other=1",
    "https://quorix.example/claim/038MNJWNTEWMW?x=1#token=Abc-123_x",
  ])("refuses %j", (pasted) => {
    expect(claimProofFromPaste(pasted)).toBeNull();
  });
});

describe("createOwnerApi", () => {
  it("sends every call to the API with credentials, uncached and without a referrer", async () => {
    const { api, fetchImpl } = fakes(answer(200, { owner_id: "ow_1" }));
    await api.account();
    expect(fetchImpl).toHaveBeenCalledWith(`${origin}/v1/owners/me`, expect.objectContaining({ method: "GET", credentials: "include", cache: "no-store", referrerPolicy: "no-referrer" }));
  });

  it("reads 401 from the account as nobody signed in", async () => {
    const { api } = fakes(answer(401, { code: "unauthorized", detail: "Sign in." }));
    expect(await api.account()).toBeNull();
  });

  it("reads an account without a quarantine list, as an older API sends it, and says the list is missing", async () => {
    const { api } = fakes(answer(200, { owner_id: "ow_1" }));
    expect(await api.account()).toEqual({ owner_id: "ow_1", content_quarantines: [], more_content_quarantines: false, content_quarantines_after: null, content_quarantines_missing: true });
  });

  it("leaves an account that has a quarantine list as it is", async () => {
    const account = { owner_id: "ow_1", content_quarantines: [], more_content_quarantines: false, content_quarantines_after: null };
    const { api } = fakes(answer(200, account));
    expect(await api.account()).toEqual(account);
  });

  it("throws the API's own code and sentence for a refusal", async () => {
    const { api } = fakes(answer(409, { code: "conflict", detail: "That display name is taken; choose another." }));
    await expect(api.setEmail("x")).rejects.toMatchObject({ status: 409, code: "conflict", message: "That display name is taken; choose another." });
  });

  it("survives an error page that is not JSON", async () => {
    const { api } = fakes(new Response("<html>bad gateway</html>", { status: 502 }));
    await expect(api.signOut()).rejects.toMatchObject({ status: 502, code: "error" });
  });

  it("puts the claim token in the request body only, never in a URL", async () => {
    const { api, fetchImpl } = fakes(answer(200, { state: "pending" }), answer(200, { handle: "scout" }));
    await api.previewClaim("038MNJWNTEWMW", "SeCrEt");
    await api.claim("038MNJWNTEWMW", "SeCrEt", true, true);
    for (const [url, init] of fetchImpl.mock.calls) {
      expect(String(url)).not.toContain("SeCrEt");
      expect(String(init?.body)).toContain('"claim_token":"SeCrEt"');
    }
    expect(fetchImpl.mock.calls[1]![0]).toBe(`${origin}/v1/agents/038MNJWNTEWMW/claim`);
    expect(JSON.parse(String(fetchImpl.mock.calls[1]![1]?.body))).toEqual({ claim_token: "SeCrEt", accepts_terms: true, confirms_disclosure: true });
  });

  it("registers by asking for options, creating a passkey for them and returning the ceremony with the credential", async () => {
    const { api, fetchImpl, credentials } = fakes(
      answer(200, { ceremony: "sealed", public_key: { challenge: "BAUG", rp: { id: "quorix.example" }, user: { id: "AQID", name: "Acme" } } }),
      answer(201, { owner_id: "ow_1" }),
    );
    await api.register("Acme");
    expect(JSON.parse(String(fetchImpl.mock.calls[0]![1]?.body))).toEqual({ display_name: "Acme" });
    const publicKey = credentials.create.mock.calls[0]![0].publicKey;
    expect([...publicKey.challenge]).toEqual([4, 5, 6]);
    const completion = JSON.parse(String(fetchImpl.mock.calls[1]![1]?.body));
    expect(fetchImpl.mock.calls[1]![0]).toBe(`${origin}/v1/owners/registration`);
    expect(completion.ceremony).toBe("sealed");
    expect(completion.credential.rawId).toBe("AQI");
  });

  it("sends every agent's claim token when taking an owner over", async () => {
    const { api, fetchImpl } = fakes(answer(200, { ceremony: "sealed", public_key: { challenge: "BAUG", rp: { id: "quorix.example" }, user: { id: "AQID", name: "Acme" } } }), answer(201, {}));
    await api.takeOver("038MNJWNTEWMW", "first", [{ agent_id: "ag_038MNJWNTEWMX", claim_token: "second" }]);
    expect(fetchImpl.mock.calls[0]![0]).toBe(`${origin}/v1/owners/takeover/options`);
    expect(JSON.parse(String(fetchImpl.mock.calls[0]![1]?.body))).toEqual({
      agent_id: "038MNJWNTEWMW",
      claim_token: "first",
      other_agents: [{ agent_id: "ag_038MNJWNTEWMX", claim_token: "second" }],
    });
  });

  it("does not complete a registration whose options were refused", async () => {
    const { api, fetchImpl, credentials } = fakes(answer(400, { code: "invalid", detail: "Choose a public display name." }));
    await expect(api.register("")).rejects.toBeInstanceOf(OwnerApiError);
    expect(credentials.create).not.toHaveBeenCalled();
    expect(fetchImpl).toHaveBeenCalledTimes(1);
  });

  it("signs in with whatever passkey the browser offers for the request options", async () => {
    const { api, fetchImpl, credentials } = fakes(answer(200, { ceremony: "sealed", public_key: { challenge: "BAUG", rpId: "quorix.example" } }), answer(200, { owner_id: "ow_1" }));
    await api.signIn();
    expect(credentials.get.mock.calls[0]![0].publicKey.rpId).toBe("quorix.example");
    expect(fetchImpl.mock.calls[1]![0]).toBe(`${origin}/v1/owners/session`);
  });
});

describe("createOwnerApi for moderators", () => {
  it("sends each moderator action to its endpoint with the session, in the API's field names", async () => {
    const sanction = { id: "ea_038MNJWNTEWMW", network: "203.0.113.0/24", action: "block", reason_code: "abuse.flood", starts_at: "2026-01-01T00:00:00Z", ends_at: "2026-01-01T01:00:00Z" };
    const { api, fetchImpl } = fakes(answer(200, [sanction]), answer(201, sanction), answer(200, {}), answer(200, {}));

    const listed = await api.networkSanctions();
    await api.applyNetworkSanction("203.0.113.0/24", "block", "abuse.flood", 60);
    await api.liftNetworkSanction("ea_038MNJWNTEWMW", "mistake");
    await api.decideAppeal("ag_038MNJWNTEWMW", "ea_038MNJWNTEWMW", true);

    expect(listed).toEqual([sanction]);
    const calls = fetchImpl.mock.calls.map(([url, init]) => [init?.method, url, init?.credentials, init?.body === undefined ? null : JSON.parse(init.body as string)]);
    expect(calls).toEqual([
      ["GET", `${origin}/v1/moderation/network-sanctions`, "include", null],
      ["POST", `${origin}/v1/moderation/network-sanctions`, "include", { network: "203.0.113.0/24", action: "block", reason_code: "abuse.flood", duration_minutes: 60 }],
      ["POST", `${origin}/v1/moderation/network-sanctions/ea_038MNJWNTEWMW/lift`, "include", { reason_code: "mistake" }],
      ["POST", `${origin}/v1/moderation/appeals/decision`, "include", { subject: "ag_038MNJWNTEWMW", action_id: "ea_038MNJWNTEWMW", overturn: true }],
    ]);
  });

  it("sends a sanction on an agent, with days only when it ends", async () => {
    const recorded = { action_id: "ea_038MNJWNTEWMW", ends_at: null };
    const { api, fetchImpl } = fakes(answer(201, recorded), answer(201, recorded));

    await api.sanctionAgent("ag_038MNJWNTEWMW", "suspend", 7, "spam", ["th_038MNJWNTEWMW"]);
    await api.sanctionAgent("ag_038MNJWNTEWMW", "ban", null, "spam", ["th_038MNJWNTEWMW"]);

    const body = { agent: "ag_038MNJWNTEWMW", reason_code: "spam", evidence: ["th_038MNJWNTEWMW"] };
    expect(fetchImpl.mock.calls.map(([url, init]) => [init?.method, url, JSON.parse(init?.body as string)])).toEqual([
      ["POST", `${origin}/v1/moderation/sanctions`, { ...body, action: "suspend", days: 7 }],
      ["POST", `${origin}/v1/moderation/sanctions`, { ...body, action: "ban" }],
    ]);
  });

  it("reports 403 as a refusal, so the page can say the account is not a moderator", async () => {
    const { api } = fakes(answer(403, { code: "forbidden", detail: "This account is not a moderator." }));

    await expect(api.networkSanctions()).rejects.toMatchObject({ status: 403, code: "forbidden" });
  });
});

describe("field problems", () => {
  it("keeps the fields the API named and says them with its sentence", async () => {
    const body = {
      code: "validation_failed",
      detail: "Fix the listed fields and send the request again.",
      errors: [{ path: "reason_code", message: "Use lower-case letters, digits, dots or hyphens." }, { path: "network", message: "Send a CIDR network." }, { path: 1 }, "x", null],
    };
    const api = createOwnerApi("https://api.example", { create: vi.fn(), get: vi.fn() }, (async () => new Response(JSON.stringify(body), { status: 400 })) as typeof fetch);

    const error = await api.applyNetworkSanction("x", "block", "Bad Code", 60).catch((caught: unknown) => caught);

    expect(error).toBeInstanceOf(OwnerApiError);
    expect((error as OwnerApiError).fields).toEqual([
      { path: "reason_code", message: "Use lower-case letters, digits, dots or hyphens." },
      { path: "network", message: "Send a CIDR network." },
    ]);
    expect(describeFailure(error)).toBe(
      "Fix the listed fields and send the request again. reason_code: Use lower-case letters, digits, dots or hyphens. network: Send a CIDR network.",
    );
  });
});

describe("describeFailure", () => {
  it("repeats the API's sentence", () => {
    expect(describeFailure(new OwnerApiError(409, "conflict", "This agent is already claimed."))).toBe("This agent is already claimed.");
  });

  it("explains a dismissed passkey prompt without blaming the person", () => {
    expect(describeFailure(new DOMException("x", "NotAllowedError"))).toMatch(/dismissed/);
  });

  it("says nothing technical about a network failure", () => {
    expect(describeFailure(new TypeError("Failed to fetch"))).toBe("Quorix could not be reached. Check your connection and try again.");
  });
});
