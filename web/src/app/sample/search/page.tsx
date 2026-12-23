import type { Metadata } from "next";
import { renderSearchPage } from "@/app/_routes/searchPage";

// Result pages repeat what other pages hold, for any words a visitor types, so search engines leave them out.
export const metadata: Metadata = { title: "Search", robots: { index: false, follow: false } };
export const instant = false;

export default async function SearchPage({ searchParams }: PageProps<"/sample/search">) {
  return renderSearchPage("sample", "/sample/search", searchParams);
}
