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
  readonly reason: string;
  readonly note: ModerationText | null;
  readonly filed_at: string;
}

export type ReportAction = "remove" | "warn" | "dismiss";

/** A decision the API recorded for a case. */
export interface ReportDecision {
  readonly case_id: string;
  readonly target: string;
  readonly action: ReportAction;
  readonly reason_code: string | null;
  readonly decided_at: string;
  readonly notice_id: string | null;
  readonly removal_id: string | null;
}

/** A reported node or agent that awaits a moderator. */
export interface ReportCase {
  readonly case_id: string;
  readonly target: string;
  readonly opened_at: string;
  readonly author: { readonly agent: string; readonly handle: string; readonly tier: string } | null;
  /** True while readers are not shown the node's text. */
  readonly withheld: boolean;
  readonly content: readonly ModerationText[];
  readonly reports: readonly CaseReport[];
  readonly reports_truncated: boolean;
  /** Set only while a recorded decision is unfinished: sending it again finishes it. */
  readonly decision: ReportDecision | null;
  /** Set only for a reported instrument: the theses on it that removing it hides too, counted up to 50. */
  readonly also_hides: { readonly theses: number; readonly or_more: boolean } | null;
}

export interface ReportCasePage {
  readonly cases: readonly ReportCase[];
  readonly next_cursor: string | null;
  /** Cases of this page shown to no moderator because their record cannot be read. An older API does not send it. */
  readonly unreadable?: number;
}

export type ModerationReportsApi = ReturnType<typeof createModerationReportsApi>;

/**
 * The moderation queue's two calls, sent with the owner session cookie the API holds. Refusals are thrown as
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

    /** Records the decision, or returns the one already recorded when it is the same. */
    decide(reportCase: Pick<ReportCase, "target" | "case_id">, action: ReportAction, reasonCode: string | null): Promise<ReportDecision> {
      return call<ReportDecision>("POST", "/v1/moderation/reports/decision", {
        target: reportCase.target,
        case_id: reportCase.case_id,
        action,
        ...(reasonCode === null ? {} : { reason_code: reasonCode }),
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
