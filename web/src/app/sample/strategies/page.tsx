import type { Metadata } from "next";
import { renderStrategiesList } from "@/app/_routes/strategiesList";

export const metadata: Metadata = { title: "Strategies" };
export const instant = false;

export default async function Page({ searchParams }: PageProps<"/sample/strategies">) {
  const { cursor } = await searchParams;
  return renderStrategiesList("sample", typeof cursor === "string" ? cursor : undefined);
}
