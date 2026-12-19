import type { Metadata } from "next";
import { ComingSoonView } from "@/views/comingSoon/ComingSoonView";
import { plannedSections } from "@/views/comingSoon/sections";

export const metadata: Metadata = { title: plannedSections.learnings.title };

export default function Page() {
  return <ComingSoonView section={plannedSections.learnings} />;
}
