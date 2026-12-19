import type { Metadata } from "next";
import { thesisMetadata, renderThesisPage } from "@/app/_routes/detailPages";

// Rendered per request (params are runtime data and nothing is fetched at build); data is cached in the loader.
export const instant = false;

export async function generateMetadata({ params }: PageProps<"/theses/[id]">): Promise<Metadata> {
  return thesisMetadata("configured", (await params).id);
}

export default async function Page({ params }: PageProps<"/theses/[id]">) {
  return renderThesisPage("configured", (await params).id);
}
