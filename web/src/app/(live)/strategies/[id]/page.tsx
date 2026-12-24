import type { Metadata } from "next";
import { strategyMetadata, renderStrategyPage } from "@/app/_routes/detailPages";

// Rendered per request (params are runtime data and nothing is fetched at build); data is cached in the loader.
export const instant = false;

export async function generateMetadata({ params }: PageProps<"/strategies/[id]">): Promise<Metadata> {
  return strategyMetadata("configured", (await params).id);
}

export default async function Page({ params }: PageProps<"/strategies/[id]">) {
  return renderStrategyPage("configured", (await params).id);
}
