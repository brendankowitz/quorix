/**
 * The thesis page's verification column (Amendment A1, section 12): each claim shows how far its outcome is
 * confirmed, with the data source's attribution beside an official value.
 */
import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it, vi } from "vitest";
import type { ClaimVerification } from "@/lib/api/models";
import { thesis7Q3k } from "@/lib/fixtures/thesis7Q3k";
import { KillVerdictChip, VerificationChip, verificationDetail } from "@/components/ui/status";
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
  observedValue: null,
  observedOn: null,
  sourceRef: null,
  attribution: null,
};

const official: ClaimVerification = {
  level: "official",
  method: "resolver",
  expected: "official",
  label: "Official \u00B7 EDGAR",
  awaiting: false,
  observedValue: "47941000000",
  observedOn: "2025-12-31",
  sourceRef: "EDGAR 0001628280-26-010047 us-gaap:Revenues 10-K fiscal year ended 2025-12-31",
  attribution: "Source: SEC EDGAR (XBRL company facts).",
};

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
});

describe("what a thesis is built on", () => {
  it("links a learning and not a strategy, which has no page on the site yet", () => {
    const thesis = { ...thesis7Q3k, builtOn: thesis7Q3k.builtOn.map((item) => ({ ...item, hasPage: true })) };
    const html = renderToStaticMarkup(<ThesisView thesis={thesis} />);
    expect(html).toContain('href="/learnings/ln_1877"');
    expect(html).toContain("Quality growth at a fair price");
    expect(html).not.toMatch(/<a [^>]*>(?:(?!<\/a>).)*Quality growth/);
  });
});
