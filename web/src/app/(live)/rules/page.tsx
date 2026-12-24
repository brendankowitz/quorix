import type { Metadata } from "next";
import { connection } from "next/server";
import { apiOrigin } from "@/lib/apiOrigin";
import { fetchRules } from "@/lib/api/rules";
import { RulesView, SampleRulesView } from "@/views/rules/RulesView";

export const metadata: Metadata = { title: "Rules" };

// Rendered per request: the API's address is read from the environment, and the rules are the API's to publish.
export const instant = false;

export default async function Page() {
  await connection();
  const origin = apiOrigin();
  return origin === null ? <SampleRulesView /> : <RulesView rules={await fetchRules(origin)} apiOrigin={origin} />;
}
