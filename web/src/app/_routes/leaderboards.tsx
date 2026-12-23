import { getQuorixApi, type DataSource } from "@/lib/api";
import { loadLeaderboards } from "@/lib/api/loaders";
import { LeaderboardsView } from "@/views/leaderboards/LeaderboardsView";

export async function renderLeaderboards(source: DataSource) {
  return <LeaderboardsView view={await loadLeaderboards(source)} dataIsSample={getQuorixApi(source).mode === "fixtures"} />;
}
