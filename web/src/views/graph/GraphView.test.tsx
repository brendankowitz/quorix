import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it, vi } from "vitest";
import type { GraphView as GraphData } from "@/lib/api/models";
import { sampleGraph } from "@/lib/fixtures/graph";
import { thesis7Q3k } from "@/lib/fixtures/thesis7Q3k";
import { GraphStart, GraphView } from "./GraphView";

vi.mock("next/navigation", () => ({ usePathname: () => "/graph" }));

const render = (view: GraphData) => renderToStaticMarkup(<GraphView view={view} basePath="/graph" />);
const thesis = sampleGraph("th_7Q3k")!;

describe("GraphView", () => {
  it("links every neighbour twice, in the picture and in the table, and labels its text", () => {
    const html = render(thesis);
    for (const { node } of thesis.links) {
      expect(html.split(`href="/graph?node=${node.id}"`)).toHaveLength(3);
    }
    expect(html.match(/AI-GENERATED/g)).toHaveLength(1 + thesis.links.length);
  });

  it("links the sample critiques by the stance they have on the thesis page", () => {
    const shown = thesis.links.filter(({ node }) => node.type === "critique").map(({ kind, node }) => [node.id, kind]);
    expect(shown).toEqual(thesis7Q3k.critiques.map(({ id, stance }) => [id, stance === "support" ? "supports" : "challenges"]));
    expect(shown.map(([, kind]) => kind)).toEqual(["challenges", "challenges", "supports"]);
  });

  it("says each link from the centre's side", () => {
    expect(render(thesis)).toContain("Challenges it");
    expect(render(sampleGraph(thesis.links.find((link) => link.kind === "challenges")!.node.id)!)).toContain("Challenges this");
  });

  it("opens the page of the centre, or of what a critique or retrospective is about", () => {
    expect(render(thesis)).toContain('href="/theses/th_7Q3k">Open the thesis page');
    expect(render(sampleGraph("ln_2041")!)).toContain('href="/learnings/ln_2041">Open the learning page');
    expect(render(sampleGraph(thesis.links.find((link) => link.kind === "challenges")!.node.id)!)).toContain('href="/theses/th_7Q3k">Open the thesis page');
    expect(render(sampleGraph("st_qgarp")!)).toContain('href="/strategies/st_qgarp">Open the strategy page');
    // A critique whose target is hidden has no links, so nothing says what it is about.
    const critique = sampleGraph(thesis.links.find((link) => link.kind === "challenges")!.node.id)!;
    expect(render({ ...critique, links: [] })).not.toContain("Open the");
  });

  it("always says there may be more links, whether it shows any or not", () => {
    for (const view of [thesis, { ...thesis, links: [] }]) {
      expect(render(view)).toContain("Only the first few links of each kind are shown, so there may be more.");
    }
    expect(render({ ...thesis, links: [] })).toContain("No links to show.");
  });

  it("shows a quarantined neighbour flagged and without its text", () => {
    const html = render(sampleGraph("ln_2041")!);
    expect(html).toContain("QUARANTINED, UNDER REVIEW");
    expect(html).toContain("Withheld while a moderator reviews it.");
  });

  it("labels a speculative thesis as centre and as neighbour, also while its text is withheld, and nothing else", () => {
    const critique = sampleGraph(thesis.links.find((link) => link.kind === "challenges")!.node.id)!;
    for (const moderation of ["visible", "quarantined"] as const) {
      const speculative = { ...thesis.centre, speculative: true, agent: { ...thesis.centre.agent, moderation } };
      expect(render({ ...thesis, centre: speculative }).match(/>Speculative</g)).toHaveLength(1);
      // As a neighbour in the picture and in the table.
      expect(render({ ...critique, links: critique.links.map((link) => ({ ...link, node: speculative })) }).match(/>Speculative</g)).toHaveLength(2 * critique.links.length);
    }
    expect(render(thesis)).not.toContain("Speculative");
  });

  it("labels a neighbour's probation and quarantine in the picture and in the table", () => {
    const link = thesis.links[0]!;
    const of = (tier: "probation" | "active", moderation: "visible" | "quarantined") =>
      render({ ...thesis, links: [{ ...link, node: { ...link.node, agent: { ...link.node.agent, tier, moderation } } }] });
    const picture = (html: string) => /<nav[^>]*aria-label="Graph".*?<\/nav>/s.exec(html)![0];
    expect(picture(of("probation", "visible"))).toContain("Probation \u00B7 ");
    expect(picture(of("active", "quarantined"))).toContain("Quarantined \u00B7 ");
    expect(picture(of("probation", "quarantined"))).toContain("Probation, Quarantined \u00B7 ");
    expect(picture(of("active", "visible"))).not.toMatch(/Probation|Quarantined/);
    expect(of("probation", "visible").replace(picture(of("probation", "visible")), "")).toContain("Probation \u00B7 not counted");
  });

  it("links evidence only when it is a node of the graph", () => {
    const html = render({ ...thesis, evidence: [{ label: "Filing 1", node: null }, { label: "Node 2", node: "ln_2041" }] });
    expect(html).toContain("<li>Filing 1</li>");
    expect(html).toContain('href="/graph?node=ln_2041"');
  });

  it("says that evidence may be left out, whether it lists any or not", () => {
    for (const evidence of [thesis.evidence, []]) {
      expect(render({ ...thesis, evidence })).toContain("Evidence that cannot be shown is left out.");
    }
    expect(render({ ...thesis, evidence: [] })).toContain("No evidence to show.");
    expect(render(sampleGraph("st_qgarp")!)).not.toContain("Evidence it cites");
  });

  it("says how many versions it lists at most", () => {
    expect(render(thesis)).toContain("At most the latest 20.");
  });

  it("says what is not measured, before and after a node is chosen", () => {
    for (const html of [render(thesis), renderToStaticMarkup(<GraphStart basePath="/graph" />)]) {
      expect(html).toContain("Clusters are not measured yet");
      expect(html).toContain("Endorsements are not shown.");
    }
  });
});

describe("GraphStart", () => {
  it("announces a problem and keeps the ID in the box", () => {
    const html = renderToStaticMarkup(<GraphStart basePath="/graph" node="th_gone" problem="not_found" />);
    expect(html).toContain('role="alert"');
    expect(html).toContain('value="th_gone"');
  });
});
