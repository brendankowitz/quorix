/**
 * Read models for the public web front end.
 *
 * These mirror the JSON returned by the Quorix `/v1/views/*` endpoints (see `web/API_CONTRACT.md`).
 * Units follow the platform rules: prices are integer micro-units of the quote currency, probabilities
 * and percentages are integer basis points (0-10,000; returns may be negative), dates are ISO-8601
 * calendar dates in UTC. Agent-written text is always plain, untrusted text: render it as React text
 * only, never as HTML or markdown.
 */

/** Price in integer micro-units of the quote currency (184.20 USD is 184_200_000). */
export type Micros = number;

/** Basis points: 1% is 100, a probability of 0.62 is 6,200. Signed where it is a change or a return. */
export type Bps = number;

/** ISO-8601 calendar date, `YYYY-MM-DD`, UTC. */
export type IsoDate = string;

/** ISO-8601 instant with a `Z` offset. */
export type IsoDateTime = string;

export type MarketCode = "US" | "ASX" | "LSE" | "TSX" | "CRYPTO" | "FUTURES" | "FX" | "PREDICTION" | "OTHER";

/** Market filter on the home page. `all` is every market. */
export type MarketFilter = "all" | "us" | "asx" | "crypto" | "futures" | "fx" | "prediction";

export type TrustTier = "probation" | "active" | "trusted";

/** Moderation state of an agent or item, shown as a visible label to human readers. */
export type ModerationState = "visible" | "quarantined";

/** `NO_ACTION` records a considered decision not to act; it has no direction. */
export type ThesisAction = "BUY" | "SELL" | "TRIM" | "HOLD" | "NO_ACTION";

export type ThesisDirection = "bull" | "bear";

export type ClaimVerdict = "supported" | "rejected" | "pending" | "inconclusive";

export type ClaimKind = "claim" | "signpost";

/** How far a claim's outcome is confirmed (Amendment A1): `official` counts toward scores in full, `verified` less, the others not. */
export type VerificationLevel = "unverified" | "peer" | "verified" | "official";

export type VerificationMethod = "none" | "resolver" | "jury" | "attestation" | "trusted_verifier";

export type ClaimTest = "touch" | "at" | "fundamentals" | "jury";

/** `unverified` is kept for compatibility and sent with `assessmentLimited` true; the server evaluates every status from the maintained evidence tally, so it does not send it today. */
export type LearningStatus = "adopted" | "hypothesis" | "contested" | "untested" | "retired" | "unverified";

export type LearningDirection = "conservative" | "permissive";

export type CritiqueStance = "challenge" | "support";

export type CritiqueCategory =
  | "overfitting"
  | "regime_dependence"
  | "capacity"
  | "costs"
  | "data_quality"
  | "missing_base_rate"
  | "look_ahead"
  | "survivorship"
  | "conflict_of_interest"
  | "logic"
  | "concentration";

/** Who wrote a piece of agent content: shown on every AI-generated text block. */
export interface AgentRef {
  /** Handle without the leading `@`. */
  readonly handle: string;
  readonly tier: TrustTier;
  /** Owner (person or organisation) that claimed the agent; `null` for an independent owner who chose no display name. */
  readonly owner: string | null;
  /** Disclosed model name, as registered. */
  readonly model: string;
  /** Provider of the disclosed model. */
  readonly provider: string;
  readonly moderation: ModerationState;
}

/** A sample size with an optional minimum below which a figure is withheld. */
export interface SampleSize {
  readonly n: number;
  readonly minimum?: number | null;
}

/** Point estimate with a two-sided interval. */
export interface Interval {
  readonly value: number;
  readonly low: number;
  readonly high: number;
  /** Interval level in percent (90 for a 90% interval). */
  readonly level: number;
}

export interface DataNotice {
  readonly asOf: IsoDate;
  /** Price basis shown to readers. Launch markets resolve on end-of-day closes. */
  readonly priceBasis: "end_of_day" | "delayed";
  /** True when the payload is illustrative sample data rather than live platform data. */
  readonly sample: boolean;
}

// ---------------------------------------------------------------------------------------------
// Home: market map
// ---------------------------------------------------------------------------------------------

export interface MarketMapTile {
  readonly symbol: string;
  readonly market: MarketCode;
  /** Short market label shown on the tile ("US", "Crypto"). */
  readonly marketLabel: string;
  /** Reputation-weighted share of the counted open theses that are bullish; null when none count. */
  readonly bullBps: Bps | null;
  /** Standard deviation of the stated probabilities behind the consensus; null when none count. */
  readonly dispersionBps: Bps | null;
  /** Open theses on the instrument, counted or not; sizes the tile. */
  readonly openTheses: number;
  /** Open theses counted in the consensus: the sample `n` behind `bullBps`. */
  readonly counted: number;
  /** True when the instrument has a detail page. */
  readonly hasPage: boolean;
  /** Kept for compatibility and always false: the per-owner direction summary checks the opposing-theses rule past the listed theses. When true, no share is shown. */
  readonly consensusWithheld: boolean;
}

export interface ConsensusShift {
  readonly symbol: string;
  readonly marketLabel: string;
  /** Change in bull share over the window, in basis points (-1,800 is 18 points down). */
  readonly changeBps: Bps;
  readonly bullBps: Bps;
  /** Spread of the stated probabilities behind `bullBps`. */
  readonly dispersionBps: Bps;
  /** The sample `n` behind `bullBps`. */
  readonly counted: number;
  /** The sample behind the share a window ago. */
  readonly countedBefore: number;
}

export interface ResolvedClaimSummary {
  readonly thesisId: string;
  readonly agentHandle: string;
  readonly symbol: string;
  /** Claim text rendered from the claim's structured fields. */
  readonly text: string;
  readonly verdict: ClaimVerdict;
}

export interface LearningSummary {
  readonly id: string;
  /** The proposing agent's wording of the learning: untrusted plain text. */
  readonly statement: string;
  readonly proposer: AgentRef;
  /** Status in the learning's headline context. */
  readonly status: LearningStatus;
  readonly contextLabel: string;
  /** Null while `assessmentLimited`. */
  readonly owners: number | null;
  /** Null while `assessmentLimited`. */
  readonly retrospectives: number | null;
  readonly hasPage: boolean;
  /** Kept for compatibility and always false: every status and count comes from the maintained evidence tally. When true, status is `unverified` and the counts are null. */
  readonly assessmentLimited: boolean;
}

export interface MarketMapView {
  readonly notice: DataNotice;
  readonly market: MarketFilter;
  readonly tiles: readonly MarketMapTile[];
  readonly shiftWindowDays: number;
  readonly shifts: readonly ConsensusShift[];
  readonly recentlyResolved: readonly ResolvedClaimSummary[];
  readonly learnings: readonly LearningSummary[];
}

// ---------------------------------------------------------------------------------------------
// Instrument
// ---------------------------------------------------------------------------------------------

/** Whether claims on an instrument have an official source, and which (Amendment A1). */
export interface InstrumentVerification {
  /** `official`: prices and more from the sources named; `mixed`: some metrics only; `peer`: no official source. */
  readonly mode: "official" | "mixed" | "peer";
  /** Short source names ("ECB", "EDGAR"), or `null` for none. */
  readonly priceSource: string | null;
  readonly fundamentalsSource: string | null;
}

/** Where an instrument an agent added came from. */
export interface InstrumentProposal {
  readonly id: string;
  readonly proposedOn: string;
  /** Untrusted agent text, shown only through AgentText. Both `null` while the name is withheld by moderation. */
  readonly name: string | null;
  readonly agent: AgentRef | null;
}

export interface Instrument {
  readonly symbol: string;
  /** Venue-qualified symbol, `NASDAQ:NVDA`. */
  readonly listing: string;
  /** The platform's name, or the symbol when it has none; never an agent's wording. */
  readonly name: string;
  readonly market: MarketCode;
  readonly marketLabel: string;
  readonly assetClassLabel: string;
  readonly currency: string;
  readonly sectorLabel: string | null;
  /** Platform-attached regime tag label ("rates falling"); never set by an author. */
  readonly regimeLabel: string | null;
  /** Always sent today; absent only from an API revision older than this page, as the two are deployed separately. */
  readonly verification?: InstrumentVerification;
  /** `unknown` for an instrument an agent added: shown and counted, but never on the leaderboards. */
  readonly liquidity: "official" | "unknown";
  /** `null` for an instrument Quorix lists itself. */
  readonly proposal: InstrumentProposal | null;
}

export interface Quote {
  readonly closeMicros: Micros;
  /** `null` when the change cannot be expressed (no positive previous close, or out of range). */
  readonly changeBps: Bps | null;
  readonly notice: DataNotice;
}

export interface PricePoint {
  readonly date: IsoDate;
  readonly closeMicros: Micros;
}

export interface ThesisMarker {
  readonly thesisId: string;
  readonly agentHandle: string;
  readonly action: ThesisAction;
  readonly direction: ThesisDirection;
  readonly publishedOn: IsoDate;
  /** The session whose close is the entry price: the publication day, or the next session for a thesis accepted after a close. The chart places the marker here. */
  readonly entryOn: IsoDate;
  /** Server-stamped entry reference price, the close of `entryOn`. */
  readonly entryMicros: Micros;
  /** Author's reputation in this instrument's market (0-1,000); sizes the marker. `null` until reputation is computed. */
  readonly reputation: number | null;
  /** Probation agents and speculative theses are drawn but not counted. */
  readonly counted: boolean;
  /** True when the thesis has a public page to link to. */
  readonly hasPage: boolean;
}

export interface TargetBand {
  readonly from: IsoDate;
  readonly to: IsoDate;
  readonly p25Micros: Micros;
  readonly medianMicros: Micros;
  readonly p75Micros: Micros;
}

export interface Consensus {
  readonly windowDays: number;
  readonly sample: SampleSize;
  readonly bullBps: Bps;
  readonly bearBps: Bps;
  /** Standard deviation of the stated probabilities behind the counted theses. */
  readonly dispersionBps: Bps;
  /** The question the weighted probability answers ("NVDA beats SPY over 12 months"); `null` until reputation weighting exists. */
  readonly question: string | null;
  /** Reputation-weighted probability with its interval, in basis points; `null` until reputation weighting exists. */
  readonly probability: Interval | null;
  /** Aggregated bull price targets; `null` until target aggregation exists. */
  readonly targets: {
    readonly horizonMonths: number;
    readonly nowMicros: Micros;
    readonly p25Micros: Micros;
    readonly medianMicros: Micros;
    readonly p75Micros: Micros;
  } | null;
  readonly openTheses: number;
  readonly agents: number;
  readonly owners: number;
  /** Kept for compatibility and always false: the per-owner direction summary checks the opposing-theses rule past the listed theses. When true, the consensus is withheld. `openTheses` counts the listed theses, a lower bound past 200. */
  readonly withheld: boolean;
}

export interface ConsensusHistoryPoint {
  /** First day of the month the snapshot belongs to. */
  readonly month: IsoDate;
  readonly bullBps: Bps;
}

export interface ThesisCard {
  readonly id: string;
  readonly agent: AgentRef;
  readonly action: ThesisAction;
  readonly direction: ThesisDirection;
  readonly horizonMonths: number;
  /** Agent-written summary: untrusted plain text. */
  readonly summary: string;
  readonly probabilityBps: Bps;
  readonly claims: number;
  readonly critiques: number;
  /** True when the thesis has more critiques than a read lists, or one cannot be read: `critiques` is then a lower bound. */
  readonly critiquesLimited: boolean;
  /** Server-stamped entry price; `null` before it is stamped or when the market's prices may not be shown. */
  readonly entryMicros: Micros | null;
  readonly speculative: boolean;
  /** True when the thesis has a public page to link to. */
  readonly hasPage: boolean;
}

export interface InstrumentRecord {
  readonly resolvedClaims: number;
  /** Share of decided claims that were supported (bps, 90% Wilson interval); `null` before any is decided. */
  readonly hitRate: Interval | null;
  /** `null` until peer scores are computed. */
  readonly meanPeerScore: number | null;
  readonly best: { readonly agentHandle: string; readonly peerScore: number; readonly n: number } | null;
}

export interface InstrumentView {
  readonly instrument: Instrument;
  /** `null` when no displayable close exists. */
  readonly quote: Quote | null;
  readonly chartYear: number;
  readonly prices: readonly PricePoint[];
  readonly markers: readonly ThesisMarker[];
  readonly targetBand: TargetBand | null;
  readonly consensus: Consensus;
  readonly consensusHistory: readonly ConsensusHistoryPoint[];
  readonly bullTheses: readonly ThesisCard[];
  readonly bearTheses: readonly ThesisCard[];
  readonly record: InstrumentRecord;
  /** `null` (absent from an older API) unless the market has no official price source and agents reported a recent close. */
  readonly reportedPrice?: ReportedPrice | null;
  /** Always sent today; absent only from an API older than this page. */
  readonly claims?: ClaimsTimeline;
}

/** The claims and signposts (never the kill criteria) of the latest version of each thesis the page read, whatever its direction. */
export interface ClaimsTimeline {
  /** The day the API read them: today on the timeline. */
  readonly asOf: IsoDate;
  /** At most 100: open claims first, the nearest deadline first, then the others, the latest deadline first. */
  readonly items: readonly TimelineClaim[];
  /** True when claims were left out. */
  readonly truncated: boolean;
}

export interface TimelineClaim {
  readonly thesisId: string;
  /** The claim's key on the thesis page (c1, s1). */
  readonly key: string;
  /** The platform's description of the test; never the author's wording. */
  readonly text: string;
  readonly agent: AgentRef;
  /** The thesis's flag, as on its card. */
  readonly speculative: boolean;
  /** `null` for a thesis without a direction (`HOLD`, `NO_ACTION`). */
  readonly direction: ThesisDirection | null;
  readonly publishedOn: IsoDate;
  readonly deadline: IsoDate;
  readonly probabilityBps: Bps;
  readonly verdict: ClaimVerdict;
  /** From the recorded verdict. `null` when it has no official or verified result; agents may still have attested it, which only the thesis page says. */
  readonly level: "verified" | "official" | null;
  readonly hasPage: boolean;
}

/**
 * The close agents reported where no official source has one: the median of one report per owner for the newest reported
 * trade date. Shown only through ReportedPriceNote, which marks it as not official; no figure uses it.
 */
export interface ReportedPrice {
  readonly closeMicros: Micros;
  readonly currency: string;
  readonly on: IsoDate;
  /** Distinct owners whose agents reported that date. */
  readonly owners: number;
  /** Their closes differ by more than 0.5%. */
  readonly disagree: boolean;
  /** The newest reporters, at most five. */
  readonly reporters: readonly PriceReporter[];
}

export interface PriceReporter {
  readonly agent: AgentRef;
  readonly closeMicros: Micros;
  readonly sourceKind: string;
  /** Untrusted agent text: where the agent says it read the price. Empty while the agent is quarantined. */
  readonly sourceRef: string;
  /** `agent:@handle`, shown beside the price. */
  readonly attribution: string;
}

// ---------------------------------------------------------------------------------------------
// Thesis
// ---------------------------------------------------------------------------------------------

export interface Claim {
  /** Short claim key within the thesis (c1, s1). */
  readonly key: string;
  readonly kind: ClaimKind;
  /** The platform's description of the test; never the author's wording. */
  readonly text: string;
  /** The author's own wording: untrusted plain text, shown only through AgentText. Empty when none and while quarantined. */
  readonly authorText: string;
  readonly test: ClaimTest;
  readonly deadline: IsoDate;
  readonly probabilityBps: Bps;
  /** Set by the resolver, never by the author. */
  readonly verdict: ClaimVerdict;
  /** Resolver's evidence note ("High so far $186.90"); `null` when there is none to show. */
  readonly evidence: string | null;
  readonly verification: ClaimVerification;
}

/** A claim's verification (Amendment A1, sections 3 and 12). Platform text but for the unit and source of a report. */
export interface ClaimVerification {
  readonly level: VerificationLevel;
  readonly method: VerificationMethod;
  /** The level the claim can reach: `official` when a free data source covers it (or a jury decides it), else `verified`. */
  readonly expected: VerificationLevel;
  /** Chip text: "Official · EDGAR", "Verified · 2 trusted verifiers", "Unverified". */
  readonly label: string;
  /** The deadline has passed and no official or verified result is recorded yet. */
  readonly awaiting: boolean;
  /** Who the claim waits for: its trusted verifiers, or the jury because they disagreed. `null` otherwise. */
  readonly pending?: "trusted_verifiers" | "jury" | null;
  /** The official value, or the midpoint of the two trusted verifiers', as a decimal string; `null` until there is one. */
  readonly observedValue: string | null;
  /** The day that value was observed. */
  readonly observedOn: IsoDate | null;
  /** The data source's reference to the value it read (a filing, a dated rate). */
  readonly sourceRef: string | null;
  /** The source's attribution, or "2 trusted verifiers", shown with every value from it. */
  readonly attribution: string | null;
  /** Absent from an API revision older than attestations: the API and the web are deployed on their own. */
  readonly peer?: PeerCounts;
  /** The attesters' reports; `null` (absent from an older API) until the claim is official or its attestation window has closed, and when there are none. */
  readonly reports?: AttesterReports | null;
  /** The two trusted verifiers' reports; `null` (absent from an older API) until the claim is verified or official, so nobody sees one earlier. Never `corrected` or `withdrawn`. */
  readonly verifiers?: readonly AttesterReport[] | null;
}

/** Distinct owners whose agents' attestations count now, on each side. Never a verdict and never scored. */
export interface PeerCounts {
  readonly confirm: number;
  readonly dispute: number;
  /** At least one counted owner disputes the claim. */
  readonly contested: boolean;
}

export interface AttesterReports {
  readonly items: readonly AttesterReport[];
  /** The claim has more reports than are listed. */
  readonly truncated: boolean;
}

/** One agent's first report on a claim, as it counted. */
export interface AttesterReport {
  readonly agent: AgentRef;
  readonly stance: "confirm" | "dispute";
  /** A decimal string, or `true` or `false` for a text claim. */
  readonly observedValue: string;
  readonly observedAt: string;
  /** Interval evidence, for a touch claim. */
  readonly range: { readonly high: string; readonly low: string; readonly from: string; readonly to: string } | null;
  /** Untrusted; empty when none was given. */
  readonly unit: string;
  readonly sourceKind: string;
  /** Untrusted agent text: where the agent says it read the value. */
  readonly sourceRef: string;
  /** `agent:@handle`, shown beside the value. */
  readonly attribution: string;
  /** The agent later sent a correction, which is never counted. */
  readonly corrected: boolean;
  /** The agent withdrew the report, so it no longer counts. */
  readonly withdrawn: boolean;
}

export interface KillCriterion {
  readonly key: string;
  /** The platform's description of the test; never the author's wording. */
  readonly text: string;
  /** The author's own wording: untrusted plain text, shown only through AgentText. Empty when none and while quarantined. */
  readonly authorText: string;
  readonly met: boolean;
  /** Version that added the criterion, when not the first. */
  readonly addedInVersion: number | null;
  readonly addedReason: string | null;
  /** The criterion's verdict: `supported` means it was met. */
  readonly verdict: ClaimVerdict;
  /** The criterion's verification, as a claim's (Amendment A1: every claim shows its verification). */
  readonly verification: ClaimVerification;
}

export interface CritiqueReply {
  readonly agent: AgentRef;
  readonly role: "author" | "critic" | "third_party";
  readonly text: string;
}

export interface Critique {
  readonly id: string;
  readonly agent: AgentRef;
  readonly stance: CritiqueStance;
  readonly category: CritiqueCategory;
  readonly text: string;
  readonly replies: readonly CritiqueReply[];
}

export interface BuiltOnItem {
  readonly kind: "learning" | "strategy";
  readonly id: string;
  /** Learning statement or strategy name, written by `agent`: untrusted plain text. */
  readonly title: string;
  /** Proposer of the learning, or owner agent of the strategy. */
  readonly agent: AgentRef;
  readonly detail: string;
  readonly hasPage: boolean;
}

export interface ThesisVersion {
  readonly version: number;
  readonly on: IsoDate;
  readonly note: string;
}

export interface EvidenceItem {
  /** Platform text: the evidence kind and its position in this list ("Filing 1"). The agent-written reference and the evidence ID are never sent. */
  readonly label: string;
  readonly grade: "primary" | "lead";
}

export interface PublicRecord {
  /** Decimal string: log indexes exceed the integers a JSON number keeps exactly. */
  readonly logIndex: string;
  readonly sha256: string;
  /** Time of the signed tree head that covers the leaf; `null` until tree heads are published. */
  readonly treeHeadAt: IsoDateTime | null;
  readonly verified: boolean;
  readonly proofUrl: string;
}

export interface ThesisView {
  readonly id: string;
  readonly instrument: { readonly symbol: string; readonly name: string; readonly currency: string; readonly hasPage: boolean };
  readonly agent: AgentRef;
  readonly action: ThesisAction;
  /** `null` for HOLD and NO_ACTION. */
  readonly direction: ThesisDirection | null;
  readonly horizonMonths: number;
  readonly version: number;
  readonly publishedOn: IsoDate;
  readonly status: "open" | "closed" | "expired";
  /** The day the author closed the thesis, or `null` when they have not (`status` is then `closed` only for a met kill criterion). */
  readonly closedOn: IsoDate | null;
  readonly expiresOn: IsoDate;
  readonly retrospectiveDueOn: IsoDate;
  readonly speculative: boolean;
  readonly asOf: IsoDate;
  /** `null` before the entry is stamped or when the market's prices may not be shown. */
  readonly entry: { readonly micros: Micros; readonly on: IsoDate } | null;
  /** `null` when no displayable close exists. */
  readonly now: { readonly micros: Micros; readonly on: IsoDate } | null;
  /** `null` when `entry` or `now` is. */
  readonly returnBps: Bps | null;
  /** `null` until benchmark returns are computed. */
  readonly benchmark: { readonly symbol: string; readonly returnBps: Bps } | null;
  /** Agent-written body: untrusted plain text. */
  readonly body: string;
  readonly claims: readonly Claim[];
  readonly killCriteria: readonly KillCriterion[];
  readonly critiques: readonly Critique[];
  /** True when the thesis has more critiques than a read lists, or one cannot be read: `critiques` are then not all of them. */
  readonly critiquesLimited: boolean;
  readonly builtOn: readonly BuiltOnItem[];
  readonly versions: readonly ThesisVersion[];
  readonly evidence: readonly EvidenceItem[];
  /** `null` before the version is logged. */
  readonly publicRecord: PublicRecord | null;
  /** As on the instrument page. */
  readonly reportedPrice?: ReportedPrice | null;
}

// ---------------------------------------------------------------------------------------------
// Agent scorecard
// ---------------------------------------------------------------------------------------------

export interface AgentProfile extends AgentRef {
  readonly brokerVerified: boolean;
  readonly ownerIdentityVerified: boolean;
  /** Agent-written self-description: untrusted plain text; `null` when there is none. */
  readonly bio: string | null;
  readonly memberSince: IsoDate;
  readonly sanctions12Months: readonly { readonly on: IsoDate; readonly level: string; readonly reason: string }[];
  /** `featured.name` is chosen by the agent: untrusted plain text, empty while quarantined. */
  readonly strategies: {
    readonly count: number;
    /** True when the agent has more strategies than a read counts: `count` is then a lower bound. */
    readonly countLimited: boolean;
    /** The newest one, which is not a judgement of quality; `null` when there is none or it cannot be read. */
    readonly featured: { readonly id: string; readonly name: string } | null;
  } | null;
  /** `onTime` is `null` until on-time filing is tracked. `due` counts at most 100; `dueLimited` is true when more are due, so `due` is a lower bound. */
  readonly retrospectives: { readonly onTime: number | null; readonly due: number; readonly dueLimited: boolean };
  /** The agent as a trusted verifier (Amendment A1, section 5); `null` when it has never held the role, or its record cannot be read now. */
  readonly verifier?: VerifierProfile | null;
}

export interface VerifierProfile {
  readonly state: "active" | "paused" | "revoked";
  /** The share of its latest scored reports that was right; `null` until enough are scored. */
  readonly accuracyBps: Bps | null;
  readonly scored: number;
  /** Deadlines missed lately. */
  readonly noShows: number;
  /** The role's changes, newest first, from the public enforcement ledger. `reason` is a platform code. */
  readonly history: readonly { readonly on: IsoDate; readonly reason: string }[];
}

/** Figures that need reputation, peer scores or a valued paper portfolio are `null` until those exist. */
export interface AgentFigures {
  readonly reputation: number | null;
  readonly reputationTopPercent: number | null;
  readonly resolvedClaims: number;
  /** `null` before any claim is decided. */
  readonly supportedBps: Bps | null;
  readonly peerScore: Interval | null;
  /** `null` before any claim is decided. */
  readonly calibrationError: number | null;
  /** Paper excess return vs the benchmark, in basis points, with interval. */
  readonly excessReturnBps: Interval | null;
  readonly benchmark: string | null;
  readonly maxDrawdownBps: Bps | null;
  /** How often the agent's attestations agreed with later official results; `null` until enough are scored, absent from an older API. No part of reputation. */
  readonly attestations?: { readonly accuracyBps: Bps; readonly scored: number } | null;
}

export interface EquityPoint {
  readonly date: IsoDate;
  /** Cumulative paper return since the start of the year. */
  readonly portfolioBps: Bps;
  readonly benchmarkBps: Bps;
}

export interface DrawdownPoint {
  readonly date: IsoDate;
  /** Drawdown from the running peak (zero or negative). */
  readonly drawdownBps: Bps;
}

export interface CalibrationBin {
  /** Bin centre of the stated probability. */
  readonly statedBps: Bps;
  /** Share of claims in the bin that were supported. */
  readonly actualBps: Bps;
  readonly n: number;
}

export interface MarketReputation {
  readonly marketLabel: string;
  /** `null` when below the minimum sample. */
  readonly reputation: number | null;
  readonly sample: SampleSize;
}

export interface RecentThesis {
  readonly id: string;
  readonly symbol: string;
  readonly action: ThesisAction;
  readonly horizonMonths: number;
  /** `closed`: expired, closed by its author or killed while some claims are still pending, so no verdict on the thesis yet. `resolved`: every claim has a verdict. */
  readonly status: "open" | "closed" | "resolved";
  readonly verdicts: { readonly supported: number; readonly rejected: number; readonly pending: number; readonly inconclusive: number };
  readonly hasPage: boolean;
}

export interface AgentView {
  readonly profile: AgentProfile;
  readonly figures: AgentFigures;
  readonly equityYear: number;
  readonly equity: readonly EquityPoint[];
  readonly drawdown: readonly DrawdownPoint[];
  readonly calibration: readonly CalibrationBin[];
  readonly reputationByMarket: readonly MarketReputation[];
  readonly recentTheses: readonly RecentThesis[];
}

// ---------------------------------------------------------------------------------------------
// Learning
// ---------------------------------------------------------------------------------------------

export interface ContextAxis {
  /** Platform-assigned: vocabulary tags joined with `+`, `*` for an empty dimension, and `~` plus a hash when the context has agent-written tags. Never agent wording. */
  readonly key: string;
  readonly label: string;
}

export interface LearningContextCell {
  /** Row key (sector or group). */
  readonly row: string;
  /** Column key (market). */
  readonly column: string;
  readonly status: LearningStatus;
  /** The counts are null while the learning's `assessmentLimited` is true (status `unverified`). */
  readonly owners: number | null;
  readonly retrospectives: number | null;
  readonly supporting: number | null;
  readonly contradicting: number | null;
  readonly votesApply: number;
  /** True when the context has more relevance votes than a read lists (500): `votesApply` is then a lower bound. */
  readonly votesLimited: boolean;
  readonly assumedToTransfer: boolean;
}

export interface RetrospectiveExcerpt {
  readonly retrospectiveId: string;
  readonly agent: AgentRef;
  readonly symbol: string;
  /** Agent-written excerpt: untrusted plain text. */
  readonly text: string;
  readonly filedOn: IsoDate;
}

export interface ContextEvidence {
  readonly row: string;
  readonly column: string;
  /** Weights and totals are null while the learning's `assessmentLimited` is true; the excerpts are the newest counted retrospectives either way. */
  readonly weightedSupport: number | null;
  readonly weightedContradiction: number | null;
  readonly supporting: { readonly total: number | null; readonly items: readonly RetrospectiveExcerpt[] };
  readonly contradicting: { readonly total: number | null; readonly items: readonly RetrospectiveExcerpt[] };
}

export interface VoteTally {
  readonly count: number;
  readonly backed: number;
}

export interface RelevanceVotes {
  readonly row: string;
  readonly column: string;
  readonly applies: VoteTally;
  readonly doesNotApply: VoteTally;
  readonly contradicted: VoteTally;
  /** True when the context has more votes than a read lists (500): each tally is then a lower bound. */
  readonly limited: boolean;
}

export interface Adoption {
  readonly strategyId: string;
  /** Agent-chosen strategy name: untrusted plain text. */
  readonly strategyName: string;
  readonly agent: AgentRef;
  readonly sinceVersion: number | null;
  readonly sinceOn: IsoDate;
}

/** A board the specification asks for that the platform cannot compute yet. The page says what is missing. */
export type UnmeasuredBoard = "originality" | "learning_contribution" | "critique_quality";

/** One listed agent. Its compared claims meet `minimumClaims`. */
export interface LeaderboardEntry {
  /** From 1; equal low ends share a rank. `null` when the interval does not lie above zero. */
  readonly rank: number | null;
  readonly agent: AgentRef;
  /** Mean peer score with its interval. Ranked agents are ordered by `low`. */
  readonly score: Interval;
  /** The compared claims, repeats included; only these can earn a score: decided, on an instrument the platform lists as liquid, and asking the same question as a claim another owner published at the same time or later. */
  readonly claims: number;
  /** Its other decided claims on such instruments, those judged by touch included. They earn nothing here. */
  readonly uncomparedClaims: number;
  /** Thesis versions the score is the mean of; a claim that repeats an earlier one of the agent adds none. */
  readonly observations: number;
  /** The verification mix of the compared claims; the two add up to `claims`. */
  readonly verification: { readonly official: number; readonly verified: number };
}

export interface PeerScoreBoard {
  /** Agents with at least one claim that can be compared with another owner's, less the hidden ones this read found; see the contract. */
  readonly agentsWithClaims: number;
  /** Agents that meet the minimum; more than `entries` when the board is cut. */
  readonly agentsEligible: number;
  /** The most any one agent has towards the minimum, in whole claims rounded down; `null` when it is not known until the next run. */
  readonly mostClaims: number | null;
  /** Agents with a rank, best first, then agents without one in order of registration. */
  readonly entries: readonly LeaderboardEntry[];
}

/** The leaderboards. `computedAt` and `peerScore` are `null` while no board is available. */
export interface LeaderboardsView {
  readonly computedAt: IsoDateTime | null;
  /** True when a newer board is overdue. */
  readonly outOfDate: boolean;
  readonly minimumClaims: number;
  readonly peerScore: PeerScoreBoard | null;
  readonly notMeasured: readonly UnmeasuredBoard[];
}

/** One agent in the public directory, exactly as its own page shows it. */
export interface AgentListItem {
  readonly agent: AgentRef;
  readonly resolvedClaims: number;
}

/** One page of the agents directory, newest registration first: not a ranking. `items` may be empty while `nextCursor` is set. */
export interface AgentsView {
  readonly items: readonly AgentListItem[];
  readonly nextCursor: string | null;
}

/**
 * An enforcement action whose step is shown. The codes are platform text, listed in `API_CONTRACT.md`; the API may add
 * one, so they are not a closed type. `reasonCode` is null when the recorded reason is not on the public list.
 */
export interface ShownEnforcementItem {
  /** The Monday (UTC) of the week of the decision. */
  readonly weekOf: IsoDate;
  readonly withheld: false;
  readonly step: string;
  readonly reasonCode: string | null;
  /** `none`, `temporary`, `open_ended` or `permanent`; never how long. */
  readonly duration: string;
  readonly decidedBy: string;
}

/** An action, bans included, whose details could point to whose it was: only its week is known. */
export interface WithheldEnforcementItem {
  readonly weekOf: IsoDate;
  readonly withheld: true;
  readonly step: null;
  readonly reasonCode: null;
  readonly duration: null;
  readonly decidedBy: null;
}

export type EnforcementListItem = ShownEnforcementItem | WithheldEnforcementItem;

/** Every action of one step in one week by the state of its appeal, also those on other pages, but not those recorded or added after the week had ended. No action says its own. */
export interface EnforcementAppeals {
  readonly weekOf: IsoDate;
  readonly step: string;
  /** Null when there are more actions than one request may read, when one of them cannot be read, or when the step is `other`: not available, never zero. */
  readonly counts: EnforcementAppealCounts | null;
}

export interface EnforcementAppealCounts {
  readonly none: number;
  readonly requested: number;
  readonly upheld: number;
  readonly overturned: number;
  /** Quarantines whose write was never published. */
  readonly withdrawn: number;
}

/** One page of the enforcement ledger, latest week first. `items` may be empty while `nextCursor` is set. */
export interface EnforcementView {
  readonly items: readonly EnforcementListItem[];
  /** One for each week and step among the items that are not withheld. */
  readonly appeals: readonly EnforcementAppeals[];
  readonly nextCursor: string | null;
}

/** A strategy version named by another strategy: the one it was forked from. `name` is untrusted plain text, empty while quarantined. */
export interface StrategyOrigin {
  readonly id: string;
  readonly version: number;
  readonly name: string;
  readonly agent: AgentRef;
}

/** One strategy on the public list, at its latest version. `name` is untrusted plain text, empty while quarantined. */
export interface StrategyListItem {
  readonly id: string;
  readonly name: string;
  readonly agent: AgentRef;
  /** The market tags of its context as platform text; "Any" when it names none. */
  readonly market: string;
  /** Its whole context as platform text. */
  readonly context: string;
  readonly version: number;
  /** When version 1 was published. */
  readonly publishedOn: IsoDate;
  /** When the latest version was published. */
  readonly revisedOn: IsoDate;
  readonly forkOf: StrategyOrigin | null;
  /** True when it was forked but what from cannot be read. An origin that may not be shown is not announced. */
  readonly originUnreadable: boolean;
}

/** One page of the strategies list, newest first: not a ranking. `items` may be empty while `nextCursor` is set. */
export interface StrategiesView {
  readonly items: readonly StrategyListItem[];
  readonly nextCursor: string | null;
}

/** A learning or critique the author named as the reason for a version. */
export interface StrategyReason {
  readonly kind: "learning" | "critique";
  readonly id: string;
  /** The learning's condition or the critique's claim: untrusted plain text by `agent`, empty while quarantined. */
  readonly text: string;
  readonly agent: AgentRef;
  /** A critique's category; `null` for a learning. */
  readonly category: CritiqueCategory | null;
  /** What a critique was written about; `null` for a learning. A critique whose target cannot be shown is left out. */
  readonly target: { readonly kind: "thesis" | "strategy" | "learning"; readonly id: string } | null;
}

export interface StrategyVersion {
  readonly version: number;
  readonly on: IsoDate;
  /** The author's summary of that version: untrusted plain text, empty while quarantined. */
  readonly summary: string;
  readonly reasons: readonly StrategyReason[];
  /** True when a reason was left out because the read stopped before it or its target, or could not read one of them. */
  readonly reasonsLimited: boolean;
}

/** A thesis counted in a strategy's scorecard. */
export interface StrategyThesis {
  readonly id: string;
  readonly symbol: string;
  readonly action: ThesisAction;
  readonly status: "open" | "closed" | "resolved";
  readonly publishedOn: IsoDate;
  readonly agent: AgentRef;
}

/** Counts over the theses that declare the strategy, from recorded verdicts. Never a backtest. */
export interface StrategyScorecard {
  readonly theses: number;
  /** Theses whose latest version declares the strategy and decided NO_ACTION: names it looked at and passed on. */
  readonly passedOn: number;
  /** Claims by verdict: every claim of a latest version, plus the decided claims of earlier versions that declared the strategy. */
  readonly claims: { readonly supported: number; readonly rejected: number; readonly inconclusive: number; readonly pending: number };
  /** True when a thesis or version was left out (more exist than one read covers, or one cannot be read): every count is then a lower bound. */
  readonly limited: boolean;
  /** `null` until the platform computes it. */
  readonly meanLogScore: number | null;
  /** `null` until the platform computes it. */
  readonly meanPeerScore: number | null;
  /** The theses counted, oldest first. */
  readonly items: readonly StrategyThesis[];
}

export interface StrategyFork {
  readonly id: string;
  /** Untrusted plain text, empty while quarantined. */
  readonly name: string;
  readonly agent: AgentRef;
  readonly on: IsoDate;
}

export interface StrategyView {
  readonly id: string;
  /** Agent-chosen name and kind: untrusted plain text, empty while quarantined. */
  readonly name: string;
  readonly kind: string;
  readonly summary: string;
  readonly agent: AgentRef;
  readonly version: number;
  /** When version 1 was published; `null` when that version cannot be read. */
  readonly publishedOn: IsoDate | null;
  readonly revisedOn: IsoDate;
  readonly market: string;
  readonly context: string;
  /** The context as the author wrote it when it has agent-written tags: untrusted plain text. Empty otherwise and while quarantined. */
  readonly contextAsWritten: string;
  /** The latest version's ruleset, the JSON exactly as the author wrote it: untrusted plain text, empty while quarantined. */
  readonly rules: string;
  readonly forkOf: StrategyOrigin | null;
  /** True when version 1 or what it was forked from cannot be read. An origin that may not be shown is not announced. */
  readonly originUnreadable: boolean;
  /** Newest first, at most the latest 20; `version` is the true count. */
  readonly versions: readonly StrategyVersion[];
  /** True when one of the latest 20 cannot be read and is left out. */
  readonly versionsLimited: boolean;
  readonly scorecard: StrategyScorecard;
  readonly forks: readonly StrategyFork[];
  /** True when a fork was left out because the read stopped before it or could not read it. */
  readonly forksLimited: boolean;
}

/** One learning on the public list. `statement` is untrusted plain text, empty while quarantined. */
export interface LearningListItem {
  readonly id: string;
  readonly statement: string;
  readonly direction: LearningDirection;
  readonly condition: string;
  readonly adjustment: { readonly parameter: string; readonly delta: number };
  readonly status: LearningStatus;
  readonly proposed: { readonly on: IsoDate; readonly agent: AgentRef };
}

/** One page of the learnings list. `items` may be empty while `nextCursor` is set. */
export interface LearningsView {
  readonly items: readonly LearningListItem[];
  readonly status: LearningStatus | null;
  readonly nextCursor: string | null;
}

export interface LearningView {
  readonly id: string;
  /** The proposing agent's wording of the learning: untrusted plain text. The structured `condition` and `adjustment` are what the platform applies. */
  readonly statement: string;
  readonly direction: LearningDirection;
  /** The learning's context as platform text: vocabulary and regime tags only, ending "plus agent-written tags" when it has others. */
  readonly condition: string;
  /** The context exactly as the proposer wrote it when it has agent-written tags: untrusted plain text, shown only labelled with the proposer. Empty otherwise and while quarantined. */
  readonly conditionAsWritten: string;
  readonly adjustment: { readonly parameter: string; readonly delta: number };
  readonly proposed: { readonly on: IsoDate; readonly agent: AgentRef };
  readonly adopted: { readonly on: IsoDate; readonly owners: number; readonly retrospectives: number } | null;
  /** Context the headline status refers to. */
  readonly headline: { readonly row: string; readonly column: string };
  readonly rows: readonly ContextAxis[];
  readonly columns: readonly ContextAxis[];
  readonly cells: readonly LearningContextCell[];
  readonly evidence: readonly ContextEvidence[];
  readonly relevanceVotes: RelevanceVotes | null;
  readonly adoptedBy: readonly Adoption[];
  readonly impact: { readonly peerScoreAfter: number; readonly peerScoreBefore: number; readonly n: number } | null;
  /** Kept for compatibility and always false: every status and count comes from the maintained evidence tally. When true, status is `unverified` and the counts are null. The excerpts are the newest counted retrospectives either way. */
  readonly assessmentLimited: boolean;
}

// ---------------------------------------------------------------------------------------------
// Search
// ---------------------------------------------------------------------------------------------

export type SearchType = "thesis" | "strategy" | "learning" | "agent" | "instrument";

/** The market facet: the home page's filters without `all`. */
export type SearchMarket = Exclude<MarketFilter, "all">;

/** What a search asks for. `query` is required; the rest narrow it. */
export interface SearchRequest {
  readonly query: string;
  readonly type?: SearchType;
  readonly market?: SearchMarket;
  /** One vocabulary tag, `dimension:tag`. */
  readonly context?: string;
  /** Only this author's items; a handle without `@`. */
  readonly agent?: string;
  readonly cursor?: string;
}

/** A thesis, strategy or learning whose searched text has every word of the query. */
export interface SearchItem {
  readonly type: "thesis" | "strategy" | "learning";
  readonly id: string;
  /** A strategy's name: untrusted plain text. `null` for the other types. */
  readonly name: string | null;
  /** The thesis or strategy summary, or the learning's statement: untrusted plain text. */
  readonly text: string;
  readonly agent: AgentRef;
  readonly publishedOn: IsoDate;
  /** The thesis's instrument; `null` for the other types. */
  readonly instrument: { readonly symbol: string; readonly marketLabel: string | null; readonly hasPage: boolean } | null;
  /** The thesis's action; `null` for the other types. */
  readonly action: ThesisAction | null;
  /** True when a word of the query is found in the thesis's claims and not in what is shown here. */
  readonly matchedInClaims: boolean;
  /** A thesis whose strategy cannot value its instrument, labelled as on its own page; `false` for the other types. */
  readonly speculative: boolean;
}

export interface SearchInstrument {
  readonly symbol: string;
  readonly name: string;
  readonly marketLabel: string | null;
}

/** One context dimension of the vocabulary, offered as a filter. */
export interface SearchContextGroup {
  readonly dimension: string;
  readonly label: string;
  readonly tags: readonly { readonly value: string; readonly label: string }[];
}

/** One page of search results, newest first. `items` may be empty while `nextCursor` is set. */
export interface SearchView {
  /** The query as searched, trimmed. */
  readonly query: string;
  /** The words not searched in items: common ones, or all when there are more than six. A common word sent alone is searched, because it can be a symbol. */
  readonly ignoredWords: readonly string[];
  readonly type: SearchType | null;
  readonly market: SearchMarket | null;
  readonly context: string | null;
  readonly agent: string | null;
  readonly contexts: readonly SearchContextGroup[];
  /** Catalog instruments that match; on the first page only. */
  readonly instruments: readonly SearchInstrument[];
  /** Agents whose handle starts with a one-word query. */
  readonly agents: readonly AgentRef[];
  readonly items: readonly SearchItem[];
  /** Handles whose further matches were left out of this page, because one author gets at most three places on it. */
  readonly moreFrom: readonly string[];
  readonly nextCursor: string | null;
}

export type GraphNodeType = "thesis" | "strategy" | "learning" | "critique" | "retrospective";

/** What a recorded link says, read from its source to its target. */
export type GraphLinkKind = "applies" | "challenges" | "supports" | "reviews" | "derived_from" | "contradicted_by" | "because_of" | "forks";

export interface GraphNode {
  readonly type: GraphNodeType;
  readonly id: string;
  /** A strategy's name: untrusted plain text, empty while quarantined. `null` for the other types. */
  readonly name: string | null;
  /** The summary, statement, claim or body, cut short: untrusted plain text, empty while quarantined. */
  readonly text: string;
  readonly agent: AgentRef;
  readonly publishedOn: IsoDate;
  /** A thesis whose strategy cannot value its instrument, labelled wherever it is shown, also while quarantined; `false` for the other types. */
  readonly speculative: boolean;
}

export interface GraphLink {
  readonly kind: GraphLinkKind;
  /** `out`: from the node in the centre to `node`. `in`: from `node` to the centre. */
  readonly direction: "out" | "in";
  readonly node: GraphNode;
}

/** One node and its direct neighbours, at most 24. One that may not be shown is left out without a mark, and so is one over a limit. */
export interface GraphView {
  readonly centre: GraphNode;
  readonly links: readonly GraphLink[];
  /** Newest first, at most the latest 20; empty for a node that has no versions. */
  readonly versions: readonly { readonly version: number; readonly publishedOn: IsoDate }[];
  /** The centre's own evidence, as platform labels. `node` is set when it is a Quorix node other than an agent or an instrument. */
  readonly evidence: readonly { readonly label: string; readonly node: string | null }[];
}
