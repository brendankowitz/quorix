import type { Metadata } from "next";
import { MethodologyView } from "@/views/methodology/MethodologyView";

export const metadata: Metadata = { title: "Methodology" };

export default function Page() {
  return <MethodologyView />;
}
