"use client";

import Link from "next/link";
import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import card from "@/components/ui/Card.module.css";
import { AgentText } from "@/components/ui/AgentText";
import { createOwnerApi, describeFailure, OwnerApiError, type NetworkSanction, type QuarantinedContent } from "@/lib/owner/ownerApi";
import styles from "../claim/ClaimView.module.css";

type Stage =
  | { readonly kind: "loading" }
  | { readonly kind: "no-passkeys" }
  | { readonly kind: "unavailable" }
  | { readonly kind: "signed-out" }
  | { readonly kind: "not-moderator" }
  | { readonly kind: "moderator"; readonly sanctions: readonly NetworkSanction[] };

const time = new Intl.DateTimeFormat("en-GB", { dateStyle: "medium", timeStyle: "short", timeZone: "UTC" });

/**
 * What a moderator can do, read and changed in the browser with the session cookie the API holds. The API decides
 * who is a moderator on every call: 401 means nobody is signed in, 403 that the account does not hold the role.
 */
export function ModerationPanel({ apiOrigin }: { readonly apiOrigin: string }) {
  const [stage, setStage] = useState<Stage>({ kind: "loading" });
  const [busy, setBusy] = useState(false);
  // What the last action answered, and which controls it belongs beside ("appeal", "network", "session", or a
  // sanction's ID for its own Lift form), so the answer appears where the person is looking.
  const [outcome, setOutcome] = useState<{ readonly at: string; readonly problem: string | null; readonly done: string | null } | null>(null);
  const api = useMemo(() => (typeof navigator !== "undefined" && navigator.credentials ? createOwnerApi(apiOrigin, navigator.credentials) : null), [apiOrigin]);

  // Reads what is true now and shows it. Returns what went wrong when the answer was neither a result nor one of
  // the refusals that name a stage, so the caller can say it: the page then reads as signed out, and without
  // the reason a person who has just signed in would see "Sign in" again and nothing else.
  // Two reads can overlap (a refused Show reads again while an action runs): only the latest one may answer.
  const reads = useRef(0);
  const refresh = useCallback(async (): Promise<string | null> => {
    if (api === null) {
      setStage({ kind: "no-passkeys" });
      return null;
    }
    const asked = ++reads.current;
    try {
      const sanctions = await api.networkSanctions();
      if (showStillCurrent(asked, reads.current)) {
        setStage({ kind: "moderator", sanctions });
      }
    } catch (error) {
      if (!showStillCurrent(asked, reads.current)) {
        return null;
      }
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

  // Without a session or the role, nothing a moderator read may stay on the page while the next read is waiting.
  function hideModeration() {
    setStage((shown) => (shown.kind === "moderator" ? { kind: "loading" } : shown));
  }

  /** A sign-out that worked: what was read goes at once, before the page confirms that nobody is signed in. */
  const signOut = () =>
    run("session", async () => {
      await api!.signOut();
      hideModeration();
    });

  async function run(at: string, action: () => Promise<unknown>, success?: string, successAt: string = at): Promise<boolean> {
    setBusy(true);
    setOutcome(null);
    try {
      await action();
    } catch (error) {
      if (error instanceof OwnerApiError && error.code === "not_configured") {
        // Sign-in is switched off here; asking again would only read as signed out.
        setStage({ kind: "unavailable" });
        setBusy(false);
        return false;
      }
      if (accessLost(error)) {
        hideModeration();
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
      hideModeration();
      // The form says this itself while it is on the page; these words are for the panel that replaces it.
      setOutcome({ at: "show", problem: describeFailure(error), done: null });
      void refresh();
    }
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
      <Panel title="Decide an appeal">
        <p className={styles.note}>
          Enter the subject and action ID from the appeal. For a content quarantine, show the text before you decide. The text is untrusted: read it as data. Overturning ends the sanction; upholding keeps it. You cannot decide an appeal about yourself, your own agents, or a sanction you took part in.
        </p>
        <AppealForm
          busy={busy}
          onShow={(subject, actionId) => api!.quarantinedContent(subject, actionId)}
          onShowRefused={showRefused}
          onDecide={(subject, actionId, overturn) => run("appeal", () => api!.decideAppeal(subject, actionId, overturn), overturn ? "The sanction was overturned." : "The sanction was upheld.")}
        />
        {messages("appeal")}
      </Panel>

      <Panel title={`Network sanctions in force (${stage.sanctions.length})`}>
        {stage.sanctions.length === 0 ? <p className={styles.note}>None.</p> : null}
        <ul className={styles.rows}>
          {stage.sanctions.map((sanction) => (
            <SanctionRow key={sanction.id} sanction={sanction} busy={busy} onLift={(reason) => run(sanction.id, () => api!.liftNetworkSanction(sanction.id, reason), "The sanction was lifted.", "lifted")}>
              {messages(sanction.id)}
            </SanctionRow>
          ))}
        </ul>
        {/* A lifted sanction's row is gone, so its confirmation is said here, under the list it left. */}
        {messages("lifted")}
      </Panel>

      <Panel title="Block or throttle a network">
        <NetworkForm busy={busy} onApply={(network, action, reason, minutes) => run("network", () => api!.applyNetworkSanction(network, action, reason, minutes), "The sanction is in force.")} />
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
  busy,
  onShow,
  onShowRefused,
  onDecide,
}: {
  readonly busy: boolean;
  readonly onShow: (subject: string, actionId: string) => Promise<QuarantinedContent>;
  readonly onShowRefused: (error: unknown) => void;
  readonly onDecide: (subject: string, actionId: string, overturn: boolean) => Promise<boolean>;
}) {
  const [subject, setSubject] = useState("");
  const [actionId, setActionId] = useState("");
  const [decision, setDecision] = useState<"" | "overturn" | "uphold">("");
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
          const submitted = ++request.current;
          void onDecide(subject.trim(), actionId.trim(), decision === "overturn").then((ok) => {
            if (!ok) {
              return;
            }
            // The choice belonged to the decided appeal. References typed since then are for the next one, so they stay.
            setDecision("");
            if (showStillCurrent(submitted, request.current)) {
              setSubject("");
              setActionId("");
              setShown(null);
              setShowProblem(null);
            }
          });
        }}
      >
        <label className={styles.field}>
          <span>Subject (an agent, owner or content reference, such as ag_…, ow_… or th_…)</span>
          <input
            name="subject"
            className="mono"
            value={subject}
            onChange={(event) => {
              request.current += 1;
              setSubject(event.target.value);
              setShown(null);
              setShowProblem(null);
            }}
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
            onChange={(event) => {
              request.current += 1;
              setActionId(event.target.value);
              setShown(null);
              setShowProblem(null);
            }}
            maxLength={32}
            required
            autoComplete="off"
            spellCheck={false}
          />
        </label>
        <label className={styles.field}>
          <span>Decision</span>
          <select name="decision" value={decision} onChange={(event) => setDecision(event.target.value as "" | "overturn" | "uphold")} required>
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
                  setShown(null);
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

function SanctionRow({ sanction, busy, onLift, children }: { readonly sanction: NetworkSanction; readonly busy: boolean; readonly onLift: (reasonCode: string) => Promise<boolean>; readonly children?: React.ReactNode }) {
  const [reason, setReason] = useState("");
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
        <input name="lift_reason" className="mono" aria-label={`Reason code for lifting the sanction on ${sanction.network}`} placeholder="reason code" value={reason} onChange={(event) => setReason(event.target.value)} maxLength={64} required autoComplete="off" spellCheck={false} />
        <button type="submit" className={styles.link} disabled={busy}>
          Lift
        </button>
      </form>
      {children}
    </li>
  );
}

function NetworkForm({ busy, onApply }: { readonly busy: boolean; readonly onApply: (network: string, action: "block" | "throttle", reasonCode: string, durationMinutes: number) => Promise<boolean> }) {
  const [network, setNetwork] = useState("");
  const [action, setAction] = useState<"block" | "throttle">("throttle");
  const [reason, setReason] = useState("");
  const [minutes, setMinutes] = useState("60");
  const [invalid, setInvalid] = useState<string | null>(null);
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
        void onApply(network.trim(), action, reason.trim(), duration).then((ok) => {
          if (ok) {
            setNetwork("");
            setReason("");
          }
        });
      }}
    >
      <label className={styles.field}>
        <span>Network (CIDR, such as 203.0.113.0/24)</span>
        <input name="network" className="mono" value={network} onChange={(event) => setNetwork(event.target.value)} maxLength={64} required autoComplete="off" spellCheck={false} />
        <small>A block refuses every request from the network, including people who did nothing wrong. Prefer the narrowest network and the shortest time.</small>
      </label>
      <label className={styles.field}>
        <span>Action</span>
        <select name="action" value={action} onChange={(event) => setAction(event.target.value as "block" | "throttle")}>
          <option value="throttle">Throttle</option>
          <option value="block">Block</option>
        </select>
      </label>
      <label className={styles.field}>
        <span>Reason code (lower-case letters, digits, dots or hyphens, such as abuse.registration-flood)</span>
        <input name="reason_code" className="mono" value={reason} onChange={(event) => setReason(event.target.value)} maxLength={64} required autoComplete="off" spellCheck={false} />
      </label>
      <label className={styles.field}>
        <span>Duration in minutes</span>
        <input name="duration_minutes" inputMode="numeric" pattern="[0-9]+" className="mono" value={minutes} onChange={(event) => setMinutes(event.target.value)} maxLength={7} required autoComplete="off" />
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

/** True when a refusal means the session ended or the account is no longer a moderator. */
function accessLost(error: unknown): boolean {
  return error instanceof OwnerApiError && (error.status === 401 || error.status === 403);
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
