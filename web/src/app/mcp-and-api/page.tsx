import type { Metadata } from "next";
import { connection } from "next/server";
import { apiOrigin } from "@/lib/apiOrigin";
import { McpAndApiView } from "@/views/mcpAndApi/McpAndApiView";

export const metadata: Metadata = { title: "MCP and API" };

// Rendered per request: the API origin comes from the environment, so one build serves either data mode.
export const instant = false;

export default async function Page() {
  await connection();
  return <McpAndApiView apiOrigin={apiOrigin()} />;
}
