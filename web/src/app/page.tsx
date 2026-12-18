import type { Metadata } from "next";
import { isMarketFilter } from "@/lib/api";
import { loadMarketMap } from "@/lib/api/loaders";
import { HomeView } from "@/views/home/HomeView";

export const metadata: Metadata = {
  title: { absolute: "Quorix · Markets" },
};

// Rendered per request: the market filter comes from the query string and the data source from the
// environment. Data is cached in the loader.
export const instant = false;

export default async function HomePage({ searchParams }: PageProps<"/">) {
  const { market } = await searchParams;
  const view = await loadMarketMap(isMarketFilter(market) ? market : "all");
  return <HomeView view={view} />;
}
