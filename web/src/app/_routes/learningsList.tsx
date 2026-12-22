import { getQuorixApi, QuorixApiError, type DataSource } from "@/lib/api";
import { loadLearnings } from "@/lib/api/loaders";
import type { LearningStatus } from "@/lib/api/models";
import { LearningsError, LearningsView } from "@/views/learnings/LearningsView";
import { isLearningsCursor } from "./learningsCursor";

const statuses = new Set<LearningStatus>(["untested", "hypothesis", "adopted", "contested", "retired"]);

export { isLearningsCursor };

export async function renderLearningsList(source: DataSource, basePath: "/learnings" | "/sample/learnings", search: { status?: string; cursor?: string }) {
  const status = search.status && statuses.has(search.status as LearningStatus) ? (search.status as LearningStatus) : undefined;
  const listHref = status ? `${basePath}?status=${status}` : basePath;
  if (search.status && status === undefined) {
    return <LearningsError invalidLink listHref={basePath} />;
  }
  if (search.cursor !== undefined && search.cursor !== "" && !isLearningsCursor(search.cursor)) {
    return <LearningsError invalidLink listHref={listHref} />;
  }

  try {
    const view = search.cursor
      ? await getQuorixApi(source).getLearnings(status, search.cursor)
      : await loadLearnings(source, status);
    return <LearningsView view={view} basePath={basePath} />;
  } catch (error) {
    if (error instanceof QuorixApiError && (error.status === 400 || error.status === 410)) {
      return <LearningsError invalidLink listHref={listHref} />;
    }
    throw error;
  }
}
