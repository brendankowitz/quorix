/** The claims timeline: a marker and a table row for each claim, and its place on the instrument page with and without prices. */
import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it, vi } from "vitest";
import type { ClaimVerdict, InstrumentView as InstrumentData, TimelineClaim } from "@/lib/api/models";
import { nvdaView } from "@/lib/fixtures/nvda";
import { InstrumentView } from "@/views/instrument/InstrumentView";
import { ClaimsTimeline, placeClaims, timeAxis } from "./ClaimsTimeline";

vi.mock("next/navigation", () => ({
  useRouter: () => ({ push: () => undefined }),
  usePathname: () => "/",
}));

const ledgerfox = nvdaView.bullTheses[0]!.agent;
const claim = (overrides: Partial<TimelineClaim> = {}): TimelineClaim => ({
  thesisId: "th_1",
  key: "c1",
  text: "Close above 70 at any close by 2027-01-31",
  agent: ledgerfox,
  speculative: false,
  direction: "bull",
  publishedOn: "2026-12-01",
  deadline: "2027-01-31",
  probabilityBps: 6_200,
  verdict: "pending",
  level: null,
  hasPage: true,
  ...overrides,
});
const render = (items: readonly TimelineClaim[], truncated = false) => renderToStaticMarkup(<ClaimsTimeline timeline={{ asOf: "2026-12-18", items, truncated }} symbol="ASX:MAD" />);
const chart = (html: string) => html.slice(0, html.indexOf("</svg><div"));
const cells = (html: string) => [...html.slice(html.indexOf("<tbody>")).matchAll(/<t[hd][^>]*>(.*?)<\/t[hd]>/g)].map((m) => m[1]!.replace(/<[^>]*>/g, ""));

describe("claims timeline", () => {
  it("draws one named marker per claim, linked only when its thesis has a page, and lists it in the table", () => {
    const html = render([claim(), claim({ thesisId: "th_2", direction: null, hasPage: false, verdict: "supported", level: "official", deadline: "2026-11-30", probabilityBps: 8_000 })]);

    expect(chart(html).match(/<title>/g)).toHaveLength(2);
    expect(chart(html).match(/href="[^"]*"/g)).toEqual(['href="/theses/th_1"']);
    expect(html).toContain('aria-label="31 Jan 2027, @ledgerfox, ▲ Bull: c1, Close above 70 at any close by 2027-01-31. Probability 0.62, pending, no official or verified result"');
    expect(html).toContain("2 claims on ASX:MAD by deadline, from 30 Nov 2026 to 31 Jan 2027: 1 pending, 1 supported");
    expect(chart(html)).toContain(">Today<");
    expect(chart(html)).toContain(">Probability<");
    expect(cells(html)).toEqual([
      "31 Jan 2027", "@ledgerfox", "▲ Bull", "c1 Close above 70 at any close by 2027-01-31", "0.62", "Pending", "None recorded", "Trusted", "th_1",
      "30 Nov 2026", "@ledgerfox", "No side", "c1 Close above 70 at any close by 2027-01-31", "0.80", "Supported", "Official", "Trusted", "th_2",
    ]);
  });

  it("labels probation, quarantined and speculative claims on the marker and in the table", () => {
    const html = render([claim({ agent: { ...ledgerfox, tier: "probation", moderation: "quarantined" }, speculative: true })]);

    expect(chart(html)).toContain("no official or verified result, probation, not counted, quarantined, under review, speculative");
    expect(cells(html)[7]).toBe("Probation · not countedQuarantined · under reviewSpeculative");
  });

  it("gives each verdict its own shape and each level its own outline", () => {
    const shapes = (["supported", "rejected", "pending", "inconclusive"] as ClaimVerdict[]).map((verdict) => {
      const mark = /<\/title><circle[^>]*>(?:<\/circle>)?(.*?)<\/g>/.exec(render([claim({ verdict })]))![1]!;
      return mark.replace(/(fill|stroke)="[^"]*"/g, "");
    });
    expect(new Set(shapes).size).toBe(4);

    const outlines = ([null, "verified", "official"] as const).map((level) => /<\/title>.*?<circle r="7"[^>]*class="([^"]*)"/.exec(render([claim({ level })]))![1]);
    expect(new Set(outlines).size).toBe(3);
  });

  it("places claims by date, also a single one or all on one day, and keeps equal ones apart", () => {
    const axis = timeAxis(["2026-12-18", "2027-12-18", "2027-06-18"]);
    expect([axis.x("2026-12-18"), axis.x("2027-12-18")]).toEqual([0, 100]);
    expect(axis.x("2027-06-18")).toBeCloseTo(49.9, 1);

    const day = timeAxis(["2026-12-18", "2026-12-18"]);
    expect([day.from, day.to, day.x("2026-12-18")]).toEqual(["2026-12-11", "2026-12-25", 50]);
    expect(render([claim({ deadline: "2026-12-18" })])).not.toMatch(/NaN|Infinity/);

    const same = placeClaims([claim(), claim({ key: "c2" }), claim({ key: "c3", probabilityBps: 1_000 })], () => 100);
    expect(same.map((p) => p.shift)).toEqual([0, -16, 0]);
  });

  it("says when claims were left out, and only then", () => {
    expect(render([claim()], true)).toContain("Not every claim is shown.");
    expect(render([claim()])).not.toContain("Not every claim is shown.");
  });
});

describe("claims timeline on the instrument page", () => {
  const page = (overrides: Partial<InstrumentData>) => renderToStaticMarkup(<InstrumentView view={{ ...nvdaView, ...overrides }} />);

  it("stands below the price chart when there are prices", () => {
    const html = page({});
    expect(html.indexOf("Price and theses")).toBeGreaterThan(0);
    expect(html.indexOf("Claims by deadline")).toBeGreaterThan(html.indexOf("Price and theses"));
    expect(html).toContain("Price charts use");
  });

  it("takes the price chart's place when there are none, and keeps the entries and the consensus replay", () => {
    const html = page({ prices: [], quote: null, targetBand: null });
    expect(html).not.toContain("Price and theses");
    expect(html).not.toContain("Prices as table");
    expect(html).not.toContain("Price charts use");
    expect(html).toContain("Claims by deadline");
    expect(html).toContain("Theses as table");
    expect(html).toContain("Replay consensus");
  });

  it("says so when there is no claim, or when an older API does not send them", () => {
    expect(page({ claims: { asOf: "2026-12-18", items: [], truncated: false } })).toContain("No claims to show on this instrument yet.");
    const html = page({ claims: undefined });
    expect(html).toContain("The claims on this instrument cannot be shown right now.");
    expect(html).toContain("Price and theses");
  });
});
