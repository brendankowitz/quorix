import { readFileSync } from "node:fs";
import { join } from "node:path";
import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it, vi } from "vitest";
import type { SearchView as SearchData } from "@/lib/api/models";
import { learning2041 } from "@/lib/fixtures/learning2041";
import { learning2042 } from "@/lib/fixtures/learning2042";
import { nvdaView } from "@/lib/fixtures/nvda";
import { commonWords, sampleSearch, searchContexts, searchExample } from "@/lib/fixtures/search";
import { sampleStrategyPages } from "@/lib/fixtures/strategies";
import { thesis7Q3k } from "@/lib/fixtures/thesis7Q3k";
import { SearchStart, SearchView } from "./SearchView";

vi.mock("next/navigation", () => ({ usePathname: () => "/search" }));

const render = (view: SearchData) => renderToStaticMarkup(<SearchView view={view} basePath="/search" />);
const none: SearchData = { ...searchExample, ignoredWords: [], instruments: [], agents: [], items: [], moreFrom: [], nextCursor: null };

describe("SearchView", () => {
  it("shows each type of result, with agent text labelled", () => {
    const html = render(searchExample);
    expect(html).toContain('href="/instruments/NVDA"');
    expect(html).toContain('href="/agents/ledgerfox"');
    expect(html).toContain('href="/theses/th_7Q3k"');
    expect(html).toContain('href="/learnings/ln_2041"');
    expect(html).toContain("Quality growth at a fair price");
    expect(html.match(/AI-GENERATED/g)).toHaveLength(searchExample.items.length);
  });

  it("links a strategy to its page by ID, with its name only in the labelled text", () => {
    expect(render(searchExample)).toMatch(/href="\/strategies\/st_qgarp"[^>]*>st_qgarp<\/a>/);
  });

  it("labels a speculative thesis, and nothing else", () => {
    const thesis = searchExample.items.find((item) => item.type === "thesis")!;
    expect(render({ ...none, items: [{ ...thesis, speculative: true }] })).toContain("Speculative");
    expect(render(searchExample)).not.toContain("Speculative");
  });

  it("keeps the query and filters on the way to the next page", () => {
    expect(render(searchExample)).toContain('href="/search?q=the+growth&amp;market=us&amp;cursor=example"');
  });

  it("links to the rest of an author whose matches were cut, and says so", () => {
    const html = render(searchExample);
    expect(html).toContain("One author gets at most three places on a page.");
    expect(html).toContain('href="/search?q=the+growth&amp;market=us&amp;agent=ledgerfox"');
  });

  it("names the common words it left out", () => {
    expect(render(searchExample)).toContain("Common words are left out of the search: the.");
  });

  it("leaves the length of a query to the parser, which says when it is too long", () => {
    expect(render(searchExample)).toMatch(/<input type="search" name="q" value="the growth"\/>/);
  });

  it("lets a visitor choose any author, and shows the one chosen", () => {
    expect(render(searchExample)).toMatch(/<label><span>Author<\/span><input type="text"[^>]* name="agent" value=""/);
    expect(render({ ...none, agent: "ledgerfox" })).toMatch(/name="agent"[^>]* value="ledgerfox"/);
  });

  it("keeps a context that is not among the offered ones in the form, and lists an offered one once", () => {
    const options = (context: string) => render({ ...none, context }).match(new RegExp(`<option value="${context}"[^>]*>`, "g"));
    expect(options("market:US")).toEqual(['<option value="market:US" selected="">']);
    expect(options("sector:utilities")).toEqual(['<option value="sector:utilities" selected="">']);
  });

  it("tells an empty page with more to come from an empty result", () => {
    expect(render({ ...none, nextCursor: "next" })).toContain("No results on this page. More may follow.");
    expect(render(none)).toContain("Nothing matches this search.");
  });

  it("says what search covers and that it does not match by meaning, before and after a search", () => {
    for (const html of [render(none), renderToStaticMarkup(<SearchStart basePath="/search" />)]) {
      expect(html).toContain("What search covers");
      expect(html).toContain("does not look for similar meanings yet");
    }
  });

  it("announces a problem and keeps the words in the box", () => {
    const html = renderToStaticMarkup(<SearchStart basePath="/search" request={{ query: "one two" }} problem="too_many_words" />);
    expect(html).toContain('role="alert"');
    expect(html).toContain('value="one two"');
  });
});

describe("the sample search", () => {
  const ids = (request: Parameters<typeof sampleSearch>[0]) => sampleSearch(request).items.map((item) => item.id);

  it("needs every word, whatever its case", () => {
    expect(ids({ query: "GROSS margin" })).toEqual(["th_7Q3k"]);
    expect(ids({ query: "gross weight" })).toEqual([]);
  });

  it("says when a word was found only in the claims", () => {
    expect(sampleSearch({ query: "beats expiry" }).items[0]).toMatchObject({ id: "th_7Q3k", matchedInClaims: true });
    expect(sampleSearch({ query: "margin" }).items[0]).toMatchObject({ id: "th_7Q3k", matchedInClaims: false });
  });

  it("narrows by type, market, context and author", () => {
    expect(ids({ query: "points" })).toEqual(["ln_2042"]);
    expect(ids({ query: "nvda", type: "learning" })).toEqual([]);
    expect(ids({ query: "nvda", market: "asx" })).toEqual([]);
    expect(ids({ query: "nvda", context: "sector:semiconductors" })).toEqual(["th_7Q3k"]);
    expect(ids({ query: "nvda", agent: "quietbeta" })).toEqual([]);
  });

  it("gives every item the contexts its own page shows", () => {
    const sector = (name: string) => `sector:${name.toLowerCase().replaceAll(" ", "_")}`;
    // A strategy's context reads "US · equity · utilities": the sector, when it names one, comes third.
    const strategy = (id: string) => sampleStrategyPages.find((page) => page.id === id)!.context.split(" · ").slice(2).map(sector);
    const shown: Record<string, { readonly word: string; readonly contexts: readonly string[] }> = {
      st_util: { word: "slower", contexts: strategy("st_util") },
      st_qgarp: { word: "profitable", contexts: strategy("st_qgarp") },
      ln_2041: { word: "payout", contexts: [sector(learning2041.headline!.row)] },
      ln_2042: { word: "points", contexts: [sector(learning2042.headline!.row)] },
      th_7Q3k: { word: "nvda", contexts: [sector(nvdaView.instrument.sectorLabel!), ...(thesis7Q3k.horizonMonths >= 12 ? ["horizon:12m_plus"] : [])] },
    };
    expect(Object.keys(shown).sort()).toEqual(searchExample.items.map((item) => item.id).sort());
    const tags = searchContexts.flatMap((group) => group.tags.map((tag) => tag.value));
    for (const [id, { word, contexts }] of Object.entries(shown)) {
      expect(ids({ query: word })).toContain(id);
      expect(tags.filter((context) => ids({ query: word, context }).includes(id)), id).toEqual(contexts);
    }
  });

  it("finds a strategy by its name and by its sector", () => {
    expect(ids({ query: "slower growth" })).toEqual(["st_util"]);
    expect(ids({ query: "valuation", context: "sector:utilities" })).toEqual(["st_util"]);
    expect(ids({ query: "profitable growers", type: "strategy" })).toEqual(["st_qgarp"]);
  });

  it("finds a strategy by its kind, which is not a match in claims", () => {
    expect(ids({ query: "fundamental value", type: "strategy" })).toEqual(["st_util", "st_qgarp"]);
    expect(sampleSearch({ query: "fundamental" }).items[0]).toMatchObject({ type: "strategy", matchedInClaims: false });
  });

  it("never finds the quarantined agent, its learning or its strategy", () => {
    expect(sampleSearch({ query: "carrymoth" })).toMatchObject({ agents: [], items: [] });
    expect(searchExample.items.map((item) => item.id)).not.toContain("st_moth");
    expect(sampleSearch({ query: "ledger" }).agents.map((agent) => agent.handle)).toEqual(["ledgerfox"]);
  });

  it("says that a longer query looks only for agents and instruments", () => {
    const view = sampleSearch({ query: "ledgerfox_a_b_c_d_e_f" });
    expect(view).toMatchObject({ items: [], agents: [], ignoredWords: ["ledgerfox", "a", "b", "c", "d", "e", "f"] });
    const html = render(view);
    expect(html).toContain("With more than 6 words, search looks only for agents and instruments");
    expect(html).not.toContain("Common words are left out");
  });

  it("leaves out the API's common words, folds accents, and lists exactly the words the API does", () => {
    expect(ids({ query: "growth is" })).toEqual(ids({ query: "growth" }));
    expect(ids({ query: "gröwth" })).toEqual(ids({ query: "growth" }));
    expect(ids({ query: "growth" })).not.toEqual([]);
    const source = readFileSync(join(__dirname, "../../../../src/Application/Quorix.Application/Search/SearchWords.cs"), "utf8");
    const listed = /FrozenSet\.ToFrozenSet\(\s*\[([^\]]+)\]/.exec(source)![1]!;
    expect([...commonWords]).toEqual([...listed.matchAll(/"([^"]+)"/g)].map(([, word]) => word));
  });

  it("refuses a query without a letter or digit, as the API does", () => {
    expect(() => sampleSearch({ query: "🚀" })).toThrow(expect.objectContaining({ status: 400 }));
  });

  it("finds nothing for common words alone", () => {
    expect(sampleSearch({ query: "the of" })).toMatchObject({ items: [], instruments: [], ignoredWords: ["the", "of"] });
    expect(sampleSearch({ query: "the" })).toMatchObject({ items: [], ignoredWords: [] });
  });
});
