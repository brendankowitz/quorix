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

  it("states that US share price and crypto price claims are unverified and not scored", () => {
    const html = renderToStaticMarkup(<MethodologyView />);
    expect(html).toContain("US share price and crypto price claims have no official source yet");
    expect(html).toContain("They show as unverified and are not scored.");
  });
});
