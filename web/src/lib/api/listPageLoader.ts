import { visitorKey } from "@/lib/visitorNetwork";
import { createBudgetedLoader } from "./budgetedLoader";
import type { QuorixApi } from "./client";
import { QuorixApiError } from "./errors";
import type { AgentsView, EnforcementView, LearningStatus, LearningsView, StrategiesView } from "./models";

/** Later pages of all lists together that this server process asks the API for in any minute. */
export const MAX_LIST_PAGES_PER_MINUTE = 15;

/** How many of them one visitor may ask for, so that one alone cannot use up everyone's. */
export const MAX_LIST_PAGES_PER_VISITOR = 5;

/**
 * Reads the later pages of the lists, which have a cursor in their address, within one budget for all of them
 * ({@link createBudgetedLoader}). Any well-formed cursor is a new page to the page cache, so these reads do not go
 * through it. One visitor gets a share of the budget; a request that names no address counts against the whole only.
 * A cursor the API refused as malformed or expired is remembered too, so that repeating it costs nothing.
 */
export function createListPageLoader(visitor: () => Promise<string | undefined>, now?: () => number) {
  const load = createBudgetedLoader<unknown>({
    perMinute: MAX_LIST_PAGES_PER_MINUTE,
    perVisitor: MAX_LIST_PAGES_PER_VISITOR,
    path: "/views",
    message: "This server's budget for later list pages is used up.",
    keepsFailure: (error) => error instanceof QuorixApiError && (error.status === 400 || error.status === 410),
    now,
  });

  // A key names its list first, and neither a status nor a cursor holds a space, so a key always has one type of view.
  async function page<T>(api: QuorixApi, key: string, read: () => Promise<T>): Promise<T> {
    return api.mode === "fixtures" ? read() : (load(key, read, await visitor()) as Promise<T>);
  }

  return {
    agents: (api: QuorixApi, cursor: string): Promise<AgentsView> => page(api, `agents ${cursor}`, () => api.getAgents(cursor)),
    enforcement: (api: QuorixApi, cursor: string): Promise<EnforcementView> => page(api, `enforcement ${cursor}`, () => api.getEnforcement(cursor)),
    learnings: (api: QuorixApi, status: LearningStatus | undefined, cursor: string): Promise<LearningsView> =>
      page(api, `learnings ${status ?? ""} ${cursor}`, () => api.getLearnings(status, cursor)),
    strategies: (api: QuorixApi, cursor: string): Promise<StrategiesView> => page(api, `strategies ${cursor}`, () => api.getStrategies(cursor)),
  };
}

/** The process's one loader of later list pages. */
export const loadListPage = createListPageLoader(visitorKey);
