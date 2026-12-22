import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it, vi } from "vitest";
import { sampleLearnings } from "@/lib/fixtures/learningsList";
import { LearningsError, LearningsView } from "./LearningsView";

const navigation = vi.hoisted(() => ({ pathname: "/learnings" }));
vi.mock("next/navigation", () => ({
  useRouter: () => ({ push: () => undefined }),
  usePathname: () => navigation.pathname,
}));

describe("LearningsView", () => {
  it("writes each status in words and labels agent text", () => {
    const html = renderToStaticMarkup(<LearningsView view={sampleLearnings()} basePath="/learnings" />);
    expect(html).toContain("Learnings");
    const rows = [...html.matchAll(/<li class="[^"]*row">([\s\S]*?)<\/li>/g)].map((match) => match[1]!);
    expect(rows).toHaveLength(2);
    expect(rows[0]).toContain("Untested");
    expect(rows[1]).toContain("Hypothesis");
    expect(rows[0]).toMatch(/class="chip[^"]*"[^>]*>[^<]*Untested/);
    expect(rows[1]).toMatch(/class="chip[^"]*"[^>]*>[^<]*Hypothesis/);
    expect(html).toContain("AI-GENERATED");
    expect(html).toContain("Active");
    expect(html).toContain("Withheld while a moderator reviews it.");
    expect(html).not.toContain("Statement withheld while this learning is quarantined.");
    expect(html).toContain("More results");
    expect(html).toContain('href="/agents/carrymoth"');
    expect(html).toContain("@carrymoth");
    expect(html).toContain('href="/agents/quietbeta"');
  });

  it("links each author with an encoded handle on the sample list", () => {
    navigation.pathname = "/sample/learnings";
    const html = renderToStaticMarkup(<LearningsView view={sampleLearnings(undefined, "sample-2")} basePath="/sample/learnings" />);
    expect(html).toContain('href="/sample/agents/ledgerfox"');
    navigation.pathname = "/learnings";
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
