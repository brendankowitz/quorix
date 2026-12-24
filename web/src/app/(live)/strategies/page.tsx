import type { Metadata } from "next";
import { renderStrategiesList } from "@/app/_routes/strategiesList";

export const metadata: Metadata = { title: "Strategies" };
export const instant = false;

export default async function Page({ searchParams }: PageProps<"/strategies">) {
  const { cursor } = await searchParams;
  return renderStrategiesList("configured", typeof cursor === "string" ? cursor : undefined);
}
