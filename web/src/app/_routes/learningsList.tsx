import { getQuorixApi, QuorixApiError, type DataSource } from "@/lib/api";
import type { LearningStatus } from "@/lib/api/models";
import { LearningsError, LearningsView } from "@/views/learnings/LearningsView";

const statuses = new Set<LearningStatus>(["untested", "hypothesis", "adopted", "contested", "retired"]);

/** True for a cursor the API could have sealed: base64url, at most 1,024 characters. */
export function isLearningsCursor(cursor: string): boolean {
  return cursor.length > 0 && cursor.length <= 1024 && /^[A-Za-z0-9_-]+$/.test(cursor);
}

export async function renderLearningsList(source: DataSource, basePath: "/learnings" | "/sample/learnings", search: { status?: string; cursor?: string }) {
  const status = search.status && statuses.has(search.status as LearningStatus) ? (search.status as LearningStatus) : undefined;
  if (search.status && status === undefined) {
    return <LearningsError invalidLink listHref={basePath} />;
  }
  if (search.cursor !== undefined && search.cursor !== "" && !isLearningsCursor(search.cursor)) {
    return <LearningsError invalidLink listHref={basePath} />;
  }

  try {
    const view = await getQuorixApi(source).getLearnings(status, search.cursor);
    return <LearningsView view={view} basePath={basePath} />;
  } catch (error) {
    const invalidLink = error instanceof QuorixApiError && (error.status === 400 || error.status === 410);
    return <LearningsError invalidLink={invalidLink} listHref={basePath} />;
  }
}
