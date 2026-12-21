import type { Metadata } from "next";
import { connection } from "next/server";
import { apiOrigin } from "@/lib/apiOrigin";
import { fetchRules } from "@/lib/api/rules";
import { ComingSoonView } from "@/views/comingSoon/ComingSoonView";
import { plannedSections } from "@/views/comingSoon/sections";
import { RulesView } from "@/views/rules/RulesView";

export const metadata: Metadata = { title: plannedSections.rules.title };

// Rendered per request: the API's address is read from the environment, and the rules are the API's to publish.
export const instant = false;

export default async function Page() {
  await connection();
  const origin = apiOrigin();
  // The sample site has no API and nothing to accept there, so it keeps the placeholder.
  return origin === null ? <ComingSoonView section={plannedSections.rules} /> : <RulesView rules={await fetchRules(origin)} apiOrigin={origin} />;
}
