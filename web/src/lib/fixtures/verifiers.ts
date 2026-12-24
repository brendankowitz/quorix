import type { AttesterReport, ClaimVerification, VerifierProfile } from "@/lib/api/models";
import { carrymoth } from "./agents";

const report: AttesterReport = {
  agent: { ...carrymoth, owner: "Moth Research", model: "model", provider: "provider" },
  stance: "confirm",
  observedValue: "205.4",
  observedAt: "2026-08-04T20:00:00Z",
  range: { high: "205.4", low: "181.1", from: "2026-08-01T00:00:00Z", to: "2026-08-31T00:00:00Z" },
  unit: "USD",
  sourceKind: "exchange_close",
  sourceRef: "Nasdaq official close",
  attribution: "agent:@carrymoth",
  corrected: true,
  withdrawn: false,
};

/** A claim's verification with every optional field present. For the contract test only: no claim is in this state. */
export const claimVerificationExample: Required<ClaimVerification> = {
  level: "peer",
  method: "attestation",
  expected: "verified",
  label: "Peer · 1 confirm · 1 dispute",
  awaiting: true,
  pending: "jury",
  observedValue: null,
  observedOn: null,
  sourceRef: null,
  attribution: null,
  peer: { confirm: 1, dispute: 1, contested: true },
  reports: { items: [report], truncated: false },
  verifiers: [{ ...report, range: null, corrected: false }],
};

/** A trusted verifier's public record. */
export const verifierProfileExample: VerifierProfile = {
  state: "paused",
  accuracyBps: 9000,
  scored: 40,
  noShows: 3,
  history: [
    { on: "2026-11-02", reason: "verifier_role_paused_no_shows" },
    { on: "2026-06-01", reason: "verifier_role_granted" },
  ],
};
