import type { Metadata } from "next";
import { instrumentMetadata, renderInstrumentPage } from "@/app/_routes/detailPages";

// Rendered per request (params are runtime data and nothing is fetched at build); data is cached in the loader.
export const instant = false;

export async function generateMetadata({ params }: PageProps<"/instruments/[symbol]">): Promise<Metadata> {
  return instrumentMetadata("configured", (await params).symbol);
}

export default async function Page({ params }: PageProps<"/instruments/[symbol]">) {
  return renderInstrumentPage("configured", (await params).symbol);
}
