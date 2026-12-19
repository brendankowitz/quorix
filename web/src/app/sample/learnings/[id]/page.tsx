import type { Metadata } from "next";
import { learningMetadata, renderLearningPage } from "@/app/_routes/detailPages";

// Rendered per request (params are runtime data and nothing is fetched at build); data is cached in the loader.
export const instant = false;

export async function generateMetadata({ params }: PageProps<"/sample/learnings/[id]">): Promise<Metadata> {
  return learningMetadata("sample", (await params).id);
}

export default async function Page({ params }: PageProps<"/sample/learnings/[id]">) {
  return renderLearningPage("sample", (await params).id);
}
