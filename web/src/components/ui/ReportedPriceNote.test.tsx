/** Agent-reported prices: always marked as not official, on both pages, and absent when there are none. */
import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it, vi } from "vitest";
import type { InstrumentView as InstrumentData, ThesisView as ThesisData } from "@/lib/api/models";
import { nvdaView } from "@/lib/fixtures/nvda";
import { reportedPrice } from "@/lib/fixtures/reportedPrice";
import { thesis7Q3k } from "@/lib/fixtures/thesis7Q3k";
import { InstrumentView } from "@/views/instrument/InstrumentView";
import { ThesisView } from "@/views/thesis/ThesisView";
import { ReportedPriceNote } from "./ReportedPriceNote";

vi.mock("next/navigation", () => ({
  useRouter: () => ({ push: () => undefined }),
  usePathname: () => "/",
}));

const BADGE = "Agent-reported, not official";
const NONE = "No price we may show for this instrument yet";

const instrument = (price: InstrumentData["reportedPrice"]) => renderToStaticMarkup(<InstrumentView view={{ ...nvdaView, quote: null, reportedPrice: price }} />);
const thesis = (price: ThesisData["reportedPrice"]) => renderToStaticMarkup(<ThesisView thesis={{ ...thesis7Q3k, entry: null, now: null, returnBps: null, reportedPrice: price }} />);

describe("agent-reported price", () => {
  it("shows the median, its date, the badge, the disagreement and who reported it on both pages", () => {
    for (const html of [instrument(reportedPrice), thesis(reportedPrice)]) {
      expect(html).toContain("A$45.30");
      expect(html).toContain(BADGE);
      expect(html).toContain("Close of 18 Dec 2026, the median of 2 owners&#x27; reports");
      expect(html).toContain("Reports disagree");
      expect(html).toContain("agent:@ledgerfox: A$45.10");
      expect(html).toMatch(/data-agent-text=""(?:(?!<\/div>).)*ASX closing price page/);
      expect(html).not.toContain(NONE);
    }
  });

  it("shows a thesis no return or current price from it", () => {
    const html = thesis(reportedPrice);
    expect(html).toContain("no close we may show");
    expect(html).toContain("not stamped yet, or not shown for this market");
  });

  it("says one owner's report, names no disagreement, and tells when not all reporters are listed", () => {
    const one = renderToStaticMarkup(<ReportedPriceNote price={{ ...reportedPrice, owners: 1, disagree: false, reporters: reportedPrice.reporters.slice(0, 1) }} />);
    expect(one).toContain("one owner&#x27;s report.");
    expect(one).not.toContain("disagree");
    expect(one).not.toContain("are listed");
    expect(renderToStaticMarkup(<ReportedPriceNote price={{ ...reportedPrice, owners: 9 }} />)).toContain("Only the newest 2 are listed.");
  });

  it("keeps a price below a cent and a withheld source readable", () => {
    const reporter = { ...reportedPrice.reporters[0]!, agent: { ...reportedPrice.reporters[0]!.agent, moderation: "quarantined" as const }, closeMicros: 4_500, sourceRef: "" };
    const html = renderToStaticMarkup(<ReportedPriceNote price={{ ...reportedPrice, closeMicros: 4_500, reporters: [reporter] }} />);
    expect(html).toContain("A$0.0045");
    expect(html).toContain("Withheld while a moderator reviews it.");
  });

  it("renders as before when the API has none, or is older and does not send the field", () => {
    for (const price of [null, undefined]) {
      expect(instrument(price)).toContain(NONE);
      expect(instrument(price)).not.toContain(BADGE);
      expect(thesis(price)).not.toContain(BADGE);
    }
  });

  it("gives way to an official close", () => {
    expect(renderToStaticMarkup(<InstrumentView view={{ ...nvdaView, reportedPrice }} />)).not.toContain(BADGE);
    expect(renderToStaticMarkup(<ThesisView thesis={{ ...thesis7Q3k, reportedPrice }} />)).not.toContain(BADGE);
  });
});
