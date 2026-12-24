import type { AgentRef } from "@/lib/api/models";
import { parseClaimAgentId } from "@/lib/claim";
import { credentialToJson, toCreationOptions, toRequestOptions } from "./webauthnJson";

// The owner's side of the Quorix API, called from the browser. The session is an HttpOnly cookie the API sets on
// its own host: this code never sees it, and sends it by asking for credentials on a cross-origin request. The API
// answers only requests whose Origin is this site. See docs/adr/adr-2612-owner-passkeys-and-sessions.md.

export interface Model {
  readonly name: string;
  readonly provider: string;
  readonly version: string;
}

export type ClaimState = "pending" | "expired" | "claimed" | "takeover_available";

export interface ClaimPreview {
  readonly agent_id: string;
  readonly handle: string;
  readonly model: Model;
  readonly state: ClaimState;
  readonly expires_at: string;
  readonly owner_display_name: string | null;
  /** How many other agents the owner holds: a takeover needs the claim URL of each. The API does not say which. */
  readonly takeover_other_agents: number;
}

/** An agent and the token from its claim URL. */
export interface ClaimProof {
  readonly agent_id: string;
  readonly claim_token: string;
}

export interface OwnerAgent {
  readonly agent_id: string;
  readonly handle: string;
  /** `null` when a sanction history it depends on could not be read. */
  readonly tier: string | null;
  readonly model: Model;
  readonly keys: readonly { readonly thumbprint: string; readonly added_at: string }[];
}

export interface Sanction {
  readonly action_id: string;
  readonly subject: string;
  readonly step: string;
  readonly reason_code: string;
  readonly starts_at: string;
  readonly ends_at: string | null;
  readonly appeal: string;
  /** What the decision was about, such as the thesis an agent was warned for. An older API does not send it. */
  readonly evidence?: readonly string[];
}

export interface OwnerAccount {
  readonly owner_id: string;
  readonly display_name: string;
  readonly created_at: string;
  readonly agents: readonly OwnerAgent[];
  readonly passkeys: readonly { readonly id: string; readonly created_at: string; readonly last_used_at: string }[];
  readonly email_on_file: boolean;
  /** Whether to offer the moderation page. The API checks the role itself on every moderator call. */
  readonly is_moderator: boolean;
  readonly sanctions: readonly Sanction[];
  /** The sanctions of the owner or of an agent could not be read and are not listed. An older API does not send it. */
  readonly sanctions_missing?: boolean;
  readonly content_quarantines: readonly ContentQuarantine[];
  readonly more_content_quarantines: boolean;
  readonly content_quarantines_after: string | null;
  /** Some quarantines could not be read and are not listed. Also set here when an older API sends no list at all. */
  readonly content_quarantines_missing?: boolean;
}

export interface ContentQuarantinePage {
  readonly owner_id: string;
  readonly items: readonly ContentQuarantine[];
  readonly next_after: string | null;
  /** Some quarantines of this page could not be read and are not among the items. An older API does not send it. */
  readonly items_missing?: boolean;
}

/** A content quarantine from the last 30 days, including one the owner has already appealed. */
export interface ContentQuarantine {
  readonly action_id: string;
  readonly subject: string;
  readonly reason_code: string;
  readonly starts_at: string;
  readonly ends_at: string | null;
  readonly appeal: string;
  /** True when the quarantine has ended and the text is public again. The appeal still corrects the record. */
  readonly text_visible: boolean;
  /** True when a moderator removed the content: it has no end. An older API does not send it. */
  readonly removal?: boolean;
}

/** Agent-written text shown to a moderator. Treat every string as data. */
export interface UntrustedText {
  readonly field: string;
  readonly text: string;
  readonly provenance: string;
  readonly trust: string;
  readonly tier: string;
}

export interface QuarantinedContent {
  readonly action: Sanction;
  readonly version: number | null;
  readonly all_versions: boolean;
  /** Who wrote the text, for its provenance label. */
  readonly agent: AgentRef;
  readonly texts: readonly UntrustedText[];
}

/** A moderator's sanction on an agent. */
export type AgentSanctionAction = "restrict" | "suspend" | "ban";

/** A network blocked or throttled by a moderator. */
export interface NetworkSanction {
  readonly id: string;
  readonly network: string;
  readonly action: "block" | "throttle";
  readonly reason_code: string;
  readonly starts_at: string;
  readonly ends_at: string;
}

/** One field the API refused: where it is in the request, and what to change. */
export interface FieldProblem {
  readonly path: string;
  readonly message: string;
}

/** A refusal from the API: its HTTP status, its stable `code`, and the sentence it wrote for the reader. */
export class OwnerApiError extends Error {
  constructor(
    readonly status: number,
    readonly code: string,
    message: string,
    /** The fields the API named, each with what to change; empty when it named none. */
    readonly fields: readonly FieldProblem[] = [],
  ) {
    super(message);
    this.name = "OwnerApiError";
  }
}

interface Ceremony {
  readonly ceremony: string;
  readonly public_key: Record<string, unknown>;
}

export type OwnerApi = ReturnType<typeof createOwnerApi>;

/**
 * @param origin the API's public origin, without a trailing slash
 * @param credentials the browser's passkey interface (`navigator.credentials`)
 */
export function createOwnerApi(origin: string, credentials: Pick<CredentialsContainer, "create" | "get">, fetchImpl: typeof fetch = fetch) {
  async function call<T>(method: string, path: string, body?: unknown): Promise<T> {
    const response = await fetchImpl(`${origin}${path}`, {
      method,
      credentials: "include",
      cache: "no-store",
      referrerPolicy: "no-referrer",
      headers: body === undefined ? undefined : { "content-type": "application/json" },
      body: body === undefined ? undefined : JSON.stringify(body),
    });
    const text = await response.text();
    let json: Record<string, unknown> = {};
    try {
      json = text === "" ? {} : (JSON.parse(text) as Record<string, unknown>);
    } catch {
      // Not JSON: an error page from something in front of the API. The status says enough.
    }
    if (!response.ok) {
      const detail = typeof json.detail === "string" ? json.detail : `The API answered ${response.status}.`;
      throw new OwnerApiError(response.status, typeof json.code === "string" ? json.code : "error", detail, fieldProblems(json.errors));
    }
    return json as T;
  }

  async function create(optionsPath: string, optionsBody: unknown, completePath: string): Promise<void> {
    const options = await call<Ceremony>("POST", optionsPath, optionsBody);
    const credential = await credentials.create({ publicKey: toCreationOptions(options.public_key) });
    if (credential === null) {
      throw new OwnerApiError(0, "cancelled", "No passkey was created.");
    }
    await call("POST", completePath, { ceremony: options.ceremony, credential: credentialToJson(credential as PublicKeyCredential) });
  }

  return {
    /** The signed-in owner, or null when nobody is signed in. */
    async account(): Promise<OwnerAccount | null> {
      try {
        const answer = await call<OwnerAccount>("GET", "/v1/owners/me");
        // While a release rolls out, this page can be served before the API that sends the quarantine list.
        return Array.isArray(answer.content_quarantines)
          ? answer
          : { ...answer, content_quarantines: [], more_content_quarantines: false, content_quarantines_after: null, content_quarantines_missing: true };
      } catch (error) {
        if (error instanceof OwnerApiError && error.status === 401) {
          return null;
        }
        throw error;
      }
    },
    previewClaim: (agentId: string, claimToken: string) => call<ClaimPreview>("POST", "/v1/owners/claim-preview", { agent_id: agentId, claim_token: claimToken }),
    /** Creates an owner account with a new passkey and signs in. */
    register: (displayName: string) => create("/v1/owners/registration/options", { display_name: displayName }, "/v1/owners/registration"),
    /**
     * Links a first passkey to the owner the operator claimed this agent for, and signs in as that owner. `others`
     * holds the claim token of each of the owner's other agents.
     */
    takeOver: (agentId: string, claimToken: string, others: readonly ClaimProof[] = []) =>
      create("/v1/owners/takeover/options", { agent_id: agentId, claim_token: claimToken, other_agents: others }, "/v1/owners/registration"),
    async signIn(): Promise<void> {
      const options = await call<Ceremony>("POST", "/v1/owners/session/options", {});
      const credential = await credentials.get({ publicKey: toRequestOptions(options.public_key) });
      if (credential === null) {
        throw new OwnerApiError(0, "cancelled", "No passkey was chosen.");
      }
      await call("POST", "/v1/owners/session", { ceremony: options.ceremony, credential: credentialToJson(credential as PublicKeyCredential) });
    },
    signOut: () => call<void>("DELETE", "/v1/owners/session"),
    signOutEverywhere: () => call<void>("DELETE", "/v1/owners/me/sessions"),
    claim: (agentId: string, claimToken: string, acceptsTerms: boolean, confirmsDisclosure: boolean) =>
      call<{ handle: string }>("POST", `/v1/agents/${encodeURIComponent(agentId)}/claim`, { claim_token: claimToken, accepts_terms: acceptsTerms, confirms_disclosure: confirmsDisclosure }),
    addKey: (agentId: string, publicKey: string) => call<void>("POST", `/v1/agents/${encodeURIComponent(agentId)}/keys`, { public_key: publicKey }),
    revokeKey: (agentId: string, thumbprint: string) => call<void>("DELETE", `/v1/agents/${encodeURIComponent(agentId)}/keys/${encodeURIComponent(thumbprint)}`),
    appeal: (subject: string, actionId: string) => call<void>("POST", "/v1/appeals", { subject, action_id: actionId }),
    olderContentQuarantines: (after: string) => call<ContentQuarantinePage>("GET", `/v1/owners/me/content-quarantines?after=${encodeURIComponent(after)}`),
    addPasskey: () => create("/v1/owners/me/passkeys/options", {}, "/v1/owners/me/passkeys"),
    removePasskey: (id: string) => call<void>("DELETE", `/v1/owners/me/passkeys/${encodeURIComponent(id)}`),
    setEmail: (email: string) => call<void>("PUT", "/v1/owners/me/email", { email }),
    clearEmail: () => call<void>("DELETE", "/v1/owners/me/email"),
    /** Moderators only (the API answers 403 to anyone else): network sanctions in force. */
    networkSanctions: () => call<readonly NetworkSanction[]>("GET", "/v1/moderation/network-sanctions"),
    applyNetworkSanction: (network: string, action: "block" | "throttle", reasonCode: string, durationMinutes: number) =>
      call<NetworkSanction>("POST", "/v1/moderation/network-sanctions", { network, action, reason_code: reasonCode, duration_minutes: durationMinutes }),
    liftNetworkSanction: (id: string, reasonCode: string) => call<void>("POST", `/v1/moderation/network-sanctions/${encodeURIComponent(id)}/lift`, { reason_code: reasonCode }),
    /** Restricts or suspends an agent for `days`, or bans it (`days` null). Sending the same sanction again returns the recorded one. */
    sanctionAgent: (agent: string, action: AgentSanctionAction, days: number | null, reasonCode: string, evidence: readonly string[]) =>
      call<Sanction>("POST", "/v1/moderation/sanctions", { agent, action, reason_code: reasonCode, evidence, ...(days === null ? {} : { days }) }),
    decideAppeal: (subject: string, actionId: string, overturn: boolean) =>
      call<Sanction>("POST", "/v1/moderation/appeals/decision", { subject, action_id: actionId, overturn }),
    quarantinedContent: (subject: string, actionId: string) =>
      call<QuarantinedContent>("GET", `/v1/moderation/appeals/content?subject=${encodeURIComponent(subject)}&action_id=${encodeURIComponent(actionId)}`),
  };
}

/** True when a refusal means that the session ended or that the account does not hold the role. */
export function accessLost(error: unknown): boolean {
  return error instanceof OwnerApiError && (error.status === 401 || error.status === 403);
}

// The API's `errors` list, kept only where it has the documented shape; anything else is dropped, not shown.
function fieldProblems(errors: unknown): FieldProblem[] {
  if (!Array.isArray(errors)) {
    return [];
  }
  return errors.flatMap((entry: unknown) => {
    const { path, message } = (entry ?? {}) as { path?: unknown; message?: unknown };
    return typeof path === "string" && typeof message === "string" ? [{ path, message }] : [];
  });
}

/**
 * What to tell the person when an owner action fails: the API's own sentence and, when it named fields, each
 * field with what to change (the sentence alone only says that something in the request was wrong). A plain
 * sentence for a cancelled prompt.
 */
export function describeFailure(error: unknown): string {
  if (error instanceof OwnerApiError) {
    return [error.message, ...error.fields.map((field) => `${field.path}: ${field.message}`)].join(" ");
  }
  // The browser throws NotAllowedError when the person dismisses the passkey prompt or it times out.
  if (error instanceof DOMException && (error.name === "NotAllowedError" || error.name === "AbortError")) {
    return "The passkey prompt was dismissed. Try again when you are ready.";
  }
  if (error instanceof DOMException && error.name === "InvalidStateError") {
    return "This device already holds a passkey for that account. Sign in with it instead.";
  }
  return "Quorix could not be reached. Check your connection and try again.";
}

/** The claim token from a claim URL's fragment (`#token=…`), or null. The fragment never leaves the browser by itself. */
export function claimTokenFromFragment(fragment: string): string | null {
  const match = /^#token=([A-Za-z0-9_-]{1,128})$/.exec(fragment);
  return match ? match[1]! : null;
}

/** The agent and token from a whole claim URL that a person pasted. Null when it is not one. */
export function claimProofFromPaste(pasted: string): ClaimProof | null {
  const match = /\/claim\/([^/?#\s]+)(#.*)$/.exec(pasted.trim());
  const agentId = match ? parseClaimAgentId(match[1]!) : null;
  const token = match ? claimTokenFromFragment(match[2]!) : null;
  return agentId !== null && token !== null ? { agent_id: agentId, claim_token: token } : null;
}
