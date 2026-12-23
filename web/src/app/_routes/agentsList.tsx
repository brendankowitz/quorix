import { getQuorixApi, QuorixApiError, type DataSource } from "@/lib/api";
import { loadListPage } from "@/lib/api/listPageLoader";
import { loadAgents } from "@/lib/api/loaders";
import { AgentsLinkExpired, AgentsView } from "@/views/agents/AgentsView";
import { isListCursor } from "./listCursor";

export async function renderAgentsList(source: DataSource, cursor: string | undefined) {
  if (cursor && !isListCursor(cursor)) {
    return <AgentsLinkExpired />;
  }

  try {
    return <AgentsView view={cursor ? await loadListPage.agents(getQuorixApi(source), cursor) : await loadAgents(source)} continued={Boolean(cursor)} />;
  } catch (error) {
    if (error instanceof QuorixApiError && error.status === 410) {
      return <AgentsLinkExpired />;
    }
    // Anything else shows the site's error page, which offers a retry.
    throw error;
  }
}
