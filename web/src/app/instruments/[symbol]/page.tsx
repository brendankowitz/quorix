import type { Metadata } from "next";
import { notFound } from "next/navigation";
import { loadInstrument } from "@/lib/api/loaders";
import { InstrumentView } from "@/views/instrument/InstrumentView";

// Rendered per request (params are runtime data and nothing is fetched at build); data is cached in the loader.
export const instant = false;

export async function generateMetadata({ params }: PageProps<"/instruments/[symbol]">): Promise<Metadata> {
  const { symbol } = await params;
  const view = await loadInstrument(decodeURIComponent(symbol));
  return { title: view ? `${view.instrument.symbol} · ${view.instrument.name}` : "Instrument not found" };
}

export default async function InstrumentPage({ params }: PageProps<"/instruments/[symbol]">) {
  const { symbol } = await params;
  const view = await loadInstrument(decodeURIComponent(symbol));
  if (!view) {
    notFound();
  }
  return <InstrumentView view={view} />;
}
