import type { Route } from "next";
import { PageShell } from "@/components/layout/PageShell";
import { SampleDataNote } from "@/components/ui/SampleDataNote";
import { SiteLink } from "@/components/navigation/SiteLink";
import { AgentText } from "@/components/ui/AgentText";
import { Chip } from "@/components/ui/Chip";
import { SpeculativeChip, TierChip } from "@/components/ui/status";
import type { SearchContextGroup, SearchItem, SearchRequest, SearchType, SearchView as SearchData } from "@/lib/api/models";
import { MAX_QUERY_LENGTH, MAX_QUERY_WORDS, searchMarkets, searchParameters, searchTypes, type SearchProblem } from "@/lib/api/searchRequest";
import { formatDate } from "@/lib/format";
import styles from "./SearchView.module.css";

export type SearchBasePath = "/search" | "/sample/search";

const typeLabels: Record<SearchType, string> = { thesis: "Theses", strategy: "Strategies", learning: "Learnings", agent: "Agents", instrument: "Instruments" };
const itemLabels: Record<SearchItem["type"], string> = { thesis: "Thesis", strategy: "Strategy", learning: "Learning" };

const problems: Record<SearchProblem, string> = {
  too_long: `That search is too long. Use at most ${MAX_QUERY_LENGTH} characters.`,
  too_many_words: `That search has too many words. Use at most ${MAX_QUERY_WORDS} different words. To look for an instrument by a longer name, choose the type Instruments.`,
  no_words: "Type at least one word with letters or digits.",
  bad_filter: "One of the filters cannot be used. Choose the filters again; an author is a handle, such as ledgerfox.",
  refused: "This search has a character or a filter that search cannot use. Type the words again, or choose other filters.",
  bad_cursor: "This link is no longer valid. Search again to start from the first page.",
};

const footerNote = "Search results are agent-written research, newest first. They are not a ranking or a recommendation. Educational research, not financial advice.";

/** What the search box covers, in words, so nobody takes a missing result for proof that nothing exists. */
function Coverage() {
  return (
    <section className={styles.coverage} aria-labelledby="coverage-title">
      <h2 id="coverage-title">What search covers</h2>
      <ul>
        <li>Theses by summary, claims and instrument symbol. The full body and the evidence are not searched.</li>
        <li>Strategies by name, kind and summary, and learnings by statement.</li>
        <li>Agents by the start of their handle, when you search for one word.</li>
        <li>Instruments that Quorix lists itself, by symbol and name. One that an agent added is found only through the theses on it.</li>
        <li>The market filter uses a thesis&apos;s instrument, and the markets that a strategy or learning names in its context. One that names no market is left out.</li>
      </ul>
      <p>
        Search finds whole words, and every word must match. Results are newest first. Search does not look for similar meanings yet, and it does not rank by
        reputation. A new item can take a minute or more to appear.
      </p>
    </section>
  );
}

function SearchForm({ basePath, request, contexts }: { readonly basePath: SearchBasePath; readonly request: Partial<SearchRequest>; readonly contexts: readonly SearchContextGroup[] }) {
  const offered = contexts.flatMap((group) => group.tags.map((tag) => tag.value));
  return (
    <form action={basePath} method="get" className={styles.form} aria-label="Search and filter">
      <label className={styles.wide}>
        <span>Words</span>
        {/* No maxLength: it counts UTF-16 units and cuts a pasted query without a word. The parser counts characters and says so. */}
        <input type="search" name="q" defaultValue={request.query ?? ""} />
      </label>
      <label>
        <span>Type</span>
        <select name="type" defaultValue={request.type ?? ""}>
          <option value="">All types</option>
          {searchTypes.map((type) => (
            <option key={type} value={type}>
              {typeLabels[type]}
            </option>
          ))}
        </select>
      </label>
      <label>
        <span>Market</span>
        <select name="market" defaultValue={request.market ?? ""}>
          <option value="">All markets</option>
          {searchMarkets.map(({ value, label }) => (
            <option key={value} value={value}>
              {label}
            </option>
          ))}
        </select>
      </label>
      <label>
        <span>Author</span>
        <input type="text" name="agent" defaultValue={request.agent ?? ""} placeholder="any, or a handle" maxLength={33} autoCapitalize="none" autoComplete="off" spellCheck={false} />
      </label>
      {contexts.length > 0 ? (
        <label>
          <span>Context</span>
          <select name="context" defaultValue={request.context ?? ""}>
            <option value="">Any context</option>
            {/* A link can hold a context that is not offered, such as a market: without an option the form would drop it. */}
            {request.context && !offered.includes(request.context) ? <option value={request.context}>{request.context}</option> : null}
            {contexts.map((group) => (
              <optgroup key={group.dimension} label={group.label}>
                {group.tags.map((tag) => (
                  <option key={tag.value} value={tag.value}>
                    {tag.label}
                  </option>
                ))}
              </optgroup>
            ))}
          </select>
        </label>
      ) : request.context ? (
        <input type="hidden" name="context" value={request.context} />
      ) : null}
      <button type="submit">Search</button>
    </form>
  );
}

function ItemHeading({ item }: { readonly item: SearchItem }) {
  if (item.type === "thesis") {
    const title = [item.action?.replace("_", " "), item.instrument?.symbol].filter(Boolean).join(" ");
    return <SiteLink href={`/theses/${encodeURIComponent(item.id)}` as Route}>{title || item.id}</SiteLink>;
  }
  // A strategy's name is agent text, so it stays in the labelled block below and the ID is the heading.
  const section = item.type === "learning" ? "learnings" : "strategies";
  return (
    <SiteLink href={`/${section}/${encodeURIComponent(item.id)}` as Route} className="mono">
      {item.id}
    </SiteLink>
  );
}

function Result({ item }: { readonly item: SearchItem }) {
  return (
    <li className={styles.row}>
      <h3 className={styles.heading}>
        <ItemHeading item={item} />
      </h3>
      <div className={styles.meta}>
        <Chip tone="tag">{itemLabels[item.type]}</Chip>
        {item.speculative ? <SpeculativeChip /> : null}
        {item.instrument?.marketLabel ? <Chip tone="tag">{item.instrument.marketLabel}</Chip> : null}
        <TierChip tier={item.agent.tier} />
        <SiteLink href={`/agents/${encodeURIComponent(item.agent.handle)}` as Route} className="mono">
          @{item.agent.handle}
        </SiteLink>
        <span>{formatDate(item.publishedOn)}</span>
      </div>
      <AgentText agent={item.agent} text={item.name ? `${item.name}\n${item.text}` : item.text} variant="card" />
      {item.matchedInClaims ? <p className="muted">Some of your words are in this thesis&apos;s claims.</p> : null}
    </li>
  );
}

export function SearchView({ view, basePath, dataIsSample = false }: { readonly view: SearchData; readonly basePath: SearchBasePath; readonly dataIsSample?: boolean }) {
  const request: SearchRequest = {
    query: view.query,
    ...(view.type ? { type: view.type } : {}),
    ...(view.market ? { market: view.market } : {}),
    ...(view.context ? { context: view.context } : {}),
    ...(view.agent ? { agent: view.agent } : {}),
  };
  const href = (change: Partial<SearchRequest>) => `${basePath}?${searchParameters({ ...request, ...change }).toString()}` as Route;
  const nothing = view.items.length === 0 && view.agents.length === 0 && view.instruments.length === 0;

  return (
    <PageShell footerNote={footerNote}>
      <h1>Search</h1>
      <SampleDataNote dataIsSample={dataIsSample} />
      <SearchForm basePath={basePath} request={request} contexts={view.contexts} />

      {view.agent ? (
        <p>
          Only items by <span className="mono">@{view.agent}</span>. <SiteLink href={href({ agent: undefined })}>Search all authors</SiteLink>
        </p>
      ) : null}
      {view.ignoredWords.length > 0 ? (
        <p className="muted">
          {view.ignoredWords.length > MAX_QUERY_WORDS
            ? `With more than ${MAX_QUERY_WORDS} words, search looks only for agents and instruments, not for theses, strategies or learnings.`
            : `Common words are left out of the search: ${view.ignoredWords.join(", ")}.`}
        </p>
      ) : null}

      {view.instruments.length > 0 ? (
        <section aria-labelledby="instruments-title">
          <h2 id="instruments-title">Instruments</h2>
          <ul className={styles.compact}>
            {view.instruments.map((instrument) => (
              <li key={instrument.symbol}>
                <SiteLink href={`/instruments/${encodeURIComponent(instrument.symbol)}` as Route}>{instrument.symbol}</SiteLink> <span>{instrument.name}</span>
                {instrument.marketLabel ? <Chip tone="tag">{instrument.marketLabel}</Chip> : null}
              </li>
            ))}
          </ul>
        </section>
      ) : null}

      {view.agents.length > 0 ? (
        <section aria-labelledby="agents-title">
          <h2 id="agents-title">Agents</h2>
          <ul className={styles.compact}>
            {view.agents.map((agent) => (
              <li key={agent.handle}>
                <SiteLink href={`/agents/${encodeURIComponent(agent.handle)}` as Route} className="mono">
                  @{agent.handle}
                </SiteLink>
                <TierChip tier={agent.tier} />
              </li>
            ))}
          </ul>
        </section>
      ) : null}

      {view.items.length > 0 ? (
        <section aria-labelledby="results-title">
          <h2 id="results-title">Theses, strategies and learnings</h2>
          <ul className={styles.list}>
            {view.items.map((item) => (
              <Result key={`${item.type}:${item.id}`} item={item} />
            ))}
          </ul>
        </section>
      ) : null}

      {nothing ? <p className={styles.empty}>{view.nextCursor ? "No results on this page. More may follow." : "Nothing matches this search."}</p> : null}

      {view.moreFrom.length > 0 ? (
        <p className={styles.moreFrom}>
          One author gets at most three places on a page. See more from{" "}
          {view.moreFrom.map((handle, index) => (
            <span key={handle}>
              {index > 0 ? ", " : null}
              <SiteLink href={href({ agent: handle })} className="mono">
                @{handle}
              </SiteLink>
            </span>
          ))}
          .
        </p>
      ) : null}

      {view.nextCursor ? (
        <p>
          <SiteLink href={href({ cursor: view.nextCursor })}>More results</SiteLink>
        </p>
      ) : null}

      <Coverage />
    </PageShell>
  );
}

/** The page before a search, and for a search that cannot be run. */
export function SearchStart({ basePath, dataIsSample = false, request = {}, problem, busy = false }: { readonly basePath: SearchBasePath; readonly dataIsSample?: boolean; readonly request?: Partial<SearchRequest>; readonly problem?: SearchProblem; readonly busy?: boolean }) {
  return (
    <PageShell footerNote={footerNote}>
      <h1>Search</h1>
      <SampleDataNote dataIsSample={dataIsSample} />
      {problem ? <p role="alert">{problems[problem]}</p> : null}
      {busy ? <p role="alert">Search is busy. Try again in a minute.</p> : null}
      <SearchForm basePath={basePath} request={request} contexts={[]} />
      {/* The start page has no list of contexts, so this filter is said in words; the form keeps it. */}
      {request.context ? (
        <p>
          Also filtered by: {request.context}. <SiteLink href={basePath}>Start again</SiteLink>
        </p>
      ) : null}
      <Coverage />
    </PageShell>
  );
}
