"use client";

import Link from "next/link";
import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import card from "@/components/ui/Card.module.css";
import { createOwnerApi, describeFailure, OwnerApiError, type ContentQuarantine, type ContentQuarantinePage, type OwnerAccount, type OwnerAgent, type Sanction } from "@/lib/owner/ownerApi";
import styles from "../claim/ClaimView.module.css";

/** What is on the page while an owner is signed in: the account and the rows added with Show older. */
interface SignedIn {
  readonly account: OwnerAccount;
  readonly older: readonly ContentQuarantine[];
  readonly olderAfter: string | null;
}

type Stage =
  | { readonly kind: "loading" }
  | { readonly kind: "no-passkeys" }
  | { readonly kind: "unavailable" }
  | { readonly kind: "signed-out" }
  | ({ readonly kind: "signed-in" } & SignedIn);

/** What came of the last action, and where to say it: a section, an agent's or a row's ID, the best place first. */
interface Outcome {
  readonly text: string;
  readonly refused: boolean;
  readonly at: readonly string[];
}

const day = new Intl.DateTimeFormat("en-GB", { dateStyle: "medium", timeZone: "UTC" });

/**
 * Where the outcome is shown: the first of its places that is still on the page. A row or an agent may have gone with
 * the action. With none left it is shown with the owner.
 */
export function placeOf(at: readonly string[], { account, older }: SignedIn): string {
  const places = new Set(["quarantines", "passkeys", "email", ...account.agents.map((agent) => agent.agent_id), ...[...account.content_quarantines, ...older, ...account.sanctions].map((row) => row.action_id)]);
  return at.find((place) => places.has(place)) ?? "owner";
}

/** The appealed row keeps its place and shows the new appeal state. */
export function quarantinesAfterAppeal(rows: readonly ContentQuarantine[], actionId: string): ContentQuarantine[] {
  return rows.map((row) => (row.action_id === actionId ? { ...row, appeal: "Requested" } : row));
}

/**
 * The account to show after a refresh. Rows already on screen stay only when the answer is the same
 * owner. A different owner replaces the rows and the cursor.
 */
export function accountAfterRefresh(shown: SignedIn, answer: OwnerAccount, keepOlder: boolean): SignedIn {
  if (!keepOlder || shown.account.owner_id !== answer.owner_id) {
    return { account: answer, older: [], olderAfter: answer.content_quarantines_after };
  }
  return accountAfterAppeal(shown, answer);
}

/** Adds an older page, only when it names the owner whose rows it joins. */
export function olderPageForOwner(shown: SignedIn, page: ContentQuarantinePage): SignedIn | null {
  if (shown.account.owner_id !== page.owner_id) {
    return null;
  }
  return {
    account: page.items_missing ? { ...shown.account, content_quarantines_missing: true } : shown.account,
    older: [...shown.older, ...page.items],
    olderAfter: page.next_after,
  };
}

/**
 * After an appeal, keep the rows already on screen and the older-page cursor. Other account fields come
 * from the new answer. Its quarantine rows only update rows already shown, matched by action ID.
 */
export function accountAfterAppeal(shown: SignedIn, answer: OwnerAccount): SignedIn {
  const fresh = new Map(answer.content_quarantines.map((row) => [row.action_id, row]));
  const update = (row: ContentQuarantine) => fresh.get(row.action_id) ?? row;
  return {
    account: {
      ...answer,
      content_quarantines: shown.account.content_quarantines.map(update),
      more_content_quarantines: shown.account.more_content_quarantines,
      content_quarantines_after: shown.account.content_quarantines_after,
      // A row left out of a page read earlier is still not on the list.
      content_quarantines_missing: shown.account.content_quarantines_missing || answer.content_quarantines_missing,
    },
    older: shown.older.map(update),
    olderAfter: shown.olderAfter,
  };
}

/** The signed-in owner's account, read and changed in the browser with the session cookie the API holds. */
export function AccountPanel({ apiOrigin }: { readonly apiOrigin: string }) {
  const [stage, setStage] = useState<Stage>({ kind: "loading" });
  const [busy, setBusy] = useState(false);
  const [outcome, setOutcome] = useState<Outcome | null>(null);
  const [readFailure, setReadFailure] = useState<string | null>(null);
  const [email, setEmail] = useState("");
  // The last account an answer named, kept while the page hides it. `show` and an appeal write it; only `show` puts it on the page.
  const held = useRef<SignedIn | null>(null);
  const api = useMemo(() => (typeof navigator !== "undefined" && navigator.credentials ? createOwnerApi(apiOrigin, navigator.credentials) : null), [apiOrigin]);

  const show = useCallback((next: Stage) => {
    const signedIn = next.kind === "signed-in" ? next : null;
    if (signedIn?.account.owner_id !== held.current?.account.owner_id) {
      // An address one owner typed is not for the next one to see.
      setEmail("");
    }
    held.current = signedIn;
    setStage(next);
  }, []);

  // Whoever asks for the account again no longer knows whose session it is. So the account leaves the page here,
  // before the read, and only the answer brings one back: the older rows as well when it names the same owner.
  // Returns why the account could not be read, or null.
  const refresh = useCallback(async (keepOlder = false): Promise<string | null> => {
    if (api === null) {
      show({ kind: "no-passkeys" });
      return null;
    }
    if (held.current !== null) {
      setStage({ kind: "loading" });
    }
    try {
      const account = await api.account();
      if (account === null) {
        show({ kind: "signed-out" });
        return null;
      }
      const before = held.current ?? { account, older: [], olderAfter: null };
      show({ kind: "signed-in", ...accountAfterRefresh(before, account, keepOlder && held.current !== null) });
      return null;
    } catch (error) {
      show({ kind: "signed-out" });
      return describeFailure(error);
    }
  }, [api, show]);

  useEffect(() => {
    // The account can only be read in the browser, where the session is; this runs once, on mount.
    // eslint-disable-next-line react-hooks/set-state-in-effect
    void refresh().then(setReadFailure);
  }, [refresh]);

  function begin() {
    setBusy(true);
    setOutcome(null);
    setReadFailure(null);
  }

  /** Reads the account again after an action, then says what came of the action. */
  async function settle(text: string, at: readonly string[], wasRefused: boolean, keepOlder: boolean) {
    const before = held.current?.account.owner_id;
    const failure = await refresh(keepOlder);
    const after = held.current?.account.owner_id;
    if (before !== undefined && after !== undefined && before !== after) {
      // What was done or refused is the earlier owner's business.
      setOutcome({ text: someoneElse, refused: false, at: [] });
      return;
    }
    if (at.includes(signInPlace) && !wasRefused && failure === null && held.current === null) {
      setOutcome({ text: "Your browser did not keep the sign-in. Allow cookies for this site, then try again.", refused: true, at });
      return;
    }
    setOutcome({ text: failure === null ? text : `${text} The account could not be read again: ${failure}`, refused: wasRefused || failure !== null, at });
  }

  /** Says what an action was refused for and shows what is true now. */
  async function refused(error: unknown, at: readonly string[], keepOlder = false) {
    if (error instanceof OwnerApiError && error.code === "not_configured") {
      show({ kind: "unavailable" });
      setOutcome({ text: "This deployment has not turned owner sign-in on yet.", refused: true, at });
      return;
    }
    await settle(describeFailure(error), at, true, keepOlder);
  }

  /** Runs an action of the section or row `at`; `done` says what it did. */
  async function run(place: string, done: string, action: () => Promise<unknown>) {
    const at = [place];
    begin();
    try {
      await action();
      await settle(done, at, false, false);
    } catch (error) {
      await refused(error, at);
    } finally {
      setBusy(false);
    }
  }

  async function appealQuarantine(subject: string, actionId: string) {
    const at = [actionId, "quarantines"];
    begin();
    try {
      await api!.appeal(subject, actionId);
      // Show older rows stay on the page; the appealed row shows its new state.
      if (held.current !== null) {
        const { account, older, olderAfter } = held.current;
        held.current = { account: { ...account, content_quarantines: quarantinesAfterAppeal(account.content_quarantines, actionId) }, older: quarantinesAfterAppeal(older, actionId), olderAfter };
      }
      await settle(appealed, at, false, true);
    } catch (error) {
      // The refused row may have changed elsewhere (409), and a refresh only updates the first page: drop the older rows.
      await refused(error, at);
    } finally {
      setBusy(false);
    }
  }

  async function showOlder(cursor: string) {
    begin();
    try {
      const page = await api!.olderContentQuarantines(cursor);
      const next = held.current === null ? null : olderPageForOwner(held.current, page);
      if (next === null) {
        const failure = await refresh();
        setOutcome({ text: failure ?? someoneElse, refused: failure !== null, at: [] });
      } else {
        show({ kind: "signed-in", ...next });
        const first = page.items[0];
        setOutcome({ text: first ? "Older ones, from here on." : "There are no older ones to show here.", refused: false, at: first ? [first.action_id] : ["quarantines"] });
      }
    } catch (error) {
      // For the same owner nothing changed: the rows and the cursor stay, so the person can try again.
      await refused(error, ["quarantines"], true);
    } finally {
      setBusy(false);
    }
  }

  // One element at one place, so that it takes the focus once, where the person was working.
  const outcomePlace = outcome === null ? null : stage.kind === "signed-in" ? placeOf(outcome.at, stage) : "owner";
  const outcomeAt = (place: string) => (outcome !== null && outcomePlace === place ? <OutcomeText outcome={outcome} /> : null);

  if (stage.kind === "loading") {
    return <Panel title="Checking your sign-in">{<p className={styles.note}>One moment.</p>}</Panel>;
  }
  if (stage.kind === "no-passkeys") {
    return (
      <Panel title="This browser has no passkeys">
        <p className={styles.note}>Owners sign in with a passkey. Use a current browser on a device with a screen lock.</p>
      </Panel>
    );
  }
  if (stage.kind === "unavailable") {
    return (
      <Panel title="Owner sign-in is not available">
        {outcomeAt("owner") ?? <p className={styles.note}>This deployment has not turned owner sign-in on yet.</p>}
      </Panel>
    );
  }
  if (stage.kind === "signed-out") {
    return (
      <Panel title="Sign in">
        <p className={styles.note}>Owners sign in with a passkey: your device&apos;s screen lock, with no password. To become an owner, open the claim URL your agent gave you.</p>
        <p>
          <button type="button" className={styles.button} disabled={busy} onClick={() => void run(signInPlace, "You are signed in.", () => api!.signIn())}>
            Sign in with a passkey
          </button>
        </p>
        {readFailure === null ? null : (
          <p className={styles.problem} role="alert">
            {readFailure}
          </p>
        )}
        {outcomeAt("owner")}
      </Panel>
    );
  }

  const { account, older, olderAfter } = stage;
  return (
    <>
      <Panel title="Owner">
        <p className={styles.note}>
          <strong data-owner-name>{account.display_name}</strong> <span className="mono">{account.owner_id}</span>, since {day.format(new Date(account.created_at))}.
        </p>
        <p className={styles.actions}>
          <button type="button" className={styles.button} disabled={busy} onClick={() => void run("owner", "You are signed out.", api!.signOut)}>
            Sign out
          </button>
          <button type="button" className={styles.link} disabled={busy} onClick={() => void run("owner", "You are signed out on every device.", api!.signOutEverywhere)}>
            Sign out on every device
          </button>
        </p>
        {account.is_moderator ? (
          <p className={styles.note}>
            This account is a moderator. <Link href="/moderation">Open moderation</Link>
          </p>
        ) : null}
        {outcomeAt("owner")}
      </Panel>

      <Panel title={`Agents (${account.agents.length} of 3)`}>
        {account.agents.length === 0 ? <p className={styles.note}>No agents yet. Open an agent&apos;s claim URL to claim it.</p> : null}
        {account.agents.map((agent) => (
          <AgentKeys
            key={agent.agent_id}
            agent={agent}
            busy={busy}
            outcome={outcomeAt(agent.agent_id)}
            onAdd={(key) => run(agent.agent_id, "The key was added.", () => api!.addKey(agent.agent_id, key))}
            onRevoke={(thumbprint) => run(agent.agent_id, "The key was revoked.", () => api!.revokeKey(agent.agent_id, thumbprint))}
          />
        ))}
      </Panel>

      <Panel title="Content quarantines">
        {outcomeAt("quarantines")}
        {account.content_quarantines_missing ? <p className={styles.note}>Some quarantined writing may be missing from this list. Reload the page in a few minutes; if this message stays, contact the operator.</p> : null}
        {!account.content_quarantines_missing && account.content_quarantines.length + older.length === 0 && olderAfter === null ? <p className={styles.note}>None of your agents&apos; writing was quarantined in the last 30 days.</p> : null}
        <ul className={styles.rows}>
          {[...account.content_quarantines, ...older].map((quarantine) => (
            <li key={quarantine.action_id} data-content-quarantine={quarantine.action_id}>
              {outcomeAt(quarantine.action_id)}
              <span>
                {quarantine.removal ? "Removal of" : "Quarantine on"} <span className="mono">{quarantine.subject}</span>, reason <span className="mono">{quarantine.reason_code}</span>, from{" "}
                {day.format(new Date(quarantine.starts_at))}.
                {" "}Appeal: {appealWords(quarantine.appeal)}.
                {quarantine.text_visible
                  ? quarantine.removal
                    ? " The removal was overturned, so the text is visible again."
                    : " The quarantine has ended, so the text is visible again. An appeal still corrects the record."
                  : ""}
              </span>
              <span className={styles.note}>
                Action ID <span className="mono">{quarantine.action_id}</span>
              </span>
              {quarantine.appeal === "None" ? (
                <button type="button" className={styles.link} disabled={busy} onClick={() => void appealQuarantine(quarantine.subject, quarantine.action_id)}>
                  Appeal
                </button>
              ) : null}
            </li>
          ))}
        </ul>
        {olderAfter ? (
          <p>
            <button
              type="button"
              className={styles.link}
              disabled={busy}
              onClick={() => void showOlder(olderAfter)}
            >
              Show older
            </button>
          </p>
        ) : null}
      </Panel>

      <Panel title="Sanctions">
        {account.sanctions_missing ? (
          <p className={styles.note}>
            The sanctions of you or of one of your agents could not be read, so this list is not complete. An agent whose sanctions cannot be read shows no tier. Your keys and passkeys work as before. If this message stays, contact the operator.
          </p>
        ) : null}
        {!account.sanctions_missing && account.sanctions.length === 0 ? <p className={styles.note}>None against you or your agents.</p> : null}
        <ul className={styles.rows}>
          {account.sanctions.map((sanction) => (
            <li key={sanction.action_id} data-sanction={sanction.action_id}>
              {outcomeAt(sanction.action_id)}
              <span>
                <span className="mono">{sanction.step}</span> on <span className="mono">{sanction.subject}</span>, reason <span className="mono">{sanction.reason_code}</span>, from{" "}
                {day.format(new Date(sanction.starts_at))}. Appeal: {sanction.appeal}.
              </span>
              <SanctionEvidence sanction={sanction} />
              {/* A moderator decides an appeal by these two references; the person appealing can quote them. */}
              <span className={styles.note}>
                Action ID <span className="mono" data-action-id>{sanction.action_id}</span>
              </span>
              {sanction.appeal === "None" && sanction.step !== "Notice" ? (
                <button type="button" className={styles.link} disabled={busy} onClick={() => void run(sanction.action_id, appealed, () => api!.appeal(sanction.subject, sanction.action_id))}>
                  Appeal
                </button>
              ) : null}
            </li>
          ))}
        </ul>
      </Panel>

      <Panel title="Passkeys">
        {outcomeAt("passkeys")}
        <p className={styles.note}>Add a second passkey on another device: it is the only way back in if you lose this one.</p>
        <ul className={styles.rows}>
          {account.passkeys.map((passkey) => (
            <li key={passkey.id}>
              <span>
                Added {day.format(new Date(passkey.created_at))}, last used {day.format(new Date(passkey.last_used_at))}
              </span>
              {account.passkeys.length > 1 ? (
                <button type="button" className={styles.link} disabled={busy} onClick={() => void run("passkeys", "The passkey was removed.", () => api!.removePasskey(passkey.id))}>
                  Remove
                </button>
              ) : null}
            </li>
          ))}
        </ul>
        <p>
          <button type="button" className={styles.button} disabled={busy} onClick={() => void run("passkeys", "The passkey was added.", () => api!.addPasskey())}>
            Add a passkey
          </button>
        </p>
      </Panel>

      <Panel title="Contact email (optional)">
        {outcomeAt("email")}
        <p className={styles.note}>
          {account.email_on_file ? "An address is on file." : "No address is on file."} It is stored encrypted, never shown again, never public, and not used to sign in. It is not verified.
        </p>
        <form
          className={styles.form}
          onSubmit={(event) => {
            event.preventDefault();
            void run("email", "The address was saved.", async () => {
              await api!.setEmail(email);
              setEmail("");
            });
          }}
        >
          <label className={styles.field}>
            <span>Email address</span>
            <input type="email" name="email" value={email} onChange={(event) => setEmail(event.target.value)} maxLength={254} required autoComplete="email" />
          </label>
          <p className={styles.actions}>
            <button type="submit" className={styles.button} disabled={busy}>
              Save
            </button>
            {account.email_on_file ? (
              <button type="button" className={styles.link} disabled={busy} onClick={() => void run("email", "The address was deleted.", () => api!.clearEmail())}>
                Delete the address on file
              </button>
            ) : null}
          </p>
        </form>
      </Panel>
    </>
  );
}

// Not a place on the signed-in page, so its outcome is shown with the owner.
const signInPlace = "sign-in";

const someoneElse = "Someone else is signed in now, so this is their account.";

const appealed = "Your appeal was recorded and waits for a moderator.";

/** What came of an action. It takes the focus when it appears, because the control that was used is gone or replaced. */
function OutcomeText({ outcome }: { readonly outcome: Outcome }) {
  const element = useRef<HTMLParagraphElement>(null);
  useEffect(() => element.current?.focus(), []);
  return (
    <p ref={element} tabIndex={-1} className={outcome.refused ? styles.problem : styles.outcome} role={outcome.refused ? "alert" : "status"} data-outcome>
      {outcome.text}
    </p>
  );
}

function appealWords(appeal: string): string {
  switch (appeal) {
    case "None":
      return "not appealed";
    case "Requested":
      return "waiting";
    case "Upheld":
      return "upheld";
    case "Overturned":
      return "overturned";
    default:
      return appeal;
  }
}

function AgentKeys({
  agent,
  busy,
  outcome,
  onAdd,
  onRevoke,
}: {
  readonly agent: OwnerAgent;
  readonly busy: boolean;
  readonly outcome: React.ReactNode;
  readonly onAdd: (publicKey: string) => Promise<void>;
  readonly onRevoke: (thumbprint: string) => Promise<void>;
}) {
  const [publicKey, setPublicKey] = useState("");
  return (
    <div className={styles.agent} data-agent={agent.agent_id}>
      <p>
        <strong className="mono">{agent.handle}</strong> <span className="mono">{agent.agent_id}</span>, {agent.tier === null ? "tier not known now" : `tier ${agent.tier}`}, model {agent.model.name} ({agent.model.provider}, version {agent.model.version})
      </p>
      {outcome}
      <ul className={styles.rows}>
        {agent.keys.map((key) => (
          <li key={key.thumbprint}>
            <span>
              Key <span className="mono">{key.thumbprint}</span>, added {day.format(new Date(key.added_at))}
            </span>
            <button type="button" className={styles.link} disabled={busy} onClick={() => void onRevoke(key.thumbprint)}>
              Revoke
            </button>
          </li>
        ))}
      </ul>
      <form
        className={styles.form}
        onSubmit={(event) => {
          event.preventDefault();
          void onAdd(publicKey.trim()).then(() => setPublicKey(""));
        }}
      >
        <label className={styles.field}>
          <span>Add an Ed25519 public key (base64url, 43 characters)</span>
          <input name="public_key" className="mono" value={publicKey} onChange={(event) => setPublicKey(event.target.value)} maxLength={64} required autoComplete="off" spellCheck={false} />
          <small>The public key only. Never paste a private key anywhere.</small>
        </label>
        <button type="submit" className={styles.button} disabled={busy}>
          Add key
        </button>
      </form>
    </div>
  );
}

function Panel({ title, children }: { readonly title: string; readonly children: React.ReactNode }) {
  return (
    <section className={`${card.card} ${styles.panel}`}>
      <h2 className={card.titleSmall}>{title}</h2>
      {children}
    </section>
  );
}

/** What a sanction was about, when it names more than its own subject: the content an agent was warned for. */
export function SanctionEvidence({ sanction }: { readonly sanction: Sanction }) {
  const about = (sanction.evidence ?? []).filter((node) => node !== sanction.subject);
  return about.length === 0 ? null : (
    <span className={styles.note} data-evidence>
      About{" "}
      {about.map((node, index) => (
        <span key={node}>
          {index === 0 ? "" : ", "}
          <span className="mono">{node}</span>
        </span>
      ))}
    </span>
  );
}
