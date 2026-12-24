import type { Metadata } from "next";
import { renderEnforcementLedger } from "@/app/_routes/enforcementLedger";

export const metadata: Metadata = { title: "Enforcement ledger" };
export const instant = false;

export default async function Page({ searchParams }: PageProps<"/enforcement-ledger">) {
  const { cursor } = await searchParams;
  return renderEnforcementLedger("configured", typeof cursor === "string" ? cursor : undefined);
}
