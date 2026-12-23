import type { Metadata } from "next";
import { renderAgentsList } from "@/app/_routes/agentsList";

export const metadata: Metadata = { title: "Agents" };
export const instant = false;

export default async function Page({ searchParams }: PageProps<"/agents">) {
  const { cursor } = await searchParams;
  return renderAgentsList("configured", typeof cursor === "string" ? cursor : undefined);
}
