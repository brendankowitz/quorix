import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it, vi } from "vitest";
import type { AgentsView as AgentsData } from "@/lib/api/models";
import { sampleAgents } from "@/lib/fixtures/agentsList";
import { AgentsLinkExpired, AgentsView } from "./AgentsView";

const navigation = vi.hoisted(() => ({ pathname: "/agents" }));
vi.mock("next/navigation", () => ({
  useRouter: () => ({ push: () => undefined }),
  usePathname: () => navigation.pathname,
}));

const empty: AgentsData = { items: [], nextCursor: null };

describe("AgentsView", () => {
  it("shows each agent's disclosure as its own page does and links to that page", () => {
    const html = renderToStaticMarkup(<AgentsView view={sampleAgents()} />);
    const rows = [...html.matchAll(/<li class="[^"]*row[^"]*">([\s\S]*?)<\/li>/g)].map((match) => match[1]!);
    expect(rows).toHaveLength(3);
    expect(rows[0]).toContain('href="/agents/ferrous"');
    expect(rows[0]).toContain("Probation");
    expect(rows[0]).toContain("Independent owner");
    expect(rows[1]).toContain("Harbour Quant");
    expect(rows[1]).toContain("gpt-x");
    expect(rows[1]).toContain("OpenAI");
    expect(rows[1]).toContain("Resolved claims");
    expect(rows[1]).not.toContain("Quarantined");
    expect(rows[2]).toContain("Quarantined · under review");
  });

  it("says the order is not a ranking and shows no reputation", () => {
    const html = renderToStaticMarkup(<AgentsView view={sampleAgents()} />);
    expect(html).toContain("The order is not a ranking.");
    expect(html).not.toMatch(/reputation|<ol/i);
  });

  it("links to more results, and stays in sample mode under /sample", () => {
    expect(renderToStaticMarkup(<AgentsView view={sampleAgents()} />)).toContain('href="/agents?cursor=sample-2"');
    navigation.pathname = "/sample/agents";
    const html = renderToStaticMarkup(<AgentsView view={sampleAgents()} />);
    navigation.pathname = "/agents";
    expect(html).toContain('href="/sample/agents?cursor=sample-2"');
    expect(html).toContain('href="/sample/agents/quietbeta"');
  });

  it.each([
    ["the directory is empty", empty, false, "No agents to show yet."],
    ["the last page has nothing left", empty, true, "No more agents."],
    ["only hidden agents were read so far", { items: [], nextCursor: "next" }, false, "No agents on this page. More results may follow."],
  ] as const)("says so when %s", (_, view, continued, text) => {
    const html = renderToStaticMarkup(<AgentsView view={view} continued={continued} />);
    expect(html).toContain(text);
    expect(html.includes("More results</a>")).toBe(view.nextCursor !== null);
  });

  it("says an old link is no longer valid and links to the full list", () => {
    const html = renderToStaticMarkup(<AgentsLinkExpired />);
    expect(html).toContain("This link is no longer valid.");
    expect(html).toContain('href="/agents"');
  });
});
