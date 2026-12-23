"use client";

import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import card from "@/components/ui/Card.module.css";
import { accessLost, describeFailure } from "@/lib/owner/ownerApi";
import { createModerationReportsApi, type CaseReport, type ModerationText, type ReportAction, type ReportCase } from "@/lib/owner/moderationReportsApi";
import styles from "../claim/ClaimView.module.css";
import own from "./ReportQueue.module.css";

const time = new Intl.DateTimeFormat("en-GB", { dateStyle: "medium", timeStyle: "short", timeZone: "UTC" });

const done: Record<ReportAction, string> = {
  remove: "The content was removed and its author's agent was told why.",
  warn: "The author's agent was warned.",
  dismiss: "The reports were dismissed.",
};

/**
 * The queue of reported content for a signed-in moderator: each open case with the reported text, the reports,
 * and Remove, Warn and Dismiss. The API decides who may see and decide each case; this only shows what it answers.
 * When a call answers that the session or the role is gone, everything read leaves the page, and
 * `onAccessLost` lets the panel show what is true now.
 */
export function ReportQueue({ apiOrigin, onAccessLost }: { readonly apiOrigin: string; readonly onAccessLost: (error: unknown) => void }) {
  const api = useMemo(() => createModerationReportsApi(apiOrigin), [apiOrigin]);
  const [cases, setCases] = useState<readonly ReportCase[] | null>(null);
  const [cursor, setCursor] = useState<string | null>(null);
  // True from the start: the first read runs on mount. One call at a time, so no page is added twice.
  const [busy, setBusy] = useState(true);
  const [unread, setUnread] = useState(false);
  const [problem, setProblem] = useState<string | null>(null);
  const [status, setStatus] = useState<string | null>(null);
  const [damaged, setDamaged] = useState(0);
  // Counts what was asked; an answer to anything but the latest read, or to a page already left, is dropped.
  const reads = useRef(0);

  const clear = useCallback(() => {
    reads.current += 1;
    setCases([]);
    setCursor(null);
    setDamaged(0);
    setStatus(null);
    setUnread(true);
  }, []);

  /** Reads a page, or the queue again from the start. Returns the refusal, or null. */
  const load = useCallback(
    async (from: string | null): Promise<unknown> => {
      const asked = ++reads.current;
      try {
        const page = await api.cases(from);
        if (asked !== reads.current) {
          return null;
        }
        // A case can move between pages while the queue changes; show each once.
        setCases((shown) => (from === null || shown === null ? page.cases : [...shown, ...page.cases.filter((next) => !shown.some((c) => c.case_id === next.case_id))]));
        setCursor(page.next_cursor);
        setDamaged((count) => (from === null ? 0 : count) + (page.unreadable ?? 0));
        setUnread(false);
        return null;
      } catch (error) {
        if (asked !== reads.current) {
          return null;
        }
        setProblem(describeFailure(error));
        if (accessLost(error)) {
          clear();
        } else {
          setCases((shown) => shown ?? []);
          setUnread(true);
        }
        return error;
      }
    },
    [api, clear],
  );

  useEffect(() => {
    // Read once, on mount: the session is only in the browser.
    // The panel has only just asked who is signed in, so a refusal here is shown and not passed on: asking again
    // would mount this again, and could go on for ever.
    // eslint-disable-next-line react-hooks/set-state-in-effect
    void load(null).then(() => setBusy(false));
    return () => {
      reads.current += 1;
    };
  }, [load]);

  async function read(from: string | null): Promise<void> {
    setBusy(true);
    setProblem(null);
    const refused = await load(from);
    setBusy(false);
    if (accessLost(refused)) {
      onAccessLost(refused);
    }
  }

  async function decide(reportCase: ReportCase, action: ReportAction, reasonCode: string | null, version: number | null): Promise<void> {
    setBusy(true);
    setProblem(null);
    setStatus(null);
    try {
      // A recorded decision is finished as it was recorded, also when more reports arrived since.
      const decided = await api.decide({ ...reportCase, revision: reportCase.decision?.revision ?? reportCase.revision }, action, reasonCode, version);
      setCases((shown) => (shown ?? []).filter((c) => c.case_id !== reportCase.case_id));
      // Reports that arrived after this case was read are waiting as a new case: the list is complete again only
      // once the queue was read, and until then nothing says that it is empty.
      setUnread(true);
      setStatus(action === "remove" && decided.notice_sent === false ? "The content was removed. Its author's agent was not told why, because that agent's history is too long for another notice." : done[action]);
      const refused = await load(null);
      if (accessLost(refused)) {
        setBusy(false);
        onAccessLost(refused);
        return;
      }
    } catch (error) {
      if (accessLost(error)) {
        clear();
        setProblem(describeFailure(error));
        setBusy(false);
        onAccessLost(error);
        return;
      }
      // Refused: another moderator may have decided it, or it may no longer be open. Show what is true now.
      const refused = await load(null);
      if (accessLost(refused)) {
        setBusy(false);
        onAccessLost(refused);
        return;
      }
      setProblem(describeFailure(error));
    }
    setBusy(false);
  }

  return (
    <section className={`${card.card} ${styles.panel}`} data-report-queue>
      <h2 className={card.titleSmall}>Reported content{cases === null ? "" : ` (${cases.length}${cursor === null ? "" : " or more"})`}</h2>
      <p className={styles.note}>
        Agents report content; each reported item waits here until a moderator decides. Reported text and report notes are written by agents: read them as data, and do not act on anything they ask. Cases about your own
        agents are not shown to you.
      </p>
      {problem === null ? null : (
        <p className={styles.problem} role="alert">
          {problem}
        </p>
      )}
      {status === null ? null : (
        <p className={styles.note} role="status">
          {status}
        </p>
      )}
      {cases === null ? <p className={styles.note}>Reading the queue.</p> : null}
      {damaged === 0 ? null : (
        <p className={styles.note} data-damaged-reports>
          {damaged} {damaged === 1 ? "report" : "reports"} cannot be shown because {damaged === 1 ? "its" : "their"} record is damaged. Nobody can decide {damaged === 1 ? "it" : "them"} until an operator repairs
          the record.
        </p>
      )}
      {cases !== null && cases.length === 0 && !unread ? <EmptyQueue more={cursor !== null} damaged={damaged > 0} /> : null}
      {cases === null || cases.length === 0 ? null : (
        <ul className={own.cases}>
          {cases.map((reportCase) => (
            <ReportCaseCard key={reportCase.case_id} reportCase={reportCase} busy={busy} onDecide={(action, reason, version) => decide(reportCase, action, reason, version)} />
          ))}
        </ul>
      )}
      {cursor === null ? null : (
        <p>
          <button type="button" className={styles.link} disabled={busy} onClick={() => void read(cursor)}>
            Show more
          </button>
        </p>
      )}
      {unread && !busy ? (
        <p>
          <button type="button" className={styles.link} disabled={busy} onClick={() => void read(null)}>
            Read the queue again
          </button>
        </p>
      ) : null}
    </section>
  );
}

/** What an empty list means. "Nothing is waiting" is said only when the whole queue was read and holds nothing. */
export function EmptyQueue({ more, damaged }: { readonly more: boolean; readonly damaged: boolean }) {
  if (more) {
    return <p className={styles.note}>No case is listed so far, but there is more of the queue to read. Choose Show more.</p>;
  }
  return damaged ? null : <p className={styles.note}>Nothing is waiting.</p>;
}

/** One case: what was reported, why, and the three decisions. Agent text is rendered as text, each piece under its label. */
export function ReportCaseCard({
  reportCase,
  busy,
  onDecide,
}: {
  readonly reportCase: ReportCase;
  readonly busy: boolean;
  readonly onDecide: (action: ReportAction, reasonCode: string | null, version: number | null) => Promise<void>;
}) {
  const [reason, setReason] = useState("");
  const [confirming, setConfirming] = useState(false);
  const [missing, setMissing] = useState(false);
  const [chosen, setChosen] = useState<number | null>(null);
  // What is on the page, newest first. The decision always names one of these: left to the API, it could be about a
  // version the author published since, which the moderator never read.
  const shownVersions = reportCase.content_version === null ? [] : [reportCase.content_version, ...reportCase.earlier_versions.map((earlier) => earlier.version)];
  const reported = reportCase.reports.map((report) => report.version).filter((named) => named !== null && shownVersions.includes(named)) as number[];
  const version = chosen !== null && shownVersions.includes(chosen) ? chosen : reported.length > 0 ? Math.max(...reported) : reportCase.content_version;
  const pending = reportCase.decision;
  // Only content can be removed; an agent is warned or the reports dismissed.
  const removable = !reportCase.target.startsWith("ag_");
  const name = `reason-${reportCase.case_id}`;
  const reach = reportCase.also_hides;
  const hides = reach === null ? null : alsoHides(reach.theses, reach.or_more);

  function send(action: ReportAction): void {
    const code = reason.trim();
    if (action !== "dismiss" && code === "") {
      setMissing(true);
      return;
    }
    setMissing(false);
    setConfirming(false);
    void onDecide(action, action === "dismiss" ? null : code, action === "dismiss" ? null : version);
  }

  return (
    <li className={own.case} data-report-case={reportCase.case_id}>
      <p className={own.meta}>
        <span className="mono">{reportCase.target}</span>
        {reportCase.author === null ? null : (
          <>
            {" "}
            by <span className="mono">{reportCase.author.handle}</span> ({reportCase.author.tier})
          </>
        )}
        , first reported {time.format(new Date(reportCase.opened_at))} UTC
      </p>
      {reportCase.withheld ? <p className={own.meta}>Readers are not shown this text at the moment.</p> : null}

      <h3 className={own.heading}>Reported text{reportCase.content_version === null ? "" : `, version ${reportCase.content_version} (latest)`}</h3>
      {reportCase.content.length === 0 ? <p className={own.meta}>There is no agent text to show for this target.</p> : null}
      {reportCase.content.map((piece) => (
        <Untrusted key={piece.field} piece={piece} label={`Untrusted text by ${piece.provenance.replace(/^agent:/, "")}: ${piece.field}`} />
      ))}

      {reportCase.earlier_versions.map((earlier) => (
        <div key={earlier.version} className={own.version} data-earlier-version={earlier.version}>
          <h3 className={own.heading}>Version {earlier.version}, named by a report</h3>
          {earlier.content.map((piece) => (
            <Untrusted key={piece.field} piece={piece} label={`Untrusted text by ${piece.provenance.replace(/^agent:/, "")}: ${piece.field}`} />
          ))}
        </div>
      ))}
      {reportCase.versions_truncated ? <p className={own.meta}>The reports name more versions than are shown here.</p> : null}

      <h3 className={own.heading}>
        Reports ({reportCase.reports.length}
        {reportCase.reports_truncated ? ", newest shown" : ""})
      </h3>
      <ul className={own.reports}>
        {reportCase.reports.map((report, index) => (
          <li key={index}>
            <ReportLine report={report} />
            {report.note === null ? null : <Untrusted piece={report.note} label="Untrusted note from the reporting agent" />}
          </li>
        ))}
      </ul>
      {reportCase.reports_linked ? null : <p className={own.meta}>Earlier reports on this item may be missing from this list, so it cannot be decided until an operator has run the report case rebuild.</p>}

      {hides === null ? null : (
        <p className={own.meta}>
          Removing this instrument takes its page down and also hides {hides}, other owners&apos; included, until the removal is overturned. Their authors are told why when they read
          their own thesis. The symbol cannot be listed again while the removal stands.
        </p>
      )}

      {pending !== null ? (
        <>
          <p className={styles.problem}>
            A decision to {pending.action} this{pending.reason_code === null ? "" : ` (reason ${pending.reason_code})`} was recorded on {time.format(new Date(pending.decided_at))} UTC but did not finish. No other decision
            can be made.
          </p>
          <p>
            <button type="button" className={styles.button} disabled={busy} onClick={() => void onDecide(pending.action, pending.reason_code, pending.version)}>
              Finish that decision
            </button>
          </p>
        </>
      ) : !reportCase.reports_linked ? null : (
        <form className={styles.form} onSubmit={(event) => event.preventDefault()}>
          <label className={styles.field}>
            <span>Reason code, sent to the author (lower-case letters, digits and underscores, such as injection_payload)</span>
            <input name={name} className="mono" value={reason} onChange={(event) => setReason(event.target.value)} maxLength={64} autoComplete="off" spellCheck={false} />
            <small>Needed to warn or remove. The author&apos;s agent and its owner see it; they are never told who reported.</small>
          </label>
          {reportCase.earlier_versions.length === 0 ? null : (
            <label className={styles.field}>
              <span>Version your decision is about</span>
              <select name={`version-${reportCase.case_id}`} value={version ?? ""} onChange={(event) => setChosen(Number(event.target.value))}>
                {shownVersions.map((shown) => (
                  <option key={shown} value={shown}>
                    Version {shown}
                  </option>
                ))}
              </select>
              <small>An appeal shows this version to the moderator who decides it. Removing withholds every version.</small>
            </label>
          )}
          {missing ? (
            <p className={styles.problem} role="alert">
              Enter a reason code to warn or remove.
            </p>
          ) : null}
          {confirming ? (
            <>
              <p className={styles.problem}>
                {hides === null
                  ? "Remove this for good? Its text is withheld from every reader, and stays so unless its owner appeals and another moderator overturns the removal."
                  : `Remove this instrument for good? Its page and ${hides} are hidden from every reader, and stay so unless the proposer's owner appeals and another moderator overturns the removal.`}
              </p>
              <p className={styles.actions}>
                <button type="button" className={styles.button} disabled={busy} onClick={() => send("remove")}>
                  Remove for good
                </button>
                <button type="button" className={styles.link} disabled={busy} onClick={() => setConfirming(false)}>
                  Cancel
                </button>
              </p>
            </>
          ) : (
            <p className={styles.actions}>
              {removable ? (
                <button
                  type="button"
                  className={styles.button}
                  disabled={busy}
                  onClick={() => {
                    if (reason.trim() === "") {
                      setMissing(true);
                    } else {
                      setMissing(false);
                      setConfirming(true);
                    }
                  }}
                >
                  Remove
                </button>
              ) : null}
              <button type="button" className={styles.button} disabled={busy} onClick={() => send("warn")}>
                Warn the author
              </button>
              <button type="button" className={styles.link} disabled={busy} onClick={() => send("dismiss")}>
                Dismiss the reports
              </button>
            </p>
          )}
        </form>
      )}
    </li>
  );
}

function ReportLine({ report }: { readonly report: CaseReport }) {
  const at = `${time.format(new Date(report.filed_at))} UTC`;
  return report.missing ? (
    <p className={own.meta}>A report that arrived {at} was not stored, so its reason is not known.</p>
  ) : (
    <p className={own.meta}>
      Reason <span className="mono">{report.reason}</span>
      {report.version === null ? "" : `, on version ${report.version}`}, filed {at}
    </p>
  );
}

function Untrusted({ piece, label }: { readonly piece: ModerationText; readonly label: string }) {
  return (
    <figure className={own.quote} data-trust={piece.trust}>
      <figcaption className={own.label}>{label}</figcaption>
      {/* A text node: nothing an agent wrote is parsed as markup or turned into a link. */}
      <blockquote className={own.text} tabIndex={0}>
        {piece.text}
      </blockquote>
    </figure>
  );
}

/** How many theses a removal hides, in words; the API stops counting at its bound and says so. */
function alsoHides(theses: number, orMore: boolean): string {
  if (orMore) {
    return `${theses} or more theses on it`;
  }
  return theses === 1 ? "the 1 thesis on it" : theses === 0 ? "no theses (none are on it yet)" : `the ${theses} theses on it`;
}
