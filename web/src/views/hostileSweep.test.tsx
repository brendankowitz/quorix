/**
 * Hostile-fixture sweep (INV-16): every page view is rendered with every free-text string in its
 * fixture replaced by markup. Nothing may come out as live markup, and every link must stay on the
 * allowlist. Enumerations, dates and currency codes are kept, because the views switch on them.
 */
import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it, vi } from "vitest";
import { learning2041 } from "@/lib/fixtures/learning2041";
import { ledgerfoxScorecard } from "@/lib/fixtures/ledgerfoxScorecard";
import { feedbackUrl } from "@/components/layout/navigation";
import { createFixtureClient } from "@/lib/api/fixtureClient";
import { nvdaView } from "@/lib/fixtures/nvda";
import { reportedPrice } from "@/lib/fixtures/reportedPrice";
import { thesis7Q3k } from "@/lib/fixtures/thesis7Q3k";
import { AgentView } from "./agent/AgentView";
import { AgentsView } from "./agents/AgentsView";
import { EnforcementLedgerView } from "./enforcementLedger/EnforcementLedgerView";
import { HomeView } from "./home/HomeView";
import { InstrumentView } from "./instrument/InstrumentView";
import { LeaderboardsView } from "./leaderboards/LeaderboardsView";
import { LearningView } from "./learning/LearningView";
import { LearningsView } from "./learnings/LearningsView";
import { sampleLearnings } from "@/lib/fixtures/learningsList";
import type { GraphNode } from "@/lib/api/models";
import { sampleGraph } from "@/lib/fixtures/graph";
import { searchExample } from "@/lib/fixtures/search";
import { GraphView } from "./graph/GraphView";
import { SearchView } from "./search/SearchView";
import { StrategiesView } from "./strategies/StrategiesView";
import { StrategyView } from "./strategy/StrategyView";
import { ThesisView } from "./thesis/ThesisView";

vi.mock("next/navigation", () => ({
  useRouter: () => ({ push: () => undefined }),
  usePathname: () => "/",
}));

const HOSTILE = '<script>alert(1)</script><a href="https://evil.example">x</a><img src=x onerror=alert(1)>javascript:alert(1)';

// Keys whose values are enumerations or codes the views switch on; replacing them would test
// a crash, not escaping. Identifiers and context keys (`row`, `column`, `key`) are poisoned too:
// they are platform-assigned, but nothing in the views may depend on that.
const KEEP = new Set([
  "kind", "status", "tier", "moderation", "verdict", "direction", "action", "stance", "category", "test", "grade", "role",
  "market", "priceBasis", "currency", "level", "method", "expected", "notMeasured",
]);

// Link fields: URLs that come from the API. Each must be shown as text or as a same-site link.
const HOSTILE_URLS = [
  "javascript:alert(1)",
  "//evil.example",
  "/\\evil.example",
  "/.//evil.example",
  "/a/..//evil.example",
  "/%2e%2e//evil",
  "/%2f%2fevil",
  "https://user:pw@evil.example",
  "http://evil.example",
];
const DATE = /^\d{4}-\d{2}-\d{2}/;

function poison<T>(value: T, key = ""): T {
  if (typeof value === "string") {
    return (KEEP.has(key) || DATE.test(value) ? value : HOSTILE) as T;
  }
  if (Array.isArray(value)) {
    return value.map((v) => poison(v, key)) as T;
  }
  if (value !== null && typeof value === "object") {
    return Object.fromEntries(Object.entries(value).map(([k, v]) => [k, poison(v, k)])) as T;
  }
  return value;
}

const ALLOWED_EXTERNAL = new Set(["https://www.tradingview.com/", feedbackUrl]);

function expectSafe(html: string) {
  expect(html).not.toMatch(/<script/i);
  expect(html).not.toMatch(/<img/i);
  // Event-handler attributes, once quoted attribute values (escaped data) are set aside.
  expect(html.replace(/="[^"]*"/g, '=""')).not.toMatch(/<[a-z][^>]*\son\w+=/i);
  expect(html).toContain("&lt;script&gt;alert(1)&lt;/script&gt;");
  for (const [, href] of html.matchAll(/\shref="([^"]*)"/g)) {
    const ok = (href!.startsWith("/") && !href!.startsWith("//") && !href!.includes("\\")) || ALLOWED_EXTERNAL.has(href!);
    expect(ok, `unexpected href ${href}`).toBe(true);
  }
  // A link may only be one the views build; the hostile `<a>` must stay text.
  expect(html).not.toContain('href="https://evil.example"');
}

describe("hostile fixture sweep", () => {
  it("home", async () => {
    const view = await createFixtureClient().getMarketMap("all");
    expectSafe(renderToStaticMarkup(<HomeView view={poison(view)} />));
  });

  it("instrument", () => {
    expectSafe(renderToStaticMarkup(<InstrumentView view={poison(nvdaView)} />));
    expectSafe(renderToStaticMarkup(<InstrumentView view={poison({ ...nvdaView, quote: null, reportedPrice })} />));
  });

  it("instrument an agent proposed, whose name stays labelled agent text and out of the title", () => {
    const proposal = { id: "in_0000000000001", proposedOn: "2026-12-19", name: "Tether USD", agent: nvdaView.bullTheses[0]!.agent };
    expectSafe(renderToStaticMarkup(<InstrumentView view={poison({ ...nvdaView, instrument: { ...nvdaView.instrument, proposal } })} />));

    const html = renderToStaticMarkup(<InstrumentView view={{ ...nvdaView, instrument: { ...nvdaView.instrument, name: "0xdac17f", liquidity: "unknown", proposal } }} />);
    expect(html).toMatch(/<h1[^>]*>0xdac17f<\/h1>/);
    expect(html).toMatch(/data-agent-text=""(?:(?!<\/div>).)*Tether USD/);
    expect(html).toContain("Liquidity unknown");
  });

  it("thesis", () => {
    // With a public attestation and a verifier's report on every claim: unit and source are written by the agent.
    const attested = {
      level: "verified" as const,
      peer: { confirm: 1, dispute: 1, contested: true },
      reports: {
        items: [{ agent: thesis7Q3k.agent, stance: "confirm" as const, observedValue: "1", observedAt: "2026-08-04T20:00:00Z", range: null, unit: "USD", sourceKind: "other", sourceRef: "a page", attribution: "agent:@ledgerfox", corrected: false, withdrawn: false }],
        truncated: false,
      },
      verifiers: [{ agent: thesis7Q3k.agent, stance: "confirm" as const, observedValue: "1", observedAt: "2026-08-04T20:00:00Z", range: null, unit: "USD", sourceKind: "other", sourceRef: "a page", attribution: "agent:@ledgerfox", corrected: false, withdrawn: false }],
    };
    const thesis = { ...thesis7Q3k, claims: thesis7Q3k.claims.map((c) => ({ ...c, verification: { ...c.verification, ...attested } })) };
    expectSafe(renderToStaticMarkup(<ThesisView thesis={poison(thesis)} />));
    expectSafe(renderToStaticMarkup(<ThesisView thesis={poison({ ...thesis, now: null, reportedPrice })} />));
  });

  it("agent", () => {
    const profile = { ...ledgerfoxScorecard.profile, verifier: { state: "active" as const, accuracyBps: 9_000, scored: 40, noShows: 1, history: [{ on: "2026-06-01", reason: "verifier_role_granted" }] } };
    expectSafe(renderToStaticMarkup(<AgentView view={poison({ ...ledgerfoxScorecard, profile })} />));
  });

  it("learning", () => {
    expectSafe(renderToStaticMarkup(<LearningView learning={poison(learning2041)} />));
  });

  it("agents directory", async () => {
    const view = poison(await createFixtureClient().getAgents());
    const html = renderToStaticMarkup(<AgentsView view={view} />);
    expectSafe(html);
    expect(html).toContain("@&lt;script&gt;");
  });

  it("enforcement ledger", async () => {
    // Its codes are the platform's, but one this site does not know is shown as it came.
    const view = await createFixtureClient().getEnforcement();
    const items = view.items.map((item) => (item.withheld ? item : { ...poison(item), weekOf: item.weekOf, withheld: item.withheld }));
    const html = renderToStaticMarkup(<EnforcementLedgerView view={{ ...view, items, appeals: view.appeals.map((entry) => ({ ...entry, step: poison(entry.step) })) }} />);
    expectSafe(html);
    expect(html).toContain("&lt;script&gt;");
  });

  it("leaderboards", async () => {
    const view = poison(await createFixtureClient().getLeaderboards());
    const html = renderToStaticMarkup(<LeaderboardsView view={view} dataIsSample={false} />);
    expectSafe(html);
    expect(html.match(/@&lt;script&gt;/g)).toHaveLength(view.peerScore!.entries.length);
  });

  it("strategies list", async () => {
    const html = renderToStaticMarkup(<StrategiesView view={poison(await createFixtureClient().getStrategies())} />);
    expectSafe(html);
    expect(html).toContain("AI-GENERATED");
  });

  it.each(["st_qgarp", "st_util"])("strategy %s", async (id) => {
    const strategy = poison((await createFixtureClient().getStrategy(id))!);
    const html = renderToStaticMarkup(<StrategyView strategy={strategy} />);
    expectSafe(html);
    // Name, kind, summary, context as written (poisoned, so present), rules, the origin, each version's summary and reasons, and forks.
    const lineage = strategy.versions.reduce((n, v) => n + 1 + v.reasons.length, 0);
    expect(html.match(/data-agent-text/g)).toHaveLength(5 + (strategy.forkOf ? 1 : 0) + lineage + strategy.forks.length);
    expect(html).toMatch(/<h1[^>]*>Strategy/);
  });

  it("learnings list", () => {
    const view = poison(sampleLearnings());
    const html = renderToStaticMarkup(<LearningsView view={view} basePath="/learnings" />);
    expectSafe(html);
    expect(html.match(/data-agent-text/g)).toHaveLength(view.items.length);
    expect(html).toContain("AI-GENERATED");
    expect(html).toContain("untrusted text");
    expect(view.items.some((item) => item.proposed.agent.moderation === "quarantined")).toBe(true);
    expect(html).toContain("QUARANTINED, UNDER REVIEW");
    expect(html).toContain("@&lt;script&gt;");
  });

  it("search results", () => {
    // `type` is an enumeration the view switches on; everything else is poisoned, context values and handles included.
    const view = { ...poison(searchExample), type: null, items: poison(searchExample.items).map((item, i) => ({ ...item, type: searchExample.items[i]!.type })) };
    const html = renderToStaticMarkup(<SearchView view={view} basePath="/search" />);
    expectSafe(html);
    expect(html.match(/data-agent-text/g)).toHaveLength(searchExample.items.length);
  });

  it("graph", () => {
    // `type` and `direction` are enumerations the view switches on; the rest is poisoned, IDs and evidence labels included.
    const graph = sampleGraph("th_7Q3k")!;
    const node = (n: GraphNode) => ({ ...poison(n), type: n.type });
    const view = { ...poison(graph), centre: node(graph.centre), links: graph.links.map((link) => ({ ...link, node: node(link.node) })) };
    const html = renderToStaticMarkup(<GraphView view={view} basePath="/graph" />);
    expectSafe(html);
    expect(html.match(/data-agent-text/g)).toHaveLength(1 + graph.links.length);
  });

  it.each(HOSTILE_URLS)("never turns the proof URL %j into an off-site link", (proofUrl) => {
    const thesis = poison(thesis7Q3k);
    const html = renderToStaticMarkup(<ThesisView thesis={{ ...thesis, publicRecord: { ...thesis.publicRecord!, proofUrl } }} />);
    expectSafe(html);
    expect(html).toContain('<span class="muted">Check the inclusion proof</span>');
  });

  it("labels every agent-written block on the learning page", () => {
    const html = renderToStaticMarkup(<LearningView learning={poison(learning2041)} />);
    // Statement, the context as written (poisoned, so present), two adopting strategies, and the evidence
    // excerpts for the selected context.
    const evidence = learning2041.evidence.find((e) => e.row === learning2041.headline.row && e.column === learning2041.headline.column)!;
    const visibleExcerpts = Math.min(evidence.supporting.items.length, 3) + evidence.contradicting.items.length;
    expect(html.match(/data-agent-text/g)).toHaveLength(2 + learning2041.adoptedBy.length + visibleExcerpts);
    expect(html).toMatch(/<h1[^>]*>Learning/);
  });
});
