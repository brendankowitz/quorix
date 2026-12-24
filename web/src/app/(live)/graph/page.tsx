import type { Metadata } from "next";
import { connection } from "next/server";
import { renderGraphPage } from "@/app/_routes/graphPage";

// Each step repeats what other pages hold, so search engines leave them out.
export const metadata: Metadata = { title: "Graph explorer", robots: { index: false, follow: false } };
export const instant = false;

export default async function GraphPage({ searchParams }: PageProps<"/graph">) {
  // Only for a real request: a render ahead of one would use up this server's budget for the API.
  await connection();
  return renderGraphPage("configured", "/graph", searchParams);
}
