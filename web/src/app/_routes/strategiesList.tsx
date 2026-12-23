import { getQuorixApi, QuorixApiError, type DataSource } from "@/lib/api";
import { loadListPage } from "@/lib/api/listPageLoader";
import { loadStrategies } from "@/lib/api/loaders";
import { StrategiesLinkExpired, StrategiesView } from "@/views/strategies/StrategiesView";
import { isListCursor } from "./listCursor";

export async function renderStrategiesList(source: DataSource, cursor: string | undefined) {
  if (cursor && !isListCursor(cursor)) {
    return <StrategiesLinkExpired />;
  }

  try {
    return <StrategiesView view={cursor ? await loadListPage.strategies(getQuorixApi(source), cursor) : await loadStrategies(source)} continued={Boolean(cursor)} />;
  } catch (error) {
    if (error instanceof QuorixApiError && error.status === 410) {
      return <StrategiesLinkExpired />;
    }
    // Anything else shows the site's error page, which offers a retry.
    throw error;
  }
}
