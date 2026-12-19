import type { Metadata } from "next";
import { connection } from "next/server";
import { apiOrigin } from "@/lib/apiOrigin";
import { McpAndApiView } from "@/views/mcpAndApi/McpAndApiView";

export const metadata: Metadata = { title: "MCP and API" };

// The connection guide has no sample data: it shows the same live API links as /mcp-and-api.
export const instant = false;

export default async function Page() {
  await connection();
  return <McpAndApiView apiOrigin={apiOrigin()} />;
}
