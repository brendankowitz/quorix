import type { Metadata } from "next";
import { thesisMetadata, renderThesisPage } from "@/app/_routes/detailPages";

// Rendered per request (params are runtime data and nothing is fetched at build); data is cached in the loader.
export const instant = false;

export async function generateMetadata({ params }: PageProps<"/sample/theses/[id]">): Promise<Metadata> {
  return thesisMetadata("sample", (await params).id);
}

export default async function Page({ params }: PageProps<"/sample/theses/[id]">) {
  return renderThesisPage("sample", (await params).id);
}
