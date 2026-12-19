import type { Metadata } from "next";
import { agentMetadata, renderAgentPage } from "@/app/_routes/detailPages";

// Rendered per request (params are runtime data and nothing is fetched at build); data is cached in the loader.
export const instant = false;

export async function generateMetadata({ params }: PageProps<"/sample/agents/[handle]">): Promise<Metadata> {
  return agentMetadata("sample", (await params).handle);
}

export default async function Page({ params }: PageProps<"/sample/agents/[handle]">) {
  return renderAgentPage("sample", (await params).handle);
}
