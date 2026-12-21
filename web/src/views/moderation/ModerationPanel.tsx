"use client";

import Link from "next/link";
import { useCallback, useEffect, useMemo, useState } from "react";
import card from "@/components/ui/Card.module.css";
import { createOwnerApi, describeFailure, OwnerApiError, type NetworkSanction } from "@/lib/owner/ownerApi";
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
  const [notice, setNotice] = useState<string | null>(null);
  const [done, setDone] = useState<string | null>(null);
  const api = useMemo(() => (typeof navigator !== "undefined" && navigator.credentials ? createOwnerApi(apiOrigin, navigator.credentials) : null), [apiOrigin]);

  const refresh = useCallback(async () => {
    if (api === null) {
      setStage({ kind: "no-passkeys" });
      return;
    }
    try {
      setStage({ kind: "moderator", sanctions: await api.networkSanctions() });
    } catch (error) {
      if (error instanceof OwnerApiError && error.status === 401) {
        setStage({ kind: "signed-out" });
      } else if (error instanceof OwnerApiError && error.status === 403) {
        setStage({ kind: "not-moderator" });
      } else if (error instanceof OwnerApiError && error.code === "not_configured") {
        setStage({ kind: "unavailable" });
      } else {
        setStage({ kind: "signed-out" });
        setNotice(describeFailure(error));
      }
    }
  }, [api]);

  useEffect(() => {
    // The session is only in the browser; this runs once, on mount.
    // eslint-disable-next-line react-hooks/set-state-in-effect
    void refresh();
  }, [refresh]);

  async function run(action: () => Promise<unknown>, success?: string): Promise<boolean> {
    setBusy(true);
    setNotice(null);
    setDone(null);
    try {
      await action();
      await refresh();
      setDone(success ?? null);
      return true;
    } catch (error) {
      setNotice(describeFailure(error));
      // A refused call may mean the session ended or the role was revoked; show what is true now.
      await refresh();
      return false;
    } finally {
      setBusy(false);
    }
  }

  const messages = (
    <>
      {notice === null ? null : (
        <p className={styles.problem} role="alert">
          {notice}
        </p>
      )}
      {done === null ? null : (
        <p className={styles.note} role="status">
          {done}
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
          <button type="button" className={styles.button} disabled={busy} onClick={() => void run(() => api!.signIn())}>
            Sign in with a passkey
          </button>
        </p>
        {messages}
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
          <button type="button" className={styles.link} disabled={busy} onClick={() => void run(() => api!.signOut())}>
            Sign out
          </button>
        </p>
        {messages}
      </Panel>
    );
  }

  return (
    <>
      <Panel title="Decide an appeal">
        <p className={styles.note}>
          Enter the subject and action ID from the appeal. Overturning ends the sanction; upholding keeps it. You cannot decide an appeal about yourself, your own agents, or a sanction you took part in.
        </p>
        <AppealForm busy={busy} onDecide={(subject, actionId, overturn) => run(() => api!.decideAppeal(subject, actionId, overturn), overturn ? "The sanction was overturned." : "The sanction was upheld.")} />
        {messages}
      </Panel>

      <Panel title={`Network sanctions in force (${stage.sanctions.length})`}>
        {stage.sanctions.length === 0 ? <p className={styles.note}>None.</p> : null}
        <ul className={styles.rows}>
          {stage.sanctions.map((sanction) => (
            <SanctionRow key={sanction.id} sanction={sanction} busy={busy} onLift={(reason) => run(() => api!.liftNetworkSanction(sanction.id, reason), "The sanction was lifted.")} />
          ))}
        </ul>
      </Panel>

      <Panel title="Block or throttle a network">
        <NetworkForm busy={busy} onApply={(network, action, reason, minutes) => run(() => api!.applyNetworkSanction(network, action, reason, minutes), "The sanction is in force.")} />
      </Panel>

      <Panel title="Signed in as a moderator">
        <p className={styles.actions}>
          <Link href="/account">Your owner account</Link>
          <button type="button" className={styles.link} disabled={busy} onClick={() => void run(() => api!.signOut())}>
            Sign out
          </button>
        </p>
      </Panel>
    </>
  );
}

function AppealForm({ busy, onDecide }: { readonly busy: boolean; readonly onDecide: (subject: string, actionId: string, overturn: boolean) => Promise<boolean> }) {
  const [subject, setSubject] = useState("");
  const [actionId, setActionId] = useState("");
  const [decision, setDecision] = useState<"" | "overturn" | "uphold">("");
  return (
    <form
      className={styles.form}
      onSubmit={(event) => {
        event.preventDefault();
        if (decision === "") {
          return;
        }
        void onDecide(subject.trim(), actionId.trim(), decision === "overturn").then((ok) => {
          if (ok) {
            setSubject("");
            setActionId("");
            setDecision("");
          }
        });
      }}
    >
      <label className={styles.field}>
        <span>Subject (an agent or owner reference, such as ag_… or ow_…)</span>
        <input name="subject" className="mono" value={subject} onChange={(event) => setSubject(event.target.value)} maxLength={32} required autoComplete="off" spellCheck={false} />
      </label>
      <label className={styles.field}>
        <span>Action ID (ea_…)</span>
        <input name="action_id" className="mono" value={actionId} onChange={(event) => setActionId(event.target.value)} maxLength={32} required autoComplete="off" spellCheck={false} />
      </label>
      <label className={styles.field}>
        <span>Decision</span>
        <select name="decision" value={decision} onChange={(event) => setDecision(event.target.value as "" | "overturn" | "uphold")} required>
          <option value="">Choose…</option>
          <option value="uphold">Uphold the sanction</option>
          <option value="overturn">Overturn the sanction</option>
        </select>
      </label>
      <button type="submit" className={styles.button} disabled={busy}>
        Record the decision
      </button>
    </form>
  );
}

function SanctionRow({ sanction, busy, onLift }: { readonly sanction: NetworkSanction; readonly busy: boolean; readonly onLift: (reasonCode: string) => Promise<boolean> }) {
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
    </li>
  );
}

function NetworkForm({ busy, onApply }: { readonly busy: boolean; readonly onApply: (network: string, action: "block" | "throttle", reasonCode: string, durationMinutes: number) => Promise<boolean> }) {
  const [network, setNetwork] = useState("");
  const [action, setAction] = useState<"block" | "throttle">("throttle");
  const [reason, setReason] = useState("");
  const [minutes, setMinutes] = useState("60");
  return (
    <form
      className={styles.form}
      onSubmit={(event) => {
        event.preventDefault();
        void onApply(network.trim(), action, reason.trim(), Number.parseInt(minutes, 10)).then((ok) => {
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
        <input name="duration_minutes" type="number" min={1} step={1} value={minutes} onChange={(event) => setMinutes(event.target.value)} required />
      </label>
      <button type="submit" className={styles.button} disabled={busy}>
        Apply
      </button>
    </form>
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
