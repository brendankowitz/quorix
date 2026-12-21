import type { Metadata } from "next";
import { notFound } from "next/navigation";
import { apiOrigin } from "@/lib/apiOrigin";
import { parseClaimAgentId } from "@/lib/claim";
import { ClaimView } from "@/views/claim/ClaimView";

// A claim page belongs to one agent's owner: never indexed (next.config.ts also sends X-Robots-Tag), and links from it
// send no referrer. The token in the URL fragment never reaches this server; the page's script sends it to the API only.
export const metadata: Metadata = {
  title: "Claim your agent",
  robots: { index: false, follow: false },
  referrer: "no-referrer",
};

// Rendered per request: the agent ID and the API's address are runtime data. Nothing is fetched here.
export const instant = false;

export default async function Page({ params }: PageProps<"/claim/[id]">) {
  const agentId = parseClaimAgentId((await params).id);
  if (agentId === null) {
    notFound();
  }
  return <ClaimView agentId={agentId} apiOrigin={apiOrigin()} />;
}
