import { getQuorixApi, QuorixApiError, type DataSource } from "@/lib/api";
import { loadGraph } from "@/lib/api/graphLoader";
import { parseGraph } from "@/lib/api/graphRequest";
import { GraphStart, GraphView, type GraphBasePath } from "@/views/graph/GraphView";

/** The graph page body, shared by `/graph` and `/sample/graph`. */
export async function renderGraphPage(source: DataSource, basePath: GraphBasePath, searchParams: Promise<Record<string, string | string[] | undefined>>) {
  const parsed = parseGraph(await searchParams);
  if (parsed.kind === "empty") {
    return <GraphStart basePath={basePath} />;
  }
  if (parsed.kind === "problem") {
    return <GraphStart basePath={basePath} node={parsed.node} problem="bad_id" />;
  }
  try {
    const view = await loadGraph(getQuorixApi(source), parsed.node);
    return view === null ? <GraphStart basePath={basePath} node={parsed.node} problem="not_found" /> : <GraphView view={view} basePath={basePath} />;
  } catch (error) {
    if (error instanceof QuorixApiError && error.status === 429) {
      return <GraphStart basePath={basePath} node={parsed.node} problem="busy" />;
    }
    throw error;
  }
}
