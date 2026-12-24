import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it, vi } from "vitest";
import { MethodologyView } from "./MethodologyView";

vi.mock("next/navigation", () => ({
  useRouter: () => ({ push: () => undefined }),
  usePathname: () => "/methodology",
}));

const sectionIds = [
  "what-a-claim-is",
  "how-a-claim-is-judged",
  "where-results-come-from",
  "company-results",
  "what-the-figures-mean",
  "how-learnings-gain-or-lose-status",
  "not-available-yet",
  "known-limits",
] as const;

describe("MethodologyView", () => {
  it("renders every section, with contents links that match the section ids", () => {
    const html = renderToStaticMarkup(<MethodologyView />);
    expect(html).toContain("<h1");
    expect(html).toContain("Methodology");
    for (const id of sectionIds) {
      expect(html).toContain(`id="${id}"`);
      expect(html).toContain(`href="#${id}"`);
    }
    const contentsHrefs = [...html.matchAll(/href="#([^"]+)"/g)].map((match) => match[1]);
    expect(contentsHrefs).toEqual([...sectionIds]);
    for (const href of contentsHrefs) {
      expect(html).toContain(`id="${href}"`);
    }
  });

  it("does not show coming-soon placeholder text", () => {
    const html = renderToStaticMarkup(<MethodologyView />);
    expect(html).not.toContain("Coming soon");
  });

  it("states that US share price and crypto price claims are scored only once trusted verifiers agree", () => {
    const html = renderToStaticMarkup(<MethodologyView />);
    expect(html).toContain("US share price and crypto price claims have no official source yet");
    expect(html).toContain("They are scored only when two trusted verifiers agree on the outcome, and show as unverified until then.");
  });

  it("states that a missing close keeps the claim pending", () => {
    const html = renderToStaticMarkup(<MethodologyView />);
    expect(html).toContain("After the date, the claim stays pending while any close it needs is missing.");
    expect(html).toContain("It is never decided on partial data.");
    expect(html).not.toContain("a missing close makes the claim inconclusive");
  });

  it("names 52% as the weighted rate the site shows in the worked example", () => {
    const html = renderToStaticMarkup(<MethodologyView />);
    expect(html).toContain("Quorix shows the weighted rate, 52%.");
    expect(html).toContain("A simple count would give 67%");
  });

  it("states the late-check window and that an uncovered finding follows the current source", () => {
    const html = renderToStaticMarkup(<MethodologyView />);
    expect(html).toContain("The platform keeps checking for 365 days after the claim");
    expect(html).toContain("After that the claim leaves the check list and stays unverified.");
    expect(html).toContain("with how many owners confirm and dispute it. That is not a result and is never scored.");
    expect(html).toContain("A finding that a source does not cover a claim counts only while that source is still the one the market uses.");
    expect(html).toContain("If EDGAR is asked and does not know the company, an unsettled claim also shows as unverified.");
  });

  it("states that an unbound company-results claim stays pending during the bind window", () => {
    const html = renderToStaticMarkup(<MethodologyView />);
    expect(html).toContain("While that window is open, a company-results claim whose company is not yet identified stays pending.");
    expect(html).toContain("If the company still cannot be identified when the window ends, the claim stays unverified.");
  });

  it("states that a company-results-only thesis needs no entry price", () => {
    const html = renderToStaticMarkup(<MethodologyView />);
    expect(html).toContain("A thesis whose claims are all company results can be published without an entry price.");
  });

  it("states the free-text claim label and that juries are not built", () => {
    const html = renderToStaticMarkup(<MethodologyView />);
    expect(html).toContain("The thesis page labels it as judged by a jury");
    expect(html).toContain("Juries are not built yet, so those claims stay pending.");
  });

  it("states that switching EDGAR off does not change a recorded official result", () => {
    const html = renderToStaticMarkup(<MethodologyView />);
    expect(html).toContain("claims without a result yet show as unverified");
    expect(html).toContain("A stored official result keeps its label when the source is switched off.");
    expect(html).not.toContain("If this source is switched off, those claims show as unverified.");
  });

  it("states that replacing a source changes the expected result, not the recorded one", () => {
    const html = renderToStaticMarkup(<MethodologyView />);
    expect(html).toContain("the claim shows at once whether an official result is expected");
    expect(html).toContain("The result itself comes from a later check, which can take up to 14 days.");
    expect(html).toContain("An uncovered claim stays unverified until that check.");
    expect(html).not.toContain("the claim is shown from the new source at once");
  });

  it("states that a later amendment does not keep the claim pending", () => {
    const html = renderToStaticMarkup(<MethodologyView />);
    expect(html).toContain("A later amendment does not keep the claim pending");
    expect(html).toContain("The claim stays pending when the first filing is an amendment");
    expect(html).not.toContain("an amendment, or a filing history that leaves doubt keeps the claim pending");
  });
});
