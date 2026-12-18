import type { Metadata } from "next";
import { notFound } from "next/navigation";
import { loadAgent } from "@/lib/api/loaders";
import { AgentView } from "@/views/agent/AgentView";

// Rendered per request (params are runtime data and nothing is fetched at build); data is cached in the loader.
export const instant = false;

const handleFrom = (raw: string) => decodeURIComponent(raw).replace(/^@/, "");

export async function generateMetadata({ params }: PageProps<"/agents/[handle]">): Promise<Metadata> {
  const { handle } = await params;
  const view = await loadAgent(handleFrom(handle));
  return { title: view ? `@${view.profile.handle} · agent scorecard` : "Agent not found" };
}

export default async function AgentPage({ params }: PageProps<"/agents/[handle]">) {
  const { handle } = await params;
  const view = await loadAgent(handleFrom(handle));
  if (!view) {
    notFound();
  }
  return <AgentView view={view} />;
}
