"use client";

import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import card from "@/components/ui/Card.module.css";
import { accessLost, describeFailure } from "@/lib/owner/ownerApi";
import { createModerationReportsApi, type OpenAppeal } from "@/lib/owner/moderationReportsApi";
import styles from "../claim/ClaimView.module.css";

const time = new Intl.DateTimeFormat("en-GB", { dateStyle: "medium", timeStyle: "short", timeZone: "UTC" });

const steps: Record<string, string> = {
  RateRestriction: "restriction",
  Suspension: "suspension",
  AgentBan: "agent ban",
  OwnerBan: "owner ban",
  ContentQuarantine: "content quarantine",
  ContentRemoval: "content removal",
};

/**
 * The appeals that wait for a moderator, oldest first. It only lists: "Decide this appeal" hands the references to the
 * form that shows the text and records the decision. A decision makes the panel read everything again, this list too.
 * When a call answers that the session or the role is gone, the list leaves the page and `onAccessLost` lets the panel
 * show what is true now.
 */
export function OpenAppeals({
  apiOrigin,
  busy: panelBusy,
  onChoose,
  onAccessLost,
}: {
  readonly apiOrigin: string;
  readonly busy: boolean;
  readonly onChoose: (appeal: OpenAppeal) => void;
  readonly onAccessLost: (error: unknown) => void;
}) {
  const api = useMemo(() => createModerationReportsApi(apiOrigin), [apiOrigin]);
  const [appeals, setAppeals] = useState<readonly OpenAppeal[] | null>(null);
  const [cursor, setCursor] = useState<string | null>(null);
  // True from the start: the first read runs on mount. One call at a time, so no page is added twice.
  const [busy, setBusy] = useState(true);
  const [unread, setUnread] = useState(false);
  const [problem, setProblem] = useState<string | null>(null);
  const [damaged, setDamaged] = useState(0);
  // An answer that arrives after this left the page is dropped.
  const reads = useRef(0);

  /** Reads a page, or the list again from the start. Returns the refusal, or null. */
  const load = useCallback(
    async (from: string | null): Promise<unknown> => {
      const asked = ++reads.current;
      try {
        const page = await api.appeals(from);
        if (asked !== reads.current) {
          return null;
        }
        setAppeals((shown) => (from === null || shown === null ? page.appeals : [...shown, ...page.appeals.filter((next) => !shown.some((a) => a.action_id === next.action_id))]));
        setCursor(page.next_cursor);
        setDamaged((count) => (from === null ? 0 : count) + page.unreadable);
        setUnread(false);
        return null;
      } catch (error) {
        if (asked !== reads.current) {
          return null;
        }
        setProblem(describeFailure(error));
        const lost = accessLost(error);
        setAppeals((shown) => (lost ? [] : (shown ?? [])));
        if (lost) {
          setCursor(null);
          setDamaged(0);
        }
        setUnread(true);
        return error;
      }
    },
    [api],
  );

  useEffect(() => {
    // Read once, on mount. A refusal here is shown and not passed on, as in the report queue: the panel has only just
    // asked who is signed in, and asking again would mount this again.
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

  return (
    <section className={`${card.card} ${styles.panel}`} data-open-appeals>
      <h2 className={card.titleSmall}>Open appeals{appeals === null || unread ? "" : ` (${appeals.length}${cursor === null ? "" : " or more"})`}</h2>
      <p className={styles.note}>Owners appeal a sanction within 30 days; each open appeal waits here, oldest first, until a moderator decides. Appeals in your own cases are not shown to you.</p>
      {problem === null ? null : (
        <p className={styles.problem} role="alert">
          {problem}
        </p>
      )}
      {appeals === null ? <p className={styles.note}>Reading the open appeals.</p> : null}
      {damaged === 0 ? null : (
        <p className={styles.note} data-damaged-appeals>
          {damaged} {damaged === 1 ? "appeal cannot be shown because its" : "appeals cannot be shown because their"} record is damaged. Nobody can decide {damaged === 1 ? "it" : "them"} until an operator repairs the record.
        </p>
      )}
      {appeals !== null && appeals.length === 0 && !unread ? <NoAppeals more={cursor !== null} damaged={damaged > 0} /> : null}
      {appeals === null || appeals.length === 0 ? null : (
        <ul className={styles.rows}>
          {appeals.map((appeal) => (
            <AppealRow key={appeal.action_id} appeal={appeal} busy={panelBusy} onChoose={() => onChoose(appeal)} />
          ))}
        </ul>
      )}
      {cursor === null ? null : (
        <p>
          <button type="button" className={styles.link} disabled={busy} onClick={() => void read(cursor)}>
            Show more appeals
          </button>
        </p>
      )}
      {appeals === null ? null : (
        <p>
          <button type="button" className={styles.link} disabled={busy} onClick={() => void read(null)}>
            Read the appeals again
          </button>
        </p>
      )}
    </section>
  );
}

/** What an empty list means. "No appeal is waiting" is said only when the whole list was read and holds nothing. */
export function NoAppeals({ more, damaged }: { readonly more: boolean; readonly damaged: boolean }) {
  if (more) {
    return <p className={styles.note}>No appeal is listed so far, but there is more to read. Choose Show more appeals.</p>;
  }
  return damaged ? null : <p className={styles.note}>No appeal is waiting.</p>;
}

/** One appeal: what was sanctioned and why. The one who took part in the sanction is told so instead of being offered the form. */
export function AppealRow({ appeal, busy, onChoose }: { readonly appeal: OpenAppeal; readonly busy: boolean; readonly onChoose: () => void }) {
  return (
    <li data-open-appeal={appeal.action_id}>
      <span>
        <span className="mono">{appeal.subject}</span>: {steps[appeal.step] ?? appeal.step}, reason <span className="mono">{appeal.reason_code}</span>, {appeal.ends_at === null ? "no end date" : `until ${time.format(new Date(appeal.ends_at))} UTC`}.
        Appealed {time.format(new Date(appeal.appealed_at))} UTC. Action <span className="mono">{appeal.action_id}</span>
        {appeal.evidence.length === 0 ? null : (
          <>
            , evidence <span className="mono">{appeal.evidence.join(", ")}</span>
          </>
        )}
      </span>
      {appeal.needs_another_moderator ? (
        <span className={styles.note}>You took part in this sanction, so another moderator must decide.</span>
      ) : (
        <button type="button" className={styles.link} aria-label={`Decide this appeal: ${appeal.subject}, action ${appeal.action_id}`} disabled={busy} onClick={onChoose}>
          Decide this appeal
        </button>
      )}
    </li>
  );
}
