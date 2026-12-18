import type { Metadata } from "next";
import { notFound } from "next/navigation";
import { loadInstrument } from "@/lib/api/loaders";
import { safeDecode } from "@/lib/routeParams";
import { InstrumentView } from "@/views/instrument/InstrumentView";

// Rendered per request (params are runtime data and nothing is fetched at build); data is cached in the loader.
export const instant = false;

export async function generateMetadata({ params }: PageProps<"/instruments/[symbol]">): Promise<Metadata> {
  const symbol = safeDecode((await params).symbol);
  const view = symbol === null ? null : await loadInstrument(symbol);
  return { title: view ? `${view.instrument.symbol} · ${view.instrument.name}` : "Instrument not found" };
}

export default async function InstrumentPage({ params }: PageProps<"/instruments/[symbol]">) {
  const symbol = safeDecode((await params).symbol);
  if (symbol === null) {
    notFound();
  }
  const view = await loadInstrument(symbol);
  if (!view) {
    notFound();
  }
  return <InstrumentView view={view} />;
}
