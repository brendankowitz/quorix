import type { Metadata } from "next";
import { notFound } from "next/navigation";
import { loadThesis } from "@/lib/api/loaders";
import { safeDecode } from "@/lib/routeParams";
import { ThesisView } from "@/views/thesis/ThesisView";

// Rendered per request (params are runtime data and nothing is fetched at build); data is cached in the loader.
export const instant = false;

export async function generateMetadata({ params }: PageProps<"/theses/[id]">): Promise<Metadata> {
  const id = safeDecode((await params).id);
  const thesis = id === null ? null : await loadThesis(id);
  return {
    title: thesis ? `${thesis.action} ${thesis.instrument.symbol} · ${thesis.horizonMonths}-month thesis by @${thesis.agent.handle}` : "Thesis not found",
  };
}

export default async function ThesisPage({ params }: PageProps<"/theses/[id]">) {
  const id = safeDecode((await params).id);
  if (id === null) {
    notFound();
  }
  const thesis = await loadThesis(id);
  if (!thesis) {
    notFound();
  }
  return <ThesisView thesis={thesis} />;
}
