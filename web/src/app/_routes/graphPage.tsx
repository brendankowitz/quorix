import { getQuorixApi, QuorixApiError, type DataSource } from "@/lib/api";
import { loadGraph } from "@/lib/api/graphLoader";
import { parseGraph } from "@/lib/api/graphRequest";
import { GraphStart, GraphView, type GraphBasePath } from "@/views/graph/GraphView";

/** The graph page body, shared by `/graph` and `/sample/graph`. */
export async function renderGraphPage(source: DataSource, basePath: GraphBasePath, searchParams: Promise<Record<string, string | string[] | undefined>>) {
  const api = getQuorixApi(source);
  const site = { basePath, dataIsSample: api.mode === "fixtures" };
  const parsed = parseGraph(await searchParams);
  if (parsed.kind === "empty") {
    return <GraphStart {...site} />;
  }
  if (parsed.kind === "problem") {
    return <GraphStart {...site} node={parsed.node} problem="bad_id" />;
  }
  try {
    const view = await loadGraph(api, parsed.node);
    return view === null ? <GraphStart {...site} node={parsed.node} problem="not_found" /> : <GraphView view={view} {...site} />;
  } catch (error) {
    if (error instanceof QuorixApiError && error.status === 429) {
      return <GraphStart {...site} node={parsed.node} problem="busy" />;
    }
    throw error;
  }
}
