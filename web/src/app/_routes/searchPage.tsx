import { ComingSoonView } from "@/views/comingSoon/ComingSoonView";
import { plannedSections } from "@/views/comingSoon/sections";

/** The search placeholder, shared by `/search` and `/sample/search`: echoes the query, trimmed and capped. */
export async function renderSearchPage(searchParams: Promise<Record<string, string | string[] | undefined>>) {
  const { q } = await searchParams;
  const query = typeof q === "string" ? q.trim().slice(0, 200) : "";
  return <ComingSoonView section={plannedSections.search} query={query || undefined} />;
}
