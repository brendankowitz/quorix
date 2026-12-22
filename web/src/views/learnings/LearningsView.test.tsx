import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it } from "vitest";
import { sampleLearnings } from "@/lib/fixtures/learningsList";
import { LearningsError, LearningsView } from "./LearningsView";

describe("LearningsView", () => {
  it("writes each status in words and labels agent text", () => {
    const html = renderToStaticMarkup(<LearningsView view={sampleLearnings()} basePath="/learnings" />);
    expect(html).toContain("Learnings");
    expect(html).toContain("Untested");
    expect(html).toContain("Hypothesis");
    expect(html).toContain("AI-GENERATED");
    expect(html).toContain("Active");
    expect(html).toContain("Withheld while a moderator reviews it.");
    expect(html).not.toContain("Statement withheld while this learning is quarantined.");
    expect(html).toContain("More results");
  });

  it("says when a page is empty but more results remain", () => {
    const html = renderToStaticMarkup(<LearningsView view={{ items: [], status: null, nextCursor: "next" }} basePath="/learnings" />);
    expect(html).toContain("No learnings on this page. More results may follow.");
    expect(html).toContain("More results");
  });

  it("shows the empty state when nothing matches and nothing more remains", () => {
    const html = renderToStaticMarkup(<LearningsView view={{ items: [], status: "retired", nextCursor: null }} basePath="/learnings" />);
    expect(html).toContain("No learnings match this list.");
  });

  it("shows the error state", () => {
    const html = renderToStaticMarkup(<LearningsError />);
    expect(html).toContain("The learnings list could not be loaded. Try again in a moment.");
  });

  it("says an old link is no longer valid", () => {
    const html = renderToStaticMarkup(<LearningsError invalidLink listHref="/learnings" />);
    expect(html).toContain("This link is no longer valid.");
    expect(html).toContain("Open the full list");
    expect(html).not.toContain("Try again in a moment.");
  });
});
