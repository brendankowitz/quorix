import type { Metadata } from "next";
import { renderLearningsList } from "@/app/_routes/learningsList";

export const metadata: Metadata = { title: "Learnings" };
export const instant = false;

export default async function Page({ searchParams }: PageProps<"/sample/learnings">) {
  const params = await searchParams;
  const status = typeof params.status === "string" ? params.status : undefined;
  const cursor = typeof params.cursor === "string" ? params.cursor : undefined;
  return renderLearningsList("sample", "/sample/learnings", { status, cursor });
}
