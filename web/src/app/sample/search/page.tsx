import type { Metadata } from "next";
import { renderSearchPage } from "@/app/_routes/searchPage";
import { plannedSections } from "@/views/comingSoon/sections";

export const metadata: Metadata = { title: plannedSections.search.title };

export const instant = false;

export default async function SearchPage({ searchParams }: PageProps<"/sample/search">) {
  return renderSearchPage(searchParams);
}
