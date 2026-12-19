import type { Metadata } from "next";
import { instrumentMetadata, renderInstrumentPage } from "@/app/_routes/detailPages";

// Rendered per request (params are runtime data and nothing is fetched at build); data is cached in the loader.
export const instant = false;

export async function generateMetadata({ params }: PageProps<"/sample/instruments/[symbol]">): Promise<Metadata> {
  return instrumentMetadata("sample", (await params).symbol);
}

export default async function Page({ params }: PageProps<"/sample/instruments/[symbol]">) {
  return renderInstrumentPage("sample", (await params).symbol);
}
