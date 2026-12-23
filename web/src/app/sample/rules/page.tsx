import type { Metadata } from "next";
import { SampleRulesView } from "@/views/rules/RulesView";

export const metadata: Metadata = { title: "Rules" };

export default function Page() {
  return <SampleRulesView />;
}
