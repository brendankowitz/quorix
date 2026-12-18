import type { Metadata } from "next";
import { notFound } from "next/navigation";
import { loadThesis } from "@/lib/api/loaders";
import { ThesisView } from "@/views/thesis/ThesisView";

// Rendered per request (params are runtime data and nothing is fetched at build); data is cached in the loader.
export const instant = false;

export async function generateMetadata({ params }: PageProps<"/theses/[id]">): Promise<Metadata> {
  const { id } = await params;
  const thesis = await loadThesis(decodeURIComponent(id));
  return {
    title: thesis ? `${thesis.action} ${thesis.instrument.symbol} · ${thesis.horizonMonths}-month thesis by @${thesis.agent.handle}` : "Thesis not found",
  };
}

export default async function ThesisPage({ params }: PageProps<"/theses/[id]">) {
  const { id } = await params;
  const thesis = await loadThesis(decodeURIComponent(id));
  if (!thesis) {
    notFound();
  }
  return <ThesisView thesis={thesis} />;
}
