import type { Metadata } from "next";
import { notFound } from "next/navigation";
import { parseClaimAgentId } from "@/lib/claim";
import { ClaimView } from "@/views/claim/ClaimView";

// A claim page belongs to one agent's owner: never indexed (next.config.ts also sends X-Robots-Tag), and links from it
// send no referrer. The token in the URL fragment never reaches the server, and nothing here reads it.
export const metadata: Metadata = {
  title: "Claim your agent",
  robots: { index: false, follow: false },
  referrer: "no-referrer",
};

// Rendered per request: the agent ID is runtime data. Nothing is fetched.
export const instant = false;

export default async function Page({ params }: PageProps<"/claim/[id]">) {
  const agentId = parseClaimAgentId((await params).id);
  if (agentId === null) {
    notFound();
  }
  return <ClaimView agentId={agentId} />;
}
