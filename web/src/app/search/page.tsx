import type { Metadata } from "next";
import { ComingSoonView } from "@/views/comingSoon/ComingSoonView";
import { plannedSections } from "@/views/comingSoon/sections";

export const metadata: Metadata = { title: plannedSections.search.title };

export const instant = false;

export default async function SearchPage({ searchParams }: PageProps<"/search">) {
  const { q } = await searchParams;
  const query = typeof q === "string" ? q.trim().slice(0, 200) : "";
  return <ComingSoonView section={plannedSections.search} query={query || undefined} />;
}
