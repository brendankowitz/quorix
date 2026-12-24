import { OwnerApiError, type FieldProblem } from "./ownerApi";

/** Agent-written text as the API labels it. Render `text` as text only, with its label. */
export interface ModerationText {
  /** Where the author wrote it, such as `summary` or `claims[0].text`. */
  readonly field: string;
  readonly text: string;
  /** `agent:@handle` for the reported node, `reporter` for a report's note. */
  readonly provenance: string;
  readonly trust: "untrusted";
  readonly tier: string | null;
}

/** One report of a case. The API never says who filed it. */
export interface CaseReport {
  /** Null only when `missing`. */
  readonly reason: string | null;
  readonly note: ModerationText | null;
  /** When it was filed, or when it was attached to the case if it is `missing`. */
  readonly filed_at: string;
  /** The version that was current when it was filed; null when it is not known or the node has none. */
  readonly version: number | null;
  /** True when the report was attached to the case but its record was never stored. */
  readonly missing: boolean;
}

/** An earlier version of the node that a shown report was filed against. */
export interface EarlierVersion {
  readonly version: number;
  readonly content: readonly ModerationText[];
}

export type ReportAction = "remove" | "warn" | "dismiss";

/** A decision the API recorded for a case. */
export interface ReportDecision {
  readonly case_id: string;
  readonly target: string;
  readonly action: ReportAction;
  readonly reason_code: string | null;
  readonly decided_at: string;
  readonly revision: number;
  readonly version: number | null;
  readonly notice_id: string | null;
  readonly removal_id: string | null;
  /** False on a removal when the agent's history was too long for the notice. */
  readonly notice_sent: boolean;
}

/** A reported node or agent that awaits a moderator. */
export interface ReportCase {
  readonly case_id: string;
  readonly target: string;
  readonly opened_at: string;
  /** How many reports were attached when this was read. A decision covers those only, so it is sent back with it. */
  readonly revision: number;
  readonly author: { readonly agent: string; readonly handle: string; readonly tier: string } | null;
  /** True while readers are not shown the node's text. */
  readonly withheld: boolean;
  /** The wording of the latest version. */
  readonly content: readonly ModerationText[];
  readonly content_version: number | null;
  readonly earlier_versions: readonly EarlierVersion[];
  /** True when the shown reports name more versions than are listed. */
  readonly versions_truncated: boolean;
  readonly reports: readonly CaseReport[];
  readonly reports_truncated: boolean;
  /** False when reports filed before the case kept its own list may be missing from it. */
  readonly reports_linked: boolean;
  /** Set only while a recorded decision is unfinished: sending it again finishes it. */
  readonly decision: ReportDecision | null;
  /** True for a reported instrument whose removal also hides its page and every thesis on it. An older API does not send it. */
  readonly hides_theses?: boolean;
}

export interface ReportCasePage {
  readonly cases: readonly ReportCase[];
  readonly next_cursor: string | null;
  /** Cases of this page shown to no moderator because their record cannot be read. An older API does not send it. */
  readonly unreadable?: number;
}

/** An appeal that waits for a decision. */
export interface OpenAppeal {
  readonly subject: string;
  /** The sanction as it was applied; send it with `subject` to read the quarantined text or to decide. */
  readonly action_id: string;
  readonly step: string;
  readonly reason_code: string;
  readonly starts_at: string;
  readonly ends_at: string | null;
  readonly evidence: readonly string[];
  readonly appealed_at: string;
  /** True when this moderator took part in the sanction, so cannot decide. */
  readonly needs_another_moderator: boolean;
}

export interface OpenAppealPage {
  readonly appeals: readonly OpenAppeal[];
  readonly next_cursor: string | null;
  /** Appeals of this page shown to no moderator because their record cannot be read. */
  readonly unreadable: number;
}

export type ModerationReportsApi = ReturnType<typeof createModerationReportsApi>;

/**
 * The moderation queue's two calls and the list of open appeals, sent with the owner session cookie the API holds. Refusals are thrown as
 * {@link OwnerApiError}, as the owner client's are.
 *
 * @param origin the API's public origin, without a trailing slash
 */
export function createModerationReportsApi(origin: string, fetchImpl: typeof fetch = fetch) {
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
      // Not JSON: the status alone says what happened.
    }
    if (!response.ok) {
      const detail = typeof json.detail === "string" ? json.detail : `The API answered ${response.status}.`;
      throw new OwnerApiError(response.status, typeof json.code === "string" ? json.code : "error", detail, fields(json.errors));
    }
    return json as T;
  }

  return {
    /** One page of open cases; pass the previous page's `next_cursor` for the next. */
    cases(cursor: string | null = null): Promise<ReportCasePage> {
      return call<ReportCasePage>("GET", `/v1/moderation/reports${cursor === null ? "" : `?cursor=${encodeURIComponent(cursor)}`}`);
    },

    /** One page of open appeals, oldest first; pass the previous page's `next_cursor` for the next. */
    appeals(cursor: string | null = null): Promise<OpenAppealPage> {
      return call<OpenAppealPage>("GET", `/v1/moderation/appeals${cursor === null ? "" : `?cursor=${encodeURIComponent(cursor)}`}`);
    },

    /** Records the decision, or returns the one already recorded when it is the same. */
    decide(reportCase: Pick<ReportCase, "target" | "case_id" | "revision">, action: ReportAction, reasonCode: string | null, version: number | null = null): Promise<ReportDecision> {
      return call<ReportDecision>("POST", "/v1/moderation/reports/decision", {
        target: reportCase.target,
        case_id: reportCase.case_id,
        revision: reportCase.revision,
        action,
        ...(reasonCode === null ? {} : { reason_code: reasonCode }),
        ...(version === null ? {} : { version }),
      });
    },
  };
}

function fields(errors: unknown): FieldProblem[] {
  if (!Array.isArray(errors)) {
    return [];
  }
  return errors.flatMap((entry: unknown) => {
    const { path, message } = (entry ?? {}) as { path?: unknown; message?: unknown };
    return typeof path === "string" && typeof message === "string" ? [{ path, message }] : [];
  });
}
