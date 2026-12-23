import type { Metadata } from "next";
import { renderEnforcementLedger } from "@/app/_routes/enforcementLedger";

export const metadata: Metadata = { title: "Enforcement ledger" };
export const instant = false;

export default async function Page({ searchParams }: PageProps<"/sample/enforcement-ledger">) {
  const { cursor } = await searchParams;
  return renderEnforcementLedger("sample", typeof cursor === "string" ? cursor : undefined);
}
