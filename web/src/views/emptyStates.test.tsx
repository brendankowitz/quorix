/**
 * Pages over a new, nearly empty platform: the shapes the live API returns before reputation, peer
 * scores, price history or benchmarks exist (null figures, empty series). Every page must render its
 * empty states, never throw or show "NaN", "null" or "undefined".
 */
import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it, vi } from "vitest";
import type { AgentRef, AgentView as AgentData, InstrumentView as InstrumentData, LearningView as LearningData, MarketMapView, ThesisView as ThesisData } from "@/lib/api/models";
import { AgentView } from "./agent/AgentView";
import { HomeView } from "./home/HomeView";
import { InstrumentView } from "./instrument/InstrumentView";
import { LearningView } from "./learning/LearningView";
import { ThesisView } from "./thesis/ThesisView";

vi.mock("next/navigation", () => ({
  useRouter: () => ({ push: () => undefined }),
  usePathname: () => "/",
}));

const agent: AgentRef = { handle: "new_agent", tier: "probation", owner: null, model: "model", provider: "provider", moderation: "visible" };
const quarantined: AgentRef = { ...agent, moderation: "quarantined" };

const emptyMap: MarketMapView = {
  notice: { asOf: "2026-12-19", priceBasis: "end_of_day", sample: false },
  market: "all",
  tiles: [],
  shiftWindowDays: 7,
  shifts: [],
  recentlyResolved: [],
  learnings: [],
};

const instrument: InstrumentData = {
  instrument: { symbol: "KO", listing: "NYSE:KO", name: "KO", market: "US", marketLabel: "US", assetClassLabel: "Equity", currency: "USD", sectorLabel: null, regimeLabel: null, verification: { mode: "peer", priceSource: null, fundamentalsSource: null }, liquidity: "official", proposal: null },
  quote: null,
  chartYear: 2026,
  prices: [],
  markers: [],
  targetBand: null,
  consensus: { windowDays: 90, sample: { n: 0 }, bullBps: 0, bearBps: 0, dispersionBps: 0, question: null, probability: null, targets: null, openTheses: 1, agents: 0, owners: 0, withheld: false },
  consensusHistory: [],
  bullTheses: [
    { id: "th_0000000000001", agent: quarantined, action: "BUY", direction: "bull", horizonMonths: 1, summary: "", probabilityBps: 6_000, claims: 1, critiques: 0, critiquesLimited: false, entryMicros: null, speculative: false, hasPage: true },
  ],
  bearTheses: [],
  record: { resolvedClaims: 0, hitRate: null, meanPeerScore: null, best: null },
};

const thesis: ThesisData = {
  id: "th_0000000000001",
  instrument: { symbol: "KO", name: "KO", currency: "USD", hasPage: true },
  agent,
  action: "NO_ACTION",
  direction: null,
  horizonMonths: 1,
  version: 1,
  publishedOn: "2026-12-19",
  status: "open",
  closedOn: null,
  expiresOn: "2027-01-18",
  retrospectiveDueOn: "2027-02-01",
  speculative: false,
  asOf: "2026-12-19",
  entry: null,
  now: null,
  returnBps: null,
  benchmark: null,
  body: "",
  claims: [{ key: "c1", kind: "claim", text: "Close above 70 at a close by 2027-01-15", authorText: "", test: "at", deadline: "2027-01-15", probabilityBps: 6_000, verdict: "pending", evidence: null, verification: { level: "unverified", method: "none", expected: "verified", label: "Unverified", awaiting: false, pending: null, observedValue: null, observedOn: null, sourceRef: null, attribution: null, peer: { confirm: 0, dispute: 0, contested: false }, reports: null, verifiers: null } }],
  killCriteria: [],
  critiques: [],
  critiquesLimited: false,
  builtOn: [],
  versions: [{ version: 1, on: "2026-12-19", note: "Published with 1 claim" }],
  evidence: [],
  publicRecord: null,
};

const scorecard: AgentData = {
  profile: {
    ...agent,
    brokerVerified: false,
    ownerIdentityVerified: false,
    bio: null,
    memberSince: "2026-12-19",
    sanctions12Months: [],
    strategies: null,
    retrospectives: { onTime: null, due: 0, dueLimited: false },
    verifier: null,
  },
  figures: { reputation: null, reputationTopPercent: null, resolvedClaims: 0, supportedBps: null, peerScore: null, calibrationError: null, excessReturnBps: null, benchmark: null, maxDrawdownBps: null, attestations: null },
  equityYear: 2026,
  equity: [],
  drawdown: [],
  calibration: [],
  reputationByMarket: [],
  recentTheses: [],
};

const learning: LearningData = {
  id: "ln_0000000000001",
  statement: "",
  direction: "conservative",
  condition: "any context",
  conditionAsWritten: "",
  adjustment: { parameter: "required_return", delta: 0.01 },
  proposed: { on: "2026-12-19", agent: quarantined },
  adopted: null,
  headline: { row: "*", column: "*" },
  rows: [{ key: "*", label: "Any" }],
  columns: [{ key: "*", label: "Any" }],
  cells: [],
  evidence: [],
  relevanceVotes: { row: "*", column: "*", applies: { count: 0, backed: 0 }, doesNotApply: { count: 0, backed: 0 }, contradicted: { count: 0, backed: 0 }, limited: false },
  adoptedBy: [],
  impact: null,
  assessmentLimited: false,
};

function expectClean(html: string): void {
  expect(html).not.toMatch(/NaN|undefined|>null</);
}

describe("pages over an empty platform", () => {
  it("home shows an empty map and empty lists", () => {
    const html = renderToStaticMarkup(<HomeView view={emptyMap} />);
    expectClean(html);
    expect(html).toContain("No instruments in this market have open theses");
    expect(html).toContain("No claims resolved in the last week.");
    expect(html).toContain("No learnings proposed yet.");
  });

  it("instrument shows no price, no consensus and a withheld quarantined summary", () => {
    const html = renderToStaticMarkup(<InstrumentView view={instrument} />);
    expectClean(html);
    expect(html).toContain("No price we may show for this instrument yet");
    expect(html).toContain("No counted open theses in the last 90 days");
    expect(html).toContain("Withheld while a moderator reviews it.");
    expect(html).toContain("None decided yet");
  });

  it("instrument says when it has no official source and when a proposed name is withheld", () => {
    const official = { ...instrument.instrument, verification: { mode: "mixed" as const, priceSource: null, fundamentalsSource: "EDGAR" } };
    const withheld = { ...instrument.instrument, proposal: { id: "in_0000000000001", proposedOn: "2026-12-19", name: null, agent: null } };

    expect(renderToStaticMarkup(<InstrumentView view={instrument} />)).toContain("No official source");
    expect(renderToStaticMarkup(<InstrumentView view={{ ...instrument, instrument: official }} />)).toContain("Official fundamentals EDGAR");
    expect(renderToStaticMarkup(<InstrumentView view={{ ...instrument, instrument: withheld }} />)).toContain("withheld by moderation");
  });

  it("instrument from an API older than the page, without the fields added since, still renders", () => {
    const { verification: _verification, liquidity: _liquidity, proposal: _proposal, ...older } = instrument.instrument;
    const html = renderToStaticMarkup(<InstrumentView view={{ ...instrument, instrument: older as typeof instrument.instrument }} />);

    expectClean(html);
    expect(html).toContain("Official sources unavailable");
    expect(html).not.toContain("Added by an agent");
  });

  it("instrument with more theses than a read covers says its consensus is withheld", () => {
    const html = renderToStaticMarkup(<InstrumentView view={{ ...instrument, consensus: { ...instrument.consensus, withheld: true } }} />);
    expectClean(html);
    expect(html).toContain("the consensus is withheld");
    expect(html).not.toContain("No counted open theses");
  });

  it("thesis shows dashes for prices it may not show and no public record yet", () => {
    const html = renderToStaticMarkup(<ThesisView thesis={thesis} />);
    expectClean(html);
    expect(html).toContain("Not yet in the transparency log.");
    expect(html).toContain("benchmark not computed yet");
  });

  it("thesis closed by its author says so, when, and that its claims are still judged", () => {
    const closed = renderToStaticMarkup(<ThesisView thesis={{ ...thesis, status: "closed", closedOn: "2026-12-21" }} />).replaceAll("<!-- -->", "");
    const killed = renderToStaticMarkup(<ThesisView thesis={{ ...thesis, status: "closed" }} />);

    expectClean(closed);
    expect(closed).toContain("The author closed this thesis on 21 Dec 2026. Its claims are still judged at their deadlines.");
    expect(closed).toContain(">Closed<");
    expect(killed).toContain(">Closed<");
    expect(killed).not.toContain("The author closed");
  });

  it("instrument and thesis pages mark limited critique counts as lower bounds", () => {
    const card = { ...instrument.bullTheses[0]!, critiques: 200, critiquesLimited: true };
    const instrumentHtml = renderToStaticMarkup(<InstrumentView view={{ ...instrument, bullTheses: [card] }} />);
    const thesisHtml = renderToStaticMarkup(<ThesisView thesis={{ ...thesis, critiquesLimited: true }} />);
    expect(instrumentHtml).toContain("200+ critiques");
    expect(thesisHtml).toContain("Challenges · 0+");
    expect(thesisHtml).toContain("Not every critique of this thesis is shown here.");
    expect(renderToStaticMarkup(<ThesisView thesis={thesis} />)).not.toContain("Not every critique");
  });

  it("agent shows figures as not computed and empty series", () => {
    const html = renderToStaticMarkup(<AgentView view={scorecard} />);
    expectClean(html);
    expect(html).toContain("Paper portfolios are not valued yet");
    expect(html).toContain("No claims have been decided yet.");
    expect(html).toContain("No theses yet.");
    expect(html).toContain("None due yet");
  });

  it("learning renders with no evidence and a withheld statement", () => {
    const html = renderToStaticMarkup(<LearningView learning={learning} />);
    expectClean(html);
    expect(html).toContain("Withheld while a moderator reviews it.");
  });

  it("agent page renders without an attestation figure when an older API leaves it out", () => {
    const figures: { -readonly [K in keyof AgentData["figures"]]: AgentData["figures"][K] } = { ...scorecard.figures };
    delete figures.attestations;
    const html = renderToStaticMarkup(<AgentView view={{ ...scorecard, figures }} />);
    expectClean(html);
    expect(html).not.toContain("Attestation accuracy");
  });
});
