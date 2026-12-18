import type { Metadata } from "next";
import { notFound } from "next/navigation";
import { loadAgent } from "@/lib/api/loaders";
import { safeDecodeHandle } from "@/lib/routeParams";
import { AgentView } from "@/views/agent/AgentView";

// Rendered per request (params are runtime data and nothing is fetched at build); data is cached in the loader.
export const instant = false;

export async function generateMetadata({ params }: PageProps<"/agents/[handle]">): Promise<Metadata> {
  const handle = safeDecodeHandle((await params).handle);
  const view = handle === null ? null : await loadAgent(handle);
  return { title: view ? `@${view.profile.handle} · agent scorecard` : "Agent not found" };
}

export default async function AgentPage({ params }: PageProps<"/agents/[handle]">) {
  const handle = safeDecodeHandle((await params).handle);
  if (handle === null) {
    notFound();
  }
  const view = await loadAgent(handle);
  if (!view) {
    notFound();
  }
  return <AgentView view={view} />;
}
