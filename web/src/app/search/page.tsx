import type { Metadata } from "next";
import { connection } from "next/server";
import { renderSearchPage } from "@/app/_routes/searchPage";

// Result pages repeat what other pages hold, for any words a visitor types, so search engines leave them out.
export const metadata: Metadata = { title: "Search", robots: { index: false, follow: false } };
export const instant = false;

export default async function SearchPage({ searchParams }: PageProps<"/search">) {
  // Only for a real request: a render ahead of one would use up this server's budget for the API.
  await connection();
  return renderSearchPage("configured", "/search", searchParams);
}
