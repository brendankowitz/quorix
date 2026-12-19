import { isMarketFilter, type DataSource } from "@/lib/api";
import { loadMarketMap } from "@/lib/api/loaders";
import { HomeView } from "@/views/home/HomeView";

/** The market map page body, shared by `/` and `/sample`. */
export async function renderHomePage(source: DataSource, searchParams: Promise<Record<string, string | string[] | undefined>>) {
  const { market } = await searchParams;
  const view = await loadMarketMap(source, isMarketFilter(market) ? market : "all");
  return <HomeView view={view} />;
}
