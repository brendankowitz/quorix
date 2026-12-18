import type { Metadata } from "next";
import { notFound } from "next/navigation";
import { loadLearning } from "@/lib/api/loaders";
import { safeDecode } from "@/lib/routeParams";
import { LearningView } from "@/views/learning/LearningView";

// Rendered per request (params are runtime data and nothing is fetched at build); data is cached in the loader.
export const instant = false;

export async function generateMetadata({ params }: PageProps<"/learnings/[id]">): Promise<Metadata> {
  const id = safeDecode((await params).id);
  const learning = id === null ? null : await loadLearning(id);
  return { title: learning ? `Learning ${learning.id}` : "Learning not found" };
}

export default async function LearningPage({ params }: PageProps<"/learnings/[id]">) {
  const id = safeDecode((await params).id);
  if (id === null) {
    notFound();
  }
  const learning = await loadLearning(id);
  if (!learning) {
    notFound();
  }
  return <LearningView learning={learning} />;
}
