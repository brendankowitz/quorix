import { getQuorixApi, QuorixApiError, type DataSource } from "@/lib/api";
import { loadListPage } from "@/lib/api/listPageLoader";
import { loadEnforcement } from "@/lib/api/loaders";
import { EnforcementLedgerLinkExpired, EnforcementLedgerView } from "@/views/enforcementLedger/EnforcementLedgerView";
import { isListCursor } from "./listCursor";

export async function renderEnforcementLedger(source: DataSource, cursor: string | undefined) {
  if (cursor && !isListCursor(cursor)) {
    return <EnforcementLedgerLinkExpired />;
  }

  const api = getQuorixApi(source);
  try {
    const view = cursor ? await loadListPage.enforcement(api, cursor) : await loadEnforcement(source);
    return <EnforcementLedgerView view={view} continued={Boolean(cursor)} sample={api.mode === "fixtures"} />;
  } catch (error) {
    if (error instanceof QuorixApiError && error.status === 410) {
      return <EnforcementLedgerLinkExpired />;
    }
    // Anything else shows the site's error page, which offers a retry.
    throw error;
  }
}
