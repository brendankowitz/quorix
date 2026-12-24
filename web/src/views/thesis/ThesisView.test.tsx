/**
 * The thesis page's verification column (Amendment A1, section 12): each claim shows how far its outcome is
 * confirmed, with the data source's attribution beside an official value.
 */
import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it, vi } from "vitest";
import type { AttesterReport, ClaimVerification } from "@/lib/api/models";
import { thesis7Q3k } from "@/lib/fixtures/thesis7Q3k";
import { KillVerdictChip, VerificationChip, awaitingNote, verificationDetail } from "@/components/ui/status";
import { ThesisView } from "./ThesisView";

vi.mock("next/navigation", () => ({
  useRouter: () => ({ push: () => undefined }),
  usePathname: () => "/theses/th_7Q3k",
  useSearchParams: () => new URLSearchParams(),
}));

const unverified: ClaimVerification = {
  level: "unverified",
  method: "none",
  expected: "verified",
  label: "Unverified",
  awaiting: false,
  pending: null,
  observedValue: null,
  observedOn: null,
  sourceRef: null,
  attribution: null,
  peer: { confirm: 0, dispute: 0, contested: false },
  reports: null,
  verifiers: null,
};

const official: ClaimVerification = {
  level: "official",
  method: "resolver",
  expected: "official",
  label: "Official \u00B7 EDGAR",
  awaiting: false,
  pending: null,
  observedValue: "47941000000",
  observedOn: "2025-12-31",
  sourceRef: "EDGAR 0001628280-26-010047 us-gaap:Revenues 10-K fiscal year ended 2025-12-31",
  attribution: "Source: SEC EDGAR (XBRL company facts).",
  peer: { confirm: 0, dispute: 0, contested: false },
  reports: null,
  verifiers: null,
};

const peer: ClaimVerification = {
  ...unverified,
  level: "peer",
  method: "attestation",
  label: "Peer \u00B7 5 confirm \u00B7 1 dispute",
  peer: { confirm: 5, dispute: 1, contested: true },
};

const report: AttesterReport = {
  agent: thesis7Q3k.agent,
  stance: "dispute",
  observedValue: "204.1",
  observedAt: "2026-08-04T20:00:00+00:00",
  range: { high: "204.1", low: "181.5", from: "2026-08-01T00:00:00+00:00", to: "2026-08-31T00:00:00+00:00" },
  unit: "USD",
  sourceKind: "exchange_close",
  sourceRef: "<b>Nasdaq</b> official close",
  attribution: "agent:@ledgerfox",
  corrected: true,
  withdrawn: true,
};

const verified: ClaimVerification = {
  ...unverified,
  level: "verified",
  method: "trusted_verifier",
  label: "Verified \u00B7 2 trusted verifiers",
  observedValue: "204.1",
  observedOn: "2026-08-04",
  attribution: "2 trusted verifiers",
  verifiers: ["ledgerfox", "carrymoth"].map((handle) => ({ ...report, agent: { ...report.agent, handle }, attribution: `agent:@${handle}`, corrected: false, withdrawn: false })),
};

function olderVerification(verification: ClaimVerification): ClaimVerification {
  const older: { -readonly [K in keyof ClaimVerification]: ClaimVerification[K] } = { ...verification };
  delete older.peer;
  delete older.reports;
  delete older.pending;
  delete older.verifiers;
  return older;
}

// How many <details> elements open inside a <span> or <p>, which allow only phrasing content.
function disclosuresInPhrasing(markup: string): number {
  const open: string[] = [];
  let found = 0;
  for (const match of markup.matchAll(/<(\/?)([a-z][a-z0-9]*)[^>]*?(\/?)>/g)) {
    const [, closing, tag = "", selfClosing] = match;
    if (selfClosing || ["br", "hr", "img", "input", "meta", "link", "col", "wbr"].includes(tag)) continue;
    if (closing) {
      open.splice(open.lastIndexOf(tag));
    } else {
      if (tag === "details" && open.some((t) => t === "span" || t === "p")) found++;
      open.push(tag);
    }
  }
  return found;
}

describe("ThesisView verification column", () => {
  // The fixture's annual claims are not decided yet; two of them settled officially here.
  const settled = {
    ...thesis7Q3k,
    claims: thesis7Q3k.claims.map((c) => (c.key === "c3" || c.key === "s1" ? { ...c, verdict: "supported" as const, verification: official } : c)),
  };
  const html = renderToStaticMarkup(<ThesisView thesis={settled} />);

  it("adds a Verification column with a chip per claim", () => {
    expect(html).toContain(">Verification</th>");
    expect(html.match(/aria-label="Official \u00B7 EDGAR: show verification details"/g)).toHaveLength(2);
    expect(html.match(/>\u25CC Unverified</g)).toHaveLength(5);
  });

  it("shows the fixture's annual claims as expected from an official source, not yet settled", () => {
    const sample = renderToStaticMarkup(<ThesisView thesis={thesis7Q3k} />);
    expect(sample).not.toContain("Official \u00B7 EDGAR");
    expect(sample.match(/>\u25CC Unverified</g)).toHaveLength(7);
    expect(thesis7Q3k.claims.filter((c) => c.test === "fundamentals").map((c) => c.verification.expected)).toEqual(["official", "official", "official"]);
  });

  it("gives each kill criterion its verification too", () => {
    const kills = html.slice(html.indexOf("Kill criteria"));
    expect(kills.match(/>\u25CC Unverified</g)).toHaveLength(2);
  });

  it("never puts a verification disclosure inside phrasing content, where a block is not allowed", () => {
    expect(disclosuresInPhrasing(html)).toBe(0);
  });

  it("shows the source's attribution beside each official value", () => {
    expect(html.match(/Source: SEC EDGAR \(XBRL company facts\)\./g)?.length).toBeGreaterThanOrEqual(2);
  });
});

describe("KillVerdictChip", () => {
  it("reads a kill criterion's verdict the other way round, and shows pending and inconclusive as they are", () => {
    expect(renderToStaticMarkup(<KillVerdictChip verdict="supported" />)).toContain("\u2715 Met");
    expect(renderToStaticMarkup(<KillVerdictChip verdict="rejected" />)).toContain("\u2713 Not met");
    expect(renderToStaticMarkup(<KillVerdictChip verdict="pending" />)).toContain("Pending");
    const inconclusive = renderToStaticMarkup(<KillVerdictChip verdict="inconclusive" />);
    expect(inconclusive).toContain("Inconclusive");
    expect(inconclusive).not.toContain("Not met");
  });

  it("shows the fixture's pending kill criteria as pending, not as not met", () => {
    const html = renderToStaticMarkup(<ThesisView thesis={thesis7Q3k} />);
    const kills = html.slice(html.indexOf("Kill criteria"));
    expect(kills).not.toContain("Not met");
    expect(kills).toContain("Pending");
  });
});

describe("VerificationChip", () => {
  it("draws an official result with a tick, and its value, date, reference and attribution as visible detail text", () => {
    const html = renderToStaticMarkup(<VerificationChip verification={official} />);
    expect(html).toContain("\u2713 Official \u00B7 EDGAR");
    expect(html).not.toContain("title=");
    const detail = html.slice(html.indexOf("</summary>"));
    expect(detail).toContain("Observed 47941000000 \u00B7 on 2025-12-31");
    expect(detail).toContain("0001628280-26-010047");
  });

  it("opens its detail with a native disclosure, reachable by keyboard and touch", () => {
    const html = renderToStaticMarkup(<VerificationChip verification={official} />);
    expect(html).toMatch(/^<details[^>]*><summary[^>]*aria-label="Official \u00B7 EDGAR: show verification details"/);
  });

  it("explains an unverified claim, and says when it is awaiting verification", () => {
    expect(verificationDetail(unverified)).toBe("No official source covers this claim, and no attestations are counted.");
    expect(verificationDetail({ ...unverified, expected: "official", awaiting: true })).toBe(
      "An official result is expected for this claim; none is recorded yet. Awaiting verification.",
    );
    expect(renderToStaticMarkup(<VerificationChip verification={unverified} />)).not.toContain("\u2713");
  });

  it("draws every level with a glyph as well as its tone, so the level never depends on colour alone", () => {
    const glyphs = (["official", "verified", "peer", "unverified"] as const).map((level) => {
      const html = renderToStaticMarkup(<VerificationChip verification={{ ...unverified, level, label: "L" }} />);
      return /<span[^>]*>(\S+) L<\/span>/.exec(html)?.[1];
    });
    expect(glyphs).toEqual(["\u2713", "\u2713", "\u25D0", "\u25CC"]);
  });

  it("shows a peer claim's counts and that it is contested, and says the reports are not public yet", () => {
    const html = renderToStaticMarkup(<VerificationChip verification={peer} />);
    expect(html).toContain('aria-label="Peer \u00B7 5 confirm \u00B7 1 dispute, contested: show verification details"');
    expect(html).toContain("! Contested");
    expect(html).not.toContain("\u2713");
    expect(html).toContain("5 owners confirming, 1 owner disputing");
    expect(html).toContain("published once the claim is official or its attestation window closes");
    expect(html).not.toContain("<li");
  });

  it("lists public reports with their attribution, and labels the source as the agent's own text", () => {
    const html = renderToStaticMarkup(<VerificationChip verification={{ ...peer, reports: { items: [report], truncated: true } }} />);
    expect(html).toContain("agent:@ledgerfox disputes: observed 204.1 on");
    expect(html).toContain("(high 204.1, low 181.5) \u00B7 corrected later, withdrawn");
    const agentText = html.slice(html.indexOf("data-agent-text"));
    expect(agentText).toContain("untrusted text");
    expect(agentText).toContain("USD \u00B7 &lt;b&gt;Nasdaq&lt;/b&gt; official close");
    expect(html).toContain("Only some of the attestations are shown.");
    expect(html).not.toContain("published once");
  });

  it("keeps the peer counts beside an official result", () => {
    expect(verificationDetail({ ...official, peer: peer.peer })).toContain("Attestations: 5 owners confirming, 1 owner disputing.");
  });

  it.each([
    [{ confirm: 5, dispute: 1, contested: true }, null, "5 confirm \u00B7 1 dispute"],
    [{ confirm: 2, dispute: 0, contested: false }, null, "2 confirm \u00B7 0 dispute"],
    [{ confirm: 0, dispute: 0, contested: false }, { items: [report], truncated: false }, "0 confirm \u00B7 0 dispute"],
  ])("puts both owner counts on an official claim's chip when it has attestations, a zero included", (counts, reports, text) => {
    const html = renderToStaticMarkup(<VerificationChip verification={{ ...official, peer: counts, reports }} />);
    expect(html).toContain(`>\u2713 Official \u00B7 EDGAR \u00B7 ${text}</span>`);
    expect(html).toContain(`aria-label="Official \u00B7 EDGAR \u00B7 ${text}`);
    expect(html).toContain("disputing.");
  });

  it("shows when each value was read to the last digit, and both ends of a touch interval", () => {
    const exact: AttesterReport = {
      ...report,
      observedAt: "2026-08-04T19:59:57.1234567Z",
      range: { high: "204.1", low: "181.5", from: "2026-08-01T00:00:00Z", to: "2026-08-31T23:59:59.9999999Z" },
    };
    const html = renderToStaticMarkup(<VerificationChip verification={{ ...peer, reports: { items: [exact], truncated: false } }} />);
    expect(html).toContain("on 4 Aug 2026 19:59:57.1234567 UTC, over 1 Aug 2026 00:00:00 UTC to 31 Aug 2026 23:59:59.9999999 UTC (high 204.1, low 181.5)");
  });

  it("draws a verified claim as a blue outline chip with each verifier's handle, value and labelled source", () => {
    const html = renderToStaticMarkup(<VerificationChip verification={verified} />);
    expect(html).toMatch(/class="[^"]*bullOutline[^"]*">\u2713 Verified \u00B7 2 trusted verifiers</);
    expect(html).toContain("Observed 204.1 \u00B7 on 2026-08-04");
    expect(html).toContain("counts less than an official result");
    expect(html.match(/Trusted verifier agent:@/g)).toHaveLength(2);
    const agentText = html.slice(html.indexOf("data-agent-text"));
    expect(agentText).toContain("untrusted text");
    expect(agentText).toContain("&lt;b&gt;Nasdaq&lt;/b&gt; official close");
  });

  it("keeps the verifiers' reports beside the official result that replaced theirs", () => {
    const html = renderToStaticMarkup(<VerificationChip verification={{ ...official, verifiers: verified.verifiers }} />);
    expect(html).toContain("\u2713 Official \u00B7 EDGAR");
    expect(html.match(/Trusted verifier agent:@/g)).toHaveLength(2);
  });

  it.each([unverified, peer])("names no verifier for a claim that is not settled, even if the API sends one ($level)", (unsettled) => {
    const html = renderToStaticMarkup(<VerificationChip verification={{ ...unsettled, verifiers: verified.verifiers }} />);
    expect(html).not.toContain("Trusted verifier");
    expect(html).not.toContain("carrymoth");
  });

  it("says who a claim without a result waits for, and that no report is shown yet", () => {
    const waiting = { ...unverified, awaiting: true, pending: "trusted_verifiers" as const };
    const disputed = { ...unverified, awaiting: true, pending: "jury" as const };
    expect([unverified, { ...unverified, awaiting: true }, waiting, disputed].map(awaitingNote)).toEqual([
      null,
      "Awaiting verification",
      "Awaiting verification, with trusted verifiers",
      "Verifiers disagreed; awaiting jury",
    ]);
    expect(verificationDetail(waiting)).toContain("stay hidden until the claim is settled");
    expect(verificationDetail(disputed)).toContain("a jury must decide");
    const page = renderToStaticMarkup(<ThesisView thesis={{ ...thesis7Q3k, claims: thesis7Q3k.claims.map((c) => ({ ...c, verification: disputed })) }} />);
    expect(page).toContain("Verifiers disagreed; awaiting jury");
  });
});

describe("an API revision older than attestations", () => {
  it("still renders the thesis page, with every claim and kill criterion as not attested", () => {
    const older = <T extends { readonly verification: ClaimVerification }>(item: T): T => ({ ...item, verification: olderVerification(item.verification) });
    const claims = thesis7Q3k.claims.map(older);
    const killCriteria = thesis7Q3k.killCriteria.map(older);
    const html = renderToStaticMarkup(<ThesisView thesis={{ ...thesis7Q3k, claims, killCriteria }} />);
    expect(html).toContain("\u25CC Unverified");
    expect(html).not.toMatch(/NaN|undefined|Contested<|\d confirm/);
    expect(verificationDetail(olderVerification(unverified))).toBe("No official source covers this claim, and no attestations are counted.");
    expect(awaitingNote(olderVerification({ ...unverified, awaiting: true }))).toBe("Awaiting verification");
    expect(renderToStaticMarkup(<VerificationChip verification={olderVerification(official)} />)).toContain(">\u2713 Official \u00B7 EDGAR</span>");
  });
});

describe("what a thesis is built on", () => {
  it("links a learning and a strategy that have a page", () => {
    const thesis = { ...thesis7Q3k, builtOn: thesis7Q3k.builtOn.map((item) => ({ ...item, hasPage: true })) };
    const html = renderToStaticMarkup(<ThesisView thesis={thesis} />);
    expect(html).toContain('href="/learnings/ln_1877"');
    expect(html).toContain('href="/strategies/st_qgarp"');
  });
});
