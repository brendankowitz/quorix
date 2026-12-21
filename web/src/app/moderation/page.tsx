import type { Metadata } from "next";
import { connection } from "next/server";
import { apiOrigin } from "@/lib/apiOrigin";
import { ModerationView } from "@/views/moderation/ModerationView";

// The moderators' page: never indexed (next.config.ts also sends X-Robots-Tag). Everything on it is read in the
// browser, with the moderator's session; this server sees none of it, and the API decides who is a moderator.
export const metadata: Metadata = {
  title: "Moderation",
  robots: { index: false, follow: false },
  referrer: "no-referrer",
};

export const instant = false;

export default async function Page() {
  // The API's address is read from the environment at request time, so one build serves any deployment.
  await connection();
  return <ModerationView apiOrigin={apiOrigin()} />;
}
