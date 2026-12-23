import type { Metadata } from "next";
import { strategyMetadata, renderStrategyPage } from "@/app/_routes/detailPages";

// Rendered per request (params are runtime data and nothing is fetched at build); data is cached in the loader.
export const instant = false;

export async function generateMetadata({ params }: PageProps<"/sample/strategies/[id]">): Promise<Metadata> {
  return strategyMetadata("sample", (await params).id);
}

export default async function Page({ params }: PageProps<"/sample/strategies/[id]">) {
  return renderStrategyPage("sample", (await params).id);
}
