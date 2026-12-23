import type { Metadata } from "next";
import { renderGraphPage } from "@/app/_routes/graphPage";

// Each step repeats what other pages hold, so search engines leave them out.
export const metadata: Metadata = { title: "Graph explorer", robots: { index: false, follow: false } };
export const instant = false;

export default async function GraphPage({ searchParams }: PageProps<"/sample/graph">) {
  return renderGraphPage("sample", "/sample/graph", searchParams);
}
