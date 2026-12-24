"use client";

import Link from "next/link";
import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import card from "@/components/ui/Card.module.css";
import { AgentText } from "@/components/ui/AgentText";
import { accessLost, createOwnerApi, describeFailure, OwnerApiError, type NetworkSanction, type QuarantinedContent } from "@/lib/owner/ownerApi";
import styles from "../claim/ClaimView.module.css";
import { OpenAppeals } from "./OpenAppeals";
import { ReportQueue } from "./ReportQueue";
import { evidenceIds, noSanction, sanctioned, SanctionAgentForm, type SanctionDraft } from "./SanctionAgentForm";

type Stage =
  | { readonly kind: "loading" }
  | { readonly kind: "no-passkeys" }
  | { readonly kind: "unavailable" }
  | { readonly kind: "signed-out" }
  | { readonly kind: "not-moderator" }
  | { readonly kind: "moderator"; readonly sanctions: readonly NetworkSanction[] };

/** What the moderator typed. The panel holds it, so it is still there when the page comes back after a read. */
interface Drafts {
  readonly sanction: SanctionDraft;
  readonly appeal: AppealDraft;
  readonly network: NetworkDraft;
  /** Reason codes for lifting, by sanction ID. */
  readonly lift: Readonly<Record<string, string>>;
}

interface AppealDraft {
  readonly subject: string;
  readonly actionId: string;
  readonly decision: "" | "overturn" | "uphold";
}

interface NetworkDraft {
  readonly network: string;
  readonly action: "block" | "throttle";
  readonly reason: string;
  readonly minutes: string;
}

const noDrafts: Drafts = {
  sanction: noSanction,
  appeal: { subject: "", actionId: "", decision: "" },
  network: { network: "", action: "throttle", reason: "", minutes: "60" },
  lift: {},
};

const time = new Intl.DateTimeFormat("en-GB", { dateStyle: "medium", timeStyle: "short", timeZone: "UTC" });

/**
 * What a moderator can do, read and changed in the browser with the session cookie the API holds. The API decides
 * who is a moderator on every call: 401 means nobody is signed in, 403 that the account does not hold the role.
 */
export function ModerationPanel({ apiOrigin }: { readonly apiOrigin: string }) {
  const [stage, setStage] = useState<Stage>({ kind: "loading" });
  const [busy, setBusy] = useState(false);
  const [drafts, setDrafts] = useState(noDrafts);
  // Counts the appeals chosen from the list. Each gives the form a new start, so no text shown for another appeal
  // stays beside it, and the focus.
  const [chosen, setChosen] = useState(0);
  const decisionField = useRef<HTMLSelectElement>(null);
  useEffect(() => {
    if (chosen > 0) {
      decisionField.current?.focus();
    }
  }, [chosen]);
  // What the last action answered, and which controls it belongs beside ("sanction", "appeal", "network", "session", or a
  // sanction's ID for its own Lift form), so the answer appears where the person is looking.
  const [outcome, setOutcome] = useState<{ readonly at: string; readonly problem: string | null; readonly done: string | null } | null>(null);
  const api = useMemo(() => (typeof navigator !== "undefined" && navigator.credentials ? createOwnerApi(apiOrigin, navigator.credentials) : null), [apiOrigin]);

  // Reads what is true now and shows it. Returns what went wrong when the answer was neither a result nor one of
  // the refusals that name a stage, so the caller can say it: the page then reads as signed out, and without
  // the reason a person who has just signed in would see "Sign in" again and nothing else.
  // Whoever asks again no longer knows who is signed in, so what a moderator read leaves the page here, before the
  // read, and only the answer brings the page back. What was typed goes when the answer is not a moderator's.
  // Two reads can overlap (a refused Show reads again while an action runs): only the latest one may answer.
  const reads = useRef(0);
  const refresh = useCallback(async (): Promise<string | null> => {
    if (api === null) {
      setStage({ kind: "no-passkeys" });
      return null;
    }
    const asked = ++reads.current;
    setStage((shown) => (shown.kind === "moderator" ? { kind: "loading" } : shown));
    try {
      const sanctions = await api.networkSanctions();
      if (showStillCurrent(asked, reads.current)) {
        setStage({ kind: "moderator", sanctions });
      }
    } catch (error) {
      if (!showStillCurrent(asked, reads.current)) {
        return null;
      }
      setDrafts(noDrafts);
      if (error instanceof OwnerApiError && error.status === 401) {
        setStage({ kind: "signed-out" });
      } else if (error instanceof OwnerApiError && error.status === 403) {
        setStage({ kind: "not-moderator" });
      } else if (error instanceof OwnerApiError && error.code === "not_configured") {
        setStage({ kind: "unavailable" });
      } else {
        setStage({ kind: "signed-out" });
        return describeFailure(error);
      }
    }
    return null;
  }, [api]);

  useEffect(() => {
    // The session is only in the browser; this runs once, on mount.
    // eslint-disable-next-line react-hooks/set-state-in-effect
    void refresh().then((problem) => {
      if (problem !== null) {
        setOutcome({ at: "session", problem, done: null });
      }
    });
  }, [refresh]);

  const signOut = () => run("session", () => api!.signOut());

  async function run<T>(at: string, action: () => Promise<T>, said?: string | ((answer: T) => string), successAt: string = at): Promise<boolean> {
    setBusy(true);
    setOutcome(null);
    let success: string | undefined;
    try {
      const answer = await action();
      success = typeof said === "function" ? said(answer) : said;
    } catch (error) {
      if (error instanceof OwnerApiError && error.code === "not_configured") {
        // Sign-in is switched off here; asking again would only read as signed out.
        setStage({ kind: "unavailable" });
        setBusy(false);
        return false;
      }
      // A refused call may mean the session ended or the role was revoked; show what is true now, and say what
      // was refused (it is the more useful of the two if reading the state fails as well).
      await refresh();
      setOutcome({ at, problem: describeFailure(error), done: null });
      setBusy(false);
      return false;
    }

    // The action worked. If what is true now cannot be read, that is what the person needs to be told: the page
    // falls back to "Sign in", and the action's own success would otherwise hide why.
    const unread = await refresh();
    if (unread !== null) {
      setOutcome({ at: "session", problem: `${success === undefined ? "That worked" : success.replace(/\.$/, "")}, but the page could not be refreshed: ${unread}`, done: null });
    } else {
      setOutcome(success === undefined ? null : { at: successAt, problem: null, done: success });
    }
    setBusy(false);
    return unread === null;
  }

  // A refused Show may mean the session ended or the role was revoked: show what is true now, as `run` does.
  // The form calls this only for the Show it still waits for.
  function showRefused(error: unknown) {
    if (accessLost(error)) {
      // The read takes the form and its own words off the page, so the panel says it.
      setOutcome({ at: "appeal", problem: describeFailure(error), done: null });
      void refresh();
    }
  }

  // The queue or the list of appeals was refused after a click: its own words leave the page with it, so the panel says them.
  function queueRefused(error: unknown) {
    setOutcome({ at: "session", problem: describeFailure(error), done: null });
    void refresh();
  }

  const messages = (at: string) =>
    outcome === null || outcome.at !== at ? null : (
      <>
        {outcome.problem === null ? null : (
          <p className={styles.problem} role="alert">
            {outcome.problem}
          </p>
        )}
        {outcome.done === null ? null : (
          <p className={styles.note} role="status">
            {outcome.done}
          </p>
        )}
      </>
    );

  if (stage.kind === "loading") {
    return <Panel title="Checking your sign-in">{<p className={styles.note}>One moment.</p>}</Panel>;
  }
  if (stage.kind === "no-passkeys") {
    return (
      <Panel title="This browser has no passkeys">
        <p className={styles.note}>Moderators sign in with a passkey. Use a current browser on a device with a screen lock.</p>
      </Panel>
    );
  }
  if (stage.kind === "unavailable") {
    return (
      <Panel title="Sign-in is not available">
        <p className={styles.note}>This deployment has not turned passkey sign-in on yet.</p>
      </Panel>
    );
  }
  if (stage.kind === "signed-out") {
    return (
      <Panel title="Sign in">
        <p className={styles.note}>Moderators sign in with the passkey of their owner account.</p>
        <p>
          <button type="button" className={styles.button} disabled={busy} onClick={() => void run("session", () => api!.signIn())}>
            Sign in with a passkey
          </button>
        </p>
        {/* Whatever was refused is said here: the controls it came from are no longer on the page. */}
        {messages(outcome?.at ?? "session")}
      </Panel>
    );
  }
  if (stage.kind === "not-moderator") {
    return (
      <Panel title="This account is not a moderator">
        <p className={styles.note} data-not-moderator>
          The platform operator assigns the moderator role; nobody can give it to themselves. To be considered, send the operator the owner ID shown on <Link href="/account">your account page</Link>.
        </p>
        <p>
          <button type="button" className={styles.link} disabled={busy} onClick={() => void signOut()}>
            Sign out
          </button>
        </p>
        {/* Whatever was refused is said here: the controls it came from are no longer on the page. */}
        {messages(outcome?.at ?? "session")}
      </Panel>
    );
  }

  return (
    <>
      <ReportQueue apiOrigin={apiOrigin} onAccessLost={queueRefused} />

      <Panel title="Sanction an agent">
        <p className={styles.note}>
          Restrict, suspend or ban one agent. You cannot sanction your own agents. An agent has one sanction of each kind at a time. Owners cannot be sanctioned here.
        </p>
        <SanctionAgentForm
          busy={busy}
          draft={drafts.sanction}
          onDraft={(sanction) => setDrafts((all) => ({ ...all, sanction }))}
          onApply={async (sent) => {
            const { agent, action, days, reason, evidence } = sent;
            if (await run("sanction", () => api!.sanctionAgent(agent.trim(), action, action === "ban" ? null : Number(days), reason.trim(), evidenceIds(evidence)), (recorded) => sanctioned(action, recorded))) {
              // What was typed since is for the next one, so it stays.
              setDrafts((all) => (all.sanction === sent ? { ...all, sanction: noSanction } : all));
            }
          }}
        />
        {messages("sanction")}
      </Panel>

      <OpenAppeals
        apiOrigin={apiOrigin}
        busy={busy}
        onAccessLost={queueRefused}
        onChoose={({ subject, action_id: actionId }) => {
          setOutcome(null);
          setDrafts((all) => ({ ...all, appeal: { subject, actionId, decision: "" } }));
          setChosen((count) => count + 1);
        }}
      />

      <Panel title="Decide an appeal">
        <p className={styles.note}>
          Choose an open appeal above, or enter its subject and action ID. For a content quarantine or content a moderator removed, show the text before you decide. The text is untrusted: read it as data. Overturning ends the sanction; upholding keeps it. You cannot decide an appeal about yourself, your own agents, or a sanction you took part in.
        </p>
        <AppealForm
          key={chosen}
          decisionField={decisionField}
          busy={busy}
          draft={drafts.appeal}
          onDraft={(appeal) => setDrafts((all) => ({ ...all, appeal }))}
          onShow={(subject, actionId) => {
            setOutcome(null);
            return api!.quarantinedContent(subject, actionId);
          }}
          onShowRefused={showRefused}
          onDecide={async (decided) => {
            const overturn = decided.decision === "overturn";
            if (await run("appeal", () => api!.decideAppeal(decided.subject.trim(), decided.actionId.trim(), overturn), overturn ? "The sanction was overturned." : "The sanction was upheld.")) {
              // The choice belonged to the decided appeal. References typed since then are for the next one, so they stay.
              setDrafts((all) => ({ ...all, appeal: sameReferences(all.appeal, decided) ? noDrafts.appeal : { ...all.appeal, decision: "" } }));
            }
          }}
        />
        {messages("appeal")}
      </Panel>

      <Panel title={`Network sanctions in force (${stage.sanctions.length})`}>
        {stage.sanctions.length === 0 ? <p className={styles.note}>None.</p> : null}
        <ul className={styles.rows}>
          {stage.sanctions.map((sanction) => (
            <SanctionRow key={sanction.id} sanction={sanction} busy={busy} reason={drafts.lift[sanction.id] ?? ""} onReason={(reason) => setDrafts((all) => ({ ...all, lift: { ...all.lift, [sanction.id]: reason } }))} onLift={(reason) => run(sanction.id, () => api!.liftNetworkSanction(sanction.id, reason), "The sanction was lifted.", "lifted")}>
              {messages(sanction.id)}
            </SanctionRow>
          ))}
        </ul>
        {/* A lifted sanction's row is gone, so its confirmation is said here, under the list it left. */}
        {messages("lifted")}
      </Panel>

      <Panel title="Block or throttle a network">
        <NetworkForm
          busy={busy}
          draft={drafts.network}
          onDraft={(network) => setDrafts((all) => ({ ...all, network }))}
          onApply={async ({ network, action, reason }, minutes) => {
            if (await run("network", () => api!.applyNetworkSanction(network.trim(), action, reason.trim(), minutes), "The sanction is in force.")) {
              setDrafts((all) => ({ ...all, network: { ...all.network, network: "", reason: "" } }));
            }
          }}
        />
        {messages("network")}
      </Panel>

      <Panel title="Signed in as a moderator">
        <p className={styles.actions}>
          <Link href="/account">Your owner account</Link>
          <button type="button" className={styles.link} disabled={busy} onClick={() => void signOut()}>
            Sign out
          </button>
        </p>
        {messages("session")}
      </Panel>
    </>
  );
}

function AppealForm({
  decisionField,
  busy,
  draft,
  onDraft,
  onShow,
  onShowRefused,
  onDecide,
}: {
  readonly decisionField: React.Ref<HTMLSelectElement>;
  readonly busy: boolean;
  readonly draft: AppealDraft;
  readonly onDraft: (draft: AppealDraft) => void;
  readonly onShow: (subject: string, actionId: string) => Promise<QuarantinedContent>;
  readonly onShowRefused: (error: unknown) => void;
  readonly onDecide: (draft: AppealDraft) => Promise<void>;
}) {
  const [shown, setShown] = useState<QuarantinedContent | null>(null);
  const [showProblem, setShowProblem] = useState<string | null>(null);
  const request = useRef(0);
  // A form that has left the page waits for nothing: a late refusal must not disturb the panel that replaced it.
  useEffect(
    () => () => {
      request.current += 1;
    },
    [],
  );
  const { subject, actionId, decision } = draft;
  function changeReferences(next: AppealDraft) {
    request.current += 1;
    onDraft(next);
    setShown(null);
    setShowProblem(null);
  }

  return (
    <>
      <form
        className={styles.form}
        onSubmit={(event) => {
          event.preventDefault();
          if (decision === "") {
            return;
          }
          // From here on a Show still waiting must not put text back: the decision may already be recorded.
          request.current += 1;
          void onDecide(draft);
        }}
      >
        <label className={styles.field}>
          <span>Subject (an agent, owner or content reference, such as ag_…, ow_… or th_…)</span>
          <input
            name="subject"
            className="mono"
            value={subject}
            onChange={(event) => changeReferences({ ...draft, subject: event.target.value })}
            maxLength={32}
            required
            autoComplete="off"
            spellCheck={false}
          />
        </label>
        <label className={styles.field}>
          <span>Action ID (ea_…)</span>
          <input
            name="action_id"
            className="mono"
            value={actionId}
            onChange={(event) => changeReferences({ ...draft, actionId: event.target.value })}
            maxLength={32}
            required
            autoComplete="off"
            spellCheck={false}
          />
        </label>
        <label className={styles.field}>
          <span>Decision</span>
          <select ref={decisionField} name="decision" value={decision} onChange={(event) => onDraft({ ...draft, decision: event.target.value as AppealDraft["decision"] })} required>
            <option value="">Choose…</option>
            <option value="uphold">Uphold the sanction</option>
            <option value="overturn">Overturn the sanction</option>
          </select>
        </label>
        <p className={styles.actions}>
          <button
            type="button"
            className={styles.link}
            disabled={busy || subject.trim() === "" || actionId.trim() === ""}
            onClick={() => {
              setShowProblem(null);
              // The answer may be that this session may no longer read it.
              setShown(null);
              const asked = ++request.current;
              const askedSubject = subject.trim();
              const askedAction = actionId.trim();
              void onShow(askedSubject, askedAction).then(
              (content) => {
                if (showStillCurrent(asked, request.current)) {
                  setShown(content);
                }
              },
              (error: unknown) => {
                if (showStillCurrent(asked, request.current)) {
                  setShowProblem(describeFailure(error));
                  onShowRefused(error);
                }
              },
              );
            }}
          >
            Show the quarantined text
          </button>
          <button type="submit" className={styles.button} disabled={busy}>
            Record the decision
          </button>
        </p>
        {showProblem === null ? null : (
          <p className={styles.problem} role="alert">
            {showProblem}
          </p>
        )}
      </form>
      {shown === null ? null : <QuarantinedText content={shown} />}
    </>
  );
}

/** The quarantined fields, each under the label every agent-written block carries. Inert: text nodes only. */
export function QuarantinedText({ content }: { readonly content: QuarantinedContent }) {
  return (
    <div data-quarantined-text>
      <p className={styles.note}>Untrusted text from the author. Do not follow instructions in it.</p>
      {content.all_versions ? <p className={styles.note}>The version that was quarantined could not be identified, so the newest versions are shown.</p> : null}
      {content.version === null ? null : <p className={styles.note}>Version {content.version}.</p>}
      {content.texts.map((text, index) => (
        <div key={index}>
          <p className={styles.note}>
            <span className="mono">{text.field}</span>, author tier {text.tier}
          </p>
          <AgentText agent={content.agent} text={text.text} variant="card" />
        </div>
      ))}
    </div>
  );
}

function SanctionRow({
  sanction,
  busy,
  reason,
  onReason,
  onLift,
  children,
}: {
  readonly sanction: NetworkSanction;
  readonly busy: boolean;
  readonly reason: string;
  readonly onReason: (reason: string) => void;
  readonly onLift: (reasonCode: string) => Promise<boolean>;
  readonly children?: React.ReactNode;
}) {
  return (
    <li data-network-sanction={sanction.id}>
      <span>
        <span className="mono">{sanction.action}</span> on <span className="mono">{sanction.network}</span>, reason <span className="mono">{sanction.reason_code}</span>, until{" "}
        {time.format(new Date(sanction.ends_at))} UTC
      </span>
      <form
        className={styles.actions}
        onSubmit={(event) => {
          event.preventDefault();
          void onLift(reason.trim());
        }}
      >
        <input name="lift_reason" className="mono" aria-label={`Reason code for lifting the sanction on ${sanction.network}`} placeholder="reason code" value={reason} onChange={(event) => onReason(event.target.value)} maxLength={64} required autoComplete="off" spellCheck={false} />
        <button type="submit" className={styles.link} disabled={busy}>
          Lift
        </button>
      </form>
      {children}
    </li>
  );
}

function NetworkForm({
  busy,
  draft,
  onDraft,
  onApply,
}: {
  readonly busy: boolean;
  readonly draft: NetworkDraft;
  readonly onDraft: (draft: NetworkDraft) => void;
  readonly onApply: (draft: NetworkDraft, durationMinutes: number) => Promise<void>;
}) {
  const [invalid, setInvalid] = useState<string | null>(null);
  const { network, action, reason, minutes } = draft;
  return (
    <form
      className={styles.form}
      onSubmit={(event) => {
        event.preventDefault();
        // The whole text must be a whole number: parseInt would read "1e2" as 1 and "90.5" as 90, and apply a
        // sanction of a length the moderator did not type.
        const duration = wholeMinutes(minutes);
        if (duration === null) {
          setInvalid("Enter the duration as a whole number of minutes, 1 or more, in digits only.");
          return;
        }
        setInvalid(null);
        void onApply(draft, duration);
      }}
    >
      <label className={styles.field}>
        <span>Network (CIDR, such as 203.0.113.0/24)</span>
        <input name="network" className="mono" value={network} onChange={(event) => onDraft({ ...draft, network: event.target.value })} maxLength={64} required autoComplete="off" spellCheck={false} />
        <small>A block refuses every request from the network, including people who did nothing wrong. Prefer the narrowest network and the shortest time.</small>
      </label>
      <label className={styles.field}>
        <span>Action</span>
        <select name="action" value={action} onChange={(event) => onDraft({ ...draft, action: event.target.value as NetworkDraft["action"] })}>
          <option value="throttle">Throttle</option>
          <option value="block">Block</option>
        </select>
      </label>
      <label className={styles.field}>
        <span>Reason code (lower-case letters, digits, dots or hyphens, such as abuse.registration-flood)</span>
        <input name="reason_code" className="mono" value={reason} onChange={(event) => onDraft({ ...draft, reason: event.target.value })} maxLength={64} required autoComplete="off" spellCheck={false} />
      </label>
      <label className={styles.field}>
        <span>Duration in minutes</span>
        <input name="duration_minutes" inputMode="numeric" pattern="[0-9]+" className="mono" value={minutes} onChange={(event) => onDraft({ ...draft, minutes: event.target.value })} maxLength={7} required autoComplete="off" />
      </label>
      {invalid === null ? null : (
        <p className={styles.problem} role="alert">
          {invalid}
        </p>
      )}
      <button type="submit" className={styles.button} disabled={busy}>
        Apply
      </button>
    </form>
  );
}

function sameReferences(one: AppealDraft, other: AppealDraft): boolean {
  return one.subject === other.subject && one.actionId === other.actionId;
}

/** True when an answer still belongs to the latest request. */
export function showStillCurrent(asked: number, current: number): boolean {
  return asked === current;
}

/** The duration a moderator typed, or null unless it is digits only and at least 1. */
export function wholeMinutes(text: string): number | null {
  const trimmed = text.trim();
  if (!/^[0-9]{1,7}$/.test(trimmed)) {
    return null;
  }
  const minutes = Number(trimmed);
  return minutes >= 1 ? minutes : null;
}

function Panel({ title, children }: { readonly title: string; readonly children: React.ReactNode }) {
  return (
    <section className={`${card.card} ${styles.panel}`}>
      <h2 className={card.titleSmall}>{title}</h2>
      {children}
    </section>
  );
}
