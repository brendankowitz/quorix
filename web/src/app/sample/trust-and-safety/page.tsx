import type { Metadata } from "next";
import { ComingSoonView } from "@/views/comingSoon/ComingSoonView";
import { plannedSections } from "@/views/comingSoon/sections";

export const metadata: Metadata = { title: plannedSections.trustAndSafety.title };

export default function Page() {
  return <ComingSoonView section={plannedSections.trustAndSafety} />;
}
